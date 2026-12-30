using Avalonia.Controls;

namespace MyNUnit.Desktop;

internal sealed partial class SavedRunWindow : Window
{
    private RunHistory.Snapshot? snapshot;
    private readonly CancellationTokenSource stop = new();

    public SavedRunWindow(HistoryRow row, string? focusTest = null)
    {
        InitializeComponent();
        Title = $"Saved results · {row}";
        Scope.Text = row.Stats?.Scope ?? row.Description;
        ToolTip.SetTip(Scope, row.Hint);
        Scope.IsVisible = !string.IsNullOrEmpty(Scope.Text);
        Closed += (_, _) =>
        {
            stop.Cancel();
            stop.Dispose();
            snapshot?.Dispose();
        };
        Opened += async (_, _) =>
        {
            var token = stop.Token;
            try
            {
                snapshot = await Task.Run(() => RunHistory.Open(row.Run, token: token), token);
                if (token.IsCancellationRequested || snapshot == null)
                {
                    snapshot?.Dispose();
                    return;
                }
                Header.Text = $"{snapshot.Artifacts.FileStem}  ·  {snapshot.Tiles.Length:N0} tests  ·  {row.Stats?.Duration}";
                RunOutput.ItemsSource = snapshot.Log.Rows;
                Outcome.ItemsSource = snapshot.Tiles.Select(t => t.Outcome).Distinct().Order().Prepend("All outcomes").ToArray();
                Outcome.SelectedIndex = 0;
                Outcome.SelectionChanged += (_, _) => Filter();
                Search.Text = snapshot.Tiles.FirstOrDefault(t => t.FullName == focusTest)?.DisplayName ?? focusTest ?? "";
                Search.TextChanging += (_, _) => Filter();
                Tests.SelectionChanged += (_, _) => SelectTest();
                Filter(focusTest);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Header.Text = $"Could not open saved results. {ex.Message}"; }
        };
    }

    private void Filter(string? focusTest = null)
    {
        var query = Search.Text?.Trim() ?? "";
        var matches = snapshot!.Tiles.Where(t => (Outcome.SelectedIndex == 0 || t.Outcome == Outcome.SelectedItem as string) &&
            t.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Tests.ItemsSource = matches;
        var exact = Array.FindIndex(matches, t => focusTest == null ? t.DisplayName == query : t.FullName == focusTest);
        Tests.SelectedIndex = matches.Length == 0 ? -1 : Math.Max(0, exact);
        if (exact > 0)
            Tests.ScrollIntoView(exact);
        SelectTest();
    }

    private void SelectTest()
    {
        var tile = Tests.SelectedItem as RunTile;
        Details.Text = tile?.Summary ?? "No tests match these filters.";
        TestOutput.ItemsSource = null;
        if (tile == null || snapshot == null)
            return;
        TestOutput.ItemsSource = snapshot.Output.GetValueOrDefault(tile.Id ?? tile.FullName)?.Rows;
        if (tile.Result is { } result)
        {
            var message = Workspace.ResultMessage(result, snapshot.Codes);
            var stack = Workspace.FailureStack(result);
            Details.Text = $"{tile.Summary}\n\n{message}\n{stack}".TrimEnd();
        }
    }
}
