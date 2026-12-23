using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Gtools.Core;

// Timestamps on the wire have microsecond precision. Original desktop timestamps
// remain untouched when an acknowledgement only changes text, style or ordering.
internal sealed record SyncTodo(string Id, string Text, int Order, int Color, bool Bold, bool Italic,
    bool Daily, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt)
{
    private static DateTimeOffset Wire(DateTimeOffset time) => time.AddTicks(-(time.Ticks % 10)).ToUniversalTime();

    internal static SyncTodo From(TodoItem item, string id) => new(id, item.Text, item.SortOrder,
        (int)item.TextColor, item.IsBold, item.IsItalic, item.IsDaily, Wire(item.CreatedAt),
        item.IsDone ? Wire(item.CompletedAt ?? item.CreatedAt) : null);

    internal TodoItem Local(long id, TodoItem? old = null) => new(id, Text, CompletedAt.HasValue, Order,
        old?.CreatedAt ?? CreatedAt, old?.CompletedAt is { } done && Wire(done) == CompletedAt ? done : CompletedAt,
        Bold, Italic, (TodoTextColor)Color, Daily);
}

internal sealed record TodoChange(SyncTodo? Before, SyncTodo? After);
internal sealed record TodoExchange(string? BoardId, long Version, string Batch, int[]? Groups, TodoChange[] Changes);
internal sealed record TodoReply(string BoardId, long Version, int[] Groups, SyncTodo[] Items,
    string[] Deleted, bool Paired, int Conflicts);
internal sealed record TodoBatch(TodoExchange Request, Dictionary<long, SyncTodo> Sent);
internal sealed record TodoCheckpoint(string? BoardId, long Version, int[]? Groups,
    Dictionary<long, SyncTodo> Baseline, TodoBatch? Pending);

public sealed partial class LocalDatabase
{
    private static TodoCheckpoint ReadCheckpoint(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS todo_checkpoint (id INTEGER PRIMARY KEY, checkpoint TEXT NOT NULL);
            SELECT checkpoint FROM todo_checkpoint WHERE id=1
            """;
        return cmd.ExecuteScalar() is string saved
            ? JsonSerializer.Deserialize<TodoCheckpoint>(saved) ?? throw new InvalidDataException()
            : new(null, 0, null, [], null);
    }

    private static void WriteCheckpoint(SqliteConnection db, SqliteTransaction tx, TodoCheckpoint state)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO todo_checkpoint(id,checkpoint) VALUES (1,$data)";
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(state));
        cmd.ExecuteNonQuery();
    }

    // One durable batch at a time. A lost HTTP reply or process exit must reuse
    // the same batch and identities, even when there were more edits offline.
    internal TodoBatch PrepareTodoSync(int[]? colorOrder)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var state = ReadCheckpoint(db, tx);
        if (state.Pending is { } retry) return retry;
        var local = ReadTodos(db, tx);
        var groups = TodoBoardOrder.Groups(colorOrder, local).Select(c => (int)c).ToArray();
        var sent = new Dictionary<long, SyncTodo>();
        var changes = new List<TodoChange>();
        foreach (var item in local)
        {
            state.Baseline.TryGetValue(item.Id, out var previous);
            var value = SyncTodo.From(item, previous?.Id ?? Guid.NewGuid().ToString("N"));
            if (previous != null && value.CreatedAt != previous.CreatedAt)
                throw new InvalidDataException("还原后的编号与同步记录不一致，已暂停同步。");
            sent[item.Id] = value;
            if (value != previous) changes.Add(new(previous, value));
        }
        foreach (var (id, previous) in state.Baseline)
            if (!sent.ContainsKey(id)) changes.Add(new(previous, null));
        var order = state.Groups?.SequenceEqual(groups) == true ? null : groups;
        var batch = new TodoBatch(new(state.BoardId, state.Version, Guid.NewGuid().ToString("N"),
            order, changes.ToArray()), sent);
        if (order != null || changes.Count > 0)
            WriteCheckpoint(db, tx, state with { Pending = batch });
        tx.Commit();
        return batch;
    }

    internal bool AcceptTodoSync(TodoBatch batch, TodoReply reply, string safetyDirectory, int[]? collapsed)
    {
        var request = batch.Request;
        if (!Guid.TryParseExact(reply.BoardId, "N", out _) || !reply.Paired || reply.Version < request.Version
            || (request.BoardId != null && reply.BoardId != request.BoardId)
            || reply.Items == null || reply.Deleted == null || reply.Groups == null
            || !reply.Groups.SequenceEqual(TodoBoardOrder.Groups(reply.Groups, []).Select(c => (int)c))
            || reply.Items.Any(x => !Guid.TryParseExact(x.Id, "N", out _) || string.IsNullOrWhiteSpace(x.Text)
                || x.Color is < 1 or > 5 || x.CreatedAt == default))
            throw new InvalidDataException("返回的待办数据无法验证。");
        var remote = reply.Items.ToDictionary(item => item.Id);
        var deleted = reply.Deleted.ToHashSet();
        if (remote.Keys.Any(deleted.Contains)) throw new InvalidDataException();

        using var db = Open();
        using var tx = db.BeginTransaction();
        var state = ReadCheckpoint(db, tx);
        if (state.Version != request.Version || state.BoardId != request.BoardId ||
            (state.Pending != null && state.Pending.Request.Batch != request.Batch))
            throw new InvalidDataException("同步批次已经改变。");

        var rows = ReadTodos(db, tx);
        var local = rows.ToDictionary(x => x.Id);
        var next = new Dictionary<long, SyncTodo>();
        var writes = new List<(long Id, SyncTodo? Value)>();
        foreach (var id in state.Baseline.Keys.Union(batch.Sent.Keys))
        {
            var sent = batch.Sent.GetValueOrDefault(id);
            var key = sent?.Id ?? state.Baseline[id].Id;
            remote.Remove(key, out var value);
            if (value == null && (!deleted.Contains(key) || state.BoardId == null))
                throw new InvalidDataException("缺少明确删除记录，已保留本地待办。");
            if (value != null && value.CreatedAt != (sent ?? state.Baseline[id]).CreatedAt)
                throw new InvalidDataException("待办身份不一致，已暂停同步。");
            var current = local.GetValueOrDefault(id);
            if ((current == null ? null : SyncTodo.From(current, key)) != sent)
            {
                // Edited while the request was travelling. Rebase on what we
                // sent, so the next exchange can merge the newer changes.
                if (sent != null) next[id] = sent;
                else if (value != null) next[id] = value;
                continue;
            }
            if (value != null) next[id] = value;
            if (sent != value) writes.Add((id, value));
        }
        if (writes.Count != 0)
        {
            var backup = TodoBackupBoard.Capture(rows.ToArray(), request.Groups ?? state.Groups, collapsed);
            new TodoBackups().Save(safetyDirectory, backup);
        }
        foreach (var (id, value) in writes)
        {
            if (value != null)
            {
                InsertRestoredTodo(db, tx, value.Local(id, local.GetValueOrDefault(id)),
                    updateExisting: local.ContainsKey(id));
                continue;
            }
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM todo_items WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        foreach (var incoming in remote.Values)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name='todo_items'),0)+1";
            var id = (long)cmd.ExecuteScalar()!;
            InsertRestoredTodo(db, tx, incoming.Local(id));
            next[id] = incoming;
        }
        WriteCheckpoint(db, tx, new(reply.BoardId, reply.Version, request.Groups ?? state.Groups, next, null));
        tx.Commit();
        return writes.Count != 0 || remote.Count != 0;
    }
}
