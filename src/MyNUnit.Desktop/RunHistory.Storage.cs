using System.Globalization;
using System.Text.Json;

namespace MyNUnit.Desktop;

internal sealed partial class RunHistory
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 100000;
    private sealed record Annotation(string Name, string Notes);

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N2} GB",
        >= 1048576 => $"{bytes / 1048576d:N2} MB",
        >= 1024 => $"{bytes / 1024d:N1} KB",
        _ => $"{bytes:N0} B"
    };

    // Only manage archives with names produced by SaveAsync. Legacy files are listed separately.
    private static bool IsRunArchive(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length == 56 && name[23] == '-' && Guid.TryParseExact(name[24..], "N", out _) &&
            DateTime.TryParseExact(name[..23], "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _);
    }

    private FileStream LockHistory(string path)
    {
        var folder = Directory.CreateDirectory(FolderFor(path));
        return File.Open(Path.Combine(folder.FullName, "history.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void WriteAtomic(string path, string text)
    {
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private string NoteFile(string path, Entry run) =>
        Path.Combine(FolderFor(path), Path.GetFileName(run.File) + ".notes.json");

    private HistoryRow DescribeRun(string path, HistoryRow row)
    {
        var file = new FileInfo(NoteFile(path, row.Run));
        var bytes = new FileInfo(row.Run.File).Length;
        if (!file.Exists)
            return row with { Bytes = bytes };
        try
        {
            var note = JsonSerializer.Deserialize<Annotation>(File.ReadAllText(file.FullName));
            return row with { Name = note?.Name ?? "", Notes = note?.Notes ?? "", Bytes = bytes + file.Length };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return row with { Bytes = bytes + file.Length, Notes = "Unreadable notes" };
        }
    }

    public void Edit(string path, Entry run, string name, string notes)
    {
        using var guard = LockHistory(path);
        if (!ListRuns(path).Contains(run))
            throw new InvalidOperationException("This saved run is no longer available.");
        var file = NoteFile(path, run);
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(notes))
            File.Delete(file);
        else
            WriteAtomic(file, JsonSerializer.Serialize(new Annotation(name.Trim(), notes.Trim())));
    }

    public int GetLimit(string path)
    {
        var file = Path.Combine(FolderFor(path), "retention.txt");
        if (!File.Exists(file))
            return DefaultLimit;
        if (int.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, out var limit) && limit is >= 0 and <= MaxLimit)
            return limit;
        throw new InvalidDataException("Invalid history limit. Automatic cleanup was skipped.");
    }

    public void Delete(string path, Entry[] selected)
    {
        using var guard = LockHistory(path);
        var runs = ListRuns(path);
        var pinned = Baseline(path, runs);
        var requested = selected.ToHashSet();
        foreach (var run in runs)
            if (requested.Contains(run) && run != pinned)
                RemoveRun(path, run);
    }

    public void ApplyRetention(string path, int? newLimit = null, Entry[]? confirmed = null)
    {
        using var guard = LockHistory(path);
        var limit = newLimit ?? GetLimit(path);
        if (limit is < 0 or > MaxLimit)
            throw new ArgumentOutOfRangeException(nameof(newLimit));
        var runs = ListRuns(path);
        var pinned = Baseline(path, runs);
        var expired = limit == 0 ? [] : runs.Skip(limit).Where(run => run != pinned).ToArray();
        if (newLimit.HasValue)
        {
            if (!expired.ToHashSet().SetEquals(confirmed ?? []))
                throw new InvalidOperationException("History changed. Check the cleanup list and try again.");
            WriteAtomic(Path.Combine(FolderFor(path), "retention.txt"), limit.ToString(CultureInfo.InvariantCulture));
        }
        foreach (var run in expired)
            RemoveRun(path, run);
    }

    private void RemoveRun(string path, Entry run)
    {
        File.Delete(run.File);
        File.Delete(NoteFile(path, run));
    }
}
