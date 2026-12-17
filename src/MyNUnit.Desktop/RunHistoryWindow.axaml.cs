using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class RunHistoryWindow : Window
{
    private RunDifference[] differences = [];
    private int request;
    private bool changing;

    private readonly Workspace workspace;
    private HistoryRow[] list = [];
    private RunHistory.Entry[] runs = [];
    public RunHistoryWindow(Workspace workspace)
    {
        this.workspace = workspace;
        InitializeComponent();
        Title = $"Run history · {workspace.LoadedAssemblyName}";
        Filter.ItemsSource = new[] { "Differences", "All tests", "Regression", "Fixed", "Still failed",
            "Changed outcomes", "New reason", "New stack", "Slowdowns",
            "Changed", "Only in A", "Only in B", "Ambiguous", "Unchanged" };
        Filter.SelectedIndex = 0;
        SortOrder.ItemsSource = new[] { "Result priority", "Largest increase", "Largest decrease", "Largest % first", "Smallest % first" };
        SortOrder.SelectedIndex = 0;
        SortOrder.SelectionChanged += (_, _) => ApplyFilter();
        PercentLimit.Value = workspace.Slowdown.Percent;
        TimeLimit.Value = workspace.Slowdown.Seconds;
        SaveLimits.Click += (_, _) =>
        {
            if (PercentLimit.Value is not { } percent || TimeLimit.Value is not { } seconds)
            {
                ThresholdError.Text = "Enter both limits.";
                return;
            }
            if (!workspace.SaveSlowdown(new(percent, seconds)))
            {
                ThresholdError.Text = workspace.Status;
                return;
            }
            ThresholdError.Text = "";
            ThresholdButton.Flyout!.Hide();
            UpdateSummary();
            ApplyFilter();
        };
        Filter.SelectionChanged += (_, _) => ApplyFilter();
        Search.TextChanged += (_, _) => ApplyFilter();
        Baseline.SelectionChanged += async (_, _) => await RefreshAsync();
        Comparison.SelectionChanged += async (_, _) => await RefreshAsync();
        Swap.Click += async (_, _) => await SelectPairAsync(Comparison.SelectedIndex, Baseline.SelectedIndex);
        Opened += async (_, _) => await LoadAsync();
    }

    private async void OpenRunResults(object? sender, TappedEventArgs e)
    {
        var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not HistoryRow { Stats: not null } row || !Runs.IsEnabled)
            return;
        e.Handled = true;
        await ViewResultsAsync(row);
    }

    private Task ViewResultsAsync(HistoryRow row) =>
        new SavedRunWindow(row) { RequestedThemeVariant = RequestedThemeVariant }.ShowDialog(this);

    private void OpenRunMenu(object? sender, ContextRequestedEventArgs e)
    {
        var atPointer = e.TryGetPosition(Runs, out _);
        var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item == null && !atPointer && Runs.SelectedItem is HistoryRow selected)
            item = Runs.ContainerFromItem(selected) as ListBoxItem;
        if (item?.DataContext is not HistoryRow row || !Runs.IsEnabled)
            return;

        Runs.SelectedItem = row;
        var readable = row.Stats != null;
        var view = new MenuItem { Header = "View results", IsEnabled = readable };
        var pin = new MenuItem { Header = row.Pinned ? "Clear baseline" : "Set baseline", IsEnabled = readable || row.Pinned };
        var useA = new MenuItem { Header = "Use as A", IsEnabled = readable && runs.Length > 1 };
        var useB = new MenuItem { Header = "Use as B", IsEnabled = readable && runs.Length > 1 };
        view.Click += async (_, _) => await ViewResultsAsync(row);
        pin.Click += async (_, _) => await ToggleBaselineAsync(row);
        useA.Click += (_, _) => Baseline.SelectedItem = row.Run;
        useB.Click += (_, _) => Comparison.SelectedItem = row.Run;
        var menu = new MenuFlyout();
        menu.Items.Add(view);
        menu.Items.Add(pin);
        menu.Items.Add(new Separator());
        menu.Items.Add(useA);
        menu.Items.Add(useB);
        menu.ShowAt(item, showAtPointer: atPointer);
        e.Handled = true;
    }

    private async Task LoadAsync()
    {
        Summary.Text = "Loading history…";
        try
        {
            list = await Task.Run(workspace.ListRuns);
            runs = list.Where(row => row.Stats != null).Select(row => row.Run).ToArray();
            CountLabel.Text = $"{list.Length:N0} runs · local time";
            NoRuns.IsVisible = list.Length == 0;
            Pair.IsVisible = Filters.IsVisible = runs.Length > 1;
            Baseline.ItemsSource = Comparison.ItemsSource = runs;
            Baseline.IsEnabled = Comparison.IsEnabled = Swap.IsEnabled =
                Filter.IsEnabled = Search.IsEnabled = runs.Length > 1;
            await ShowListAsync(list.Length > 0 ? 0 : -1);
        }
        catch (Exception ex)
        {
            Summary.Text = $"Could not list saved runs. {ex.Message}";
        }
    }

    private async Task ShowListAsync(int index)
    {
        Runs.ItemsSource = list;
        Runs.SelectedIndex = index;
        var pinned = list.FirstOrDefault(row => row.Pinned)?.Run;
        PinLabel.Text = pinned == null ? "Auto · previous run" : $"Baseline · {pinned}";
        if (runs.Length == 0)
        {
            Summary.Text = list.Length == 0 ? "Run tests to save the first result for this assembly." : "No readable runs.";
            return;
        }
        if (runs.Length == 1)
        {
            Comparison.SelectedIndex = 0;
            Summary.Text = "Right-click the saved run to view results. Run tests again to compare.";
            return;
        }
        var reference = Array.IndexOf(runs, pinned);
        await SelectPairAsync(reference > 0 ? reference : 1, 0);
    }

    private async Task ToggleBaselineAsync(HistoryRow row)
    {
        var index = Array.IndexOf(list, row);
        Runs.IsEnabled = false;
        try
        {
            var next = row.Pinned ? null : row.Run;
            await workspace.SetBaselineAsync(next);
            list = list.Select(item => item with { Pinned = item.Run == next }).ToArray();
            await ShowListAsync(index);
        }
        catch (Exception ex) { PinLabel.Text = $"Baseline error: {ex.Message}"; }
        finally
        {
            Runs.IsEnabled = true;
        }
    }

    private async Task SelectPairAsync(int a, int b)
    {
        changing = true;
        Baseline.SelectedIndex = a;
        Comparison.SelectedIndex = b;
        changing = false;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (changing || Comparison.SelectedItem is not RunHistory.Entry right || Baseline.SelectedItem is not RunHistory.Entry left)
            return;
        var current = ++request;
        Highlights.IsVisible = false;
        differences = [];
        ApplyFilter();
        Empty.IsVisible = false;
        BeforeSummary.Text = AfterSummary.Text = "";
        if (left == right)
        {
            Summary.Text = "Choose two different runs to compare.";
            return;
        }
        Summary.Text = "Reading saved results…";
        try
        {
            var (rows, before, after) = await Task.Run(() =>
            {
                var a = RunHistory.ReadResults(left, includeDetails: true);
                var b = RunHistory.ReadResults(right, includeDetails: true);
                return (RunDifference.Compare(a, b), Describe(a), Describe(b));
            });
            if (current != request)
                return;
            differences = rows;
            BeforeSummary.Text = before;
            AfterSummary.Text = after;
            UpdateSummary();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (current == request)
                Summary.Text = $"Could not read the selected runs. {ex.Message}";
        }
    }

    private void UpdateSummary()
    {
        if (differences.Length == 0)
        {
            Summary.Text = "No results to compare.";
            return;
        }
        differences = differences.Select(row => row with { Slower = workspace.Slowdown.Matches(row) }).ToArray();
        int Count(string change) => differences.Count(row => row.Change == change);
        Highlights.IsVisible = true;
        Regressions.Text = $"{Count("Regression"):N0} regressions";
        Fixes.Text = $"{Count("Fixed"):N0} fixed";
        Slowdowns.Text = $"{differences.Count(r => r.Slower):N0} slowdowns";
        Summary.Text = $"{Count("Still failed")} still failed  ·  {differences.Count(r => r.ReasonChanged)} new reasons  ·  " +
            $"{Count("Changed")} other changes  ·  {Count("Only in A")} only in A  ·  {Count("Only in B")} only in B  ·  " +
            $"{Count("Ambiguous")} ambiguous  ·  {Count("Unchanged")} unchanged outcomes";
    }

    private static string Describe(RunResult[] cases) =>
        $"{cases.Length:N0} tests  ·  " + string.Join("  ·  ", cases.GroupBy(test => test.Outcome).OrderBy(group => group.Key)
            .Select(group => $"{group.Count():N0} {group.Key}"));

    private void ApplyFilter()
    {
        var query = Search.Text?.Trim() ?? "";
        var filter = Filter.SelectedItem as string;
        var filtered = differences.Where(row => row.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) && row.Matches(filter));
        var rows = RunDifference.Sort(filtered, SortOrder.SelectedItem as string).ToArray();
        Rows.SelectedIndex = -1;
        Rows.ItemsSource = rows;
        RowCount.Text = $"{rows.Length:N0} shown";
        Empty.Text = Filter.SelectedIndex == 0 && query.Length == 0 && differences.Length > 0
            ? "No differences" : "No matching results";
        Empty.IsVisible = rows.Length == 0;
    }

    private async void CompareFailure(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RunDifference { CanInspect: true } row } ||
            Baseline.SelectedItem is not RunHistory.Entry left || Comparison.SelectedItem is not RunHistory.Entry right)
            return;
        e.Handled = true;
        Rows.SelectedItem = row;
        await new FailureComparisonWindow(row, left.ToString(), right.ToString())
            { RequestedThemeVariant = RequestedThemeVariant }.ShowDialog(this);
    }
}
