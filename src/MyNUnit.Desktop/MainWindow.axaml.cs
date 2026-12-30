using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace MyNUnit.Desktop;

internal sealed partial class MainWindow : Window
{
    public static readonly FuncValueConverter<string, string> RecentFileName = new(FormatRecentFileName);

    internal static string FormatRecentFileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return "";

        // Product/tests/cppbin/<configuration>/tests.exe
        var parts = path.Replace('\\', '/').Split('/');
        var file = parts[^1];
        if (parts.Length >= 5 && file.Equals("tests.exe", StringComparison.OrdinalIgnoreCase) &&
            parts[^3].Equals("cppbin", StringComparison.OrdinalIgnoreCase) &&
            parts[^4].Equals("tests", StringComparison.OrdinalIgnoreCase) &&
            parts[^2].Length > 0 && parts[^5].Length > 0 && !parts[^5].EndsWith(':'))
            return $"{file} ({parts[^5]})";

        return file;
    }

    private readonly Workspace workspace;
    private Size normalWindowSize;
    private bool restoreMaximized;

    private readonly AppUpdates? updates;

    public MainWindow(Workspace workspace, string? assembly, AppUpdates? updates = null)
    {
        this.workspace = workspace;
        InitializeComponent();
        DataContext = workspace;
        // The comparison strip can appear after the failure preview has been laid out.
        SourceScroll.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Height <= 0 || !SourceScroll.IsVisible)
                return;
            var target = workspace.Source.Lines.FirstOrDefault(line => line.IsTarget);
            if (target == null)
                return;
            var center = (target.Number - workspace.Source.Lines[0].Number + 0.5) * SourceCode.LineHeight;
            var offset = SourceScroll.Offset;
            if (Math.Abs(center - offset.Y - e.PreviousSize.Height / 2) <= 2)
                SourceScroll.Offset = new Vector(offset.X, center - e.NewSize.Height / 2);
        };
        this.updates = updates;
        if (updates is not null)
        {
            updates.Changed += RefreshUpdateButton;
            workspace.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Workspace.IsBusy))
                    RefreshUpdateButton();
            };
            Opened += async (_, _) => await updates.CheckAsync(automatic: true);
            Closed += (_, _) => updates.Cancel();
        }
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && !workspace.IsDiscovering)
            {
                CategoriesPanel.FocusSearch();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        // Select the frame before the text control captures the pointer for dragging.
        StackFrames.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is SelectableTextBlock { DataContext: SourceFrame frame } &&
                e.GetCurrentPoint(StackFrames).Properties.IsLeftButtonPressed)
                StackFrames.SelectedItem = frame;
        }, RoutingStrategies.Tunnel);
        // Listen on the whole row, including the indentation outside the item template.
        Tests.AddHandler(PointerPressedEvent, BeginGroupClick, RoutingStrategies.Tunnel);
        Tests.AddHandler(PointerReleasedEvent, EndGroupClick, RoutingStrategies.Tunnel);
        InitializeProgress();
        RestoreWindowLayout(workspace.WindowLayout);
        normalWindowSize = new Size(Width, Height);
        SizeChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal && e.NewSize is { Width: > 0, Height: > 0 })
                normalWindowSize = e.NewSize;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState is WindowState.Normal or WindowState.Maximized)
                restoreMaximized = WindowState == WindowState.Maximized;
        };
        Closing += (_, _) => SaveWindowLayout();
        var startupAssembly = string.IsNullOrWhiteSpace(assembly) ? workspace.AssemblyPath : assembly;
        if (!string.IsNullOrWhiteSpace(startupAssembly))
            Opened += async (_, _) => await OpenAssemblyAsync(startupAssembly);
        Closed += (_, _) => workspace.Close();
    }

    private void RefreshUpdateButton()
    {
        if (updates is null)
            return;
        UpdateButton.IsVisible = true;
        UpdateButton.Content = updates.Label;
        UpdateButton.IsEnabled = updates.CanAct(workspace.IsBusy);
        ToolTip.SetTip(UpdateButton, updates.Hint);
    }

    private async void UpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (updates is null || !updates.CanAct(workspace.IsBusy))
            return;
        if (updates.Ready)
        {
            if (updates.ScheduleRestart(workspace.IsBusy))
                Close();
        }
        else if (updates.Available)
            await updates.DownloadAsync();
        else
            await updates.CheckAsync(automatic: false);
    }

    private void RestoreWindowLayout(WindowLayout? layout)
    {
        if (layout is null)
            return;

        if (double.IsFinite(layout.Width) && layout.Width > 0)
            Width = Math.Max(MinWidth, layout.Width);
        if (double.IsFinite(layout.Height) && layout.Height > 0)
            Height = Math.Max(MinHeight, layout.Height);

        if (layout.ExplorerWidthRatio is > 0 and < 1)
        {
            WorkspacePanels.ColumnDefinitions[0].Width = Star(layout.ExplorerWidthRatio);
            WorkspacePanels.ColumnDefinitions[2].Width = Star(1 - layout.ExplorerWidthRatio);
        }
        if (layout.TestTreeHeightRatio is > 0 and < 1)
        {
            ExplorerPanels.RowDefinitions[0].Height = Star(layout.TestTreeHeightRatio);
            ExplorerPanels.RowDefinitions[2].Height = Star(1 - layout.TestTreeHeightRatio);
        }
        if (layout.DetailsHeightRatio is > 0 and < 1)
        {
            DetailPanels.RowDefinitions[1].Height = Star(layout.DetailsHeightRatio);
            DetailPanels.RowDefinitions[3].Height = Star(1 - layout.DetailsHeightRatio);
        }

        restoreMaximized = layout.Maximized;
        if (restoreMaximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveWindowLayout()
    {
        var columns = WorkspacePanels.ColumnDefinitions;
        var explorer = ExplorerPanels.RowDefinitions;
        var details = DetailPanels.RowDefinitions;
        var size = WindowState == WindowState.Normal && ClientSize is { Width: > 0, Height: > 0 } ? ClientSize : normalWindowSize;
        workspace.SaveWindowLayout(new WindowLayout(size.Width, size.Height, restoreMaximized,
            Ratio(columns[0].Width, columns[2].Width), Ratio(explorer[0].Height, explorer[2].Height),
            Ratio(details[1].Height, details[3].Height)));
    }

    private static GridLength Star(double weight) => new(weight, GridUnitType.Star);
    private static double Ratio(GridLength first, GridLength second) => first.Value / (first.Value + second.Value);

    private void DismissPreviousBuild(object? sender, RoutedEventArgs e) => workspace.DismissPreviousBuildBanner();

    private async void ReloadAssembly(object? sender, RoutedEventArgs e)
    {
        if (workspace.LoadedAssemblyPath is { } path)
            await OpenAssemblyAsync(path);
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

    private void DetailsResized(object? sender, SizeChangedEventArgs e) =>
        RunTotals.Classes.Set("compact", e.NewSize.Width < 540);

    private void OpenCategoryRule(object? sender, RoutedEventArgs e) => CategoriesPanel.OpenRule();
    private async void RunOrStop(object? sender, RoutedEventArgs e)
    {
        if (workspace.IsDiscovering)
            workspace.Stop();
        else if (workspace.IsBusy)
        {
            if (!workspace.CanRunOrStop)
                return;
            var dialog = new StopRunWindow { RequestedThemeVariant = workspace.ColorThemeVariant };
            // The runner can finish while the user is deciding.
            void CloseWhenFinished(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(Workspace.CanRunOrStop) && (!workspace.IsBusy || !workspace.CanRunOrStop))
                    dialog.Close(false);
            }
            workspace.PropertyChanged += CloseWhenFinished;
            try
            {
                if (await dialog.ShowDialog<bool>(this))
                    workspace.Stop();
            }
            finally { workspace.PropertyChanged -= CloseWhenFinished; }
        }
        else if (workspace.CanRunCheckedMatches)
            await workspace.RunCheckedMatchesAsync();
        else
            await workspace.RunMatchedAsync();
    }

    private void FilterComparison(object? sender, RoutedEventArgs e) =>
        workspace.FilterComparison((sender as Button)?.Tag as string);

    private async void ShowHistory(object? sender, RoutedEventArgs e)
    {
        var dialog = new RunHistoryWindow(workspace) { RequestedThemeVariant = workspace.ColorThemeVariant };
        await dialog.ShowDialog(this);
    }

    private async void RerunFailed(object? sender, RoutedEventArgs e) => await workspace.RerunFailedAsync();

    private void CheckTestGroup(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: TestNode group })
            workspace.CheckGroup(group);
    }

    private (IPointer Pointer, TestNode Group, Point Position)? groupPress;

    private static TestNode? GroupAt(Visual? source)
    {
        if (source is null || source.FindAncestorOfType<CheckBox>(includeSelf: true) is not null)
            return null;
        return source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
            is TestNode { IsTest: false } group ? group : null;
    }

    private void BeginGroupClick(object? sender, PointerPressedEventArgs e)
    {
        groupPress = null;
        if (e.GetCurrentPoint(Tests).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
            GroupAt(e.Source as Visual) is { } group)
            groupPress = (e.Pointer, group, e.GetPosition(Tests));
    }

    private void EndGroupClick(object? sender, PointerReleasedEventArgs e)
    {
        if (groupPress is not { } press || press.Pointer != e.Pointer)
            return;
        groupPress = null;
        var position = e.GetPosition(Tests);
        // The list may capture the pointer. Hit-test the actual release position before toggling.
        if (e.InitialPressMouseButton == MouseButton.Left && ((Vector)(position - press.Position)).Length <= 10 &&
            GroupAt(Tests.InputHitTest(position) as Visual) == press.Group)
            workspace.ToggleGroup(press.Group);
    }

    private void NavigateTestGroup(object? sender, KeyEventArgs e)
    {
        if (Tests.SelectedItem is not TestNode node || e.Key is not (Key.Left or Key.Right))
            return;
        if (!node.IsTest && node.IsExpanded == (e.Key == Key.Left))
            workspace.ToggleGroup(node);
        else if ((e.Key == Key.Left ? node.Parent : node.Children.FirstOrDefault()) is { } target)
        {
            Tests.SelectedItem = target;
            Tests.ScrollIntoView(target);
        }
        e.Handled = true;
    }

    private void OpenTestMenu(object? sender, ContextRequestedEventArgs e)
    {
        var atPointer = e.TryGetPosition(Tests, out _);
        var row = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (row is null && !atPointer && Tests.SelectedItem is { } selected)
            row = Tests.ContainerFromItem(selected) as ListBoxItem;
        if (row?.DataContext is not TestNode node || node.OutsideFilter || !workspace.CanRun)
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
        if (node.Case is { } test)
        {
            var history = new MenuItem { Header = "View test history" };
            history.Click += async (_, _) =>
            {
                var dialog = new TestHistoryWindow(workspace, test.FullName)
                    { RequestedThemeVariant = workspace.ColorThemeVariant };
                await dialog.ShowDialog(this);
            };
            menu.Items.Add(history);
        }
        menu.ShowAt(row, showAtPointer: atPointer);
        e.Handled = true;
    }

    private RunGroup? activeRange;
    private FlyoutBase HeatmapFlyout => FlyoutBase.GetAttachedFlyout(TestRunProgress)!;
    private bool refreshQueued;

    private void ShowAllTests(object? sender, RoutedEventArgs e) => workspace.Progress.Filter = OutcomeFilter.All;

    private void InitializeProgress()
    {
        var progress = workspace.Progress;
        TestRunProgress.SetSource(progress);
        progress.SelectionChanged += () =>
        {
            TestRunProgress.InvalidateVisual();
            Heatmap.InvalidateVisual();
        };
        TestRunProgress.SizeChanged += (_, e) => progress.FitWidth(e.NewSize.Width);
        TestRunProgress.Preview += PreviewGroup;
        TestRunProgress.Activated += OpenGroup;
        Heatmap.Preview += PreviewCase;
        Heatmap.Activated += index =>
        {
            if (activeRange is { } group)
                OpenCase(group.Start + index);
        };
        HeatmapScroll.ScrollChanged += (_, _) => Heatmap.InvalidateVisual();
        HeatmapFlyout.Closed += (_, _) =>
        {
            activeRange = null;
            TestRunProgress.OpenRange = null;
            TestRunProgress.InvalidateVisual();
            PreviewGroup(TestRunProgress.Current);
        };
        progress.LayoutChanged += () =>
        {
            if (activeRange is not null)
                HeatmapFlyout.Hide();
            activeRange = null;
            TestRunProgress.OpenRange = null;
            TestRunProgress.SetSource(progress);
            PreviewGroup(-1);
        };
        progress.GroupChanged += group =>
        {
            TestRunProgress.InvalidateVisual();
            if (refreshQueued || (activeRange != group && TestRunProgress.Current < 0))
                return;
            refreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                refreshQueued = false;
                PreviewGroup(TestRunProgress.Current);
                RefreshHeatmap();
            }, DispatcherPriority.Render);
        };
    }

    private void PreviewGroup(int index)
    {
        var progress = workspace.Progress;
        string? text = null;
        if (index >= 0 && index < progress.Groups.Count && activeRange is null)
        {
            var group = progress.Groups[index];
            text = group.Count == 1 ? progress.DisplayTiles[group.Start].Summary : group.Summary;
        }
        ToolTip.SetTip(TestRunProgress, text);
    }

    private void OpenGroup(int index)
    {
        var group = workspace.Progress.Groups[index];
        if (group.Count == 1)
        {
            OpenCase(group.Start);
            return;
        }
        activeRange = group;
        TestRunProgress.OpenRange = group;
        TestRunProgress.InvalidateVisual();
        PreviewGroup(-1);
        RangeTitle.Text = group.Title;
        RangeFailed.IsChecked = false;
        RangeFailed.IsEnabled = !workspace.Progress.IsFiltered;
        Heatmap.HighlightFailures = false;
        Heatmap.SetSource(workspace.Progress, group, HeatmapScroll);
        HeatmapScroll.Offset = default;
        RefreshHeatmap();
        HeatmapFlyout.ShowAt(TestRunProgress);
    }

    private void RefreshHeatmap()
    {
        if (activeRange is not { } group)
            return;
        RangePassed.Text = $"{group.Passed:N0} passed";
        RangeFailed.Content = $"{group.Failed:N0} failed";
        RangeSkipped.Text = $"{group.Skipped:N0} skipped";
        PreviewCase(Heatmap.Current);
        Heatmap.InvalidateVisual();
    }

    private void PreviewCase(int index)
    {
        if (activeRange is not { } group)
            return;
        var tile = index < 0 ? null : workspace.Progress.DisplayTiles[group.Start + index];
        HeatmapPreview.Text = tile is null ? "Hover to inspect a test. Click to open details." :
            $"#{tile.Index + 1:N0}  {tile.Name}\n{tile.Outcome}  {tile.Duration}";
        ToolTip.SetTip(Heatmap, tile?.Summary);
    }

    private void HighlightFailures(object? sender, RoutedEventArgs e)
    {
        Heatmap.HighlightFailures = RangeFailed.IsChecked == true;
        Heatmap.InvalidateVisual();
    }

    private void CloseHeatmap(object? sender, RoutedEventArgs e) => HeatmapFlyout.Hide();

    private void OpenCase(int index)
    {
        if (activeRange is not null)
            HeatmapFlyout.Hide();
        workspace.SelectRunTile(workspace.Progress.DisplayTiles[index]);
        if (workspace.SelectedNode is { } node)
            Tests.ScrollIntoView(node);
        DetailsTabs.SelectedIndex = 0;
    }

    private void ApplySourceMapping(object? sender, RoutedEventArgs e) => workspace.ApplySourceMapping();

    private async void ExportResult(object? sender, RoutedEventArgs e) => await ExportAsync(xml: true);
    private async void ExportLog(object? sender, RoutedEventArgs e) => await ExportAsync(xml: false);

    private async Task ExportAsync(bool xml)
    {
        ExportRunButton.Flyout?.Hide();
        var extension = xml ? "xml" : "log";
        var label = xml ? "NUnit result XML" : "Run log";
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Export {label} from the last run",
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

    private void PrepareStackPicker(object? sender, EventArgs e)
    {
        StackFrames.Width = Math.Clamp(SourceToolbar.Bounds.Width - 48, 280, 860);
    }

    private void FrameTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SourceFrame frame)
        {
            workspace.Source.SelectedFrame = frame;
            StackPicker.Flyout?.Hide();
        }
    }

    private void FrameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && StackFrames.SelectedItem is SourceFrame)
        {
            StackPicker.Flyout?.Hide();
            e.Handled = true;
        }
    }

    private void SourceLineAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Border { DataContext: SourceLine { IsTarget: true } } line)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (line.TranslatePoint(new Point(0, line.Bounds.Height / 2), SourceScroll) is not { } center)
                return;
            var offset = SourceScroll.Offset.Y + center.Y - SourceScroll.Viewport.Height / 2;
            SourceScroll.Offset = new Vector(0, offset);
        }, DispatcherPriority.Loaded);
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
