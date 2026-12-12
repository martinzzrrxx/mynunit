using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace MyNUnit.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly Workspace workspace;

    public MainWindow(Workspace workspace, string? assembly)
    {
        this.workspace = workspace;
        InitializeComponent();
        DataContext = workspace;
        if (!string.IsNullOrWhiteSpace(assembly))
        {
            workspace.AssemblyPath = assembly;
            Opened += async (_, _) => await workspace.DiscoverAsync();
        }
        Closed += (_, _) => workspace.Close();
    }

    private async void Browse(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open NUnit test assembly",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Managed assembly") { Patterns = ["*.dll", "*.exe"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            workspace.AssemblyPath = path;
            await workspace.DiscoverAsync();
        }
    }

    private async void Discover(object? sender, RoutedEventArgs e) => await workspace.DiscoverAsync();
    private async void RunSelected(object? sender, RoutedEventArgs e) => await workspace.RunSelectedAsync();
    private async void RunMatches(object? sender, RoutedEventArgs e) => await workspace.RunMatchedAsync();
    private async void RerunFailed(object? sender, RoutedEventArgs e) => await workspace.RerunFailedAsync();
    private void Stop(object? sender, RoutedEventArgs e) => workspace.Stop();
    private void ApplySourceMapping(object? sender, RoutedEventArgs e) => workspace.Source.Load();

    private async void OpenSource(object? sender, RoutedEventArgs e)
    {
        if (workspace.Source.LocalFile is not { } path)
            return;

        try
        {
            var file = await StorageProvider.TryGetFileFromPathAsync(path);
            if (file is null || !await Launcher.LaunchFileAsync(file))
                workspace.Source.ReportOpenFailure($"Could not open {path} with the default application.");
        }
        catch (Exception exception)
        {
            workspace.Source.ReportOpenFailure(exception.Message);
        }
    }
}
