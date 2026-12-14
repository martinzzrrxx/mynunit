using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace MyNUnit.Desktop;

// One drawing surface for the overview, another for the scrollable detail grid.
internal sealed class RunSurface : Control
{
    private const int Columns = 16;
    private const int Cell = 20;
    private int current = -1;
    private RunProgress? progress;
    private RunGroup? range;
    private ScrollViewer? viewport;
    public bool HighlightFailures { get; set; }
    public event Action<int>? Activated;
    public event Action<int>? Preview;
    public int Current => current;
    public RunGroup? OpenRange { get; set; }
    public int SelectedCell
    {
        get
        {
            if (progress is null || Count == 0)
                return -1;
            var index = progress.SelectedIndex;
            if (range is not null)
                return index >= range.Start && index < range.Start + range.Count ? index - range.Start : -1;
            if (OpenRange is not null)
                index = OpenRange.Start;
            return index < 0 ? -1 : (int)(((long)(index + 1) * Count - 1) / progress.DisplayTiles.Count);
        }
    }
    private int Count => range?.Count ?? progress?.Groups.Count ?? 0;
    private double Pitch => range is null ? Bounds.Width / Math.Max(1, Count) : Cell;

    public void SetSource(RunProgress source, RunGroup? group = null, ScrollViewer? scroll = null)
    {
        progress = source;
        range = group;
        viewport = scroll;
        current = -1;
        if (group is not null)
        {
            Width = Columns * Cell;
            Height = ((group.Count + Columns - 1) / Columns) * Cell;
        }
        InvalidateVisual();
    }

    private Rect CellBounds(int index) => range is null
        ? new Rect(index * Pitch, 0, Pitch, Bounds.Height)
        : new Rect(index % Columns * Cell, index / Columns * Cell, Cell, Cell);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (progress is null || Count == 0 || Pitch <= 0 ||
            (range is not null && range.Start + range.Count > progress.DisplayTiles.Count))
            return;
        var first = 0;
        var end = Count;
        if (viewport is not null)
        {
            first = (int)(viewport.Offset.Y / Cell) * Columns;
            end = Math.Min(end, ((int)((viewport.Offset.Y + viewport.Bounds.Height) / Cell) + 1) * Columns);
        }
        var selected = SelectedCell;
        for (var i = first; i < end; i++)
        {
            var bounds = CellBounds(i);
            // Include the cell gaps in pointer hit testing.
            context.FillRectangle(Brushes.Transparent, bounds);
            var rect = bounds.Deflate(new Thickness(Math.Min(1.5, Pitch / 5), 2));
            if (range is not null)
            {
                var tile = progress.DisplayTiles[range.Start + i];
                using var opacity = context.PushOpacity(HighlightFailures && tile.Outcome != "Failed" ? 0.16 : 1);
                context.DrawRectangle(tile.Fill, null, rect, 3, 3);
            }
            else
            {
                var group = progress.Groups[i];
                if (group.Count == 1)
                    context.DrawRectangle(progress.DisplayTiles[group.Start].Fill, null, rect, 3, 3);
                else
                {
                    context.DrawRectangle(RunTile.PendingTile, null, rect, 3, 3);
                    if (group.Filled > 0)
                    {
                        var width = Math.Clamp(rect.Width * group.Filled / group.Count, Math.Min(3, rect.Width), rect.Width);
                        context.DrawRectangle(group.Fill, null, rect.WithWidth(width), 2, 2);
                    }
                }
            }
            if (selected == i)
                context.DrawRectangle(null, new Pen(SelectionOutline, 2), rect.Inflate(0.5), 4, 4);
            else if (current == i)
                context.DrawRectangle(null, new Pen(RunTile.ColorFor("Running"), 1), rect.Inflate(0.5), 4, 4);
        }
    }

    public static readonly StyledProperty<IBrush> SelectionOutlineProperty =
        AvaloniaProperty.Register<RunSurface, IBrush>(nameof(SelectionOutline), Brushes.Black);

    public IBrush SelectionOutline
    {
        get => GetValue(SelectionOutlineProperty);
        set => SetValue(SelectionOutlineProperty, value);
    }

    static RunSurface() => AffectsRender<RunSurface>(SelectionOutlineProperty);

    private int Hit(Point point)
    {
        if (Count == 0 || Pitch <= 0 || !new Rect(Bounds.Size).Contains(point))
            return -1;
        var index = (int)(point.X / Pitch) + (range is null ? 0 : (int)(point.Y / Cell) * Columns);
        return index < Count ? index : -1;
    }

    private void Select(int index)
    {
        if (current == index)
            return;
        current = index;
        Preview?.Invoke(index);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Select(Hit(e.GetPosition(this)));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Select(-1);
    }

    protected override void OnTapped(TappedEventArgs e)
    {
        base.OnTapped(e);
        var index = Hit(e.GetPosition(this));
        if (index >= 0)
        {
            Activated?.Invoke(index);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Count == 0)
            return;
        var step = range is null ? 1 : Columns;
        switch (e.Key)
        {
            case Key.Enter or Key.Space:
                Activated?.Invoke(Math.Max(0, current));
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End:
                var next = e.Key switch
                {
                    Key.Home => 0,
                    Key.End => Count - 1,
                    Key.Left => current - 1,
                    Key.Right => current + 1,
                    Key.Up => current - step,
                    _ => current + step
                };
                Select(Math.Clamp(next, 0, Count - 1));
                this.BringIntoView(CellBounds(current));
                break;
            default: return;
        }
        e.Handled = true;
    }
}
