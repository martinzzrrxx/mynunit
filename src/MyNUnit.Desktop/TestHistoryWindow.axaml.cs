using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class TestHistoryWindow : Window
{
    private readonly CancellationTokenSource stop = new();

    public TestHistoryWindow(Workspace workspace, string fullName)
    {
        InitializeComponent();
        Title = $"Test history · {fullName}";
        TestName.Text = fullName;
        ToolTip.SetTip(TestName, fullName);
        DurationFilter.ItemsSource = new[] { "All", "Failed", "Passed" };
        DurationFilter.SelectedIndex = 0;
        Closed += (_, _) =>
        {
            stop.Cancel();
            stop.Dispose();
        };
        Opened += async (_, _) =>
        {
            try
            {
                var history = await workspace.TestHistoryAsync(fullName, stop.Token);
                if (!stop.IsCancellationRequested)
                    Display(history);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { Status.Text = $"Could not read test history. {ex.Message}"; }
        };
        Runs.SelectionChanged += (_, _) => Chart.Highlight(Runs.SelectedItem as TestRunPoint);
        Chart.Picked += row =>
        {
            Runs.SelectedItem = row;
            Runs.ScrollIntoView(row);
        };
        Runs.DoubleTapped += async (_, e) =>
        {
            var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (item?.DataContext is not TestRunPoint row)
                return;
            e.Handled = true;
            var dialog = new SavedRunWindow(row.Archive, fullName) { RequestedThemeVariant = RequestedThemeVariant };
            await dialog.ShowDialog(this);
        };
    }

    private void Display(TestHistory history)
    {
        var total = history.Passed + history.Failed;
        Rate.Text = total == 0 ? "—" : $"{100m * history.Passed / total:0.#}%";
        Passed.Text = history.Passed.ToString("N0");
        Failed.Text = history.Failed.ToString("N0");
        Switches.Text = total < 2 ? "—" : history.Changes.ToString("N0");
        Streak.Text = total == 0 ? "—" : $"{history.Streak:N0} {history.Latest.ToLowerInvariant()}";
        var trend = history.Trend;
        Average.Text = trend.Length == 0 ? "—" : Workspace.FormatSeconds(trend.Average(r => r.Seconds!.Value));
        DurationFilter.SelectionChanged += (_, _) => ShowTrend(trend);
        ShowTrend(trend);
        Runs.ItemsSource = history.Rows;
        Runs.SelectedIndex = history.Rows.Length == 0 ? -1 : 0;
        Status.Text = history.Rows.Length == 0 ? "No saved results for this test." :
            $"{history.Rows.Length:N0} records · Statistics use only passed and failed results.";
        if (history.Ambiguous + history.Unreadable > 0)
            Status.Text += $" Excluded {history.Ambiguous:N0} ambiguous, {history.Unreadable:N0} unreadable.";
    }

    private void ShowTrend(TestRunPoint[] trend)
    {
        var rows = DurationFilter.SelectedItem is string outcome && outcome != "All"
            ? trend.Where(row => row.Outcome == outcome).ToArray() : trend;
        Chart.SetPoints(rows);
        Peak.Text = Chart.Maximum > 0 ? Workspace.FormatSeconds(Chart.Maximum) : "";
        EmptyChart.IsVisible = rows.Length == 0;
        FirstTime.HorizontalAlignment = rows.Length == 1
            ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Left;
        FirstTime.Text = rows.FirstOrDefault()?.Date;
        LastTime.Text = rows.Length > 1 ? rows[^1].Date : null;
    }
}

internal sealed class DurationChart : Control
{
    private TestRunPoint[] points = [];
    private TestRunPoint? selected;
    public decimal Maximum { get; private set; }
    public event Action<TestRunPoint>? Picked;

    public DurationChart()
    {
        PointerPressed += (_, e) =>
        {
            if (points.Length == 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;
            var fraction = Math.Clamp((e.GetPosition(this).X - 7) / Math.Max(1, Bounds.Width - 14), 0, 1);
            Picked?.Invoke(points[(int)Math.Round(fraction * (points.Length - 1))]);
        };
    }

    public void SetPoints(TestRunPoint[] values)
    {
        points = values;
        Maximum = values.Max(r => r.Seconds) ?? 0;
        InvalidateVisual();
    }

    public void Highlight(TestRunPoint? row)
    {
        selected = row;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        IBrush Brush(string key) => (IBrush)this.FindResource(ActualThemeVariant, key)!;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var grid = new Pen(Brush("PanelDivider"));
        var line = new Pen(Brush("ActiveText"), 1.5);
        var pass = Brush("SuccessText");
        var fail = Brush("ErrorText");
        var height = Bounds.Height - 14;
        for (int i = 0; i <= 2; i++)
        {
            var y = 7 + height * i / 2;
            context.DrawLine(grid, new Point(0, y), new Point(Bounds.Width, y));
        }
        Point? previous = null, focus = null;
        for (var i = 0; i < points.Length; i++)
        {
            var row = points[i];
            var x = points.Length == 1 ? Bounds.Width / 2 : 7 + (Bounds.Width - 14) * i / (points.Length - 1);
            var ratio = Maximum == 0 ? 0 : (double)(row.Seconds!.Value / Maximum);
            var point = new Point(x, 7 + height * (1 - ratio));
            if (previous.HasValue)
                context.DrawLine(line, previous.Value, point);
            context.DrawEllipse(row.Outcome == "Passed" ? pass : fail, null, point, 3.5, 3.5);
            if (row == selected)
                focus = point;
            previous = point;
        }
        if (focus.HasValue)
            context.DrawEllipse(null, line, focus.Value, 6, 6);
    }
}
