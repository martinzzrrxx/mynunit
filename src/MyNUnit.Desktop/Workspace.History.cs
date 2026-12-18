namespace MyNUnit.Desktop;

internal sealed record ComparisonSummary(string Reference, RunDifference[] Rows)
{
    public string Regressions => $"{Rows.Count(r => r.Change == "Regression")} regressions";
    public string Fixed => $"{Rows.Count(r => r.Change == "Fixed")} fixed";
    public string StillFailed => $"{Rows.Count(r => r.Change == "Still failed")} still failed";
}

internal sealed partial class Workspace
{
    public SlowdownThreshold Slowdown { get; private set; } = new();

    public bool SaveSlowdown(SlowdownThreshold threshold)
    {
        if (!SaveSettings(settings => settings with { Slowdown = threshold }))
            return false;
        Slowdown = threshold;
        return true;
    }

    private RunHistory.Entry? displayedRun;
    private HashSet<string>? comparisonNames;
    public ComparisonSummary? Comparison { get; private set; }
    public bool HasComparison => Comparison != null;
    public string? ComparisonFilter { get; private set; }
    public bool HasComparisonFilter => comparisonNames != null;
    public HistoryRow[] ListRuns() => loadedAssembly is { } path ? history.ReadList(path) : [];

    private string HistoryPath => loadedAssembly is { } path && !IsBusy ? path :
        throw new InvalidOperationException("History is unavailable while tests are running.");

    public int HistoryLimit => history.GetLimit(HistoryPath);

    public Task<FlakyReport> AnalyzeFlakyTestsAsync(int? limit, CancellationToken token)
    {
        var path = HistoryPath;
        var tests = catalog;
        return Task.Run(() => history.AnalyzeFlakyTests(path, tests.Select(t => t.FullName), limit, token), token);
    }

    public bool CanRunFlakyTests => CanViewHistory && loadedAssembly == AssemblyPath && !ShowAssemblyChange;

    public Task RunFlakyTestsAsync(string[] names)
    {
        if (!CanRunFlakyTests)
        {
            Status = "Reload the assembly before rerunning flaky tests.";
            return Task.CompletedTask;
        }
        return RunAsync(names, "Flaky tests", includeFilters: false);
    }

    public Task<TestHistory> TestHistoryAsync(string fullName, CancellationToken token)
    {
        var path = HistoryPath;
        return Task.Run(() => history.ReadTestHistory(path, fullName, token), token);
    }

    public Task EditRunAsync(RunHistory.Entry run, string name, string notes)
    {
        var path = HistoryPath;
        return Task.Run(() => history.Edit(path, run, name, notes));
    }

    public async Task RemoveRunsAsync(RunHistory.Entry[] runs, int? limit = null)
    {
        var path = HistoryPath;
        try
        {
            await Task.Run(() =>
            {
                if (limit.HasValue)
                    history.ApplyRetention(path, limit, runs);
                else
                    history.Delete(path, runs);
            });
        }
        finally
        {
            FilterComparison(null);
            await UpdateComparisonAsync(File.Exists(displayedRun?.File) ? displayedRun : null);
        }
    }

    public async Task SetBaselineAsync(RunHistory.Entry? entry)
    {
        if (loadedAssembly is not { } path || IsBusy)
            return;
        await Task.Run(() => history.SetBaseline(path, entry));
        FilterComparison(null);
        await UpdateComparisonAsync(displayedRun);
    }

    private async Task UpdateComparisonAsync(RunHistory.Entry? current)
    {
        displayedRun = current;
        Comparison = null;
        if (current != null && loadedAssembly is { } path)
        {
            var names = Progress.Tiles.Select(tile => tile.FullName).ToHashSet(StringComparer.Ordinal);
            try
            {
                Comparison = await Task.Run(() =>
                {
                    var runs = history.ListRuns(path);
                    var pinned = history.Baseline(path, runs);
                    var previous = pinned ?? runs.SkipWhile(run => run != current).Skip(1).FirstOrDefault();
                    if (previous == null || previous == current)
                        return null;
                    var pairs = RunDifference.Compare(RunHistory.ReadResults(previous), RunHistory.ReadResults(current))
                        .Where(row => names.Contains(row.FullName) && row.Before != null && row.After != null)
                        .ToArray();
                    var rows = pairs.Where(row => row.Change is "Regression" or "Fixed" or "Still failed").ToArray();
                    var label = pinned == null ? "Previous run" : "Baseline";
                    return new ComparisonSummary($"{label} · {previous.Saved.ToLocalTime():g} · {pairs.Length:N0} matched", rows);
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Status += $" Could not compare runs. {ex.Message}";
            }
        }
        Notify(nameof(Comparison));
        Notify(nameof(HasComparison));
    }

    public void FilterComparison(string? change)
    {
        if (ComparisonFilter == change)
            return;
        ComparisonFilter = change;
        comparisonNames = change == null ? null : Comparison?.Rows.Where(row => row.Change == change)
            .Select(row => row.FullName).ToHashSet(StringComparer.Ordinal);
        Notify(nameof(ComparisonFilter));
        Notify(nameof(HasComparisonFilter));
        RefreshOutcomeFilter();
    }
}
