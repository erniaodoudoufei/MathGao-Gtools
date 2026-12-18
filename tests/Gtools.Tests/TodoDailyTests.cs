using System.Security.Cryptography;
using System.Text.Json;
using Gtools.Core;
using Microsoft.Data.Sqlite;

namespace Gtools.Tests;

public sealed class TodoDailyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Gtools.Tests", Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_root, "todo.db");

    public TodoDailyTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private LocalDatabase Database() { var db = new LocalDatabase(File); db.Initialize(); return db; }
    private static DateTime Today => DateTime.Today;
    private static TodoItem Item(LocalDatabase db, long id) => db.ListTodo().Single(x => x.Id == id);

    [Fact]
    public void DailyFlagPersistsAndCanBeTurnedOff()
    {
        var db = Database();
        var id = db.AddTodo("写日记", TodoTextColor.Green);
        Assert.False(Item(db, id).IsDaily);

        db.SetTodoDaily(id, true);
        Assert.True(Item(new LocalDatabase(File), id).IsDaily);

        db.SetTodoDaily(id, false);
        Assert.False(Item(db, id).IsDaily);
    }

    [Fact]
    public void CheckedDailyItemStaysDoneTodayAndComesBackTomorrowInItsOldPlace()
    {
        var db = Database();
        var ids = new[] { "Obsidian", "写日记", "跳绳打卡" }.Select(x => db.AddTodo(x, TodoTextColor.Green)).ToArray();
        db.SetTodoDaily(ids[1], true);
        db.UpdateTodoStyle(ids[1], true, true, TodoTextColor.Green);
        var before = Item(db, ids[1]);
        var order = db.ListTodo().Select(x => x.Id).ToArray();

        db.SetTodoDone(ids[1], true);
        Assert.Equal(0, db.ResetDailyTodos(Today));
        Assert.True(Item(db, ids[1]).IsDone);

        Assert.Equal(1, db.ResetDailyTodos(Today.AddDays(1)));
        // 回到勾选之前的样子：未完成、没有完成时间，排序、颜色、样式、每日标记都不变。
        Assert.Equal(before, Item(db, ids[1]));
        Assert.Equal(order, db.ListTodo().Select(x => x.Id));
    }

    [Fact]
    public void OnlyDailyItemsAreReset()
    {
        var db = Database();
        var once = db.AddTodo("一次性的事");
        var daily = db.AddTodo("写日记");
        db.SetTodoDaily(daily, true);
        db.SetTodoDone(once, true);
        db.SetTodoDone(daily, true);

        Assert.Equal(1, db.ResetDailyTodos(Today.AddDays(1)));
        Assert.True(Item(db, once).IsDone);
        Assert.False(Item(db, daily).IsDone);
    }

    [Fact]
    public void SkippingSeveralDaysStillResets()
    {
        var db = Database();
        var id = db.AddTodo("跳绳打卡");
        db.SetTodoDaily(id, true);
        db.SetTodoDone(id, true);

        // 程序三天没开，开机那一刻照样恢复。
        Assert.Equal(1, db.ResetDailyTodos(Today.AddDays(3)));
        Assert.False(Item(db, id).IsDone);
    }

    [Fact]
    public void ClockMovedBackwardsDoesNotReset()
    {
        var db = Database();
        var id = db.AddTodo("写日记");
        db.SetTodoDaily(id, true);
        db.SetTodoDone(id, true);

        Assert.Equal(0, db.ResetDailyTodos(Today.AddDays(-1)));
        Assert.True(Item(db, id).IsDone);
    }

    [Fact]
    public void ResettingTwiceIsANoOp()
    {
        var db = Database();
        var id = db.AddTodo("写日记");
        db.SetTodoDaily(id, true);
        db.SetTodoDone(id, true);

        Assert.Equal(1, db.ResetDailyTodos(Today.AddDays(1)));
        Assert.Equal(0, db.ResetDailyTodos(Today.AddDays(1)));
        Assert.Equal(0, db.ResetDailyTodos(Today.AddDays(2)));
    }

    [Fact]
    public void ClearCompletedKeepsDailyItems()
    {
        var db = Database();
        var once = db.AddTodo("一次性的事");
        var daily = db.AddTodo("写日记");
        db.SetTodoDaily(daily, true);
        db.SetTodoDone(once, true);
        db.SetTodoDone(daily, true);

        var history = new TodoUndoHistory(db);
        Assert.Equal(1, history.ClearCompleted());
        Assert.Equal(new[] { daily }, db.ListTodo().Select(x => x.Id));
        Assert.Equal("清除「一次性的事」", history.NextDescription);

        // 只剩每日事项打着勾：什么都不删，也不留一条空的撤销记录。
        history.Undo();
        db.SetTodoDone(once, false);
        Assert.Equal(0, history.ClearCompleted());
        Assert.False(history.CanUndo);
        Assert.Equal(2, db.ListTodo().Count);
    }

    [Fact]
    public void UndoingADeleteRestoresTheDailyFlag()
    {
        var db = Database();
        var id = db.AddTodo("写日记");
        db.SetTodoDaily(id, true);
        var history = new TodoUndoHistory(db);

        history.Delete(id);
        history.Undo();

        Assert.True(Item(db, id).IsDaily);
    }

    [Fact]
    public void LegacyDatabaseGainsTheColumnWithEveryItemNotDaily()
    {
        using (var connection = new SqliteConnection($"Data Source={File};Pooling=False"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE todo_items(id INTEGER PRIMARY KEY AUTOINCREMENT,text_value TEXT NOT NULL,
                  is_done INTEGER NOT NULL DEFAULT 0,sort_order INTEGER NOT NULL DEFAULT 0,created_at TEXT NOT NULL,completed_at TEXT,
                  is_bold INTEGER NOT NULL DEFAULT 0,is_italic INTEGER NOT NULL DEFAULT 0,text_color INTEGER NOT NULL DEFAULT 0);
                INSERT INTO todo_items VALUES(42,'合成旧任务',1,8,'2026-10-01T12:00:00+08:00','2026-10-02T12:00:00+08:00',1,0,3);
                """;
            command.ExecuteNonQuery();
        }

        var db = Database();
        var item = Assert.Single(db.ListTodo());
        Assert.False(item.IsDaily);
        Assert.Equal(new TodoItem(42, "合成旧任务", true, 8, DateTimeOffset.Parse("2026-10-01T12:00:00+08:00"),
            DateTimeOffset.Parse("2026-10-02T12:00:00+08:00"), true, false, TodoTextColor.Green), item);

        // 旧的已完成事项不会因为升级而被当成每日事项复位；再次初始化也不出错。
        Assert.Equal(0, db.ResetDailyTodos(Today.AddDays(30)));
        Database();
        Assert.True(Assert.Single(db.ListTodo()).IsDone);
    }

    [Fact]
    public void BackupsOfOrdinaryItemsSerializeExactlyAsBefore()
    {
        // 备份文件对 JSON 算 SHA256。普通事项如果多写出一个 isDaily:false，旧备份会全部校验失败。
        var item = new TodoItem(1, "普通事项", true, 3, DateTimeOffset.Parse("2026-11-20T08:00:00+08:00"),
            DateTimeOffset.Parse("2026-11-20T09:00:00+08:00"), true, false, TodoTextColor.Purple);
        var json = JsonSerializer.Serialize(item, GtoolsJson.Options);
        Assert.DoesNotContain("isDaily", json, StringComparison.OrdinalIgnoreCase);

        var daily = JsonSerializer.Serialize(item with { IsDaily = true }, GtoolsJson.Options);
        Assert.Contains("\"isDaily\": true", daily);
    }

    [Fact]
    public void BackupWrittenByTheOldVersionStillValidates()
    {
        // 按 1.1.29 的条目结构（没有 IsDaily）写一份备份，校验值也按旧结构计算，再用新代码读取。
        var created = new DateTimeOffset(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);
        var oldItem = new
        {
            Id = 7L, Text = "旧版备份里的事项", IsDone = false, SortOrder = 2,
            CreatedAt = DateTimeOffset.Parse("2026-11-20T08:00:00+08:00"), CompletedAt = (DateTimeOffset?)null,
            IsBold = false, IsItalic = true, TextColor = TodoTextColor.Green
        };
        var content = new { CreatedUtc = created, Board = new { Items = new[] { oldItem }, ColorOrder = new[] { 1, 3 }, CollapsedColors = Array.Empty<int>() } };
        var compact = new JsonSerializerOptions(GtoolsJson.Options) { WriteIndented = false };
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content, compact)));
        var path = Path.Combine(_root, "Gtools-todo-20261121-100000000-legacy.json");
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(new { Format = "GtoolsTodoBackup", Version = 1, Content = content, Sha256 = hash }, GtoolsJson.Options));

        var restored = Assert.Single(TodoBackups.Read(path).Content.Board.Items);
        Assert.Equal("旧版备份里的事项", restored.Text);
        Assert.False(restored.IsDaily);
        Assert.Equal(0, TodoBackups.List(_root).InvalidCount);
    }

    [Fact]
    public void BackupRoundTripKeepsTheDailyFlagAndRestoresIt()
    {
        var db = Database();
        var daily = db.AddTodo("跳绳打卡");
        db.SetTodoDaily(daily, true);
        db.AddTodo("一次性的事");
        var folder = Path.Combine(_root, "backups");
        var saved = new TodoBackups().Save(folder, TodoBackupBoard.Capture(db.ListTodo().ToArray(), null, null));

        var board = TodoBackups.Read(saved.Latest.Path).Content.Board;
        Assert.True(board.Items.Single(x => x.Id == daily).IsDaily);
        Assert.False(board.Items.Single(x => x.Id != daily).IsDaily);

        db.ReplaceTodos([]);
        db.ReplaceTodos(board.Items);
        Assert.True(Item(db, daily).IsDaily);
    }
}
