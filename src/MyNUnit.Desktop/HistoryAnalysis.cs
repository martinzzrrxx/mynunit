using System.IO.Compression;
using System.Xml;

namespace MyNUnit.Desktop;

internal enum AnalysisKind { Flaky, Performance }
internal abstract record AnalysisRow(string FullName)
{
    public string DisplayName { get; init; } = FullName;
}
internal sealed record FlakyTest(string FullName, Stability Stats) : AnalysisRow(FullName);
internal sealed record AnalysisReport(AnalysisRow[] Tests, int Scanned, int Unreadable, int Ambiguous);

internal sealed record PerformanceTest : AnalysisRow
{
    public decimal[] Samples { get; }
    public int Runs => Samples.Length;
    public decimal Total { get; }
    public decimal Average => Total / Runs;
    public decimal Median { get; }
    public decimal Min { get; }
    public decimal Max { get; }
    public string AverageText => Workspace.FormatSeconds(Average);
    public string MedianText => Workspace.FormatSeconds(Median);
    public string MinText => Workspace.FormatSeconds(Min);
    public string MaxText => Workspace.FormatSeconds(Max);
    public string TotalText => Workspace.FormatSeconds(Total);

    public PerformanceTest(string name, List<decimal> newestFirst) : base(name)
    {
        Samples = newestFirst.ToArray();
        Array.Reverse(Samples);
        Total = Samples.Sum();
        newestFirst.Sort();
        Min = newestFirst[0];
        Max = newestFirst[^1];
        Median = (newestFirst[(Runs - 1) / 2] + newestFirst[Runs / 2]) / 2;
    }
}

internal sealed partial class RunHistory
{
    public AnalysisReport Analyze(string path, IEnumerable<string> catalog, AnalysisKind kind, int? limit, CancellationToken token)
    {
        var current = catalog.CountBy(name => name, StringComparer.Ordinal)
            .Where(pair => pair.Value == 1 && pair.Key.Length > 0)
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var stats = new Dictionary<string, Stability>(StringComparer.Ordinal);
        var originals = new Dictionary<string, string>(StringComparer.Ordinal);
        var durations = new Dictionary<string, List<decimal>>(StringComparer.Ordinal);
        var matches = new Dictionary<string, Case?>(StringComparer.Ordinal);
        int scanned = 0, unreadable = 0, ambiguous = 0;
        foreach (var run in ListRuns(path).Take(limit ?? int.MaxValue))
        {
            token.ThrowIfCancellationRequested();
            scanned++;
            matches.Clear();
            try
            {
                using var zip = OpenArchive(run);
                var summary = ReadSummary(zip);

                // Resolve duplicates before counting any outcome, even if one occurrence was skipped.
                foreach (var test in summary.Cases)
                {
                    token.ThrowIfCancellationRequested();
                    if (current.Contains(test.FullName) && !matches.TryAdd(test.FullName, test))
                        matches[test.FullName] = null;
                }
                if (kind == AnalysisKind.Performance &&
                    matches.Values.Any(c => c is { Outcome: "Passed", Ignored: false, Seconds: null }))
                    ReadLegacyTimings(zip, matches, token);
            }
            catch (Exception ex) when (ArchiveReadError(ex))
            {
                unreadable++;
                continue;
            }

            foreach (var (name, test) in matches)
            {
                if (test == null)
                {
                    ambiguous++;
                    continue;
                }
                if (test.Ignored)
                    continue;
                if (test.OriginalName != null)
                    originals.TryAdd(name, test.OriginalName);
                if (kind == AnalysisKind.Performance)
                {
                    if (test.Outcome == "Passed" && test.Seconds is { } seconds)
                    {
                        if (!durations.TryGetValue(name, out var samples))
                            durations[name] = samples = [];
                        samples.Add(seconds);
                    }
                    continue;
                }
                if (!stats.TryGetValue(name, out var counts))
                    stats[name] = counts = new Stability();
                counts.Add(test.Outcome);
            }
        }
        AnalysisRow[] tests = kind == AnalysisKind.Performance
            ? durations.Select(pair => new PerformanceTest(pair.Key, pair.Value)
                { DisplayName = originals.GetValueOrDefault(pair.Key, pair.Key) }).ToArray()
            : stats.Where(pair => pair.Value.Changes > 0).Select(pair => new FlakyTest(pair.Key, pair.Value)
                { DisplayName = originals.GetValueOrDefault(pair.Key, pair.Key) }).ToArray();
        return new AnalysisReport(tests, scanned, unreadable, ambiguous);
    }

    // Old summaries only contain rounded durations. Read the report once for the whole assembly.
    private static void ReadLegacyTimings(ZipArchive zip, Dictionary<string, Case?> matches, CancellationToken token)
    {
        if (zip.GetEntry("results.xml") is not { } report)
            return;
        using var stream = report.Open();
        using var reader = XmlReader.Create(stream);
        while (reader.ReadToFollowing("test-case"))
        {
            token.ThrowIfCancellationRequested();
            if (reader.GetAttribute("fullname") is not { } name ||
                matches.GetValueOrDefault(name) is not { Outcome: "Passed", Seconds: null } test ||
                (test.Id != null && test.Id != reader.GetAttribute("id")))
                continue;
            matches[name] = test with { Seconds = Workspace.ParseDuration(reader.GetAttribute("duration")) };
        }
    }
}
