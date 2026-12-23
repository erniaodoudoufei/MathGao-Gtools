using Gtools.App;
using Gtools.Core;
using System.Net;
using System.Net.Http.Json;

namespace Gtools.Tests;

public sealed class TodoSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),"Gtools.Tests",Guid.NewGuid().ToString("N"));
    private readonly LocalDatabase _db;
    private readonly string _board = Guid.NewGuid().ToString("N");
    private static readonly int[] Order = [1,5,3,4,2];
    private string FilePath => Path.Combine(_root, "db.sqlite");
    public TodoSyncTests()
    {
        _db = new LocalDatabase(FilePath);
        _db.Initialize();
    }

    public void Dispose() => Directory.Delete(_root, true);

    private TodoReply Reply(SyncTodo[] items, long version = 1, params string[] deleted) =>
        new(_board, version, Order, items, deleted, true, 0);

    private void Seed()
    {
        _db.AddTodo("同名", TodoTextColor.Purple);
        var b = _db.AddTodo("同名", TodoTextColor.Red);
        _db.UpdateTodoStyle(b, true, true, TodoTextColor.Red);
        _db.SetTodoDaily(b, true);
        _db.SetTodoDone(b, true);
    }

    [Fact]
    public void FirstMergePreservesDuplicatesIdentitiesDatesAndExistingWebItems()
    {
        Seed();
        var before = _db.ListTodo().ToArray();
        var start = _db.PrepareTodoSync(Order);
        Assert.Equal(Order, start.Request.Groups);
        Assert.All(start.Request.Changes, c => Assert.Null(c.Before));
        var extra = start.Sent.Values.First() with { Id = Guid.NewGuid().ToString("N"), Text = "来自手机" };
        Assert.True(_db.AcceptTodoSync(start, Reply([..start.Sent.Values,extra]), _root, []));
        var after = new LocalDatabase(FilePath).ListTodo();
        Assert.Equal(3, after.Count);
        foreach (var item in before) Assert.Contains(item, after);
        Assert.Contains(after, i => i.Text == extra.Text);
        Assert.Empty(_db.PrepareTodoSync(Order).Request.Changes);
    }

    [Fact]
    public void CrashOrNetworkLossReplaysExactBatchThenUploadsNewerEdits()
    {
        Seed();
        var send = _db.PrepareTodoSync(Order);
        var (id, old) = send.Sent.First();
        _db.UpdateTodoText(id,"请求发出后又修改");
        var retry = new LocalDatabase(FilePath).PrepareTodoSync(Order);
        Assert.Equal(send.Request.Batch, retry.Request.Batch);
        Assert.Equal(old, retry.Sent[id]);
        _db.AcceptTodoSync(retry, Reply([..retry.Sent.Values]), _root, []);
        var delta = Assert.Single(_db.PrepareTodoSync(Order).Request.Changes);
        Assert.Equal(old,delta.Before);
        Assert.Equal("请求发出后又修改",delta.After!.Text);
    }

    [Fact]
    public void TruncatedBoardWrongOwnerAndMissingDeletionNeverRemoveLocalRows()
    {
        Seed();
        var batch = _db.PrepareTodoSync(Order);
        var copy = _db.ListTodo().ToArray();
        Assert.Throws<InvalidDataException>(() => _db.AcceptTodoSync(batch, Reply([]),_root,[]));
        _db.AcceptTodoSync(batch,Reply([..batch.Sent.Values]),_root,[]);
        var poll = _db.PrepareTodoSync(Order);
        Assert.Throws<InvalidDataException>(() => _db.AcceptTodoSync(poll, Reply([],2),_root,[]));
        Assert.Throws<InvalidDataException>(() => _db.AcceptTodoSync(poll, Reply([],2) with { BoardId = Guid.NewGuid().ToString("N") },_root,[]));
        Assert.Equal(copy, _db.ListTodo());
    }

    [Fact]
    public void PhoneEditCheckAndDeleteRetainVerifiedBackupAndLocalIds()
    {
        Seed();
        var before = _db.ListTodo().ToArray();
        var batch = _db.PrepareTodoSync(Order);
        _db.AcceptTodoSync(batch,Reply([..batch.Sent.Values]),_root,[]);
        var (id, item) = batch.Sent.First();
        var second = batch.Sent.Last().Value;
        var poll = _db.PrepareTodoSync(Order);
        var change = item with { Text="手机修改", CompletedAt=DateTimeOffset.UnixEpoch, Bold=true, Color=3 };
        _db.AcceptTodoSync(poll, Reply([change],2,second.Id),_root,[]);
        var row = Assert.Single(_db.ListTodo());
        Assert.Equal(id,row.Id);
        Assert.True(row.IsDone && row.IsBold);
        Assert.Equal(TodoTextColor.Green,row.TextColor);
        Assert.Equal("手机修改",row.Text);
        Assert.Equal(before,Assert.Single(TodoBackups.List(_root).Entries).Content.Board.Items);
        Assert.Empty(_db.PrepareTodoSync(Order).Request.Changes);
    }

    [Fact]
    public void DesktopDeleteUndoDuringFlightCannotBeLost()
    {
        Seed();
        var start = _db.PrepareTodoSync(Order);
        _db.AcceptTodoSync(start,Reply([..start.Sent.Values]),_root,[]);
        var row = _db.ListTodo().First();
        _db.DeleteTodo(row.Id);
        var delete = _db.PrepareTodoSync(Order);
        var change = Assert.Single(delete.Request.Changes);
        Assert.Null(change.After);
        _db.RestoreTodo([row]);
        _db.AcceptTodoSync(delete,Reply([..delete.Sent.Values],2,change.Before!.Id),_root,[]);
        var restore = Assert.Single(_db.PrepareTodoSync(Order).Request.Changes);
        Assert.Null(restore.Before);
        Assert.NotNull(restore.After);
        Assert.Contains(row,_db.ListTodo());
    }

    // Opt-in cross-project smoke test. Only a development server on loopback with
    // a disposable test account can be used. No production credentials or data.
    [LoopbackFact]
    [Trait("Category", "Loopback")]
    public async Task LiveIsolatedScheduleRoundTrip()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("GTOOLS_TEST_SCHEDULE_PORT")!);
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/api/") };
        (await browser.PostAsJsonAsync("login",new {username="trial",password="isolated-local-test"})).EnsureSuccessStatusCode();
        browser.DefaultRequestHeaders.Add("X-Gtools-Pair","1");
        var pair = await browser.PostAsJsonAsync("gtools/code",new {});
        var code = (await pair.Content.ReadFromJsonAsync<Dictionary<string,string>>())!["code"];
        using var desktop = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false }) { BaseAddress=new Uri(browser.BaseAddress,"gtools/") };
        var client = new TodoSyncClient(desktop);
        var token = await client.PairAsync(code,default);
        await Assert.ThrowsAsync<HttpRequestException>(()=>client.PairAsync(code,default));
        Seed();
        var batch = _db.PrepareTodoSync(Order);
        var first = await client.SendAsync(token,batch.Request,default);
        var replay = await client.SendAsync(token,batch.Request,default);
        Assert.Equal(first!.Version,replay!.Version);
        _db.AcceptTodoSync(batch, replay, _root, []);
        var poll = _db.PrepareTodoSync(Order);
        Assert.Empty(poll.Request.Changes);
        Assert.Null(await client.SendAsync(token,poll.Request,default));
        var (id, old) = batch.Sent.First();
        var fromWeb = old with { Text = "在手机上编辑", CompletedAt = DateTimeOffset.UtcNow };
        var post = new TodoExchange(first.BoardId, first.Version, Guid.NewGuid().ToString("N"), null,[new(old,fromWeb)]);
        (await browser.PostAsJsonAsync("gtools/board",post)).EnsureSuccessStatusCode();
        _db.UpdateTodoStyle(id,true,false,TodoTextColor.Green);
        var changes = _db.PrepareTodoSync(Order);
        var merged = await client.SendAsync(token, changes.Request,default);
        _db.AcceptTodoSync(changes,merged!,_root,[]);
        var row = _db.ListTodo().Single(i=>i.Id==id);
        Assert.True(row.IsDone && row.IsBold);
        Assert.Equal(fromWeb.Text,row.Text);
        Assert.Empty(_db.PrepareTodoSync(Order).Request.Changes);
        _db.DeleteTodo(id);
        var delete = _db.PrepareTodoSync(Order);
        var gone = await client.SendAsync(token,delete.Request,default);
        Assert.Contains(old.Id,gone!.Deleted);
        Assert.DoesNotContain((await browser.GetFromJsonAsync<TodoReply>("gtools/board"))!.Items,x=>x.Id==old.Id);
        (await browser.DeleteAsync("gtools/device")).EnsureSuccessStatusCode();
        var denied = await Assert.ThrowsAsync<HttpRequestException>(()=>client.SendAsync(token,poll.Request,default));
        Assert.Equal(HttpStatusCode.Unauthorized,denied.StatusCode);
    }

    private sealed class LoopbackFactAttribute : FactAttribute
    {
        public LoopbackFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GTOOLS_TEST_SCHEDULE_PORT")))
                Skip = "仅在一次性课程表测试服务启动后执行";
        }
    }
}
