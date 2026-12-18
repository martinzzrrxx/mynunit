using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class FlakyTestsView : UserControl
{
    private readonly Workspace workspace;
    private CancellationTokenSource? scan;
    private FlakyTest[] tests = [];
    private Button? sortHeader;
    private object? sortLabel;
    private bool descending = true;

    private bool needsRefresh = true;

    public FlakyTestsView(Workspace workspace, Window owner)
    {
        this.workspace = workspace;
        InitializeComponent();
        Range.ItemsSource = new[] { "Last 10 runs", "Last 20 runs", "Last 50 runs", "All runs" };
        Range.SelectedIndex = 1;
        SetSortHeader(BySwitches);
        foreach (var header in new[] { ByTest, ByRuns, ByPassed, ByFailed, ByRate, BySwitches, ByStreak })
            header.Click += (_, _) =>
            {
                SetSortHeader(header);
                Sort();
            };
        owner.Closed += (_, _) => scan?.Cancel();
        Range.SelectionChanged += async (_, _) => await LoadAsync();
        Rows.SelectionChanged += (_, _) => UpdateSelection();
        Rows.DoubleTapped += async (_, e) =>
        {
            var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (item?.DataContext is not FlakyTest test)
                return;
            e.Handled = true;
            var dialog = new TestHistoryWindow(workspace, test.FullName) { RequestedThemeVariant = owner.RequestedThemeVariant };
            await dialog.ShowDialog(owner);
        };
        SelectAll.Click += (_, _) =>
        {
            if (Rows.SelectedItems!.Count == Rows.ItemCount)
                Rows.UnselectAll();
            else
                Rows.SelectAll();
        };
        Rerun.Click += (_, _) =>
        {
            if (!workspace.CanRunFlakyTests)
            {
                Summary.Text = "Reload the assembly before rerunning tests.";
                Rerun.IsEnabled = false;
                return;
            }
            owner.Close(Rows.SelectedItems!.Cast<FlakyTest>().Select(row => row.FullName).ToArray());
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
        tests = [];
        Rows.ItemsSource = tests;
        SelectAll.IsEnabled = false;
        UpdateSelection();
        Empty.IsVisible = true;
        Empty.Text = "Reading saved runs…";
        Summary.Text = "";
        int? limit = Range.SelectedIndex switch { 0 => 10, 1 => 20, 2 => 50, _ => null };
        try
        {
            var report = await workspace.AnalyzeFlakyTestsAsync(limit, request.Token);
            if (request.IsCancellationRequested)
                return;
            tests = report.Tests;
            Sort();
            SelectAll.IsEnabled = tests.Length > 0;
            Empty.IsVisible = tests.Length == 0;
            Empty.Text = report.Scanned == 0 ? "Run tests to save results for this assembly." :
                "No current test has both passed and failed in these runs.";
            Summary.Text = $"{tests.Length:N0} flaky tests · {report.Scanned:N0} saved runs";
            if (report.Unreadable + report.Ambiguous > 0)
                Summary.Text += $" · Skipped {report.Unreadable:N0} unreadable runs and {report.Ambiguous:N0} ambiguous results";
            if (!workspace.CanRunFlakyTests)
                Summary.Text += " · Reload the assembly to rerun tests.";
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
        descending = header == sortHeader ? !descending : header != ByTest && header != ByRate;
        sortHeader = header;
        sortLabel = header.Content;
        header.Content = $"{sortLabel} {(descending ? "↓" : "↑")}";
    }

    private void Sort()
    {
        var selected = Rows.SelectedItems!.Cast<FlakyTest>().ToArray();
        IOrderedEnumerable<FlakyTest> Order<T>(Func<FlakyTest, T> key, IComparer<T>? comparer = null) =>
            descending ? tests.OrderByDescending(key, comparer) : tests.OrderBy(key, comparer);

        var ordered = sortHeader?.Name switch
        {
            nameof(ByTest) => Order(row => row.FullName, StringComparer.Ordinal),
            nameof(ByRuns) => Order(row => row.Stats.Total),
            nameof(ByPassed) => Order(row => row.Stats.Passed),
            nameof(ByFailed) => Order(row => row.Stats.Failed),
            nameof(ByRate) => Order(row => row.Stats.PassRate),
            nameof(ByStreak) => Order(row => row.Stats.Streak),
            _ => Order(row => row.Stats.Changes)
        };
        Rows.ItemsSource = ordered.ThenBy(row => row.FullName, StringComparer.Ordinal).ToArray();
        Rows.SelectedItems = selected.ToList();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var count = Rows.SelectedItems!.Count;
        SelectAll.Content = count > 0 && count == Rows.ItemCount ? "Clear selection" : "Select all";
        Rerun.IsEnabled = count > 0 && workspace.CanRunFlakyTests;
        Rerun.Content = count == 0 ? "Rerun selected" : $"Rerun selected ({count:N0})";
    }
}
