using Gtools.App;
using Gtools.Core;

namespace Gtools.Tests;

public sealed class TodoBackupTests
{
    private static readonly DateTimeOffset Today = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);
    private sealed class TestTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static TodoBackupBoard Board(params TodoItem[] items) => TodoBackupBoard.Capture(items,
        [(int)TodoTextColor.Red, (int)TodoTextColor.Purple, (int)TodoTextColor.Green], [(int)TodoTextColor.Purple]);

    [Fact]
    public void SnapshotPreservesTheBoardAndDeduplicatesAcrossRestarts()
    {
        using var fixture = new ClipboardFixture();
        var path = Path.Combine(fixture.Root, "snapshots");
        var clock = new TestTime(Today);
        var item = new TodoItem(1, "合成长期事项\n第二行", true, -3, Today.ToOffset(TimeSpan.FromHours(8)),
            Today.AddHours(1), true, true, TodoTextColor.Purple);
        var original = Board(item);
        var written = new TodoBackups(clock).Save(path, original);
        Assert.True(written.Created);
        var restored = TodoBackups.Read(written.Latest.Path).Content.Board;
        Assert.Equal(original.Items, restored.Items);
        Assert.Equal(original.ColorOrder, restored.ColorOrder);
        Assert.Equal(original.CollapsedColors, restored.CollapsedColors);
        clock.Now = Today.AddDays(2);
        var unchanged = new TodoBackups(clock).Save(path, original);
        Assert.False(unchanged.Created);
        Assert.Equal(written.Latest.Path, unchanged.Latest.Path);
        Assert.Single(Directory.GetFiles(path));
        Assert.True(new TodoBackups(clock).Save(path, original with { CollapsedColors = [] }).Created);
    }

    [Fact]
    public void RetentionKeepsFiveTodayAndDailyVersionsForThePrevious29Days()
    {
        using var fixture = new ClipboardFixture();
        var path = Path.Combine(fixture.Root, "snapshots");
        var clock = new TestTime(Today);
        var store = new TodoBackups(clock);
        string Save(DateTimeOffset date)
        {
            clock.Now = date;
            return store.Save(path, Board(), force: true, prune: false).Latest.Path;
        }
        var expired = Save(Today.AddDays(-30));
        var boundary = Save(Today.AddDays(-29));
        var yesterdayEarlier = Save(Today.AddDays(-1));
        var yesterdayLatest = Save(Today.AddDays(-1).AddMinutes(1));
        var todayPaths = Enumerable.Range(0, 6).Select(i => Save(Today.AddMinutes(i))).ToArray();
        var unrelated = Path.Combine(path, "important.json");
        File.WriteAllText(unrelated, "{}");
        var broken = Path.Combine(path, "Gtools-todo-unreadable.json");
        File.WriteAllText(broken, """{"format":"GtoolsTodoBackup","version":1}""");

        Assert.False(store.Save(path, Board()).Created);
        Assert.Equal(7, TodoBackups.List(path).Entries.Length);
        Assert.Equal(1, TodoBackups.List(path).InvalidCount);
        Assert.True(File.Exists(boundary) && File.Exists(yesterdayLatest));
        Assert.All(todayPaths.Skip(1), file => Assert.True(File.Exists(file)));
        Assert.All(new[] { expired, yesterdayEarlier, todayPaths[0] }, file => Assert.False(File.Exists(file)));
        Assert.True(File.Exists(unrelated) && File.Exists(broken));

        clock.Now = Today.AddDays(90);
        Assert.False(store.Save(path, Board()).Created);
        Assert.Equal(todayPaths[^1], Assert.Single(TodoBackups.List(path).Entries).Path);
    }

    [Fact]
    public async Task UnavailableTargetReportsFailureAndRetriesWithoutTouchingOtherFiles()
    {
        using var fixture = new ClipboardFixture();
        var blocked = Path.Combine(fixture.Root, "offline");
        File.WriteAllText(blocked, "occupied");
        var target = Path.Combine(blocked, "snapshots");
        var settings = new SettingsStore(Path.Combine(fixture.Root, "settings.json"));
        var service = new TodoBackupService(fixture.Database, settings, target);
        await service.CheckAsync();
        Assert.Contains("备份失败", service.Status);
        Assert.Equal("occupied", File.ReadAllText(blocked));
        File.Delete(blocked);
        Directory.CreateDirectory(blocked);
        await service.CheckAsync();
        Assert.Contains("备份已校验", service.Status);
        Assert.Single(TodoBackups.List(target).Entries);
        await service.ConfigureAsync(false, target);
        fixture.Database.AddTodo("合成暂停期间任务");
        await service.CheckAsync();
        Assert.Single(TodoBackups.List(target).Entries);
        await service.SaveNowAsync();
        Assert.Equal(2, TodoBackups.List(target).Entries.Length);
    }

    [Fact]
    public void AlteredContentIsRejectedAndDoesNotPreventCreatingAValidBackup()
    {
        using var fixture = new ClipboardFixture();
        var path = Path.Combine(fixture.Root, "snapshots");
        var backup = new TodoBackups(new TestTime(Today));
        var original = Board(new TodoItem(1, "original", false, 0, Today, null));
        var first = backup.Save(path, original).Latest.Path;
        File.WriteAllText(first, File.ReadAllText(first).Replace("original", "altered", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => TodoBackups.Read(first));
        Assert.True(backup.Save(path, original).Created);
        Assert.Equal(1, TodoBackups.List(path).InvalidCount);
        Assert.True(File.Exists(first));
    }

    [Fact]
    public async Task MergeKeepsEditsAndFullRestoreProtectsThePreviousBoard()
    {
        using var fixture = new ClipboardFixture();
        var db = fixture.Database;
        var target = Path.Combine(fixture.Root, "snapshots");
        var settingsFile = Path.Combine(fixture.Root, "settings.json");
        var settings = new SettingsStore(settingsFile);
        var service = new TodoBackupService(db, settings, target);
        var original = db.AddTodo("原有待办");
        var removed = db.AddTodo("合成被删除任务", TodoTextColor.Purple);
        db.SetTodoDone(removed, true);
        var snapshot = Board(db.ListTodo().ToArray());
        db.UpdateTodoText(original, "后来编辑");
        db.DeleteTodo(removed);
        db.AddTodo("后来新增");
        var vocabulary = db.AddVocabulary("synthetic", "定义", "", "", "");

        Assert.Equal(1, await service.RestoreMissingAsync(snapshot.Items));
        Assert.Equal(0, await service.RestoreMissingAsync(snapshot.Items));
        Assert.Equal("后来编辑", db.ListTodo().Single(item => item.Id == original).Text);
        Assert.Equal(snapshot.Items.Single(item => item.Id == removed), db.ListTodo().Single(item => item.Id == removed));
        var before = db.ListTodo().ToArray();
        var protectedPath = await service.RestoreBoardAsync(snapshot);
        Assert.Equal(before, TodoBackups.Read(protectedPath).Content.Board.Items);
        Assert.Equal(snapshot.Items, db.ListTodo());
        Assert.Equal(vocabulary, Assert.Single(db.SearchVocabulary("synthetic")).Id);
        var reloaded = new SettingsStore(settingsFile);
        await reloaded.LoadAsync();
        Assert.Equal(snapshot.ColorOrder, reloaded.Current.TodoColorGroupOrder);
        Assert.Equal(snapshot.CollapsedColors, reloaded.Current.TodoCollapsedColorGroups);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullRestoreLeavesCurrentBoardIntactWhenSafetyCopyOrSettingsWriteFails(bool blockBackup)
    {
        using var fixture = new ClipboardFixture();
        var target = Path.Combine(fixture.Root, "snapshots");
        var settingsFile = Path.Combine(fixture.Root, "settings.json");
        if (blockBackup) File.WriteAllText(target, "occupied");
        else Directory.CreateDirectory(settingsFile + ".tmp");
        var store = new SettingsStore(settingsFile);
        var db = fixture.Database;
        db.AddTodo("当前待办");
        var before = db.ListTodo().ToArray();
        var service = new TodoBackupService(db, store, target);
        await Assert.ThrowsAnyAsync<Exception>(() => service.RestoreBoardAsync(Board()));
        Assert.Equal(before, db.ListTodo());
        Assert.Null(store.Current.TodoColorGroupOrder);
        if (!blockBackup) Assert.Equal(before, Assert.Single(TodoBackups.List(target).Entries).Content.Board.Items);
    }

    [Fact]
    public async Task LegacyDefaultRestoresAsBlueWithoutChangingTheBackupFile()
    {
        using var fixture = new ClipboardFixture();
        var directory = Path.Combine(fixture.Root, "external");
        var target = Path.Combine(fixture.Root, "snapshots");
        var settings = new SettingsStore(Path.Combine(fixture.Root, "settings.json"));
        var old = new TodoItem(42, "合成未设色任务", false, -6, Today, null, true, true, TodoTextColor.Default);
        var legacy = new TodoBackupBoard([old], [1, 0, 5, 4, 3, 2], [0, 4]);
        var path = new TodoBackups(new TestTime(Today)).Save(directory, legacy).Latest.Path;
        var bytes = File.ReadAllBytes(path);
        var verified = TodoBackups.Read(path).Content.Board;
        Assert.Equal(TodoTextColor.Default, Assert.Single(verified.Items).TextColor);
        var service = new TodoBackupService(fixture.Database, settings, target);
        Assert.Equal(1, await service.RestoreMissingAsync(verified.Items));
        var blue = old with { TextColor = TodoTextColor.Blue };
        Assert.Equal(blue, Assert.Single(fixture.Database.ListTodo()));
        fixture.Database.DeleteTodo(old.Id);
        await service.RestoreBoardAsync(verified);
        Assert.Equal(blue, Assert.Single(fixture.Database.ListTodo()));
        Assert.Equal(new[] { 1, 5, 4, 3, 2 }, settings.Current.TodoColorGroupOrder);
        Assert.Equal(new[] { 4 }, settings.Current.TodoCollapsedColorGroups);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
