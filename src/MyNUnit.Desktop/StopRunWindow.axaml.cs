using Avalonia.Controls;

namespace MyNUnit.Desktop;

internal sealed partial class StopRunWindow : Window
{
    public StopRunWindow()
    {
        InitializeComponent();
        Opened += (_, _) => KeepRunning.Focus();
        KeepRunning.Click += (_, _) => Close(false);
        ConfirmStop.Click += (_, _) => Close(true);
    }
}
