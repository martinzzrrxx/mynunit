using System.IO.Compression;
using System.Globalization;
using System.Text.Json;
using System.Xml;

namespace MyNUnit.Desktop;

internal sealed record TestRunPoint(HistoryRow Archive, string Outcome, decimal? Seconds)
{
    public DateTime RunTime { get; init; } = Archive.Run.Saved.ToLocalTime();
    public string Date => RunTime.ToString("yyyy-MM-dd HH:mm:ss");
    public string Duration => Seconds is { } seconds ? Workspace.FormatSeconds(seconds) : "—";
    public bool Completed => Outcome is "Passed" or "Failed";
}

// Feed results newest first so the streak always describes the latest completed runs.
internal sealed class Stability
{
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Total => Passed + Failed;
    public int Changes { get; private set; }
    public int Streak { get; private set; }
    public string Latest { get; private set; } = "";
    public int FailureStreak => Latest == "Failed" ? Streak : 0;
    public decimal PassRate => Total == 0 ? 0 : 100m * Passed / Total;
    public string RateText => Total == 0 ? "—" : $"{PassRate:0.#}%";
    public string StreakText => Total == 0 ? "—" : $"{Streak:N0} {Latest.ToLowerInvariant()}";
    private string previous = "";

    public void Add(string outcome)
    {
        if (outcome is not ("Passed" or "Failed"))
            return;
        if (Total == 0)
            Latest = outcome;
        else if (outcome != previous)
            Changes++;
        if (Changes == 0)
            Streak++;
        previous = outcome;
        if (outcome == "Passed")
            Passed++;
        else
            Failed++;
    }
}

internal sealed class TestHistory
{
    public TestRunPoint[] Rows { get; }
    public TestRunPoint[] Trend { get; }
    public Stability Stats { get; } = new();
    public int Ambiguous { get; }
    public int Unreadable { get; }

    // Archives arrive newest first. The chart reads from oldest to newest.
    public TestHistory(TestRunPoint[] rows, int ambiguous, int unreadable)
    {
        Rows = rows;
        Ambiguous = ambiguous;
        Unreadable = unreadable;
        foreach (var row in rows)
            Stats.Add(row.Outcome);
        Trend = rows.Where(row => row.Completed && row.Seconds.HasValue).Reverse().ToArray();
    }
}

internal sealed partial class RunHistory
{
    public TestHistory ReadTestHistory(string path, string fullName, CancellationToken token)
    {
        var rows = new List<TestRunPoint>();
        int ambiguous = 0, unreadable = 0;
        var runs = ListRuns(path);
        var pinned = Baseline(path, runs);
        foreach (var run in runs)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var zip = ZipFile.OpenRead(run.File);
                var summary = ReadSummary(zip);
                if (summary.Cases == null || summary.Cases.Any(c => c == null))
                    throw new InvalidDataException("Invalid test list.");
                var matches = summary.Cases.Where(c => c.FullName == fullName).Take(2).ToArray();
                if (matches.Length == 0)
                    continue;
                if (matches.Length > 1)
                {
                    ambiguous++;
                    continue;
                }
                var test = matches[0];
                var outcome = test.Ignored ? "Ignored" : string.IsNullOrEmpty(test.Outcome) ? "Not run" : test.Outcome;
                var seconds = outcome is "Passed" or "Failed"
                    ? test.Seconds ?? ReadLegacyDuration(zip, test, token) : null;
                var stats = Count(summary.Cases, summary.Elapsed, summary.Version);
                var archive = DescribeRun(path, new HistoryRow(run, stats, run == pinned));
                // RunArtifacts embeds the local run start in the file stem, including for stopped runs.
                var started = summary.FileStem is { Length: >= 16 } stem &&
                    DateTime.TryParseExact(stem[^16..], "-yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var time) ? time : run.Saved.ToLocalTime();
                rows.Add(new TestRunPoint(archive, outcome, seconds) { RunTime = started });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or XmlException)
            {
                unreadable++;
            }
        }
        return new TestHistory(rows.ToArray(), ambiguous, unreadable);
    }

    // Older summaries contain rounded display text. Stream only as far as the matching XML element.
    private static decimal? ReadLegacyDuration(ZipArchive zip, Case test, CancellationToken token)
    {
        if (zip.GetEntry("results.xml") is not { } report)
            return null;
        using var stream = report.Open();
        using var reader = XmlReader.Create(stream);
        while (reader.ReadToFollowing("test-case"))
        {
            token.ThrowIfCancellationRequested();
            if (test.Id != null ? reader.GetAttribute("id") != test.Id : reader.GetAttribute("fullname") != test.FullName)
                continue;
            return Workspace.ParseDuration(reader.GetAttribute("duration"));
        }
        return null;
    }
}
