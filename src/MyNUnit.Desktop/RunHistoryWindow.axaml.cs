using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class RunHistoryWindow : Window
{
    private RunDifference[] differences = [];
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? comparisonRead;
    private bool changing;

    private readonly Workspace workspace;
    private HistoryRow[] list = [];
    private HistoryRow[] runs = [];
    public RunHistoryWindow(Workspace workspace)
    {
        this.workspace = workspace;
        InitializeComponent();
        Title = $"History · {workspace.LoadedAssemblyName}";
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        HistoryTabs.SelectionChanged += async (_, e) =>
        {
            if (e.Source != HistoryTabs || HistoryTabs.SelectedItem is not TabItem tab ||
                (tab != FlakyTab && tab != PerformanceTab))
                return;
            tab.Content ??= new HistoryAnalysisView(workspace, this,
                tab == FlakyTab ? AnalysisKind.Flaky : AnalysisKind.Performance);
            await ((HistoryAnalysisView)tab.Content).EnsureLoadedAsync();
        };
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

        if (!Runs.SelectedItems!.Contains(row))
            Runs.SelectedItem = row;
        var selectedRows = Selection();
        var readable = row.Stats != null;
        var view = new MenuItem { Header = "View results", IsEnabled = readable,
            Icon = Glyph("M1 1 H15 V15 H1 Z M2.5 2.5 V13.5 H13.5 V2.5 Z M5 5 H11 V6.5 H5 Z M5 9 H11 V10.5 H5 Z") };
        var pin = new MenuItem { Header = row.Pinned ? "Clear baseline" : "Set baseline", IsEnabled = readable || row.Pinned,
            Icon = Glyph(row.Pinned ? "M2 1 H14 V16 L8 12 L2 16 Z" :
                "M2 1 H14 V16 L8 12 L2 16 Z M3.5 2.5 V13 L8 10 L12.5 13 V2.5 Z") };
        var useA = new MenuItem { Header = "Use as A", IsEnabled = readable && runs.Length > 1, Icon = Letter("A") };
        var useB = new MenuItem { Header = "Use as B", IsEnabled = readable && runs.Length > 1, Icon = Letter("B") };
        view.Click += async (_, _) => await ViewResultsAsync(row);
        pin.Click += async (_, _) => await ToggleBaselineAsync(row);
        useA.Click += (_, _) => Baseline.SelectedItem = row;
        useB.Click += (_, _) => Comparison.SelectedItem = row;
        var edit = new MenuItem { Header = "Edit name and notes…", IsEnabled = selectedRows.Length == 1,
            Icon = Glyph("M1 11 L10 2 L14 6 L5 15 L1 15 Z M2.5 11.6 V13.5 H4.4 L12 6 L10 4 Z M11 1 L12 0 L16 4 L15 5 Z") };
        edit.Click += async (_, _) => await EditAsync(row);
        var delete = new MenuItem { Header = "Delete…", IsEnabled = selectedRows.Any(r => !r.Pinned),
            Classes = { "danger" }, InputGesture = new KeyGesture(Key.Delete),
            Icon = Glyph("M1 2 H6 V0 H10 V2 H15 V3.5 H1 Z M3 5 H4.5 V14 H11.5 V5 H13 V15.5 H3 Z M6 6 H7.3 V12 H6 Z M8.7 6 H10 V12 H8.7 Z") };
        delete.Click += async (_, _) => await RemoveAsync(selectedRows);
        var menu = new MenuFlyout
        {
            Items = { view, edit, pin, new Separator(), useA, useB, new Separator(), delete }
        };
        menu.ShowAt(item, showAtPointer: atPointer);
        e.Handled = true;
    }

    private static PathIcon Glyph(string data) => new() { Width = 13, Height = 13, Data = Geometry.Parse(data) };
    private static TextBlock Letter(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold };

    private HistoryRow[] Selection() => Runs.SelectedItems!.Cast<HistoryRow>().ToArray();

    private async void RunsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || !Runs.IsEnabled)
            return;
        e.Handled = true;
        await RemoveAsync(Selection());
    }

    private void OpenStorage(object? sender, EventArgs e)
    {
        StorageError.Text = "";
        try { KeepLimit.Value = workspace.HistoryLimit; }
        catch (Exception ex)
        {
            KeepLimit.Value = null;
            StorageError.Text = ex.Message;
        }
    }

    private async void ApplyStorage(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (KeepLimit.Value is not { } value || value != decimal.Truncate(value) || value is < 0 or > RunHistory.MaxLimit)
        {
            StorageError.Text = "Enter a whole number from 0 to 100000.";
            return;
        }
        StorageButton.Flyout!.Hide();
        var limit = (int)value;
        await RemoveAsync(limit == 0 ? [] : list.Skip(limit).ToArray(), limit);
    }

    private async Task EditAsync(HistoryRow row)
    {
        var dialog = new HistoryActionWindow(row) { RequestedThemeVariant = RequestedThemeVariant };
        if (await dialog.ShowDialog<bool>(this))
            await ChangeAsync(() => workspace.EditRunAsync(row.Run, dialog.NameText, dialog.NotesText));
    }

    private async Task RemoveAsync(HistoryRow[] selected, int? limit = null)
    {
        var targets = selected.Where(row => !row.Pinned).ToArray();
        if (targets.Length > 0)
        {
            var dialog = new HistoryActionWindow(targets, targets.Length != selected.Length, limit)
                { RequestedThemeVariant = RequestedThemeVariant };
            if (!await dialog.ShowDialog<bool>(this))
                return;
        }
        else if (!limit.HasValue)
            return;
        FlakyTab.IsEnabled = PerformanceTab.IsEnabled = false;
        try
        {
            if (targets.Length > 0)
            {
                (FlakyTab.Content as HistoryAnalysisView)?.InvalidateHistory();
                (PerformanceTab.Content as HistoryAnalysisView)?.InvalidateHistory();
            }
            await ChangeAsync(() => workspace.RemoveRunsAsync(targets.Select(r => r.Run).ToArray(), limit));
        }
        finally { FlakyTab.IsEnabled = PerformanceTab.IsEnabled = true; }
    }

    private async Task ChangeAsync(Func<Task> change)
    {
        Runs.IsEnabled = StorageButton.IsEnabled = false;
        string? error = null;
        try { await change(); }
        catch (Exception ex) { error = ex.Message; }
        await LoadAsync();
        if (error != null)
            PinLabel.Text = $"History error: {error}";
        Runs.IsEnabled = true;
    }

    private async Task LoadAsync()
    {
        if (lifetime.IsCancellationRequested)
            return;
        var token = lifetime.Token;
        Summary.Text = "Loading history…";
        try
        {
            var selected = (Runs.SelectedItem as HistoryRow)?.Run;
            var left = (Baseline.SelectedItem as HistoryRow)?.Run;
            var right = (Comparison.SelectedItem as HistoryRow)?.Run;
            list = await Task.Run(() => workspace.ListRuns(token), token);
            if (token.IsCancellationRequested)
                return;
            Usage.Text = $"{list.Length:N0} runs · {RunHistory.FormatBytes(list.Sum(row => row.Bytes))}";
            CountLabel.Text = $"{Usage.Text} · local time";
            NoRuns.IsVisible = list.Length == 0;
            var index = Array.FindIndex(list, row => row.Run == selected);
            await ShowListAsync(index < 0 && list.Length > 0 ? 0 : index, left, right);
            StorageButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Summary.Text = $"Could not list saved runs. {ex.Message}";
        }
    }

    private async Task ShowListAsync(int index, RunHistory.Entry? left = null, RunHistory.Entry? right = null)
    {
        comparisonRead?.Cancel();
        differences = [];
        ApplyFilter();
        Empty.IsVisible = Highlights.IsVisible = false;
        BeforeSummary.Text = AfterSummary.Text = "";
        runs = list.Where(row => row.Stats != null).ToArray();
        Pair.IsVisible = Filters.IsVisible = runs.Length > 1;
        changing = true;
        Baseline.ItemsSource = Comparison.ItemsSource = runs;
        changing = false;
        Runs.ItemsSource = list;
        Runs.SelectedIndex = index;
        var pinned = list.FirstOrDefault(row => row.Pinned);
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
        var a = Array.FindIndex(runs, row => row.Run == left);
        var b = Array.FindIndex(runs, row => row.Run == right);
        if (a >= 0 && b >= 0)
        {
            await SelectPairAsync(a, b);
            return;
        }
        var reference = Array.IndexOf(runs, pinned);
        await SelectPairAsync(reference >= 0 ? reference : 1, reference == 0 ? 1 : 0);
    }

    private async Task ToggleBaselineAsync(HistoryRow row)
    {
        var index = Array.IndexOf(list, row);
        Runs.IsEnabled = StorageButton.IsEnabled = false;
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
            Runs.IsEnabled = StorageButton.IsEnabled = true;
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
        if (changing || lifetime.IsCancellationRequested || Comparison.SelectedItem is not HistoryRow right || Baseline.SelectedItem is not HistoryRow left)
            return;
        comparisonRead?.Cancel();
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
        using var read = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        comparisonRead = read;
        var token = read.Token;
        try
        {
            var (rows, before, after) = await Task.Run(() =>
            {
                var a = RunHistory.ReadResults(left.Run, includeDetails: true, token);
                var b = RunHistory.ReadResults(right.Run, includeDetails: true, token);
                token.ThrowIfCancellationRequested();
                return (RunDifference.Compare(a, b), Describe(a), Describe(b));
            }, token);
            if (token.IsCancellationRequested)
                return;
            differences = rows;
            BeforeSummary.Text = before;
            AfterSummary.Text = after;
            UpdateSummary();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Summary.Text = $"Could not read the selected runs. {ex.Message}";
        }
        finally
        {
            if (comparisonRead == read)
                comparisonRead = null;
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
        var filtered = differences.Where(row => row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) && row.Matches(filter));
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
            Baseline.SelectedItem is not HistoryRow left || Comparison.SelectedItem is not HistoryRow right)
            return;
        e.Handled = true;
        Rows.SelectedItem = row;
        await new FailureComparisonWindow(row, left.ToString(), right.ToString())
            { RequestedThemeVariant = RequestedThemeVariant }.ShowDialog(this);
    }
}
