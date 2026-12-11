using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Gtools.Core;

internal sealed record TodoBackupBoard(TodoItem[] Items, int[] ColorOrder, int[] CollapsedColors)
{
    internal static TodoBackupBoard Capture(TodoItem[] items, int[]? colorOrder, int[]? collapsed)
    {
        var normalized = items.Select(item => TodoBoardOrder.IsPaletteColor(item.TextColor) ? item
            : item with { TextColor = TodoBoardOrder.NormalizeStoredColor(item.TextColor) }).ToArray();
        return new(normalized, TodoBoardOrder.Groups(colorOrder, normalized).Select(color => (int)color).ToArray(),
            TodoBoardOrder.CollapsedGroups(collapsed).Select(color => (int)color).ToArray());
    }
}

internal sealed record TodoBackupContent(DateTimeOffset CreatedUtc, TodoBackupBoard Board);
internal sealed record TodoBackupFile(string Format, int Version, TodoBackupContent Content, string Sha256);
internal sealed record TodoBackupEntry(string Path, TodoBackupContent Content);
internal sealed record TodoBackupCatalog(TodoBackupEntry[] Entries, int InvalidCount);
internal sealed record TodoBackupResult(TodoBackupEntry Latest, bool Created, bool CleanupFailed);

internal sealed class TodoBackups(TimeProvider? clock = null)
{
    private const string Format = "GtoolsTodoBackup";
    private const string Prefix = "Gtools-todo-";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private static readonly JsonSerializerOptions Json = new(GtoolsJson.Options) { WriteIndented = false };

    internal static string NormalizeDirectory(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        if (!Path.IsPathFullyQualified(path.Trim()) || full == Path.GetPathRoot(full))
            throw new ArgumentException("请选择备份专用文件夹。");
        return full;
    }

    internal static TodoBackupEntry Read(string path)
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<TodoBackupFile>(stream, Json);
        if (file is not { Format: Format, Version: 1, Content.Board: { } board }
            || file.Content.CreatedUtc.Offset != TimeSpan.Zero || file.Content.CreatedUtc == default
            || board.Items is null || board.ColorOrder is null || board.CollapsedColors is null
            || board.Items.Any(item => item is null || item.Id <= 0 || string.IsNullOrWhiteSpace(item.Text)
                || !Enum.IsDefined(item.TextColor))
            || board.Items.Select(item => item.Id).Distinct().Count() != board.Items.Length
            || !string.Equals(file.Sha256, Hash(file.Content), StringComparison.Ordinal))
            throw new InvalidDataException("备份格式不受支持或校验失败。");
        return new(path, file.Content);
    }

    internal static TodoBackupCatalog List(string path)
    {
        var directory = NormalizeDirectory(path);
        var backups = new List<TodoBackupEntry>();
        var invalid = 0;
        if (!Directory.Exists(directory)) return new([], 0);
        foreach (var file in Directory.EnumerateFiles(directory, Prefix + "*.json"))
        {
            try
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                backups.Add(Read(file));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                invalid++;
            }
        }
        return new(backups.OrderByDescending(entry => entry.Content.CreatedUtc)
            .ThenByDescending(entry => entry.Path, StringComparer.Ordinal).ToArray(), invalid);
    }

    internal TodoBackupResult Save(string path, TodoBackupBoard board, bool force = false, bool prune = true)
    {
        var directory = NormalizeDirectory(path);
        Directory.CreateDirectory(directory);
        var existing = List(directory).Entries;
        var now = _clock.GetUtcNow();
        var latest = existing.FirstOrDefault();
        var created = force || latest is null || Hash(latest.Content.Board) != Hash(board);
        if (created)
        {
            var content = new TodoBackupContent(now, board);
            var file = new TodoBackupFile(Format, 1, content, Hash(content));
            var timestamp = now.ToString("yyyyMMdd-HHmmssfffffff", CultureInfo.InvariantCulture);
            var final = Path.Combine(directory, $"{Prefix}{timestamp}-{Guid.NewGuid():N}.json");
            var temporary = final + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, file, GtoolsJson.Options);
                    stream.Flush(flushToDisk: true);
                }
                Read(temporary);
                File.Move(temporary, final);
                latest = new(final, content);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        var saved = latest!;
        return new(saved, created, prune && Prune(existing, saved, now));
    }

    private bool Prune(TodoBackupEntry[] existing, TodoBackupEntry saved, DateTimeOffset now)
    {
        DateOnly LocalDay(DateTimeOffset time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, _clock.LocalTimeZone).DateTime);
        var today = LocalDay(now);
        var all = existing.Prepend(saved).DistinctBy(entry => entry.Path)
            .OrderByDescending(entry => entry.Content.CreatedUtc).ToArray();
        var keep = all.GroupBy(entry => LocalDay(entry.Content.CreatedUtc))
            .Where(group => group.Key >= today.AddDays(-29))
            .SelectMany(group => group.Take(group.Key >= today ? 5 : 1))
            .Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        keep.Add(all[0].Path);
        keep.Add(saved.Path);
        var failed = false;
        foreach (var expired in all.Where(entry => !keep.Contains(entry.Path)))
        {
            try
            {
                if ((File.GetAttributes(expired.Path) & FileAttributes.ReparsePoint) == 0) File.Delete(expired.Path);
            }
            catch (FileNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        }
        return failed;
    }

    private static string Hash<T>(T payload) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, Json)));
}
