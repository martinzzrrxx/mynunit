using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class HistoryAnalysisView : UserControl
{
    private readonly Workspace workspace;
    private CancellationTokenSource? scan;
    private readonly AnalysisKind kind;
    private AnalysisReport? report;
    private Button? sortHeader;
    private object? sortLabel;
    private bool descending = true;

    private bool needsRefresh = true;

    public HistoryAnalysisView(Workspace workspace, Window owner, AnalysisKind kind)
    {
        this.workspace = workspace;
        this.kind = kind;
        InitializeComponent();
        Range.ItemsSource = new[] { "Last 10 runs", "Last 20 runs", "Last 50 runs", "All runs" };
        Range.SelectedIndex = 1;
        var performance = kind == AnalysisKind.Performance;
        PerformanceHeaders.IsVisible = Search.IsVisible = performance;
        FlakyHeaders.IsVisible = !performance;
        Search.TextChanged += (_, _) => Sort();
        SetSortHeader(performance ? ByAverage : BySwitches);
        var headers = performance ? PerformanceHeaders : FlakyHeaders;
        foreach (var header in headers.Children.OfType<Button>())
            header.Click += (_, _) =>
            {
                SetSortHeader(header);
                Sort();
            };
        owner.Closed += (_, _) => scan?.Cancel();
        Range.SelectionChanged += async (_, _) => await LoadAsync();
        Rows.DoubleTapped += async (_, e) =>
        {
            var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (item?.DataContext is not AnalysisRow test)
                return;
            e.Handled = true;
            var dialog = new TestHistoryWindow(workspace, test.FullName) { RequestedThemeVariant = owner.RequestedThemeVariant };
            await dialog.ShowDialog(owner);
        };
    }

    public void InvalidateHistory()
    {
        scan?.Cancel();
        needsRefresh = true;
    }

    public Task EnsureLoadedAsync() => needsRefresh ? LoadAsync() : Task.CompletedTask;

    private async Task LoadAsync()
    {
        needsRefresh = false;
        scan?.Cancel();
        using var request = new CancellationTokenSource();
        scan = request;
        report = null;
        Rows.ItemsSource = null;
        Empty.IsVisible = true;
        Empty.Text = "Reading saved runs…";
        Summary.Text = "";
        int? limit = Range.SelectedIndex switch { 0 => 10, 1 => 20, 2 => 50, _ => null };
        try
        {
            var result = await workspace.AnalyzeHistoryAsync(kind, limit, request.Token);
            if (request.IsCancellationRequested)
                return;
            report = result;
            Sort();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                needsRefresh = true;
                Empty.Text = $"Could not analyze test history. {ex.Message}";
            }
        }
        finally
        {
            if (scan == request)
                scan = null;
        }
    }

    private void SetSortHeader(Button header)
    {
        if (sortHeader != null)
            sortHeader.Content = sortLabel;
        descending = header == sortHeader ? !descending : header != ByTest && header != ByName && header != ByRate;
        sortHeader = header;
        sortLabel = header.Content;
        header.Content = $"{sortLabel} {(descending ? "↓" : "↑")}";
    }

    private void Sort()
    {
        if (report == null)
            return;
        var selected = Rows.SelectedItem;
        var query = Search.Text?.Trim() ?? "";
        var tests = report.Tests.Where(row => row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
        IOrderedEnumerable<AnalysisRow> Order<T>(Func<AnalysisRow, T> key, IComparer<T>? comparer = null) =>
            descending ? tests.OrderByDescending(key, comparer) : tests.OrderBy(key, comparer);
        IOrderedEnumerable<AnalysisRow> Timed(Func<PerformanceTest, decimal> key) =>
            Order(row => key((PerformanceTest)row));
        IOrderedEnumerable<AnalysisRow> Flaky(Func<Stability, decimal> key) =>
            Order(row => key(((FlakyTest)row).Stats));

        var ordered = sortHeader?.Name switch
        {
            nameof(ByTest) or nameof(ByName) => Order(row => row.DisplayName, StringComparer.Ordinal),
            nameof(ByRuns) => Flaky(stats => stats.Total),
            nameof(ByPassed) => Flaky(stats => stats.Passed),
            nameof(ByFailed) => Flaky(stats => stats.Failed),
            nameof(ByRate) => Flaky(stats => stats.PassRate),
            nameof(ByStreak) => Flaky(stats => stats.Streak),
            nameof(BySwitches) => Flaky(stats => stats.Changes),
            nameof(ByCount) => Timed(row => row.Runs),
            nameof(ByAverage) => Timed(row => row.Average),
            nameof(ByMedian) => Timed(row => row.Median),
            nameof(ByMin) => Timed(row => row.Min),
            nameof(ByMax) => Timed(row => row.Max),
            nameof(ByTotal) => Timed(row => row.Total),
            nameof(ByTrend) => Timed(row => row.Samples[^1]),
            _ => throw new InvalidOperationException("Unknown history column.")
        };
        var visible = ordered.ThenBy(row => row.DisplayName, StringComparer.Ordinal).ToArray();
        Rows.ItemsSource = visible;
        if (selected is AnalysisRow row && visible.Contains(row))
            Rows.SelectedItem = row;
        Empty.IsVisible = visible.Length == 0;
        Empty.Text = report.Scanned == 0 ? "Run tests to save results for this assembly." :
            report.Tests.Length > 0 ? "No tests match this search." :
            kind == AnalysisKind.Performance ? "No passing times recorded for current tests in these runs." :
            "No current test has both passed and failed in these runs.";
        var label = kind == AnalysisKind.Performance ? "tests" : "flaky tests";
        Summary.Text = $"{visible.Length:N0} {label} · {report.Scanned:N0} saved runs";
        if (report.Unreadable + report.Ambiguous > 0)
            Summary.Text += $" · Skipped {report.Unreadable:N0} unreadable runs and {report.Ambiguous:N0} ambiguous results";
    }
}
