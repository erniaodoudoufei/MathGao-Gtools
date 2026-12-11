using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Gtools.Core;
using Microsoft.Win32;

namespace Gtools.App;

internal sealed class TodoBackupWindow : Window
{
    private readonly TodoBackupService _service;
    private readonly Action<bool> _afterRestore;
    private readonly StackPanel _layout = new() { Margin = new Thickness(12) };
    private readonly CheckBox _enabled = new() { Content = "自动备份", Margin = new Thickness(4) };
    private readonly TextBox _directory = new() { IsReadOnly = true, Margin = new Thickness(4) };
    private readonly TextBlock _status = Ui.Text("", 12);
    private readonly TextBlock _feedback = Ui.Text("", 12);
    private readonly TextBlock _preview = Ui.Text("选择备份查看待办。", 12);
    private readonly ComboBox _versions = new() { Margin = new Thickness(4), DisplayMemberPath = nameof(VersionChoice.Label) };
    private readonly ListBox _tasks = new() { Margin = new Thickness(4), Height = 255, SelectionMode = SelectionMode.Multiple };
    private readonly Button _recover;
    private readonly Button _replace;
    private TodoBackupEntry? _selected;
    private bool _busy;

    private sealed record VersionChoice(TodoBackupEntry Entry)
    {
        public string Label => $"{Entry.Content.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {Entry.Content.Board.Items.Length} 项";
    }

    private sealed record TaskChoice(TodoItem Item)
    {
        public string Label => $"{(Item.IsDone ? "☑" : "☐")} {Item.Text}";
    }

    internal TodoBackupWindow(TodoBackupService service, Action<bool> afterRestore)
    {
        _service = service;
        _afterRestore = afterRestore;
        Title = "Gtools · 待办备份";
        Width = 670;
        Height = 700;
        MinWidth = 490;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _enabled.Click += async (_, _) => await RunAsync(async () =>
        {
            await service.ConfigureAsync(_enabled.IsChecked == true, service.DirectoryPath);
            await ReloadAsync();
        });
        _layout.Children.Add(_enabled);
        _layout.Children.Add(Ui.Text("备份目录", 12));
        _layout.Children.Add(_directory);
        _layout.Children.Add(_status);
        _layout.Children.Add(Ui.Text("运行时每 5 分钟检查。当天留最近 5 份，之前 29 天每天留一份。", 12));
        var choose = Command("更换目录…", ChooseDirectoryAsync);
        choose.IsEnabled = !service.Isolated;
        AddCommands(choose, Command("打开目录", OpenDirectoryAsync), Command("立即备份", async () =>
        {
            await service.SaveNowAsync();
            await ReloadAsync();
        }));

        _layout.Children.Add(Ui.Text("查看并恢复", 15, FontWeights.SemiBold));
        _versions.SelectionChanged += (_, _) =>
        {
            if (_versions.SelectedItem is VersionChoice choice) ShowPreview(choice.Entry);
        };
        _layout.Children.Add(_versions);
        AddCommands(Command("刷新备份列表", ReloadAsync), Command("从文件打开…", OpenFileAsync));
        _layout.Children.Add(_preview);
        var taskText = new FrameworkElementFactory(typeof(TextBlock));
        taskText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TaskChoice.Label)));
        taskText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        _tasks.ItemTemplate = new DataTemplate { VisualTree = taskText };
        _tasks.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(_tasks, ScrollBarVisibility.Disabled);
        _layout.Children.Add(_tasks);
        _recover = Command("找回选中的缺失事项", RecoverAsync);
        _replace = Command("整板还原…", ReplaceAsync);
        _tasks.SelectionChanged += (_, _) => UpdateRestoreButtons();
        AddCommands(_recover, _replace);
        _layout.Children.Add(_feedback);

        Content = new ScrollViewer { Content = _layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        RenderStatus();
        UpdateRestoreButtons();
        service.Changed += RenderStatus;
        Loaded += async (_, _) => await RunAsync(ReloadAsync);
        Closing += (_, args) => args.Cancel = _busy;
        Closed += (_, _) => service.Changed -= RenderStatus;
    }

    private Button Command(string title, Func<Task> action)
    {
        var button = Ui.Button(title, async (_, _) => await RunAsync(action));
        button.Margin = new Thickness(4);
        button.Padding = new Thickness(5, 3, 5, 3);
        return button;
    }

    private void AddCommands(params Button[] buttons)
    {
        var row = new WrapPanel();
        foreach (var button in buttons) row.Children.Add(button);
        _layout.Children.Add(row);
    }

    private void RenderStatus()
    {
        _enabled.IsChecked = _service.Enabled;
        _directory.Text = _service.DirectoryPath;
        _status.Text = _service.Status;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _layout.IsEnabled = false;
        _feedback.Text = "";
        try { await action(); }
        catch (Exception ex) { _feedback.Text = $"操作未完成 · {ex.Message}"; }
        finally
        {
            _layout.IsEnabled = true;
            _busy = false;
            RenderStatus();
        }
    }

    private async Task ChooseDirectoryAsync()
    {
        var picker = new OpenFolderDialog { Title = "选择待办备份文件夹" };
        if (picker.ShowDialog(this) != true) return;
        await _service.ConfigureAsync(_service.Enabled, picker.FolderName);
        ShowPreview(null);
        await ReloadAsync();
    }

    private Task OpenDirectoryAsync()
    {
        var folder = TodoBackups.NormalizeDirectory(_service.DirectoryPath);
        if (!Directory.Exists(folder)) throw new IOException("备份目录尚未建立或目标盘不可用。");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    private async Task OpenFileAsync()
    {
        var picker = new OpenFileDialog { Title = "打开 Gtools 待办备份", Filter = "待办备份 (*.json)|*.json" };
        if (picker.ShowDialog(this) != true) return;
        var entry = await Task.Run(() => TodoBackups.Read(picker.FileName));
        _versions.SelectedIndex = -1;
        ShowPreview(entry);
    }

    private async Task ReloadAsync()
    {
        var catalog = await _service.ListAsync();
        var versions = catalog.Entries.Select(entry => new VersionChoice(entry)).ToArray();
        var selectedPath = _selected?.Path;
        _versions.ItemsSource = versions;
        _versions.SelectedItem = versions.FirstOrDefault(choice => choice.Entry.Path == selectedPath) ?? versions.FirstOrDefault();
        if (_versions.SelectedItem is null) ShowPreview(null);
        if (catalog.InvalidCount > 0) _feedback.Text = $"有 {catalog.InvalidCount} 份备份未能读取或校验。";
    }

    private void ShowPreview(TodoBackupEntry? entry)
    {
        _selected = entry;
        var original = entry?.Content.Board;
        var board = original is null ? null : TodoBackupBoard.Capture(original.Items, original.ColorOrder, original.CollapsedColors);
        _tasks.ItemsSource = board is null ? Array.Empty<TaskChoice>() : TodoBoardOrder
            .Display(board.Items, TodoBoardOrder.Groups(board.ColorOrder, board.Items)).Select(item => new TaskChoice(item)).ToArray();
        _tasks.SelectAll();
        _preview.Text = entry is null ? "暂无可预览的备份。" : $"{new VersionChoice(entry).Label} · 点任一行可切换选择。";
        UpdateRestoreButtons();
    }

    private void UpdateRestoreButtons()
    {
        _recover.IsEnabled = _tasks.SelectedItems.Count != 0;
        _replace.IsEnabled = _selected is not null;
    }

    private async Task RecoverAsync()
    {
        var items = _tasks.SelectedItems.Cast<TaskChoice>().Select(choice => choice.Item).ToArray();
        var count = await _service.RestoreMissingAsync(items);
        if (count != 0) _afterRestore(false);
        _feedback.Text = $"找回 {count} 项，已有 {items.Length - count} 项。";
    }

    private async Task ReplaceAsync()
    {
        if (_selected is not { } entry) return;
        var confirm = MessageBox.Show(this, $"用 {new VersionChoice(entry).Label} 的备份替换当前待办和分组？程序会先把当前待办另存一份。",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        var previous = await _service.RestoreBoardAsync(entry.Content.Board);
        _afterRestore(true);
        await ReloadAsync();
        _feedback.Text = $"已整板还原。恢复前备份：{previous}";
    }
}
