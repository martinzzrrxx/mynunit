using Avalonia.Controls;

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
            "Changed", "Only in A", "Only in B", "Ambiguous", "Unchanged" };
        Filter.SelectedIndex = 0;
        Filter.SelectionChanged += (_, _) => ApplyFilter();
        Search.TextChanged += (_, _) => ApplyFilter();
        Rows.SelectionChanged += (_, _) => ShowDetail();
        Runs.SelectionChanged += (_, _) => UpdateActions();
        UseA.Click += (_, _) => Baseline.SelectedItem = ((HistoryRow)Runs.SelectedItem!).Run;
        UseB.Click += (_, _) => Comparison.SelectedItem = ((HistoryRow)Runs.SelectedItem!).Run;
        ViewRun.Click += async (_, _) =>
        {
            if (Runs.SelectedItem is HistoryRow row)
                await new SavedRunWindow(row) { RequestedThemeVariant = RequestedThemeVariant }.ShowDialog(this);
        };
        Pin.Click += async (_, _) => await ToggleBaselineAsync();
        Baseline.SelectionChanged += async (_, _) => await RefreshAsync();
        Comparison.SelectionChanged += async (_, _) => await RefreshAsync();
        Swap.Click += async (_, _) => await SelectPairAsync(Comparison.SelectedIndex, Baseline.SelectedIndex);
        Opened += async (_, _) => await LoadAsync();
    }

    private void UpdateActions()
    {
        var selected = Runs.SelectedItem as HistoryRow;
        ViewRun.IsEnabled = selected?.Stats != null;
        UseA.IsEnabled = UseB.IsEnabled = ViewRun.IsEnabled && runs.Length > 1;
        Pin.IsEnabled = ViewRun.IsEnabled || selected?.Pinned == true;
        Pin.Content = selected?.Pinned == true ? "Clear baseline" : "Set baseline";
    }

    private async Task LoadAsync()
    {
        Summary.Text = "Loading history…";
        try
        {
            list = await Task.Run(workspace.ListRuns);
            runs = list.Where(row => row.Stats != null).Select(row => row.Run).ToArray();
            CountLabel.Text = $"{list.Length:N0} saved runs · local time";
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
        UpdateActions();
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
            Summary.Text = "One readable run. Choose View results to inspect it or run tests again to compare.";
            return;
        }
        var reference = Array.IndexOf(runs, pinned);
        await SelectPairAsync(reference > 0 ? reference : 1, 0);
    }

    private async Task ToggleBaselineAsync()
    {
        if (Runs.SelectedItem is not HistoryRow row)
            return;
        var index = Runs.SelectedIndex;
        Runs.IsEnabled = Pin.IsEnabled = false;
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
            UpdateActions();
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
                var a = RunHistory.ReadResults(left);
                var b = RunHistory.ReadResults(right);
                return (RunDifference.Compare(a, b), Describe(a), Describe(b));
            });
            if (current != request)
                return;
            differences = rows;
            BeforeSummary.Text = before;
            AfterSummary.Text = after;
            int Count(string change) => rows.Count(row => row.Change == change);
            Summary.Text =
                $"{Count("Regression")} regressions  ·  {Count("Fixed")} fixed  ·  {Count("Still failed")} still failed  ·  {Count("Changed")} other changes  ·  " +
                $"{Count("Only in A")} only in A  ·  {Count("Only in B")} only in B  ·  {Count("Ambiguous")} ambiguous  ·  {Count("Unchanged")} unchanged";
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (current == request)
                Summary.Text = $"Could not read the selected runs. {ex.Message}";
        }
    }

    private static string Describe(RunResult[] cases) =>
        $"{cases.Length:N0} tests  ·  " + string.Join("  ·  ", cases.GroupBy(test => test.Outcome).OrderBy(group => group.Key)
            .Select(group => $"{group.Count():N0} {group.Key}"));

    private void ApplyFilter()
    {
        var query = Search.Text?.Trim() ?? "";
        var rows = differences.Where(row => row.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
            (Filter.SelectedItem switch
            {
                "All tests" => true,
                "Differences" => row.Change is not ("Unchanged" or "Still failed"),
                _ => row.Change == Filter.SelectedItem as string
            })).ToArray();
        Rows.ItemsSource = rows;
        RowCount.Text = $"{rows.Length:N0} shown";
        Empty.Text = Filter.SelectedIndex == 0 && query.Length == 0 && differences.Length > 0
            ? "No outcome changes" : "No matching results";
        Empty.IsVisible = rows.Length == 0;
        ShowDetail();
    }

    private void ShowDetail() => Detail.Text = Rows.SelectedItem is RunDifference row ? row.FullName :
        "Only in A/B means a test was absent from the other run. Duplicate names are shown separately as ambiguous.";
}
