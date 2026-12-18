using System.IO.Compression;
using System.Text.Json;

namespace MyNUnit.Desktop;

internal sealed record FlakyTest(string FullName, Stability Stats);
internal sealed record FlakyReport(FlakyTest[] Tests, int Scanned, int Unreadable, int Ambiguous);

internal sealed partial class RunHistory
{
    public FlakyReport AnalyzeFlakyTests(string path, IEnumerable<string> catalog, int? limit, CancellationToken token)
    {
        var current = catalog.CountBy(name => name, StringComparer.Ordinal)
            .Where(pair => pair.Value == 1 && pair.Key.Length > 0)
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var stats = new Dictionary<string, Stability>(StringComparer.Ordinal);
        var matches = new Dictionary<string, Case?>(StringComparer.Ordinal);
        int scanned = 0, unreadable = 0, ambiguous = 0;
        foreach (var run in ListRuns(path).Take(limit ?? int.MaxValue))
        {
            token.ThrowIfCancellationRequested();
            scanned++;
            Summary summary;
            try
            {
                using var zip = ZipFile.OpenRead(run.File);
                summary = ReadSummary(zip);
                if (summary.Cases == null || summary.Cases.Any(c => c?.FullName == null))
                    throw new InvalidDataException("Invalid test list.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                unreadable++;
                continue;
            }

            // Resolve duplicates before counting any outcome, even if one occurrence was skipped.
            matches.Clear();
            foreach (var test in summary.Cases)
            {
                token.ThrowIfCancellationRequested();
                if (current.Contains(test.FullName) && !matches.TryAdd(test.FullName, test))
                    matches[test.FullName] = null;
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
                if (!stats.TryGetValue(name, out var counts))
                    stats[name] = counts = new Stability();
                counts.Add(test.Outcome);
            }
        }
        var tests = stats.Where(pair => pair.Value.Changes > 0)
            .Select(pair => new FlakyTest(pair.Key, pair.Value)).ToArray();
        return new FlakyReport(tests, scanned, unreadable, ambiguous);
    }
}
