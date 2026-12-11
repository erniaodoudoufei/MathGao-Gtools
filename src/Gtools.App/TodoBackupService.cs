using System.Windows.Threading;
using Gtools.Core;
using Microsoft.Win32;

namespace Gtools.App;

internal sealed class TodoBackupService(LocalDatabase database, SettingsStore store, string? isolatedDirectory)
{
    private readonly TodoBackups _backups = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(5) };
    private bool _running;
    private string? _message;
    private DateTimeOffset? _lastSaved;

    internal bool Isolated => isolatedDirectory is not null;
    internal bool Enabled => store.Current.TodoBackupEnabled;
    internal string DirectoryPath => isolatedDirectory ?? store.Current.TodoBackupDirectory;
    internal string Status
    {
        get
        {
            var saved = _lastSaved is { } time ? $"最近成功备份 {time.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "当前目录尚无已确认的备份";
            return $"{saved} · {(_message ?? (Enabled ? "等待检查" : "自动备份已暂停"))}";
        }
    }
    internal event Action? Changed;

    internal void Start()
    {
        _running = true;
        _timer.Tick += OnTick;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        _timer.Start();
        _ = CheckAsync();
    }

    internal void Stop()
    {
        if (!_running) return;
        _running = false;
        _timer.Stop();
        _timer.Tick -= OnTick;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
    }

    private void OnTick(object? sender, EventArgs args) => _ = CheckAsync();

    private void OnPowerChanged(object? sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume)
            _ = _timer.Dispatcher.InvokeAsync(() => { if (_running) _ = CheckAsync(); });
    }

    internal async Task ConfigureAsync(bool enabled, string path)
    {
        var target = TodoBackups.NormalizeDirectory(isolatedDirectory ?? path);
        await _operations.WaitAsync();
        try
        {
            var previousEnabled = Enabled;
            var previousPath = store.Current.TodoBackupDirectory;
            store.Current.TodoBackupEnabled = enabled;
            if (!Isolated) store.Current.TodoBackupDirectory = target;
            try { await store.SaveAsync(); }
            catch
            {
                store.Current.TodoBackupEnabled = previousEnabled;
                store.Current.TodoBackupDirectory = previousPath;
                throw;
            }
            if (!Isolated && !string.Equals(previousPath, target, StringComparison.OrdinalIgnoreCase)) _lastSaved = null;
            _message = enabled ? "等待检查" : "自动备份已暂停";
            Changed?.Invoke();
        }
        finally { _operations.Release(); }
        if (enabled) await CheckAsync();
    }

    internal async Task CheckAsync()
    {
        if (!Enabled || !_operations.Wait(0)) return;
        try { await SaveAsync(force: false); }
        catch (Exception ex)
        {
            _message = $"备份失败 · {ex.Message} · 将自动重试";
            DiagnosticLog.Write("todo-backup", "save.failed", ex.GetType().Name, "Warning");
            Changed?.Invoke();
        }
        finally { _operations.Release(); }
    }

    internal async Task SaveNowAsync()
    {
        await _operations.WaitAsync();
        try { await SaveAsync(force: true); }
        catch (Exception ex)
        {
            _message = $"备份失败 · {ex.Message}";
            Changed?.Invoke();
            throw;
        }
        finally { _operations.Release(); }
    }

    private async Task<TodoBackupResult> SaveAsync(bool force, bool prune = true)
    {
        var path = DirectoryPath;
        var order = store.Current.TodoColorGroupOrder?.ToArray();
        var collapsed = store.Current.TodoCollapsedColorGroups?.ToArray();
        var result = await Task.Run(() =>
        {
            var board = TodoBackupBoard.Capture(database.ListTodo().ToArray(), order, collapsed);
            return _backups.Save(path, board, force, prune);
        });
        _lastSaved = result.Latest.Content.CreatedUtc;
        _message = result.CleanupFailed ? "备份可用，部分旧文件暂时无法清理"
            : result.Created ? "备份已校验" : "内容无变化";
        Changed?.Invoke();
        return result;
    }

    internal async Task<TodoBackupCatalog> ListAsync()
    {
        await _operations.WaitAsync();
        try
        {
            var path = DirectoryPath;
            var catalog = await Task.Run(() => TodoBackups.List(path));
            _lastSaved = catalog.Entries.FirstOrDefault()?.Content.CreatedUtc;
            Changed?.Invoke();
            return catalog;
        }
        finally { _operations.Release(); }
    }

    internal async Task<int> RestoreMissingAsync(TodoItem[] items)
    {
        await _operations.WaitAsync();
        try { return await Task.Run(() => database.RestoreMissingTodos(items)); }
        finally { _operations.Release(); }
    }

    internal async Task<string> RestoreBoardAsync(TodoBackupBoard board)
    {
        await _operations.WaitAsync();
        try
        {
            var previous = await SaveAsync(force: true, prune: false);
            var oldOrder = store.Current.TodoColorGroupOrder;
            var oldCollapsed = store.Current.TodoCollapsedColorGroups;
            var normalized = TodoBackupBoard.Capture(board.Items, board.ColorOrder, board.CollapsedColors);
            store.Current.TodoColorGroupOrder = normalized.ColorOrder;
            store.Current.TodoCollapsedColorGroups = normalized.CollapsedColors;
            var settingsSaved = false;
            try
            {
                await store.SaveAsync();
                settingsSaved = true;
                await Task.Run(() => database.ReplaceTodos(normalized.Items));
            }
            catch
            {
                store.Current.TodoColorGroupOrder = oldOrder;
                store.Current.TodoCollapsedColorGroups = oldCollapsed;
                if (settingsSaved)
                {
                    try { await store.SaveAsync(); }
                    catch (Exception ex)
                    {
                        throw new IOException($"待办未替换，分组设置回滚失败。恢复前备份：{previous.Latest.Path}", ex);
                    }
                }
                throw;
            }
            return previous.Latest.Path;
        }
        finally { _operations.Release(); }
    }
}
