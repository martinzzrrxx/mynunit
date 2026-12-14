using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace MyNUnit.Desktop;

internal sealed class OutcomeIcon : Border
{
    public static readonly StyledProperty<string> OutcomeProperty =
        AvaloniaProperty.Register<OutcomeIcon, string>(nameof(Outcome), "");

    private readonly PathIcon mark = new()
    {
        Width = 8,
        Height = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Ellipse dot = new()
    {
        Width = 6,
        Height = 6,
        Opacity = 0.45,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private static readonly Geometry Check = Geometry.Parse("M0 4 L1.5 2.5 3.5 4.5 7 0.5 8.5 2 3.5 7.5 Z");
    private static readonly Geometry Cross = Geometry.Parse("M0 1.5 L1.5 0 4 2.5 6.5 0 8 1.5 5.5 4 8 6.5 6.5 8 4 5.5 1.5 8 0 6.5 2.5 4 Z");
    private static readonly Geometry Dash = Geometry.Parse("M0 3 H8 V5 H0 Z");
    private static readonly Geometry Play = Geometry.Parse("M1 0 L8 4 1 8 Z");

    public string Outcome
    {
        get => GetValue(OutcomeProperty);
        set => SetValue(OutcomeProperty, value);
    }

    public OutcomeIcon()
    {
        Width = Height = 15;
        CornerRadius = new CornerRadius(7.5);
        Update();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OutcomeProperty)
            Update();
    }

    private void Update()
    {
        var geometry = Outcome switch
        {
            "Passed" => Check,
            "Failed" => Cross,
            "Running" => Play,
            "" or "Queued" => null,
            _ => Dash
        };

        if (geometry is null)
        {
            dot.Fill = RunTile.ColorFor("Queued");
            Child = dot;
            Background = Brushes.Transparent;
        }
        else
        {
            mark.Data = geometry;
            mark.Foreground = Outcome is "Skipped" or "Ignored" ? Brushes.Black : Brushes.White;
            mark.Height = geometry == Dash ? 2 : 8;
            Child = mark;
            Background = RunTile.ColorFor(Outcome);
        }

        ToolTip.SetTip(this, Outcome.Length == 0 ? "Not run" : Outcome);
    }
}
