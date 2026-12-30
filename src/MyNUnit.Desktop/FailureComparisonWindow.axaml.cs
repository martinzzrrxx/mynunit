using Avalonia.Controls;

namespace MyNUnit.Desktop;

internal sealed partial class FailureComparisonWindow : Window
{
    public FailureComparisonWindow(RunDifference row, string a, string b)
    {
        InitializeComponent();
        TestName.Text = row.DisplayName;
        LeftTitle.Text = $"A · {a} · {row.BeforeText}";
        RightTitle.Text = $"B · {b} · {row.AfterText}";
        Summary.Text = row.Change == "Still failed"
            ? $"{(row.ReasonChanged ? "Message changed" : "Same message")} · {(row.StackChanged ? "Stack changed" : "Same stack")}"
            : row.Change;
        var messages = FailureLine.Align(row.Before?.Message ?? "", row.After?.Message ?? "");
        var frames = FailureLine.Align(row.Before?.Stack ?? "", row.After?.Stack ?? "");
        Lines.ItemsSource = new[] { new FailureLine("Error message", "Error message", false) }
            .Concat(messages).Append(new("Stack trace", "Stack trace", false)).Concat(frames).ToArray();
    }
}
