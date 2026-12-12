using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly Workspace workspace;

    public MainWindow(Workspace workspace, string? assembly)
    {
        this.workspace = workspace;
        InitializeComponent();
        DataContext = workspace;
        var startupAssembly = string.IsNullOrWhiteSpace(assembly) ? workspace.AssemblyPath : assembly;
        if (!string.IsNullOrWhiteSpace(startupAssembly))
            Opened += async (_, _) => await OpenAssemblyAsync(startupAssembly);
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
            await OpenAssemblyAsync(path);
    }

    private async void OpenRecent(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox picker && e.AddedItems.OfType<string>().FirstOrDefault() is { } path)
        {
            picker.SelectedIndex = -1;
            await OpenAssemblyAsync(path);
        }
    }

    private Task OpenAssemblyAsync(string path)
    {
        if (!workspace.CanEdit)
            return Task.CompletedTask;
        workspace.AssemblyPath = path;
        return workspace.DiscoverAsync();
    }

    private void ClearCategoryFilters(object? sender, RoutedEventArgs e) => workspace.ClearCategoryFilters();
    private void SavePreset(object? sender, RoutedEventArgs e) => workspace.SavePreset();
    private void ApplyPreset(object? sender, RoutedEventArgs e) => workspace.ApplyPreset();
    private async void RunOrStop(object? sender, RoutedEventArgs e)
    {
        if (workspace.IsBusy)
            workspace.Stop();
        else
            await workspace.RunMatchedAsync();
    }

    private async void RerunFailed(object? sender, RoutedEventArgs e) => await workspace.RerunFailedAsync();

    private void OpenTestMenu(object? sender, ContextRequestedEventArgs e)
    {
        var atPointer = e.TryGetPosition(Tests, out _);
        var row = (e.Source as Control)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (row is null && !atPointer && Tests.SelectedItem is { } selected)
            row = Tests.TreeContainerFromItem(selected) as TreeViewItem;
        if (row?.DataContext is not TestNode node || !workspace.CanRun)
            return;

        Tests.SelectedItem = node;
        var run = new MenuItem { Header = node.IsTest ? "Run this test" : "Run tests in this group" };
        run.Click += async (_, _) => await workspace.RunNodeAsync(node);
        var menu = new MenuFlyout();
        menu.Items.Add(run);
        if (workspace.CanRunCheckedMatches)
        {
            var runChecked = new MenuItem { Header = "Run checked matches" };
            runChecked.Click += async (_, _) => await workspace.RunCheckedMatchesAsync();
            menu.Items.Add(runChecked);
        }
        menu.ShowAt(row, showAtPointer: atPointer);
        e.Handled = true;
    }

    private void PreviousProgressPage(object? sender, RoutedEventArgs e) => workspace.Progress.MovePage(-1);
    private void NextProgressPage(object? sender, RoutedEventArgs e) => workspace.Progress.MovePage(1);
    private void ProgressPointerEntered(object? sender, PointerEventArgs e) => workspace.Progress.IsPointerOver = true;
    private void ProgressPointerExited(object? sender, PointerEventArgs e) => workspace.Progress.IsPointerOver = false;
    private void ProgressViewportResized(object? sender, SizeChangedEventArgs e) => workspace.Progress.FitWidth(e.NewSize.Width);

    private void OpenProgressTile(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RunTile tile })
        {
            workspace.SelectRunTile(tile);
            DetailsTabs.SelectedIndex = 0;
        }
    }
    private void ApplySourceMapping(object? sender, RoutedEventArgs e) => workspace.ApplySourceMapping();

    private async void ExportResult(object? sender, RoutedEventArgs e) => await ExportAsync(xml: true);
    private async void ExportLog(object? sender, RoutedEventArgs e) => await ExportAsync(xml: false);

    private async Task ExportAsync(bool xml)
    {
        var extension = xml ? "xml" : "log";
        var label = xml ? "NUnit result XML" : "Run log";
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export " + label,
                SuggestedFileName = $"{workspace.ExportFileStem}.{extension}",
                DefaultExtension = extension,
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType(label) { Patterns = [$"*.{extension}"] }]
            });
            if (file is null)
                return;

            await using (var stream = await file.OpenWriteAsync())
                await workspace.ExportAsync(stream, xml);
            workspace.ReportExport($"Exported {file.Name}.");
        }
        catch (Exception exception)
        {
            workspace.ReportExport($"Could not export {label}. {exception.Message}");
        }
    }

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
