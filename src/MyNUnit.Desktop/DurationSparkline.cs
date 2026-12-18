using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyNUnit.Desktop;

internal sealed class DurationSparkline : Control
{
    public DurationSparkline()
    {
        DataContextChanged += (_, _) =>
        {
            ToolTip.SetTip(this, null);
            InvalidateVisual();
        };
        PointerMoved += (_, e) =>
        {
            if (DataContext is not PerformanceTest test)
                return;
            var fraction = Math.Clamp((e.GetPosition(this).X - 3) / Math.Max(1, Bounds.Width - 6), 0, 1);
            var index = (int)Math.Round(fraction * (test.Runs - 1));
            ToolTip.SetTip(this, $"Pass {index + 1:N0} of {test.Runs:N0} · {Workspace.FormatSeconds(test.Samples[index])}");
        };
    }

    public override void Render(DrawingContext context)
    {
        if (DataContext is not PerformanceTest test || Bounds.Width < 6)
            return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var color = (IBrush)this.FindResource(ActualThemeVariant, "ActiveText")!;
        var pen = new Pen(color, 1.4);
        var spread = test.Max - test.Min;
        Point previous = default;
        for (int i = 0; i < test.Runs; i++)
        {
            var x = test.Runs == 1 ? Bounds.Width / 2 : 3 + i * (Bounds.Width - 6) / (test.Runs - 1);
            var ratio = spread == 0 ? 0.5 : (double)((test.Samples[i] - test.Min) / spread);
            var point = new Point(x, 3 + (1 - ratio) * (Bounds.Height - 6));
            if (i > 0)
                context.DrawLine(pen, previous, point);
            previous = point;
        }
        context.DrawEllipse(color, null, previous, 2.4, 2.4);
    }
}
