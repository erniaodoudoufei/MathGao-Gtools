using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;
using Gtools.Core;

namespace Gtools.App;

internal sealed class TodoSyncClient(HttpClient http)
{
    private sealed record PairResponse(string Token);

    internal async Task<string> PairAsync(string code, CancellationToken cancel)
    {
        using var response = await http.PostAsJsonAsync("pair", new { code }, cancel);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<PairResponse>(cancel);
        return reply?.Token is { Length: 43 } token ? token : throw new InvalidDataException();
    }

    internal async Task<TodoReply?> SendAsync(string token, TodoExchange payload, CancellationToken cancel)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "device/sync");
        message.Headers.Authorization = new("Bearer", token);
        message.Content = JsonContent.Create(payload);
        using var response = await http.SendAsync(message, cancel);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.NoContent && payload.BoardId != null
            && payload.Changes.Length == 0 && payload.Groups == null) return null;
        return await response.Content.ReadFromJsonAsync<TodoReply>(cancel) ?? throw new InvalidDataException();
    }
}

// Only this service can read the dedicated, per-Windows-user credential. No
// credentials, pairing codes, URLs with query strings, or task contents in logs.
internal sealed class TodoSyncService(LocalDatabase db, GtoolsSettings settings, Func<bool> busy,
    Action refresh, Action<string> notify) : IDisposable
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri("https://ke.mathgao.com/api/gtools/"), Timeout = TimeSpan.FromSeconds(12)
    };
    private readonly TodoSyncClient _client = new(Http);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly CancellationTokenSource _stop = new();
    private static string Credential => Path.Combine(AppPaths.Data, "todo-device.bin");
    private static string Safety => Path.Combine(AppPaths.Root, "TodoSyncBackups");
    private string? _token;
    private bool _running;
    private bool _warned;
    private bool _stopped;
    private int _failures;
    internal bool Connected => _token != null;
    internal string Status { get; private set; } = "未连接，待办仅保存在本机";
    internal event Action? Changed;

    internal void Start()
    {
        _timer.Tick += Tick;
        if (!File.Exists(Credential)) return;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Credential), null, DataProtectionScope.CurrentUser);
            _token = Encoding.UTF8.GetString(bytes);
            _ = SyncAsync();
        }
        catch (Exception ex) { Error(ex); }
    }

    private void Tick(object? sender, EventArgs args) => _ = SyncAsync();

    private void Schedule()
    {
        if (!Connected || _stopped) return;
        _timer.Interval = TimeSpan.FromSeconds(_failures == 0 ? 8 : Math.Min(120, 8 << Math.Min(4, _failures)));
        _timer.Start();
    }

    internal async Task ConnectAsync(string code)
    {
        if (_running || _stopped) return;
        _running = true;
        try
        {
            var token = await _client.PairAsync(code.Trim().Replace("-", "").Replace(" ", ""), _stop.Token);
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Credential + ".tmp", encrypted);
            File.Move(Credential + ".tmp", Credential, true);
            _token = token;
            _failures = 0;
        }
        catch (Exception ex)
        {
            Status = ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized }
                ? "配对码已过期或不正确，请重新生成。" : "配对失败，请检查网络后重试。";
            return;
        }
        finally { _running = false; Changed?.Invoke(); }
        await SyncAsync();
    }

    internal void Disconnect()
    {
        if (_running) return;
        try
        {
            File.Delete(Credential);
            _timer.Stop();
            _token = null;
            Status = "已停止同步，两端待办均保留。可在课表中解除配对。";
        }
        catch (IOException) { Status = "断开失败，请重试。"; }
        catch (UnauthorizedAccessException) { Status = "无法移除本机凭据。"; }
        Changed?.Invoke();
    }

    internal async Task SyncAsync()
    {
        if (_stopped || _running || _token is null) return;
        _timer.Stop();
        if (busy()) { Schedule(); return; }
        _running = true;
        Changed?.Invoke();
        try
        {
            var order = settings.TodoColorGroupOrder?.ToArray();
            var folded = settings.TodoCollapsedColorGroups.ToArray();
            var batch = await Task.Run(() =>
            {
                var prepared = db.PrepareTodoSync(order);
                if (prepared.Request.BoardId == null)
                {
                    var board = TodoBackupBoard.Capture(db.ListTodo().ToArray(), order, folded);
                    new TodoBackups().Save(Path.Combine(Safety, "BeforeFirstSync"), board, prune: false);
                }
                return prepared;
            }, _stop.Token);
            var reply = await _client.SendAsync(_token, batch.Request, _stop.Token);
            if (_stopped || busy()) return;
            if (reply != null)
            {
                var changed = await Task.Run(() => db.AcceptTodoSync(batch, reply, Safety, folded), _stop.Token);
                if (!_stopped && changed) refresh();
                if (reply.Conflicts > 0 && !_stopped) notify("两端同时修改过待办，请核对保留的内容。");
            }
            _failures = 0;
            _warned = false;
            Status = $"已连接 · 最近同步 {DateTime.Now:MM-dd HH:mm:ss}";
        }
        catch (Exception ex) when (!_stopped) { Error(ex); }
        catch (Exception) when (_stopped) { }
        finally
        {
            _running = false;
            if (!_stopped) { Schedule(); Changed?.Invoke(); }
        }
    }

    private void Error(Exception ex)
    {
        _failures++;
        Status = ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } or CryptographicException =>
                "连接已失效，请在课表重新配对。",
            InvalidDataException or HttpRequestException { StatusCode: HttpStatusCode.Conflict } =>
                "同步内容有冲突，已保留本地数据。请先检查备份。",
            IOException or UnauthorizedAccessException => "请检查本地同步备份目录，稍后自动重试。",
            _ => "同步暂未完成，本地修改已保留，将自动重试。"
        };
        DiagnosticLog.Write("todo-sync", "exchange.failed", ex.GetType().Name, "Warning");
        if (!_warned && (_failures >= 3 || ex is CryptographicException or InvalidDataException))
        {
            _warned = true;
            notify(Status);
        }
    }

    internal void Show(Window? owner)
    {
        var win = new Window { Title = "Gtools · 课程表待办同步", Width = 440, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
        if (owner != null) win.Owner = owner;
        var panel = new StackPanel { Margin = new Thickness(20) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12), FontSize = 15 };
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "在 ke.mathgao.com 打开「待办 → 连接电脑」，输入 5 分钟内有效的配对码。仅同步待办，首次合并前会自动备份。", TextWrapping = TextWrapping.Wrap });
        var code = new PasswordBox { Margin = new Thickness(0,10,0,10), Padding = new Thickness(7), MaxLength = 32 };
        panel.Children.Add(code);
        var buttons = new WrapPanel();
        var pair = Ui.Button("配对并同步", async (_,_) => { await ConnectAsync(code.Password); code.Clear(); });
        var now = Ui.Button("立即同步", async (_,_) => await SyncAsync());
        var stop = Ui.Button("断开本机", (_,_) => Disconnect());
        buttons.Children.Add(pair);buttons.Children.Add(now);buttons.Children.Add(stop);panel.Children.Add(buttons);
        void Update()
        {
            status.Text = _running ? "正在同步…" : Status;
            pair.IsEnabled = !_running && code.Password.Length >= 16;
            now.IsEnabled = stop.IsEnabled = !_running && Connected;
        }
        code.PasswordChanged += (_,_) => Update();
        Changed += Update;
        win.Closed += (_,_) => Changed -= Update;
        win.Content = panel;
        Update();
        win.ShowDialog();
    }

    public void Dispose()
    {
        if (_stopped) return;
        _stopped = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        _stop.Cancel();
        _stop.Dispose();
    }
}
