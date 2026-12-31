using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyNUnit.Desktop;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using System.IO.Compression;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

if (args is ["--verify-update", var baselinePath, var feedPath])
{
    await VerifyUpdate(baselinePath, feedPath);
    return;
}

if (args.Length is < 1 or > 2 || args is ["--discover"])
    throw new ArgumentException("Specify the modern sample DLL and, on Windows, the optional legacy sample DLL. Use --discover <DLL> for discovery only.");

if (OperatingSystem.IsWindows())
    VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
await using var session = HeadlessUnitTestSession.StartNew(typeof(SmokeAppBuilder));
await session.Dispatch<int>(async () =>
{
    var settingsDirectory = Directory.CreateTempSubdirectory("mynunit-smoke-settings-");
    var settingsPath = Path.Combine(settingsDirectory.FullName, "settings.json");
    var settingsStore = new SettingsStore(settingsPath);
    File.WriteAllText(settingsPath, """
        {"RecentAssemblies":[],"Presets":[],"BuildRoot":"","LocalRoot":"","AssemblySelections":{
          "one":{"Search":"abc","MatchAll":false,"AdvancedRule":"","Include":["A"],"Exclude":[],"CheckedTests":[],"Favorites":["A","B"]},
          "two":{"Search":"","MatchAll":false,"AdvancedRule":"","Include":[],"Exclude":[],"CheckedTests":[],"Favorites":["B","C"]}
        }}
        """);
    Require(settingsStore.Load().FavoriteCategories.SequenceEqual(["A", "B", "C"]),
        "Old per-assembly favorites should be merged without duplicates.");
    settingsStore.Update(settings => settings with { FavoriteCategories = [] });
    var migrated = settingsStore.Load();
    Require(migrated.FavoriteCategories.Length == 0 && migrated.AssemblySelections["one"].Include.SequenceEqual(["A"]) &&
        !File.ReadAllText(settingsPath).Contains("\"Favorites\""), "Old stars returned or migration changed filters.");
    File.WriteAllText(settingsPath, """{"RecentAssemblies":[],"Presets":[],"BuildRoot":"","LocalRoot":"","Slowdown":null}""");
    var workspace = new Workspace(settingsStore);
    Require(workspace.Slowdown == new SlowdownThreshold(), "Invalid saved thresholds did not fall back to defaults.");
    var window = new MainWindow(workspace, null);
    window.Show();
    try
    {
        if (args is ["--discover", var assembly])
        {
            await Task.Delay(200);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long last = 0, maxGap = 0;
            var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            pulse.Tick += (_, _) =>
            {
                var now = clock.ElapsedMilliseconds;
                maxGap = Math.Max(maxGap, now - last);
                last = now;
            };
            pulse.Start();
            workspace.AssemblyPath = assembly;
            await workspace.DiscoverAsync();
            Console.WriteLine($"{workspace.Status} in {clock.ElapsedMilliseconds} ms");
            Require(workspace.CanRun, workspace.Status);
            await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
            var firstLayout = clock.ElapsedMilliseconds;
            maxGap = Math.Max(maxGap, firstLayout - last);
            pulse.Stop();
            var tree = window.FindControl<ListBox>("Tests")!;
            var rows = workspace.ExplorerRows;
            var realized = tree.GetRealizedContainers().Count();
            Console.WriteLine($"First layout {firstLayout} ms, max UI pulse gap {maxGap} ms, tree rows {realized}/{rows.Count}");
            Require(realized > 0 && realized < 100, "Explorer created rows outside the viewport.");
            var categoryList = window.FindControl<CategoryPanel>("CategoriesPanel")!
                .GetVisualDescendants().OfType<ListBox>().Single();
            var rendered = categoryList.GetRealizedContainers().Count();
            Console.WriteLine($"Category rows {rendered}/{workspace.Categories.Count}");
            if (workspace.Categories.Count > 0)
            {
                Require(rendered > 0 && rendered < 100, "Categories created rows outside the viewport.");
                var lastCategory = workspace.VisibleCategories.Last();
                categoryList.ScrollIntoView(workspace.Categories.Count - 1);
                await Task.Delay(100);
                workspace.CategorySearch = lastCategory.Name;
                window.UpdateLayout();
                Require(workspace.VisibleCategories.First() == lastCategory && categoryList.ContainerFromIndex(0) != null,
                    "An exact category match should be visible first after scrolling.");
                workspace.CategorySearch = "";
            }
            var first = rows[0];
            if (!first.IsTest)
            {
                var count = rows.Count;
                workspace.ToggleGroup(first);
                workspace.ToggleGroup(first);
                Require(rows.Count == count, "Expansion changed the number of rows.");
            }
            tree.ScrollIntoView(rows.Count - 1);
            await Task.Delay(100);
            Require(tree.ContainerFromIndex(rows.Count - 1) is not null && tree.GetRealizedContainers().Count() < 100,
                "Scrolling to the last row did not recycle containers.");
            var test = FindCases(workspace.TestTree).Last();
            tree.ScrollIntoView(0);
            await Task.Delay(100);
            workspace.Progress.Start([test.Case!.FullName]);
            Dispatcher.UIThread.RunJobs();
            Tap(window, window.FindControl<RunSurface>("TestRunProgress")!, new Point(5, 5));
            await Task.Delay(100);
            Require(tree.ContainerFromItem(test) is ListBoxItem { IsSelected: true } && !test.IsChecked,
                "Progress selection did not scroll to the last test in the virtualized explorer.");
            workspace.Progress.Clear();
            test.IsChecked = true;
            var searchStarted = clock.ElapsedMilliseconds;
            workspace.Search = test.Case!.FullName;
            window.UpdateLayout();
            Require(FindCases(workspace.TestTree).Any(n => n.IsChecked), "Search lost a checked test.");
            var clearStarted = clock.ElapsedMilliseconds;
            workspace.Search = "";
            window.UpdateLayout();
            Console.WriteLine($"Search {clearStarted - searchStarted} ms, clear {clock.ElapsedMilliseconds - clearStarted} ms");
            Require(workspace.CanRunCheckedMatches, "Clearing search lost the checked selection.");
            return 0;
        }
        VerifyTheme();
        if (OperatingSystem.IsWindows())
            await VerifyUpdateControls();
        VerifyMappedSource();
        VerifyStatusAndCategoryLayout();
        await VerifyProcessUsage();
        await VerifySuite(args[0], "WritesAllOutput", "FailsWithSourceLocation", "sample failure",
            ["console-1", "error-1", "trace-1"], expectCode: false);
        if (args.Length == 2)
        {
            window.FindControl<ComboBox>("ColorThemePicker")!.SelectedItem = "Dark";
            Dispatcher.UIThread.RunJobs();
            Require(window.ActualThemeVariant == ThemeVariant.Dark, "The live theme did not switch to Dark.");
            await VerifySuite(args[1], "WritesOutput", "ThrowsNativeError", "legacy native error",
                ["legacy-stdout-1", "legacy-stderr-1", "legacy-trace-1"], expectCode: true);
            window.FindControl<ComboBox>("ColorThemePicker")!.SelectedItem = "Light";
        }
        VerifyLogStorage();
        VerifyProgressGroups();
        VerifySkippedGroups();
        VerifyRunDifferences();
        VerifyHeatmap(window, workspace);
        await VerifySavedSettings();
        await VerifyAssemblyChanges();
    }
    finally
    {
        if (window.IsVisible)
            window.Close();
        File.Delete(settingsPath);
        File.Delete(settingsPath + ".lock");
        settingsDirectory.Delete(recursive: true);
    }
    return 0;

    async Task VerifyUpdateControls()
    {
        Require(AppUpdates.ForInstallation() is null && !window.FindControl<Button>("UpdateButton")!.IsVisible,
            "A loose build should not offer installed updates.");
        var folder = Directory.CreateTempSubdirectory("mynunit-feed-");
        var store = new SettingsStore(Path.Combine(folder.FullName, "settings.json"));
        var model = new Workspace(store);
        var feed = folder.CreateSubdirectory("feed");
        var cache = folder.CreateSubdirectory("cache");
        var locator = new TestVelopackLocator("MyNUnit.Desktop", "1.0.0", cache.FullName);
        var updates = new AppUpdates(new UpdateManager(new SimpleFileSource(feed), locator: locator));
        var host = new MainWindow(model, null, updates);
        try
        {
            File.WriteAllText(Path.Combine(feed.FullName, "releases.win.json"), """{"Assets":[]}""");
            host.Show();
            var button = host.FindControl<Button>("UpdateButton")!;
            while (!button.IsVisible || !button.IsEnabled)
                await Task.Delay(20, timeout.Token);
            Require(Equals(button.Content, "Check for updates"), "Automatic checks should stay quiet.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!button.IsEnabled)
                await Task.Delay(20, timeout.Token);
            Require(Equals(button.Content, "Up to date"), $"Manual update check failed. {updates.Hint}");
        }
        finally
        {
            host.Close();
            folder.Delete(recursive: true);
        }
    }

    void VerifyMappedSource()
    {
        var path = Path.Combine(settingsDirectory.FullName, "Example.cs");
        try
        {
            File.WriteAllLines(path, Enumerable.Range(1, 3000).Select(n => $"// line {n}"));
            var preview = new SourcePreview { BuildRoot = "build", LocalRoot = settingsDirectory.FullName };
            preview.SetStack("at First() in build/Example.cs:line 2308\nat Last() in build/Example.cs:line 3000");
            Require(preview.Lines.Count == 201 && preview.Lines[0].Number == 2208 &&
                preview.Lines[100] is { IsTarget: true, Text: "// line 2308" } && preview.Lines[^1].Number == 2408,
                "Mapped source should provide 100 lines on either side of the selected frame.");
            preview.SelectedFrame = preview.Frames.Last();
            Require(preview.Lines.Count == 101 && preview.Lines[^1] is { IsTarget: true, Number: 3000 },
                "Mapped source should stop at the last line of the file.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    async Task VerifyAssemblyChanges()
    {
        var folder = Directory.CreateTempSubdirectory("mynunit-rebuild-");
        var copy = Path.Combine(folder.FullName, Path.GetFileName(args[0]));
        var store = new SettingsStore(Path.Combine(folder.FullName, "settings.json"));
        var model = new Workspace(store);
        var host = new MainWindow(model, null);
        host.Show();
        try
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(args[0]))!))
                File.Copy(file, Path.Combine(folder.FullName, Path.GetFileName(file)));
            model.AssemblyPath = copy;
            await model.DiscoverAsync();
            Require(model.CanRun && !model.ShowAssemblyChange, model.Status);
            model.Categories.Single(c => c.Name == "Network").Included = true;
            var root = model.TestTree.Single();
            var nested = root.Children.First(child => !child.IsTest);
            model.ToggleGroup(nested);
            model.ToggleGroup(root);
            Require(model.ExplorerRows.Count == 1 && nested.IsExpanded, "Expected a collapsed root with an expanded child.");
            var failed = FindCases(model.TestTree).Single(t => t.Name == "FailsWithSourceLocation");
            failed.IsChecked = true;
            model.SelectedNode = failed;
            await model.RunCheckedMatchesAsync();
            Require(model.Progress.Failed == 1 && model.CanRerun, model.Status);
            var original = model.ListRuns().Single().Run.File;
            var legacy = Path.GetDirectoryName(original) + ".zip";
            File.Move(original, legacy);
            using (var archive = ZipFile.Open(legacy, ZipArchiveMode.Update))
            {
                archive.GetEntry("totals.json")!.Delete();
                var entry = archive.GetEntry("summary.json")!;
                JsonNode saved;
                using (var stream = entry.Open())
                    saved = JsonNode.Parse(stream)!;
                foreach (var item in saved["Cases"]!.AsArray())
                    item!.AsObject().Remove("Seconds");
                entry.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("summary.json").Open());
                writer.Write(saved.ToJsonString());
            }
            Require(model.ListRuns().Single().Stats?.Failed == 1, "The previous archive format was not recognized.");
            model.Progress.FailuresOnly = true;
            await model.RunMatchedAsync();
            Require(model.Progress.Total == 1 && model.Progress.DisplayTiles.Single().Outcome == "Failed" &&
                FindCases(model.TestTree).Single() is { IsChecked: true, Outcome: "Failed" } &&
                model.SelectedNode?.Case == failed.Case, "A filtered run lost its scope, selection or result.");
            var summary = model.Progress.Summary;
            var runs = model.ListRuns();
            Require(runs.Length == 2 && runs[1].Run.File == legacy &&
                model.Comparison?.Rows.Single().Change == "Still failed", "Two failures did not compare automatically.");
            var perTest = await model.TestHistoryAsync(failed.Case!.FullName, timeout.Token);
            Require(perTest is { Stats: { Failed: 2, Passed: 0, Changes: 0, Streak: 2 }, Trend.Length: 2 } &&
                perTest.Trend[0].Archive.Run.File == legacy &&
                perTest.Trend[0].Seconds == RunHistory.ReadResults(runs[1].Run, true).Single().Seconds,
                "Test history lost a saved failure, legacy timing or reversed the trend.");
            var broken = Path.Combine(Path.GetDirectoryName(original)!, $"20260101-000000-0000000-{Guid.NewGuid():N}.zip");
            var duplicate = Path.Combine(Path.GetDirectoryName(original)!, $"20260102-000000-0000000-{Guid.NewGuid():N}.zip");
            File.WriteAllText(broken, "invalid");
            using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Create))
            {
                var test = new { FullName = failed.Case.FullName, Outcome = "Passed" };
                using var stream = zip.CreateEntry("summary.json").Open();
                System.Text.Json.JsonSerializer.Serialize(stream, new { Cases = new[] { test, test } });
            }
            Require(await model.TestHistoryAsync(failed.Case.FullName, timeout.Token) is
                { Ambiguous: 1, Unreadable: 1, Rows.Length: 2, Stats: { Failed: 2, Passed: 0 } },
                "A duplicate or unreadable run affected individual results.");
            Require((await model.TestHistoryAsync(failed.Case.FullName.ToUpperInvariant(), timeout.Token)).Rows.Length == 0,
                "Test history matched the wrong name.");
            File.Delete(duplicate);
            using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("summary.json").Open());
                writer.Write("""{"Cases":[null]}""");
            }
            File.SetLastWriteTimeUtc(broken, runs[0].Run.Saved.AddMinutes(2));
            File.SetLastWriteTimeUtc(duplicate, runs[0].Run.Saved.AddMinutes(1));
            Require(model.ListRuns().Count(row => row.Stats == null) == 2,
                "Malformed summaries should stay removable without hiding readable runs.");
            var recovery = new RunHistory(store.HistoryDirectory);
            using (var fallback = recovery.Load(copy, runs[0].Stats!.Version, [failed.Case], timeout.Token))
                Require(fallback?.Entry == runs[0].Run && fallback.SkippedArchives == 2, "A damaged newer archive prevented recovery.");
            File.Delete(broken);
            File.Delete(duplicate);
            using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Create))
            {
                var test = new { FullName = failed.Case.FullName, Outcome = "Passed", Seconds = decimal.MaxValue };
                using (var writer = new StreamWriter(zip.CreateEntry("totals.json").Open()))
                    writer.Write("bad cache");
                using (var writer = new StreamWriter(zip.CreateEntry("results.xml").Open()))
                    writer.Write("<test-run/>");
                using (var output = new BinaryWriter(zip.CreateEntry("output.bin").Open()))
                {
                    output.Write(0);
                    output.Write(0);
                }
                using var stream = zip.CreateEntry("summary.json").Open();
                var similar = new { FullName = test.FullName + "Extra", Outcome = "Passed", Seconds = 1m };
                System.Text.Json.JsonSerializer.Serialize(stream, new { Cases = new[] { similar, test } });
            }
            Require(await model.TestHistoryAsync(failed.Case.FullName, timeout.Token) is { Trend.Length: 2, Rows.Length: 3 },
                "Invalid timing should not discard a valid outcome or distort the chart.");
            var temporary = model.ListRuns().Single(row => row.Run.File == duplicate);
            Require(temporary.Stats?.Passed == 2, "Bad cached totals hid a readable summary.");
            var focused = new SavedRunWindow(temporary, failed.Case.FullName);
            focused.Show(host);
            try
            {
                while (focused.FindControl<TextBlock>("Header")!.Text == "Loading saved results…")
                    await Task.Delay(10, timeout.Token);
                Dispatcher.UIThread.RunJobs();
                Require(focused.FindControl<ListBox>("Tests")!.SelectedItem is RunTile exact &&
                    exact.FullName == failed.Case.FullName, "A partial name match replaced the requested saved test.");
            }
            finally { focused.Close(); }
            var temporaryEntry = temporary.Run;
            using (var reader = RunHistory.OpenArchive(temporaryEntry))
            {
                recovery.Delete(copy, [temporaryEntry]);
                Require(reader.GetEntry("summary.json") != null, "Cleanup interrupted an active archive reader.");
            }
            Require(!File.Exists(duplicate), "An active reader prevented history cleanup.");
            var mixed = new TestHistory([
                new(runs[0], "Passed", 0), new(runs[0], "Skipped", null), new(runs[0], "Passed", null),
                new(runs[0], "Failed", 1), new(runs[0], "Interrupted", null), new(runs[0], "Passed", 2)], 0, 0);
            Require(mixed.Stats is { Passed: 3, Failed: 1, Changes: 2, Streak: 2, Latest: "Passed" } &&
                mixed.Trend.Select(p => p.Seconds).SequenceEqual(new decimal?[] { 2, 1, 0 }),
                "Stability statistics or timed samples included non-results.");
            var historyDialog = new RunHistoryWindow(model);
            historyDialog.Show(host);
            try
            {
                var label = historyDialog.FindControl<TextBlock>("Summary")!;
                while (label.Text is null or "Loading history…" or "Reading saved results…")
                    await Task.Delay(20, timeout.Token);
                Require(label.Text.Contains("1 still failed"), label.Text);
                historyDialog.Width = historyDialog.MinWidth;
                historyDialog.Height = historyDialog.MinHeight;
                historyDialog.RequestedThemeVariant = ThemeVariant.Dark;
                Dispatcher.UIThread.RunJobs();
                historyDialog.UpdateLayout();
                Require(historyDialog.FindControl<ListBox>("Runs")!.Bounds.Height >= 48 &&
                    historyDialog.FindControl<ListBox>("Rows")!.Bounds.Height >= 72 &&
                    historyDialog.FindControl<TextBox>("Search")!.Bounds.Width >= 140 &&
                    historyDialog.FindControl<StackPanel>("Highlights")!.IsEffectivelyVisible,
                    "Run history lost controls at minimum window size.");
                historyDialog.FindControl<ComboBox>("Filter")!.SelectedItem = "Still failed";
                var comparison = historyDialog.FindControl<ListBox>("Rows")!;
                Require(comparison.ItemCount == 1, "History filter did not show the failure.");
                comparison.SelectedIndex = 0;
                var diff = (RunDifference)comparison.SelectedItem!;
                Require(diff.Before!.Message.Contains("sample failure") && diff.After!.Stack.Length > 0 &&
                    diff.DeltaSeconds.HasValue && diff.CanInspect,
                    "The comparison did not load the original NUnit details.");
                comparison.SelectedIndex = -1;
                Dispatcher.UIThread.RunJobs();
                var row = comparison.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.ContextMenu != null);
                var point = row.TranslatePoint(new Point(20, 10), historyDialog)!.Value;
                historyDialog.MouseDown(point, MouseButton.Right);
                historyDialog.MouseUp(point, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();
                var menu = row.ContextMenu!;
                Require(menu.IsOpen && menu.Items[0] is MenuItem { IsEnabled: true }, "No failure context action.");
                Tap(historyDialog, (MenuItem)menu.Items[0]!, new Point(20, 10));
                var inspect = historyDialog.OwnedWindows.OfType<FailureComparisonWindow>().Single();
                Require(inspect.FindControl<ListBox>("Lines")!.ItemCount > 2, "Failure comparison has no detail rows.");
                inspect.Close();
                Dispatcher.UIThread.RunJobs();
                Tap(historyDialog, row, new Point(20, 10));
                Tap(historyDialog, row, new Point(20, 10));
                historyDialog.OwnedWindows.OfType<FailureComparisonWindow>().Single().Close();
                historyDialog.FindControl<NumericUpDown>("PercentLimit")!.Value = 35;
                historyDialog.FindControl<NumericUpDown>("TimeLimit")!.Value = 0.5m;
                historyDialog.FindControl<Button>("SaveLimits")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(store.Load().Slowdown == new SlowdownThreshold(35, 0.5m), "Slowdown thresholds were not saved.");
                var savedRuns = historyDialog.FindControl<ListBox>("Runs")!;
                void ChooseRunAction(int index, string action)
                {
                    Dispatcher.UIThread.RunJobs();
                    var target = savedRuns.ContainerFromIndex(index)!;
                    var position = target.TranslatePoint(new Point(25, 12), historyDialog)!.Value;
                    historyDialog.MouseDown(position, MouseButton.Right);
                    historyDialog.MouseUp(position, MouseButton.Right);
                    Dispatcher.UIThread.RunJobs();
                    Require(savedRuns.SelectedIndex == index, "History menu targeted the wrong run.");
                    var command = historyDialog.GetVisualDescendants().OfType<MenuItem>().Single(i => Equals(i.Header, action));
                    Tap(historyDialog, command, new Point(20, 10));
                }
                ChooseRunAction(0, "Use as A");
                ChooseRunAction(1, "Use as B");
                Require(historyDialog.FindControl<ComboBox>("Baseline")!.SelectedIndex == 0 &&
                    historyDialog.FindControl<ComboBox>("Comparison")!.SelectedIndex == 1, "History menu did not update A and B.");
                ChooseRunAction(0, "View results");
                var savedViewer = historyDialog.OwnedWindows.OfType<SavedRunWindow>().Single();
                Require(savedViewer.Title!.Contains(runs[0].Run.ToString()), "Opened the wrong saved results.");
                savedViewer.Close();
                Dispatcher.UIThread.RunJobs();
                var secondRun = savedRuns.ContainerFromIndex(1)!;
                Tap(historyDialog, secondRun, new Point(25, 12));
                Tap(historyDialog, secondRun, new Point(25, 12));
                var doubleClicked = historyDialog.OwnedWindows.OfType<SavedRunWindow>().Single();
                Require(doubleClicked.Title!.Contains(runs[1].Run.ToString()), "Double-click opened the wrong saved run.");
                doubleClicked.Close();
                ChooseRunAction(0, "Set baseline");
                while (!savedRuns.IsEnabled)
                    await Task.Delay(20, timeout.Token);
                Require(historyDialog.FindControl<ComboBox>("Baseline")!.SelectedIndex == 0 &&
                    historyDialog.FindControl<ComboBox>("Comparison")!.SelectedIndex == 1,
                    "Pinning the newest run reversed the reference and comparison.");
                ChooseRunAction(1, "Set baseline");
                while (!savedRuns.IsEnabled)
                    await Task.Delay(20, timeout.Token);
                Require(model.ListRuns().Single(row => row.Pinned).Run.File == legacy, "Baseline was not persisted.");
                ChooseRunAction(1, "Edit name and notes…");
                var editor = historyDialog.OwnedWindows.OfType<HistoryActionWindow>().Single();
                editor.FindControl<TextBox>("RunName")!.Text = "Reference";
                editor.FindControl<TextBox>("RunNotes")!.Text = "First\nSecond";
                editor.FindControl<Button>("ConfirmAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!savedRuns.IsEnabled || savedRuns.Items[1] is not HistoryRow { Name: "Reference" })
                    await Task.Delay(20, timeout.Token);
                var annotated = model.ListRuns()[1];
                Require(annotated is { Name: "Reference", Pinned: true } && annotated.Notes.Replace("\r", "") == "First\nSecond" &&
                    annotated.Run == runs[1].Run && annotated.Bytes > runs[1].Bytes, "Editing changed the archive or lost notes.");
                savedRuns.SelectAll();
                savedRuns.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete });
                var confirm = historyDialog.OwnedWindows.OfType<HistoryActionWindow>().Single();
                Require(confirm.FindControl<ListBox>("Targets")!.ItemCount == 1, "Delete included the baseline.");
                confirm.FindControl<Button>("CancelAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(model.ListRuns().Length == 2, "Cancel deleted a run.");
            }
            finally { historyDialog.Close(); }
            var viewer = new SavedRunWindow(runs[1]);
            viewer.Show(host);
            try
            {
                var header = viewer.FindControl<TextBlock>("Header")!;
                while (header.Text == "Loading saved results…")
                    await Task.Delay(20, timeout.Token);
                Require(viewer.FindControl<SelectableTextBlock>("Details")!.Text?.Contains("sample failure") == true &&
                    viewer.FindControl<LogView>("RunOutput")!.ItemCount > 0, $"Missing saved details. {header.Text}");
            }
            finally { viewer.Close(); }
            model.Progress.Filter = OutcomeFilter.All;
            model.FilterComparison("Regression");
            Require(model.NoMatchingResults && !model.CanRun, "An empty comparison filter should show no matches.");
            model.FilterComparison("Still failed");
            Require(FindCases(model.TestTree).Single().Name == failed.Name, "Comparison filter selected the wrong case.");
            model.FilterComparison(null);
            model.Progress.FailuresOnly = true;
            var firstLog = string.Concat(model.RunOutput.Select(row => row.Raw));
            using var firstXml = new MemoryStream();
            await model.ExportAsync(firstXml, xml: true);
            model.AssemblyPath = Path.GetFullPath(args[0]);
            await model.DiscoverAsync();
            Require(!model.Progress.FailuresOnly && !model.Progress.IsVisible && !model.CanRerun && !model.CanExportRun &&
                !model.HasSelectedTest && model.IncludedCount == 0 && !model.CanRunCheckedMatches,
                "A different DLL with the same file name inherited a previous run.");
            model.Search = "Skips";
            await model.RunMatchedAsync();
            model.Progress.Filter = OutcomeFilter.Ignored;
            Require(model.Progress.DisplayTiles.Count == 1 && FindCases(model.TestTree).Single().Name == "Skips",
                "An NUnit Ignore result was missing from the ignored filter.");
            model.Progress.Filter = OutcomeFilter.Skipped;
            Require(model.Progress.NoResults && model.NoMatchingResults, "Ignored tests also appeared as skipped.");
            model.Progress.Filter = OutcomeFilter.All;
            model.Search = "WritesAllOutput";
            await model.RunMatchedAsync();
            Require(model.Progress.Passed == 2, model.Status);
            var history = new RunHistory(store.HistoryDirectory);
            Require(model.ListRuns() is [{ Pinned: false, Stats.Scope: "Matching tests · Search: WritesAllOutput" }, { Pinned: false }] &&
                model.Comparison?.Rows.Length == 0, "Disjoint runs or a different assembly inherited results or a baseline.");
            var partialDialog = new RunHistoryWindow(model);
            partialDialog.Show(host);
            try
            {
                var label = partialDialog.FindControl<TextBlock>("Summary")!;
                while (label.Text is null or "Loading history…" or "Reading saved results…")
                    await Task.Delay(20, timeout.Token);
                Require(label.Text.Contains("1 only in A") && label.Text.Contains("2 only in B"), label.Text);
                partialDialog.FindControl<Button>("Swap")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (label.Text == "Reading saved results…")
                    await Task.Delay(20, timeout.Token);
                Require(label.Text.Contains("2 only in A") && label.Text.Contains("1 only in B"), label.Text);
            }
            finally { partialDialog.Close(); }
            var kept = FindCases(model.TestTree).First().Case!;
            using (var subset = history.Load(model.AssemblyPath, "rebuilt", [kept], timeout.Token))
            {
                Require(subset is { PreviousBuild: true, Tiles.Length: 1, Results.Count: 1 } &&
                    subset.Results.ContainsKey(kept.FullName), "A removed test survived a rebuild.");
            }
            using (var ambiguous = history.Load(model.AssemblyPath, "rebuilt", [kept, kept], timeout.Token))
                Require(ambiguous == null, "A duplicate name inherited a previous result.");
            var latestRun = history.ReadList(model.AssemblyPath)[0];
            var renamed = kept with { FullName = "mynunit:case:one", OriginalName = kept.FullName };
            using (var oldNames = RunHistory.Open(latestRun.Run, latestRun.Stats!.Version,
                [renamed, renamed with { FullName = "mynunit:case:two" }], timeout.Token))
                Require(oldNames == null, "An old ambiguous result became a rerun target on the same build.");
            model.AssemblyPath = copy;
            await model.DiscoverAsync();
            Require(model.Search == "" && model.IncludedCount == 1 && model.CanRunCheckedMatches &&
                model.SelectedNode is { IsChecked: true, Outcome: "Failed" } && model.CanRerun &&
                model.Progress.Summary == summary && model.SelectedDetail.Contains("sample failure") &&
                model.Source.Lines.Any(l => l.IsTarget) && string.Concat(model.RunOutput.Select(row => row.Raw)) == firstLog,
                $"Restoring a failure lost filters, selection, output or source. {model.Status}");
            using var restoredXml = new MemoryStream();
            await model.ExportAsync(restoredXml, xml: true);
            Require(firstXml.ToArray().SequenceEqual(restoredXml.ToArray()), "Last-run XML changed after switching.");
            Require(model.ExplorerRows.Count == 1 && !model.TestTree.Single().IsExpanded,
                "Switching assemblies reopened a collapsed group.");
            model.Search = "Writes";
            Require(model.ExplorerRows.Any(row => row.IsTest), "Search did not reveal matches under a collapsed root.");
            model.ToggleGroup(model.TestTree.Single());
            var selected = FindCases(model.TestTree).First();
            model.CheckGroup(selected.Parent!);
            Require(selected.Parent!.CheckState == true && selected.Parent.TestCount == 2,
                "The parameterized group was not fully checked before reload.");
            var tree = model.TestTree;
            var reload = host.FindControl<Button>("ReloadAssemblyButton")!;
            var stamp = File.GetLastWriteTimeUtc(copy).AddMinutes(1);
            File.SetLastWriteTimeUtc(copy, stamp);
            using (File.Open(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Task.Delay(2000, timeout.Token);
                Require(!model.ShowAssemblyChange, "Reload offered while the assembly was locked.");
            }
            while (!model.ShowAssemblyChange)
                await Task.Delay(50, timeout.Token);
            host.UpdateLayout();
            Require(reload.IsEffectivelyVisible, "Assembly prompt missing.");
            Require(ReferenceEquals(tree, model.TestTree), "A rebuild silently replaced the current test tree.");
            File.Delete(copy);
            Tap(host, reload, new Point(8, 8));
            while (model.IsBusy)
                await Task.Delay(25, timeout.Token);
            await Task.Delay(1100, timeout.Token);
            Require(model.ShowAssemblyChange && reload.IsEffectivelyVisible && ReferenceEquals(tree, model.TestTree) &&
                model.CanExportResult && model.Progress.Failed == 1,
                "Failed reload should retain the current tree and offer a retry.");

            File.Copy(args[0], copy + ".tmp");
            File.WriteAllText(copy + ".extra-case", "");
            File.SetLastWriteTimeUtc(copy + ".tmp", stamp.AddMinutes(1));
            File.Move(copy + ".tmp", copy, true);
            Tap(host, reload, new Point(8, 8));
            while (model.IsBusy)
                await Task.Delay(25, timeout.Token);
            Require(!model.ShowAssemblyChange && !ReferenceEquals(tree, model.TestTree) && model.CanRun &&
                model.ShowPreviousBuildBanner && model.Progress.Failed == 1 && model.CanRerun && model.CanExportRun &&
                model.Search == "Writes" && model.IncludedCount == 1 &&
                FindCases(model.TestTree).Count() == 3 && FindCases(model.TestTree).All(t => t.IsChecked) &&
                FindCases(model.TestTree).Single(t => t.Name == "WritesAllOutput(3)").Parent!.CheckState == true,
                $"Reload did not preserve test selection. {model.Status}");
            var added = FindCases(model.TestTree).Single(t => t.Name == "WritesAllOutput(3)");
            Require(!model.TestTree.Single().IsExpanded && model.ExplorerRows.All(row => row.Depth == 0),
                $"Reload forgot the collapsed search group. Rows: {string.Join(", ", model.ExplorerRows.Select(row => row.Name))}");
            Require(added.Outcome == "", "A newly discovered test inherited a previous result.");
            added.IsChecked = false;
            await model.DiscoverAsync();
            Require(FindCases(model.TestTree).Count(t => t.IsChecked) == 2 &&
                !FindCases(model.TestTree).Single(t => t.Name == added.Name).IsChecked,
                "Reload overwrote a manual exception to a checked group.");
            File.Delete(copy + ".extra-case");
            await model.DiscoverAsync();
            Require(FindCases(model.TestTree).Count(t => t.IsChecked) == 2, "Lost individual selections.");
            File.WriteAllText(copy + ".extra-case", "");
            await model.DiscoverAsync();
            Require(!FindCases(model.TestTree).Single(t => t.Name == added.Name).IsChecked,
                "Individually checked tests were promoted to an entire group.");
            model.Search = "";
            Require(!model.TestTree.Single().IsExpanded, "Search changed the original tree layout.");
            Require(model.ShowPreviousBuildBanner &&
                FindCases(model.TestTree).Single(t => t.Name == failed.Name).Outcome == "Failed",
                "The previous failure was lost when the search changed.");
            var dismiss = host.FindControl<Button>("DismissPreviousBuildButton")!;
            Require(dismiss.IsEffectivelyVisible, "The previous build banner has no visible dismiss button.");
            Tap(host, dismiss, new Point(8, 8));
            Require(!dismiss.IsEffectivelyVisible && model.Progress.Failed == 1 && model.CanRerun &&
                model.CanExportResult && FindCases(model.TestTree).Single(t => t.Name == failed.Name).Outcome == "Failed",
                "Dismissing the banner should hide only the notice and retain the previous results.");
            host.Close();
            var restarted = new Workspace(store);
            var reopened = new MainWindow(restarted, null);
            reopened.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                while (restarted.IsBusy)
                    await Task.Delay(25, timeout.Token);
                Require(restarted.ShowPreviousBuildBanner && restarted.CanRerun && restarted.Progress.Failed == 1 &&
                    FindCases(restarted.TestTree).Single(t => t.Name == failed.Name).Outcome == "Failed",
                    $"Startup lost the previous build's failure. {restarted.Status}");
                Require(restarted.Comparison?.Reference.StartsWith("Baseline") == true, "Restart lost the baseline.");
                var restoredRoot = restarted.TestTree.Single();
                Require(!restoredRoot.IsExpanded && restarted.ExplorerRows.Count == 1, "Startup reopened a collapsed root.");
                restarted.ToggleGroup(restoredRoot);
                Require(restoredRoot.Children.Single(child => child.Group?.Path == nested.Group!.Path).IsExpanded &&
                    restarted.ExplorerRows.Any(row => row.Depth > 1), "Startup lost a hidden child's expansion.");
                await restarted.RerunFailedAsync();
                Require(restarted.ListRuns().Length == 3 && restarted.Comparison?.Reference.StartsWith("Baseline") == true,
                    "Rerun replaced an archive or ignored the pinned baseline.");
                await restarted.SetBaselineAsync(null);
                Require(restarted.Comparison?.Reference.StartsWith("Previous run") == true, "Baseline did not clear.");
                Require(!restarted.ShowPreviousBuildBanner && restarted.Progress.Total == 1 && restarted.Progress.Failed == 1,
                    "Rerunning the previous failure did not replace the old results.");
                Require(restarted.Slowdown == new SlowdownThreshold(35, 0.5m), "Restart lost the slowdown thresholds.");
                var storage = new RunHistory(store.HistoryDirectory);
                var archives = storage.ListRuns(copy);
                var oldest = archives.Last();
                Require(storage.ReadList(copy).Last().Name == "Reference", "Restart lost notes.");
                storage.SetBaseline(copy, oldest);
                var archiveFolder = Path.GetDirectoryName(archives[0].File)!;
                var unrelated = Path.Combine(archiveFolder, "other.zip");
                File.Copy(archives[0].File, unrelated);
                for (var i = 0; i < 50; i++)
                {
                    var file = Path.Combine(archiveFolder, $"20260101-000000-0000000-{Guid.NewGuid():N}.zip");
                    File.Copy(archives[0].File, file);
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(i + 1));
                }
                storage.ApplyRetention(copy);
                Require(storage.GetLimit(copy) == 50 && storage.ListRuns(copy).Length == 51 &&
                    File.Exists(oldest.File) && File.Exists(unrelated), "Default cleanup did not protect the baseline or unrelated files.");
                storage.ApplyRetention(copy, 0);
                storage.ApplyRetention(copy);
                Require(storage.ListRuns(copy).Length == 51 && storage.GetLimit(copy) == 0, "Unlimited history failed.");
                var management = new RunHistoryWindow(restarted);
                management.Show(reopened);
                try
                {
                    var button = management.FindControl<Button>("StorageButton")!;
                    var records = management.FindControl<ListBox>("Runs")!;
                    while (!button.IsEnabled)
                        await Task.Delay(20, timeout.Token);
                    Tap(management, button, new Point(15, 10));
                    var limit = management.FindControl<NumericUpDown>("KeepLimit")!;
                    Require(limit.Value == 0, "Storage did not load the unlimited setting.");
                    limit.Value = 1;
                    management.FindControl<Button>("ApplyLimit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var cleanup = management.OwnedWindows.OfType<HistoryActionWindow>().Single();
                    Require(cleanup.FindControl<ListBox>("Targets")!.ItemCount == 49, "Cleanup preview was incorrect.");
                    cleanup.FindControl<Button>("ConfirmAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (!button.IsEnabled || records.ItemCount != 2)
                        await Task.Delay(20, timeout.Token);
                    Require(storage.ListRuns(copy).Length == 2 && storage.GetLimit(copy) == 1 &&
                        storage.GetLimit(copy + ".other") == 50, "Retention was not scoped to the assembly.");
                    records.SelectAll();
                    Dispatcher.UIThread.RunJobs();
                    var position = records.ContainerFromIndex(1)!.TranslatePoint(new Point(25, 12), management)!.Value;
                    management.MouseDown(position, MouseButton.Right);
                    management.MouseUp(position, MouseButton.Right);
                    Dispatcher.UIThread.RunJobs();
                    var delete = management.GetVisualDescendants().OfType<MenuItem>().Single(i => Equals(i.Header, "Delete…"));
                    Require(delete.IsEnabled && records.SelectedItems!.Count == 2, "Right-click lost the selection.");
                    Tap(management, delete, new Point(20, 10));
                    var deletion = management.OwnedWindows.OfType<HistoryActionWindow>().Single();
                    deletion.FindControl<Button>("ConfirmAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (!button.IsEnabled || records.ItemCount != 1)
                        await Task.Delay(20, timeout.Token);
                    Require(records.ItemCount == 1 && management.FindControl<ListBox>("Rows")!.ItemCount == 0,
                        "Deletion left stale comparisons.");
                }
                finally { management.Close(); }
                Require(restarted.ListRuns() is [{ Pinned: true }] && restarted.Comparison == null, "Batch delete lost the baseline.");
                await restarted.SetBaselineAsync(null);
                await restarted.RemoveRunsAsync([oldest]);
                Require(restarted.ListRuns().Length == 0 && !Directory.EnumerateFiles(archiveFolder, "*.notes.json").Any(),
                    "Removing the last run left history or notes behind.");
                await VerifyFlakyTests(reopened, restarted, archiveFolder);
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            if (host.IsVisible)
                host.Close();
            folder.Delete(recursive: true);
        }
    }

    async Task VerifyFlakyTests(MainWindow host, Workspace model, string directory)
    {
        var names = FindCases(model.TestTree).Where(t => t.Name.StartsWith("WritesAllOutput("))
            .Select(t => t.Case!.FullName).Order().ToArray();
        Require(names.Length == 3, "Expected three current parameterized tests.");
        for (int i = 0; i < 11; i++)
        {
            var file = Path.Combine(directory, $"20260101-000000-0000000-{Guid.NewGuid():N}.zip");
            var cases = new List<object>();
            void Add(string name, string outcome) => cases.Add(new { FullName = name, Outcome = outcome,
                Seconds = i == 0 ? (decimal?)null : name == names[0] ? i : 0.1m });
            Add(names[0], i % 2 == 0 ? "Passed" : "Failed");
            Add(names[1], i < 3 ? "Failed" : i == 3 ? "Skipped" : "Passed");
            Add(names[2], i == 10 ? "Failed" : "Passed");
            if (i == 1)
                Add(names[2], "Failed");
            Add("Removed.Test", i == 1 ? "Failed" : "Passed");
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                using (var stream = zip.CreateEntry("summary.json").Open())
                    System.Text.Json.JsonSerializer.Serialize(stream, new { Cases = cases.ToArray() });
                using var writer = new StreamWriter(zip.CreateEntry("results.xml").Open());
                writer.Write(new XElement("test-run",
                    new XElement("test-case", new XAttribute("fullname", names[0]), new XAttribute("duration", "0")),
                    new XElement("test-case", new XAttribute("fullname", names[2]), new XAttribute("duration", "0.1"))));
            }
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-i - 1));
        }
        var recent = await model.AnalyzeHistoryAsync(AnalysisKind.Flaky, 10, timeout.Token);
        Require(recent is { Scanned: 10, Ambiguous: 1, Tests.Length: 2 } &&
            recent.Tests.Single(t => t.FullName == names[0]) is FlakyTest { Stats: { Changes: 9, PassRate: 50 } } &&
            recent.Tests.Single(t => t.FullName == names[1]) is FlakyTest { Stats: { Changes: 1, Latest: "Failed", Streak: 3, Total: 9 } },
            "Flaky analysis included a duplicate, skipped, missing or out-of-range result.");
        model.Search = "FailsWithSourceLocation";
        host.FindControl<Button>("HistoryButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var history = host.OwnedWindows.OfType<RunHistoryWindow>().Single();
        var tabs = history.FindControl<TabControl>("HistoryTabs")!;
        var flakyTab = history.FindControl<TabItem>("FlakyTab")!;
        Require(tabs.SelectedIndex == 0 && flakyTab.Content == null, "Flaky analysis should load on demand.");
        while (!history.FindControl<Button>("StorageButton")!.IsEnabled)
            await Task.Delay(10, timeout.Token);
        var runs = history.FindControl<ListBox>("Runs")!;
        runs.SelectedIndex = 10;
        runs.ScrollIntoView(10);
        history.UpdateLayout();
        var search = history.FindControl<TextBox>("Search")!;
        search.Text = "Writes";
        Tap(history, flakyTab, new Point(20, 12));
        var flaky = (HistoryAnalysisView)flakyTab.Content!;
        var rows = flaky.FindControl<ListBox>("Rows")!;
        while (rows.ItemCount != 3)
            await Task.Delay(10, timeout.Token);
        var performanceTab = history.FindControl<TabItem>("PerformanceTab")!;
        Require(performanceTab.Content == null, "Performance loaded before opening its tab.");
        tabs.SelectedIndex = 2;
        var performance = (HistoryAnalysisView)performanceTab.Content!;
        var times = performance.FindControl<ListBox>("Rows")!;
        while (times.ItemCount != 3)
            await Task.Delay(10, timeout.Token);
        Require(times.Items[0] is PerformanceTest { Runs: 6, Min: 0, Max: 10, Average: 5, Median: 5, Total: 30 } first &&
            first.Samples.SequenceEqual(new decimal[] { 10, 8, 6, 4, 2, 0 }),
            "Performance lost legacy timings, counted failures, or reordered the trend.");
        tabs.SelectedIndex = 0;
        history.UpdateLayout();
        Require(search.Text == "Writes" && runs.SelectedIndex == 10 && runs.ContainerFromIndex(10) != null,
            "Switching tabs reset run history.");
        runs.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete });
        var confirm = history.OwnedWindows.OfType<HistoryActionWindow>().Single();
        confirm.FindControl<Button>("ConfirmAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (!flakyTab.IsEnabled || runs.ItemCount != 10)
            await Task.Delay(10, timeout.Token);
        tabs.SelectedIndex = 1;
        while (rows.ItemCount != 2)
            await Task.Delay(10, timeout.Token);
        Require(rows.Items.Cast<FlakyTest>().All(t => t.FullName != names[2]), "Deletion left stale flaky results.");
        var range = flaky.FindControl<ComboBox>("Range")!;
        range.SelectedIndex = 2;
        range.SelectedIndex = 3;
        range.SelectedIndex = 0;
        while (rows.ItemCount != 2)
            await Task.Delay(10, timeout.Token);
        Require(((FlakyTest)rows.Items[0]!).FullName == names[0], "Expected most switches first.");
        rows.SelectedIndex = 0;
        void CheckHeader(string name, int first, string arrow)
        {
            var button = flaky.FindControl<Button>(name)!;
            Tap(history, button, new Point(10, 10));
            Require(((FlakyTest)rows.Items[0]!).FullName == names[first] &&
                button.Content!.ToString()!.EndsWith(arrow, StringComparison.Ordinal) &&
                ((FlakyTest)rows.SelectedItem!).FullName == names[0], $"Wrong order, arrow or selection for {name}.");
        }
        CheckHeader("BySwitches", 1, "↑");
        CheckHeader("BySwitches", 0, "↓");
        CheckHeader("ByTest", 0, "↑");
        CheckHeader("ByTest", 1, "↓");
        CheckHeader("ByRuns", 0, "↓");
        CheckHeader("ByRuns", 1, "↑");
        CheckHeader("ByPassed", 1, "↓");
        CheckHeader("ByPassed", 0, "↑");
        CheckHeader("ByFailed", 0, "↓");
        CheckHeader("ByFailed", 1, "↑");
        CheckHeader("ByRate", 0, "↑");
        CheckHeader("ByRate", 1, "↓");
        CheckHeader("ByStreak", 1, "↓");
        CheckHeader("ByStreak", 0, "↑");
        CheckHeader("ByStreak", 1, "↓");
        Require(((FlakyTest)rows.Items[0]!).FullName == names[1] && rows.SelectedIndex == 1,
            "Sorting lost the selected flaky test or ranked the wrong failure streak.");
        tabs.SelectedIndex = 0;
        history.UpdateLayout();
        tabs.SelectedIndex = 1;
        history.UpdateLayout();
        Require(range.SelectedIndex == 0 && Equals(flaky.FindControl<Button>("ByStreak")!.Content, "Current streak ↓") &&
            Equals(flaky.FindControl<Button>("ByRate")!.Content, "Pass rate") && rows.SelectedIndex == 1,
            "Switching tabs reset flaky test filters, sorting or selection.");
        CheckHeader("ByRate", 0, "↑");
        history.UpdateLayout();
        var item = (ListBoxItem)rows.ContainerFromIndex(0)!;
        Tap(history, item, new Point(25, 12));
        Tap(history, item, new Point(25, 12));
        var details = history.OwnedWindows.OfType<TestHistoryWindow>().Single();
        Require(details.Title!.Contains(names[0]), "Flaky row opened a different test.");
        details.Close();
        Require(flaky.FindControl<Button>("Rerun") == null, "History still offers reruns.");
        tabs.SelectedIndex = 2;
        while (times.ItemCount != 3)
            await Task.Delay(10, timeout.Token);
        Require(times.Items[0] is PerformanceTest { Runs: 5, Average: 4, Median: 4, Total: 20 } &&
            times.Items.Cast<PerformanceTest>().Single(t => t.FullName == names[2]).Runs == 9,
            "Performance did not refresh after deletion or included a duplicate.");
        history.UpdateLayout();
        Require(times.GetVisualDescendants().OfType<DurationSparkline>().Any(), "Missing duration trend.");
        var headers = performance.FindControl<Grid>("PerformanceHeaders")!.Children.OfType<Button>().ToArray();
        Require(headers.Length == 8 && headers.All(button => ToolTip.GetTip(button) is string), "Missing performance tooltips.");
        Tap(history, performance.FindControl<Button>("ByAverage")!, new Point(10, 10));
        Require(times.Items[0] is PerformanceTest { Average: 0.1m }, "Average sorting failed.");
        var query = performance.FindControl<TextBox>("Search")!;
        query.Text = names[0].ToUpperInvariant();
        Dispatcher.UIThread.RunJobs();
        history.UpdateLayout();
        Require(times.ItemCount == 1 && times.Items[0] is PerformanceTest { Average: 4 }, "Performance search failed.");
        var timed = (ListBoxItem)times.ContainerFromIndex(0)!;
        Tap(history, timed, new Point(25, 12));
        Tap(history, timed, new Point(25, 12));
        var testHistory = history.OwnedWindows.OfType<TestHistoryWindow>().Single();
        Require(testHistory.Title!.Contains(names[0]), "Performance opened the wrong test.");
        testHistory.Close();
        history.Close();
    }

    void VerifyStatusAndCategoryLayout()
    {
        var label = window.FindControl<TextBlock>("AppVersionStatus")!;
        var originalWidth = window.Width;
        window.Width = window.MinWidth;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var position = label.TranslatePoint(new Point(0, 0), window)!.Value;
        Require(label.Bounds.Width > 0 && position.X + label.Bounds.Width <= window.ClientSize.Width,
            "Version label was clipped at minimum width.");
        var panel = window.FindControl<CategoryPanel>("CategoriesPanel")!;
        var search = panel.FindControl<TextBox>("CategorySearchBox")!;
        var title = panel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Categories");
        var rule = panel.FindControl<Button>("RuleButton")!;
        var start = search.TranslatePoint(default, panel)!.Value;
        var end = rule.TranslatePoint(default, panel)!.Value;
        var heading = title.TranslatePoint(default, panel)!.Value;
        Require(search.Bounds.Width >= 76 && title.TranslatePoint(new Point(title.Bounds.Width, 0), panel)!.Value.X <= start.X &&
            start.X + search.Bounds.Width <= end.X && heading.Y >= start.Y && end.Y < start.Y + search.Bounds.Height,
            $"Category header at minimum width: title {heading} {title.Bounds}, search {start} {search.Bounds}, Rule {end}, panel {panel.Bounds}.");
        window.Width = originalWidth;
        Dispatcher.UIThread.RunJobs();
        var expected = AppVersionInfo.FromAssembly(typeof(Workspace).Assembly);
        Require(label.IsVisible && label.Text == expected.Text && label.Text.StartsWith("v", StringComparison.Ordinal) &&
            Equals(ToolTip.GetTip(label), expected.Details) && expected.Details.StartsWith($"MyNUnit {expected.Text}", StringComparison.Ordinal),
            $"The status bar did not report the expected application version: {label.Text}.");
        Require(AppVersionInfo.Create("0.6.0+acc95bbd3d7a8e9f", null) == new AppVersionInfo("v0.6.0", "MyNUnit v0.6.0 (acc95bb)") &&
            AppVersionInfo.Create("v1.2.3-beta.1", null) == new AppVersionInfo("v1.2.3-beta.1", "MyNUnit v1.2.3-beta.1") &&
            AppVersionInfo.Create(null, new Version(2, 4, 1, 0)) == new AppVersionInfo("v2.4.1", "MyNUnit v2.4.1") &&
            AppVersionInfo.Create(null, new Version(2, 4, 1, 5)) == new AppVersionInfo("v2.4.1.5", "MyNUnit v2.4.1.5"),
            "Version formatting did not handle release, prerelease, or assembly version fallbacks.");
    }

    async Task VerifyProcessUsage()
    {
        var cpu = window.FindControl<TextBlock>("CpuStatus")!;
        var ram = window.FindControl<TextBlock>("RamStatus")!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (cpu.Text == "CPU —" && !deadline.IsCancellationRequested)
            await Task.Delay(25, timeout.Token);
        Require(cpu.Text is { } sample && sample.StartsWith("CPU ", StringComparison.Ordinal) && sample != "CPU —" &&
            ram.Text is { } memory && memory.StartsWith("RAM ", StringComparison.Ordinal) && memory.EndsWith(" MiB", StringComparison.Ordinal) &&
            cpu.Bounds.Right < ram.Bounds.Left,
            $"Expected separate CPU and memory readings: {cpu.Text}, {ram.Text}.");
    }

    void VerifyTheme()
    {
        var picker = window.FindControl<ComboBox>("ColorThemePicker")!;
        Require(Equals(picker.SelectedItem, "System") && window.RequestedThemeVariant == ThemeVariant.Default,
            "Settings from an older version should follow the system theme.");

        var sourcePreview = window.FindControl<Border>("SourceViewport")!;
        picker.SelectedItem = "Dark";
        Dispatcher.UIThread.RunJobs();
        Require(window.ActualThemeVariant == ThemeVariant.Dark && settingsStore.Load().ColorTheme == "Dark",
            "Choosing Dark did not apply and save the theme.");
        var darkBackground = ((ISolidColorBrush)window.Background!).Color;
        var darkSource = ((ISolidColorBrush)sourcePreview.Background!).Color;
        VerifyCompactControls();

        picker.SelectedItem = "Light";
        Dispatcher.UIThread.RunJobs();
        Require(window.ActualThemeVariant == ThemeVariant.Light && settingsStore.Load().ColorTheme == "Light" &&
            window.Background is ISolidColorBrush lightBackground && lightBackground.Color.G > darkBackground.G &&
            sourcePreview.Background is ISolidColorBrush lightSource && lightSource.Color.G > darkSource.G,
            "Choosing Light did not update and save the window and source preview colors.");
        VerifyCompactControls();
    }

    void VerifyCompactControls()
    {
        window.UpdateLayout();
        var run = window.FindControl<Button>("RunOrStopButton")!;
        var search = window.FindControl<CategoryPanel>("CategoriesPanel")!.FindControl<TextBox>("CategorySearchBox")!;
        var recent = window.FindControl<ComboBox>("RecentAssemblyPicker")!;
        var icon = run.GetVisualDescendants().OfType<PathIcon>().Single(i => i.IsVisible);
        var presenter = run.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(p => p.Name == "PART_ContentPresenter");
        Require(run.Bounds.Height <= 26 && run.CornerRadius.TopLeft <= 3 &&
            search.Bounds.Height <= 24 && recent.Bounds.Height <= 24, "Toolbar and inputs lost compact sizing.");
        Require(!run.IsEnabled && presenter.Background is ISolidColorBrush { Color.A: 0 } &&
            window.TryFindResource("DisabledText", window.ActualThemeVariant, out var disabled) &&
            Equals(icon.Foreground, disabled), "Disabled run button lost its themed icon or transparent background.");
    }

    async Task VerifySuite(string path, string passing, string failing, string message, string[] markers, bool expectCode)
    {
        workspace.Search = "";
        workspace.AdvancedRule = "";
        var loading = window.FindControl<ProgressBar>("DiscoveryProgress")!;
        var runButton = window.FindControl<Button>("RunOrStopButton")!;
        workspace.AssemblyPath = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.dll");
        await workspace.DiscoverAsync();
        Require(!loading.IsEffectivelyVisible && workspace.CanEdit, "Failed discovery left the workspace busy.");
        Require(!workspace.CanRun && workspace.Status.Contains("not found", StringComparison.OrdinalIgnoreCase),
            $"The missing assembly did not produce a usable error. {workspace.Status}");

        workspace.AssemblyPath = path;
        var discovery = workspace.DiscoverAsync();
        Require(loading.IsEffectivelyVisible && loading.IsIndeterminate && runButton.IsEnabled && !workspace.CanEdit,
            "Discovery did not show the loading animation with Stop enabled.");
        Click(runButton);
        await discovery;
        Require(!loading.IsEffectivelyVisible && workspace.CanEdit && workspace.Status.StartsWith("Stopped", StringComparison.Ordinal),
            $"Stopping discovery did not restore the workspace. {workspace.Status}");
        await workspace.DiscoverAsync();
        Require(!loading.IsEffectivelyVisible && !loading.IsIndeterminate, "Discovery animation stayed active.");
        Require(workspace.CanRun, workspace.Status);
        Require(workspace.RunnerRuntime.StartsWith(expectCode ? ".NET Framework" : ".NET ", StringComparison.Ordinal),
            $"Unexpected runtime label {workspace.RunnerRuntime}.");
        var runtimeLabel = window.FindControl<TextBlock>("RunnerRuntimeStatus")!;
        Require(Workspace.FormatRunnerRuntime(".NET Framework 4.8.10011.0") == ".NET Framework 4.8" &&
            Workspace.FormatRunnerRuntime(".NET 6.0.36") == ".NET 6.0.36" &&
            ToolTip.GetTip(runtimeLabel) is string hint && hint.Split(Environment.NewLine) is [var fullRuntime, var loadedPath] &&
            runtimeLabel.Text == Workspace.FormatRunnerRuntime(fullRuntime) && loadedPath == workspace.LoadedAssemblyPath &&
            (!expectCode || fullRuntime.Length > runtimeLabel.Text.Length),
            "The runtime label or its full version and assembly path tooltip is incorrect.");

        var tree = window.FindControl<ListBox>("Tests")!;
        if (!expectCode)
        {
            workspace.AdvancedRule = "(cat == Network && cat != Quarantined) || cat == ErrorCodes || cat == SetupFailure";
            var parent = workspace.TestTree.Single();
            while (parent.Children.Count == 1)
                parent = parent.Children.Single();
            var initiallyExpanded = parent.IsExpanded;
            if (!initiallyExpanded)
                workspace.ToggleGroup(parent);
            var groups = parent.Children.Where(group => group.Name is "RunnerSamples" or "FailureCodeSamples").ToArray();
            Require(groups.Length == 2 && parent.Children.Count == 3, "Expected three sibling fixtures.");
            foreach (var group in groups)
                ToggleCheck(group);
            Click(runButton);
            await WaitForRun();
            var expected = FindCases(groups).Select(node => node.Case!.FullName).Order();
            var groupReport = XDocument.Parse(await Export(xml: true)).Descendants("test-case").ToArray();
            var actual = groupReport.Select(node => (string)node.Attribute("fullname")!).Order();
            Require(actual.SequenceEqual(expected), "Toolbar ran tests outside the two checked groups.");
            Require(parent.Duration == Workspace.FormatSeconds(groupReport.Sum(Workspace.DurationSeconds) ?? 0) &&
                groups.Single(group => group.HasFailures).Duration == Workspace.FormatSeconds(
                    groupReport.Where(node => (string?)node.Attribute("result") == "Failed").Sum(Workspace.DurationSeconds) ?? 0),
                "Collapsed groups should sum all child durations, including failures, exactly once.");
            Require(groups.Single(group => group.Name == "RunnerSamples") is { AllPassed: true, GroupCount: "0/2" } &&
                groups.Single(group => group.Name == "FailureCodeSamples") is { HasFailures: true, GroupCount: "2/2" } &&
                parent is { HasFailures: true, GroupCount: "2/5" }, "Collapsed fixture results did not reach the parent.");
            foreach (var group in groups)
                workspace.CheckGroup(group);
            if (!initiallyExpanded)
                workspace.ToggleGroup(parent);
        }
        workspace.AdvancedRule = "(cat == Network && cat != Quarantined) || cat == Quarantined";
        Require(FindCases(workspace.TestTree).Count() == 3, "The category exception did not restore the quarantined case.");
        var checkedCases = FindCases(workspace.TestTree).Where(test => test.Name.StartsWith(passing, StringComparison.Ordinal)).ToArray();
        foreach (var item in checkedCases)
            item.IsChecked = true;
        Require(ToolTip.GetTip(runButton)?.ToString()?.StartsWith("Run checked", StringComparison.Ordinal) == true,
            "The toolbar did not indicate it would run the checked tests.");
        Click(runButton);
        await WaitForRun();
        Require(workspace.Progress is { Total: 2, Passed: 2 }, "Toolbar ignored individually checked tests.");
        Require(workspace.TestTree.Single() is { AllPassed: false, HasFailures: false, GroupCount: "0/3" },
            "A partially run group should stay neutral.");
        foreach (var item in checkedCases)
            item.IsChecked = false;
        Click(runButton);
        await WaitForRun();
        Require(workspace.Progress.Total == 3, "Clearing all checks should restore the full filtered run.");
        Require(workspace.TestTree.Single() is { HasFailures: true, GroupCount: "1/3" },
            "A failed child should mark the group as failed exactly once.");
        VerifyGroupResult(workspace.TestTree.Single(), "Failed", "ErrorText");
        var outcomePicker = window.FindControl<ComboBox>("OutcomePicker")!;
        outcomePicker.SelectedItem = OutcomeFilter.Passed;
        Require(FindCases(workspace.TestTree).Count() == 2 && workspace.Progress.DisplayTiles.Count == 2 &&
            workspace.Progress.Groups.All(group => group.Passed == group.Count), "Passed filter mismatch.");
        outcomePicker.SelectedItem = OutcomeFilter.Failed;
        var failedCase = FindCases(workspace.TestTree).Single();
        Require(failedCase.Outcome == "Failed" && workspace.ExplorerRows.Contains(failedCase) &&
            workspace.Progress.DisplayTiles.Single().FullName == failedCase.Case!.FullName &&
            workspace.Progress.Total == 3, "Explorer and progress failures differ.");
        Click(window.FindControl<Button>("ClearProgressFilter")!);
        Require(Equals(outcomePicker.SelectedItem, OutcomeFilter.All) && FindCases(workspace.TestTree).Count() == 3 && workspace.Progress.DisplayTiles.Count == 3,
            "Clearing the progress filter did not restore the explorer.");
        workspace.AdvancedRule = "cat == Network && cat != Quarantined";
        var rerunButton = window.FindControl<Button>("RerunFailedButton")!;
        Require(ReferenceEquals(tree.ItemsSource, workspace.ExplorerRows), "The explorer did not bind to the filtered tree.");
        var cases = FindCases(workspace.TestTree).ToArray();
        Require(cases.Length == 2 && cases.All(test => test.Name.StartsWith(passing, StringComparison.Ordinal)),
            "The advanced rule should retain only the two parameterized cases.");

        var selected = cases.Single(test => test.Name == $"{passing}(1)");
        var root = workspace.TestTree.Single(node => FindCases([node]).Contains(selected));
        Require(root is { AllPassed: true, GroupCount: "0/2" }, "Filtering out the failure should restore the passing group.");
        VerifyGroupResult(root, "Passed", "SuccessText");
        Require(root.IsExpanded && root.Children.Any(child => !child.IsTest) &&
            root.Children.All(child => !child.IsExpanded), "Only the first tree level should expand by default.");
        ClickTreeRow(root);
        Require(!root.IsExpanded, "Clicking an expanded group did not collapse it.");
        ClickTreeRow(root);
        Require(root.IsExpanded, "Clicking the same label twice did not reopen the group.");
        var rootRow = (ListBoxItem)tree.ContainerFromItem(root)!;
        Tap(window, rootRow, new Point(100, 1));
        Require(!root.IsExpanded, "The top edge of the group row was not clickable.");
        ClickTreeRow(root, 20);
        Require(root.IsExpanded, "The group did not reopen after clicking the edge.");
        var pressPoint = TreeLabelPoint(root, 10);
        window.MouseDown(pressPoint, MouseButton.Left);
        window.MouseMove(pressPoint + new Vector(6, 0));
        window.MouseUp(pressPoint + new Vector(6, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Require(!root.IsExpanded, "Slight pointer movement prevented a group click.");
        ClickTreeRow(root);
        Require(root.IsExpanded, "The group did not reopen after a moving click.");
        var boundary = rootRow.TranslatePoint(new Point(80, rootRow.Bounds.Height - 2), window)!.Value;
        window.MouseDown(boundary, MouseButton.Left);
        window.MouseMove(boundary + new Vector(0, 5));
        window.MouseUp(boundary + new Vector(0, 5), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Require(root.IsExpanded, "Releasing over the next row toggled the original group.");
        var nested = root.Children.First(child => !child.IsTest);
        var nestedRow = (ListBoxItem)tree.ContainerFromItem(nested)!;
        Tap(window, nestedRow, new Point(8, nestedRow.Bounds.Height / 2));
        Require(nested.IsExpanded, "Clicking the indentation did not expand the group.");
        Tap(window, nestedRow, new Point(8, nestedRow.Bounds.Height / 2));
        Require(!nested.IsExpanded, "Clicking the indentation again did not collapse the group.");
        for (var branch = root; !branch.Children.Contains(selected);)
        {
            branch = branch.Children.Single(child => FindCases([child]).Contains(selected));
            ClickTreeRow(branch);
            Require(branch.IsExpanded, "Clicking a nested group did not expand it.");
        }
        ToggleCheck(root);
        Require(root.IsExpanded && root.CheckState == true && cases.All(node => node.IsChecked),
            "Checking a group should select its children and keep it expanded.");
        workspace.CheckGroup(root);
        selected.IsChecked = true;
        Require(root.CheckState is null, "A partial selection should have a mixed checkbox.");
        workspace.SelectedNode = cases.Single(test => test != selected);
        await RunFromTree(selected, "Run this test");
        Require(workspace.Status == "1 completed · 0 failed" && selected.Outcome == "Passed",
            $"The selected test did not pass. {workspace.Status}");
        ChooseTreeAction(selected, "View test history");
        var testHistory = window.OwnedWindows.OfType<TestHistoryWindow>().Single();
        try
        {
            while (testHistory.FindControl<TextBlock>("Status")!.Text == "Reading test history…")
                await Task.Delay(10, timeout.Token);
            var records = testHistory.FindControl<ListBox>("Runs")!;
            Require(records.SelectedItem is TestRunPoint { Outcome: "Passed", Seconds: not null } &&
                testHistory.FindControl<TextBlock>("Rate")!.Text == "100%", "Test history did not show the selected case.");
            records.SelectedIndex = -1;
            testHistory.UpdateLayout();
            var chart = testHistory.FindControl<DurationChart>("Chart")!;
            var durationFilter = testHistory.FindControl<ComboBox>("DurationFilter")!;
            durationFilter.SelectedItem = "Failed";
            Require(testHistory.FindControl<TextBlock>("EmptyChart")!.IsVisible &&
                string.IsNullOrEmpty(testHistory.FindControl<TextBlock>("FirstTime")!.Text) && records.ItemCount > 0,
                "The duration filter retained stale labels or filtered the history list.");
            durationFilter.SelectedItem = "Passed";
            Require(!testHistory.FindControl<TextBlock>("EmptyChart")!.IsVisible &&
                testHistory.FindControl<TextBlock>("FirstTime")!.Text == ((TestRunPoint)records.Items[records.ItemCount - 1]!).Date &&
                testHistory.FindControl<TextBlock>("LastTime")!.Text == ((TestRunPoint)records.Items[0]!).Date,
                "The filtered chart did not show the oldest and newest run times.");
            durationFilter.SelectedItem = "All";
            testHistory.UpdateLayout();
            Tap(testHistory, chart, new Point(7, 40));
            Require(records.SelectedIndex == records.ItemCount - 1, "The first point did not locate the oldest run.");
            Tap(testHistory, chart, new Point(chart.Bounds.Width - 7, 40));
            Require(records.SelectedIndex == 0, "The last point did not locate the newest run.");
            var historyRow = (ListBoxItem)records.ContainerFromIndex(0)!;
            Tap(testHistory, historyRow, new Point(25, 12));
            Tap(testHistory, historyRow, new Point(25, 12));
            var viewer = testHistory.OwnedWindows.OfType<SavedRunWindow>().Single();
            while (viewer.FindControl<TextBlock>("Header")!.Text == "Loading saved results…")
                await Task.Delay(10, timeout.Token);
            Require(viewer.FindControl<ListBox>("Tests")!.SelectedItem is RunTile tile &&
                tile.FullName == selected.Case!.FullName, "Test history opened the wrong saved result.");
            viewer.Close();
        }
        finally { testHistory.Close(); }
        var progressStrip = window.FindControl<RunSurface>("TestRunProgress")!;
        var passedTile = workspace.Progress.Tiles.Single();
        Dispatcher.UIThread.RunJobs();
        Require(workspace.Progress is { Total: 1, Completed: 1 } && passedTile.Outcome == "Passed" &&
            passedTile.Summary.Contains(selected.Duration, StringComparison.Ordinal) && selected.Duration.Length > 0 &&
            workspace.Progress.Groups.Count == 1 && progressStrip.Bounds.Width > 300,
            "The selected run did not report progress and duration.");
        workspace.ToggleGroup(root);
        Tap(window, progressStrip, new Point(5, 5));
        window.MouseMove(new Point(1, 1));
        Dispatcher.UIThread.RunJobs();
        Require(root.IsExpanded && tree.ContainerFromItem(selected) is ListBoxItem { IsSelected: true } &&
            progressStrip.Current == -1 && progressStrip.SelectedCell == 0 && selected.IsChecked,
            "Progress selection did not persist or expand the tree to the checked case.");
        Require(workspace.SelectedDetail.Contains(selected.Duration, StringComparison.Ordinal),
            "The test details did not show the same duration as the tree.");
        Require(markers.All(marker => string.Concat(workspace.RunOutput.Select(row => row.Raw)).Contains(marker, StringComparison.Ordinal)),
            "The run lost Console or Trace output.");
        VerifyExportMenu(hasXml: true);
        var report = XDocument.Parse(await Export(xml: true));
        var test = report.Descendants("test-case").Single();
        Require(report.Root?.Name == "test-run" && (string?)report.Root.Attribute("passed") == "1" &&
            (string?)test.Attribute("name") == selected.Name, "The exported NUnit report did not match the selected test.");
        var exportedLog = await Export(xml: false);
        Require(markers.All(marker => exportedLog.Contains(marker, StringComparison.Ordinal)),
            "The exported log lost Console or Trace output.");

        var sawPartialProgress = false;
        void ObserveProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs notification)
        {
            if (notification.PropertyName == nameof(RunProgress.Completed) && workspace.IsBusy &&
                workspace.Progress.Completed == 1 && workspace.Progress.Total == 2)
                sawPartialProgress = true;
        }
        workspace.Progress.PropertyChanged += ObserveProgress;
        try
        {
            var group = workspace.TestTree.Single(node => FindCases([node]).Contains(selected));
            await RunFromTree(group, "Run tests in this group");
        }
        finally
        {
            workspace.Progress.PropertyChanged -= ObserveProgress;
        }
        Require(workspace.Progress.Passed == 2 && workspace.Progress.Failed == 0, "Wrong pass and failure counts.");
        Require(sawPartialProgress && workspace.Progress is { Total: 2, Completed: 2 } &&
            cases.All(test => test.Duration.Length > 0), "Batch progress did not update as each case finished.");
        foreach (var leaf in cases)
        {
            ClickTreeRow(leaf);
            Require(progressStrip.SelectedCell >= 0 &&
                workspace.Progress.DisplayTiles[progressStrip.SelectedCell].FullName == leaf.Case!.FullName,
                "Clicking a test did not move the progress selection to its tile.");
        }
        workspace.Progress.FailuresOnly = true;
        Require(progressStrip.SelectedCell == -1 && workspace.NoMatchingResults && !workspace.CanRun &&
            workspace.ExplorerRows.Count == 0, "Passed tests remained visible or runnable in failures-only mode.");
        workspace.Progress.FailuresOnly = false;
        Require(progressStrip.SelectedCell >= 0, "Returning to all tests lost the selection.");
        ClickTreeRow(workspace.TestTree.Single());
        Require(progressStrip.SelectedCell == -1, "Selecting a group left a stale test highlight.");

        workspace.AdvancedRule = "";
        workspace.Search = failing;
        var failure = FindCases(workspace.TestTree).Single();
        workspace.SelectedNode = failure;
        await workspace.RunMatchedAsync();
        var failureDetails = window.FindControl<SelectableTextBlock>("FailureDetails")!;
        var detail = failureDetails.Text ?? "";
        Require(failure.Outcome == "Failed" && detail.Contains(message, StringComparison.Ordinal), "The failure detail was not shown.");
        Require(detail == workspace.SelectedDetail && detail.Contains(failure.Duration, StringComparison.Ordinal) &&
            detail.IndexOf(message, StringComparison.Ordinal) < detail.IndexOf(failure.Case!.FullName, StringComparison.Ordinal) &&
            detail.Contains("RunnerSamples.cs", StringComparison.Ordinal), "The top error panel did not show the full failure and stack.");
        Require(!expectCode || detail.Contains("Error code: 12345", StringComparison.Ordinal),
            "The failure detail did not contain the legacy error code.");
        Require(failure.Duration.Length > 0 && workspace.Progress.Completed == workspace.Progress.Total,
            "A failed result did not count toward progress or report its duration.");
        Require(workspace.Source.Lines.Any(line => line.IsTarget), "The source preview did not load the failed line.");
        Dispatcher.UIThread.RunJobs();
        failureDetails.SelectAll();
        Require(failureDetails.SelectedText == detail && failureDetails.FocusAdorner is null &&
            failureDetails.Parent is Border { BorderThickness: var thickness } && thickness == default,
            "Failure details should be selectable without a panel or focus border.");
        var title = window.FindControl<SelectableTextBlock>("TestTitle")!;
        var pathLabel = window.FindControl<SelectableTextBlock>("SourcePath")!;
        var code = window.FindControl<CodePreview>("SourceCode")!;
        title.SelectAll();
        pathLabel.SelectAll();
        code.SelectAll();
        Require(title.SelectedText == workspace.SelectedTitle && pathLabel.SelectedText == workspace.Source.Message,
            "Selecting the full test title or source path lost text.");
        Require(code.SelectedText?.ReplaceLineEndings("\n") == string.Join("\n", workspace.Source.Lines.Select(line => line.Text)),
            "Selecting source code lost lines or included gutter text.");
        var viewport = window.FindControl<Border>("SourceViewport")!;
        var top = viewport.TranslatePoint(default, code)!.Value.Y;
        var sourceScroll = window.FindControl<ScrollViewer>("SourceScroll")!;
        var target = workspace.Source.Lines.Single(line => line.IsTarget);
        Require(workspace.Source.Lines.Count > 19 && workspace.Source.Lines[0].Number == Math.Max(1, target.Number - 100),
            "Source preview did not include the expanded context.");
        var targetCenter = (target.Number - workspace.Source.Lines[0].Number + 0.5) * code.LineHeight - top;
        Require(Math.Abs(targetCenter - sourceScroll.Viewport.Height / 2) <= 2,
            $"Source target at {targetCenter} was not centered in the {sourceScroll.Viewport.Height} px viewport.");
        // End the drag on the failing statement, rather than a potentially blank line at the top.
        var firstLine = target.Number - workspace.Source.Lines[0].Number - 2;
        var start = code.TranslatePoint(new Point(1, (firstLine + 0.5) * code.LineHeight), window)!.Value;
        var end = start + new Vector(30, 2 * code.LineHeight);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
        window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
        var copied = (await window.Clipboard!.TryGetTextAsync())?.ReplaceLineEndings("\n");
        Require(copied == code.SelectedText?.ReplaceLineEndings("\n") && copied?.TrimEnd('\n').Split('\n').Length == 3 &&
            copied.Split('\n')[1] == workspace.Source.Lines[firstLine + 1].Text,
            $"Dragging across source lines and copying did not preserve the selected code: {copied}.");
        var picker = window.FindControl<Button>("StackPicker")!;
        var frames = window.FindControl<ListBox>("StackFrames")!;
        Require(picker.IsEffectivelyVisible && !picker.Flyout!.IsOpen &&
            picker.GetVisualAncestors().Contains(window.FindControl<Grid>("SourceToolbar")!),
            "Stack trace should start collapsed in the source toolbar.");
        var original = workspace.Source.SelectedFrame!;
        workspace.Source.SetStack($"at {original.Method} in {original.BuildPath}:line {original.Line}\n" +
            $"at Caller() in {original.BuildPath}:line 1");
        Tap(window, picker, new Point(12, 12));
        Require(picker.Flyout!.IsOpen && Equals(frames.SelectedItem, original),
            "Stack picker did not open at the current frame.");
        var frameText = frames.GetVisualDescendants().OfType<SelectableTextBlock>()
            .First(block => block.DataContext is SourceFrame && block.Text?.StartsWith("at ", StringComparison.Ordinal) == true);
        var drag = frameText.TranslatePoint(new Point(3, 6), window)!.Value;
        window.MouseMove(drag);
        window.MouseDown(drag, MouseButton.Left);
        window.MouseMove(drag + new Vector(36, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(drag + new Vector(36, 0), MouseButton.Left);
        Require(picker.Flyout.IsOpen && !string.IsNullOrEmpty(frameText.SelectedText),
            "Dragging across a stack frame should select text and keep the picker open.");
        Require(workspace.Progress.Failed == 1 && workspace.Progress.Passed == 0 &&
            frames.SelectedItem is SourceFrame, "Failure counts or source selection missing.");
        var caller = frames.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == "at Caller()");
        Tap(window, caller, new Point(16, 6));
        Require(!picker.Flyout.IsOpen && workspace.Source.SelectedFrame?.Line == 1 &&
            workspace.Source.Lines.Any(line => line.Number == 1 && line.IsTarget),
            "Choosing a stack frame did not close the picker and highlight its line.");
        var failureReport = XDocument.Parse(await Export(xml: true));
        Require((string?)failureReport.Root?.Attribute("result") == "Failed" &&
            failureReport.Descendants("failure").Any(node => node.Value.Contains(message, StringComparison.Ordinal)) &&
            (await Export(xml: false)).Contains(message, StringComparison.Ordinal),
            "The exported result or log lost the failure.");

        Require(rerunButton.IsEnabled, "Rerun failed was disabled after a failure.");
        Click(rerunButton);
        await WaitForRun();
        Require(workspace.Status == "1 completed · 1 failed" && failure.Outcome == "Failed",
            $"Rerun failed did not return a fresh result. {workspace.Status}");

        var failedTile = workspace.Progress.Tiles.Single();
        Require(failedTile.Outcome == "Failed" && !Equals(failedTile.Fill, passedTile.Fill) &&
            failedTile.Summary.Contains(failure.Duration, StringComparison.Ordinal), "The failed tile lost its color or tooltip details.");
        workspace.Search = "NoSuchVisibleCase";
        var details = window.FindControl<TabControl>("DetailsTabs")!;
        details.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Tap(window, progressStrip, new Point(5, 5));
        Require(workspace.SelectedNode is { OutsideFilter: true } && tree.SelectedItem == workspace.SelectedNode &&
            workspace.Search == "NoSuchVisibleCase" && !workspace.CanRun, "Revealing a filtered test changed the run scope.");
        Require(details.SelectedIndex == 0 && workspace.SelectedDetail.Contains(message, StringComparison.Ordinal) &&
            workspace.Source.Lines.Any(line => line.IsTarget), "Clicking a filtered-out case's tile did not open its failure.");

        workspace.Search = "SameCase";
        var repeated = FindCases(workspace.TestTree).OrderBy(n => n.Case!.FullName).ToArray();
        Require(repeated.Select(n => n.Name).SequenceEqual(["SameCase", "SameCase"]) &&
            repeated[0].Case!.FullName != repeated[1].Case!.FullName, "Repeated names should only differ internally.");
        var originalName = repeated[0].Case!.NUnitFullName;
        var allOccurrences = new CategoryExpression($"test == \"{originalName}\"").Parse();
        Require(repeated.All(n => allOccurrences(n.Case!)) && repeated.All(n => !n.Case!.FullName.StartsWith(originalName)),
            "Exact rules should match all occurrences and internal keys must not use display-name suffixes.");
        await workspace.RunMatchedAsync();
        Require(repeated[0].Outcome == "Passed" && repeated[1].Outcome == "Failed" &&
            workspace.Progress is { Total: 2, Passed: 1, Failed: 1 }, $"Same-name results collided. {workspace.Status}");
        foreach (var item in repeated)
        {
            workspace.SelectedNode = item;
            Require(workspace.SelectedTitle == originalName && !workspace.SelectedDetail.Contains(item.Case!.FullName) &&
                workspace.Progress.SelectedTile?.DisplayName == originalName, "Internal key leaked into test details.");
            var output = string.Concat((workspace.SelectedOutput ?? []).Select(row => row.Raw));
            Require(item.Outcome == "Passed" ? output.Contains("case-1") && !output.Contains("case-2")
                : output.Contains("case-2") && !output.Contains("case-1"), "Same-name output was misattributed.");
        }
        var sameXml = XDocument.Parse(await Export(xml: true)).Descendants("test-case").ToArray();
        Require(sameXml.Length == 2 && sameXml.All(t => (string?)t.Attribute("name") == "SameCase" &&
            (string?)t.Attribute("fullname") == originalName && t.Attribute("mynunit-original") == null) &&
            sameXml.Select(t => (string?)t.Attribute("id")).Distinct().Count() == 2,
            "XML export should preserve NUnit names and IDs.");
        var duplicateRun = workspace.ListRuns()[0];
        var sameHistory = RunHistory.ReadResults(duplicateRun.Run, includeDetails: true);
        Require(sameHistory.Select(t => t.FullName).Distinct().Count() == 2, "History merged repeated tests.");
        var secondKey = repeated[1].Case!.FullName;
        var savedDuplicates = new SavedRunWindow(duplicateRun, secondKey);
        savedDuplicates.Show(window);
        try
        {
            while (savedDuplicates.FindControl<TextBlock>("Header")!.Text == "Loading saved results…")
                await Task.Delay(10, timeout.Token);
            Dispatcher.UIThread.RunJobs();
            Require(savedDuplicates.FindControl<ListBox>("Tests")!.SelectedItem is RunTile saved &&
                saved.FullName == secondKey && saved.DisplayName == originalName,
                "Opening history for the second duplicate selected the wrong result.");
        }
        finally { savedDuplicates.Close(); }
        await workspace.RerunFailedAsync();
        Require(workspace.Progress.Tiles.Single() is { Name: "SameCase", Outcome: "Failed" },
            "Rerunning a failed case selected its sibling.");
        repeated[0].IsChecked = true;
        await workspace.RunCheckedMatchesAsync();
        Require(workspace.Progress.Tiles.Single() is { Name: "SameCase", Outcome: "Passed" },
            "Checking a case selected its sibling.");
        repeated[0].IsChecked = false;
        Require(await workspace.TestHistoryAsync(repeated[0].Case!.FullName, timeout.Token) is
                { Ambiguous: 0, Stats: { Passed: 2, Failed: 0 } } &&
            await workspace.TestHistoryAsync(repeated[1].Case!.FullName, timeout.Token) is
                { Ambiguous: 0, Stats: { Passed: 0, Failed: 2 } }, "Same-name cases shared history.");

        workspace.Search = "RequiresSetup";
        var setup = FindCases(workspace.TestTree).Single();
        workspace.SelectedNode = setup;
        await workspace.RunMatchedAsync();
        Require(setup.Outcome == "Failed" && workspace.SelectedDetail.Contains("Fixture setup failed.", StringComparison.Ordinal)
            && workspace.Source.Lines.Any(line => line.IsTarget && line.Text.Contains("Fixture setup failed.", StringComparison.Ordinal)),
            "The failed fixture's cause or source line was lost.");
        var savedSetup = RunHistory.ReadResults(workspace.ListRuns()[0].Run, includeDetails: true).Single();
        Require(savedSetup.Message.Contains("Fixture setup failed.", StringComparison.Ordinal) &&
            savedSetup.Stack.Contains("RunnerSamples.cs", StringComparison.Ordinal),
            "History comparison lost the parent fixture's failure or stack trace.");

        if (OperatingSystem.IsWindows())
        {
            workspace.Search = "UnhandledExceptionRecovery";
            await workspace.RunMatchedAsync();
            Require(workspace.Progress is { Total: 3, Completed: 3, Failed: 1, Passed: 2 } &&
                workspace.Progress.Tiles.Single(t => t.Name == "B_BackgroundException").Outcome == "Failed" &&
                workspace.Progress.Tiles.Single(t => t.Name == "C_Continue").Outcome == "Passed",
                $"Unhandled exception interrupted the batch: {workspace.Status}, {workspace.Progress.Summary}");
            var combined = XDocument.Parse(await Export(xml: true)).Descendants("test-case").ToArray();
            var crash = combined.Single(t => (string?)t.Attribute("name") == "B_BackgroundException");
            const string diagnostic = "Remote host disconnected during SSL negotiation.";
            var savedCrash = RunHistory.ReadResults(workspace.ListRuns()[0].Run, includeDetails: true)
                .Single(t => t.FullName.EndsWith(".B_BackgroundException", StringComparison.Ordinal));
            Require(combined.Length == 3 && crash.Element("failure")?.Element("message")?.Value.Contains(diagnostic) == true &&
                savedCrash.Message.Contains(diagnostic) && savedCrash.Stack.Contains("RunnerSamples.cs") &&
                (await Export(xml: false)).Contains("Restarting runner after unhandled exception"),
                "The recovered report or history lost the unhandled exception or its stack.");

            workspace.Search = "AccessViolationRecovery";
            await workspace.RunMatchedAsync();
            Require(workspace.Progress is { Total: 3, Completed: 3, Failed: 1, Passed: 2 } &&
                workspace.Progress.Tiles.Single(t => t.Name == "B_Crash").Result?.Value.Contains("AccessViolationException") == true,
                $"Access violation recovery failed: {workspace.Status}, {workspace.Progress.Summary}");
            var recovered = XDocument.Parse(await Export(xml: true));
            Require(recovered.Descendants("test-case").Count() == 3 && (int?)recovered.Root?.Attribute("failed") == 1 &&
                (await Export(xml: false)).Contains("Restarting runner after access violation") &&
                RunHistory.ReadResults(workspace.ListRuns()[0].Run, includeDetails: true).Count() == 3,
                "Recovery lost or duplicated results in the report or history.");
            workspace.Search = "B_Crash";
            await workspace.RunMatchedAsync();
            Require(workspace.Progress is { Total: 1, Completed: 1, Failed: 1 } &&
                XDocument.Parse(await Export(xml: true)).Descendants("test-case").Single().Attribute("result")?.Value == "Failed" &&
                !(await Export(xml: false)).Contains("Restarting runner"),
                "A crash in the last test should finish the report without launching another runner.");
        }

        string? oldLog = null;
        if (!expectCode)
        {
            workspace.Search = "LeavesForegroundThreadAlive";
            Click(runButton);
            while (!workspace.IsBusy)
                await Task.Delay(10, timeout.Token);
            Click(runButton);
            var pendingStop = window.OwnedWindows.OfType<StopRunWindow>().Single();
            while (workspace.IsBusy && workspace.Progress.Completed == 0)
                await Task.Delay(25, timeout.Token);
            Require(workspace.Progress is { Completed: 1, Passed: 1 }, "The foreground-worker test did not finish.");
            var deadline = Task.Delay(TimeSpan.FromSeconds(4));
            while (workspace.IsBusy && !deadline.IsCompleted)
                await Task.Delay(25, timeout.Token);
            Require(!pendingStop.IsVisible && !workspace.IsBusy && workspace.CanRun && runButton.IsEnabled &&
                ToolTip.GetTip(runButton)?.ToString()?.StartsWith("Run", StringComparison.Ordinal) == true &&
                workspace.CanExportResult && workspace.CanExportLog,
                $"Runner lingered after the final report or lost the result: {workspace.Status}, {workspace.Progress.Summary}");
            var workerLog = await Export(xml: false);
            Require(workerLog.Contains("foreground worker still alive") && workerLog.Contains("fixture cleanup completed"),
                "The runner stopped before fixture teardown completed.");
            var summary = workspace.Progress.Summary;
            await Task.Delay(250);
            Require(workspace.Progress.Summary == summary, "The elapsed time kept increasing after completion.");

            workspace.Search = "ExitsBeforeReportingResult";
            var interrupted = FindCases(workspace.TestTree).Single();
            await workspace.RunMatchedAsync();
            Require(interrupted.Outcome == "Interrupted" &&
                workspace.Status == "Runner exited before returning the result report (exit code 0).",
                $"An early exit was not reported as an interruption. {workspace.Status}");
            Require(!workspace.CanExportResult && workspace.CanExportLog, "An interrupted run exposed stale XML.");

            workspace.Search = "WritesLongRunLog";
            workspace.SelectedNode = FindCases(workspace.TestTree).Single();
            details.SelectedIndex = 1;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            long last = 0, maxGap = 0;
            pulse.Tick += (_, _) =>
            {
                var now = timer.ElapsedMilliseconds;
                maxGap = Math.Max(maxGap, now - last);
                last = now;
            };
            pulse.Start();
            await workspace.RunMatchedAsync();
            await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
            pulse.Stop();
            maxGap = Math.Max(maxGap, timer.ElapsedMilliseconds - last);
            Console.WriteLine($"Run output stress: {timer.ElapsedMilliseconds} ms, max UI pulse gap {maxGap} ms.");
            var log = window.FindControl<LogView>("RunOutput")!;
            oldLog = workspace.LogStoragePath;
            Require(oldLog is not null && File.Exists(oldLog), "Large log did not spill to disk.");
            Require(log.ItemCount > 20_000 && log.GetRealizedContainers().Count() is > 0 and < 150,
                $"Log did not virtualize {log.ItemCount} rows.");
            var displayed = string.Concat(workspace.RunOutput.Select(row => row.Raw));
            Require(displayed.Contains("first log marker") && displayed.Contains("last console marker") &&
                displayed.Split("burst ").Length == 20_001, "Log view lost output.");
            var logPoint = log.TranslatePoint(new Point(20, 10), window)!.Value;
            window.MouseDown(logPoint, MouseButton.Right);
            window.MouseUp(logPoint, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Require(log.ContextMenu!.IsOpen, "Log context menu did not open.");
            Tap(window, (MenuItem)log.ContextMenu.Items[3]!, new Point(20, 10));
            Require(log.Selection.SelectedIndexes.Count == log.ItemCount, "Select all missed virtualized rows.");
            Require(log.IsKeyboardFocusWithin, "Selecting log rows from the menu did not preserve keyboard focus.");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            for (var i = 0; i < 100 && (await window.Clipboard!.TryGetTextAsync()) != displayed; i++)
                await Task.Delay(25);
            var clipboardText = await window.Clipboard!.TryGetTextAsync();
            Require(clipboardText == displayed, $"Copy changed or truncated virtualized rows: {clipboardText?.Length}/{displayed.Length}, selected {log.Selection.SelectedIndexes.Count}.");
            log.UnselectAll();
            log.SelectedIndex = 0;
            log.Selection.Select(1);
            window.MouseDown(logPoint, MouseButton.Right);
            window.MouseUp(logPoint, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Tap(window, (MenuItem)log.ContextMenu.Items[0]!, new Point(20, 10));
            var pair = workspace.RunOutput[0].Raw + workspace.RunOutput[1].Raw;
            for (var i = 0; i < 100 && (await window.Clipboard!.TryGetTextAsync()) != pair; i++)
                await Task.Delay(25);
            Require(await window.Clipboard!.TryGetTextAsync() == pair, "Right-click copy lost the multi-row selection.");
            log.UnselectAll();
            log.ScrollIntoView(log.ItemCount - 1);
            await Task.Delay(100);
            Require(log.ContainerFromIndex(log.ItemCount - 1) is not null, "Could not reach the final log row.");
            var switchTime = timer.ElapsedMilliseconds;
            details.SelectedIndex = 0;
            await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
            Console.WriteLine($"Switch to test details: {timer.ElapsedMilliseconds - switchTime} ms.");
            var testLog = string.Concat(workspace.SelectedOutput!.Select(row => row.Raw));
            Require(window.FindControl<LogView>("TestOutput")!.GetRealizedContainers().Count() is > 0 and < 100,
                "Test details did not virtualize the full output.");
            Require(testLog.Contains("first log marker") && testLog.Contains("last trace marker") &&
                testLog.Contains("last console marker"), "Test output was incomplete.");
            var fullLog = await Export(xml: false);
            var payload = new string('L', 1_000_000);
            Require(displayed.Contains(payload) && testLog.Contains(payload) && fullLog.Contains(payload, StringComparison.Ordinal) &&
                (await Export(xml: true)).Contains(payload, StringComparison.Ordinal), "Export truncated a long console line.");
            Require(fullLog.Length > 1_000_000 && fullLog.Contains("first log marker", StringComparison.Ordinal) &&
                fullLog.Split("burst ", StringSplitOptions.None).Length == 20_001 &&
                fullLog.Contains("last trace marker", StringComparison.Ordinal), "Export lost trace output.");
        }

        workspace.Search = expectCode ? "WritesTraceBeforeWaiting" : "WaitsAfterWritingTrace";
        var included = workspace.Categories.Single(c => c.Name == "LongRunning");
        var excluded = workspace.Categories.Single(c => c.Name == "Quarantined");
        included.Included = true;
        excluded.Excluded = true;
        var waiting = FindCases(workspace.TestTree).Single();
        var playIcon = runButton.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.IsVisible);
        Require(ToolTip.GetTip(runButton)?.ToString()?.StartsWith("Run all tests", StringComparison.Ordinal) == true,
            "The idle run button did not describe its action.");
        Click(runButton);
        Require(oldLog is null || !File.Exists(oldLog), "The previous log file survived the next run.");
        var marker = expectCode ? "legacy cancellation marker" : "sample running";
        while (workspace.IsBusy && !string.Concat(workspace.RunOutput.Select(row => row.Raw)).Contains(marker, StringComparison.Ordinal))
            await Task.Delay(30, timeout.Token);
        Require(workspace.IsBusy, $"The long-running test finished before its Trace appeared. {workspace.Status}");
        Require(workspace.Progress is { Total: 1, Completed: 0 } && waiting.Duration.Length == 0 &&
            workspace.Progress.Tiles.Single().Outcome == "Running",
            "An active test was counted as finished.");
        Require(runButton.IsEnabled && ToolTip.GetTip(runButton)?.ToString()?.StartsWith("Stop", StringComparison.Ordinal) == true &&
            !rerunButton.IsEnabled && !playIcon.IsVisible &&
            runButton.GetVisualDescendants().OfType<PathIcon>().Count(icon => icon.IsVisible) == 1,
            "The toolbar did not switch to its running state.");
        var categories = window.FindControl<CategoryPanel>("CategoriesPanel")!;
        Button CategoryTabButton(string name) => categories.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("tab") && b.Content?.ToString()?.StartsWith(name, StringComparison.Ordinal) == true);
        var originalTree = workspace.TestTree;
        Tap(window, CategoryTabButton("Included"), new Point(10, 10));
        Require(workspace.IncludedCategories && workspace.VisibleCategories.Single() == included,
            "Cannot browse included categories during a run.");
        var actions = categories.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext == included).ToArray();
        Require(actions.Length == 3 && actions.All(b => !b.IsEffectivelyEnabled) &&
            categories.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Clear filters" or "Presets ▾")
                .All(b => !b.IsEffectivelyEnabled), "Category changes were available during a run.");
        Tap(window, CategoryTabButton("Excluded"), new Point(10, 10));
        Require(workspace.ExcludedCategories && workspace.VisibleCategories.Single() == excluded,
            "Cannot browse excluded categories during a run.");
        Tap(window, CategoryTabButton("All"), new Point(10, 10));
        Require(workspace.AllCategories && workspace.VisibleCategories.Count == workspace.Categories.Count &&
            categories.FindControl<TextBox>("CategorySearchBox")!.IsEffectivelyEnabled &&
            ReferenceEquals(originalTree, workspace.TestTree) && included.Included && excluded.Excluded,
            "Browsing categories changed the active filters or test tree.");
        var options = categories.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "•••"));
        Tap(window, options, new Point(10, 10));
        var commands = window.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible &&
            m.Header is "Clear included" or "Clear excluded").ToArray();
        Require(commands.Length == 2 && commands.All(m => !m.IsEffectivelyEnabled),
            "Category menu offered to clear filters during a run.");
        options.Flyout!.Hide();
        Dispatcher.UIThread.RunJobs();
        Tap(window, categories.FindControl<Button>("RuleButton")!, new Point(10, 10));
        var ruleEditor = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.AcceptsReturn && box.IsEffectivelyVisible);
        Require(ruleEditor.IsReadOnly, "Advanced rule is editable during a run.");
        categories.FindControl<Button>("RuleButton")!.Flyout!.Hide();
        Dispatcher.UIThread.RunJobs();
        Click(runButton);
        var confirmation = window.OwnedWindows.OfType<StopRunWindow>().Single();
        Require(workspace.IsBusy && waiting.Outcome == "Running", "Stop cancelled the run before confirmation.");
        Click(confirmation.FindControl<Button>("KeepRunning")!);
        Dispatcher.UIThread.RunJobs();
        Require(!confirmation.IsVisible && workspace.IsBusy && waiting.Outcome == "Running",
            "Dismissing the stop prompt interrupted the run.");
        Click(runButton);
        confirmation = window.OwnedWindows.OfType<StopRunWindow>().Single();
        Click(confirmation.FindControl<Button>("ConfirmStop")!);
        await WaitForRun();
        Require(categories.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("mode") && b.IsEffectivelyEnabled),
            "Category editing remained disabled after the run.");
        workspace.ClearCategoryFilters();
        Require(waiting.Outcome == "Stopped" && workspace.CanRun && string.Concat(workspace.RunOutput.Select(row => row.Raw)).Contains(marker, StringComparison.Ordinal),
            $"The tool did not recover cleanly from cancellation. {workspace.Status}");
        Require(workspace.Progress is { Total: 1, Completed: 0 } &&
            workspace.Progress.Tiles.Single().Outcome == "Stopped", "Cancellation should preserve the last reported progress.");
        VerifyExportMenu(hasXml: false);
        Require(!workspace.CanExportResult && workspace.CanExportLog &&
            (await Export(xml: false)).Contains(marker, StringComparison.Ordinal), "Cancellation should preserve its partial log only.");

        workspace.Search = $"{passing}(1)";
        await RunFromTree(FindCases(workspace.TestTree).Single(), "Run checked matches");
        Require(workspace.Status == "1 completed · 0 failed",
            $"The next run after cancellation did not pass. {workspace.Status}");

        async Task RunFromTree(TestNode node, string action)
        {
            ChooseTreeAction(node, action);
            await WaitForRun();
        }

        void ChooseTreeAction(TestNode node, string action)
        {
            var point = TreeLabelPoint(node, 3);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Require(ReferenceEquals(tree.SelectedItem, node), "Right-click did not target the clicked node.");
            var item = window.GetVisualDescendants().OfType<MenuItem>().Single(item => Equals(item.Header, action));
            Require(item.ActualThemeVariant == window.ActualThemeVariant, "The context menu did not inherit the window theme.");
            var menuPoint = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(menuPoint, MouseButton.Left);
            window.MouseUp(menuPoint, MouseButton.Left);
        }

        void VerifyGroupResult(TestNode group, string outcome, string resource)
        {
            Dispatcher.UIThread.RunJobs();
            var icon = tree.GetVisualDescendants().OfType<OutcomeIcon>()
                .Single(item => ReferenceEquals(item.DataContext, group));
            Require(icon.IsVisible && icon.Outcome == outcome, $"Expected a {outcome} group icon.");
            Require(group.Duration.Length > 0 && tree.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                ReferenceEquals(label.DataContext, group) && label.IsVisible && label.Text == group.Duration),
                "Missing group duration in the test tree.");
            var labels = tree.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => ReferenceEquals(label.DataContext, group) &&
                    (label.Text == group.Name || label.Text == group.GroupCount)).ToArray();
            Require(window.TryFindResource(resource, window.ActualThemeVariant, out var brush) &&
                labels.Length == 2 && labels.All(label => Equals(label.Foreground, brush)),
                $"The group name and count should use {resource}.");
        }

        void ToggleCheck(TestNode group)
        {
            Dispatcher.UIThread.RunJobs();
            var box = tree.GetVisualDescendants().OfType<CheckBox>()
                .Single(control => ReferenceEquals(control.DataContext, group) && control.IsVisible);
            var point = box.TranslatePoint(new Point(9, 10), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        void ClickTreeRow(TestNode node, double offset = 3)
        {
            var point = TreeLabelPoint(node, offset);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        Point TreeLabelPoint(TestNode node, double offset)
        {
            Dispatcher.UIThread.RunJobs();
            var row = (ListBoxItem)tree.ContainerFromItem(node)!;
            var label = row.GetVisualDescendants().OfType<TextBlock>()
                .First(control => ReferenceEquals(control.DataContext, node) && control.Text == node.Name);
            return label.TranslatePoint(new Point(offset, label.Bounds.Height / 2), window)!.Value;
        }

        async Task WaitForRun()
        {
            while (workspace.IsBusy)
                await Task.Delay(25, timeout.Token);
        }

        void VerifyExportMenu(bool hasXml)
        {
            var export = window.FindControl<Button>("ExportRunButton")!;
            var history = window.FindControl<Button>("HistoryButton")!;
            Require(rerunButton.Bounds.X < runButton.Bounds.X && runButton.Bounds.X < history.Bounds.X &&
                history.Bounds.X < export.Bounds.X && history.Content is PathIcon && ToolTip.GetTip(history) is string,
                "Expected rerun and run before the history icon and export button.");
            Require(export.IsEnabled && export.FindAncestorOfType<TabControl>() is null,
                "Export should be available from the global toolbar.");
            Tap(window, export, new Point(12, 12));
            Require(export.Flyout!.IsOpen && window.FindControl<Button>("ExportResultButton")!.IsEnabled == hasXml &&
                window.FindControl<Button>("ExportLogButton")!.IsEnabled, "Incorrect last-run export options.");
            export.Flyout.Hide();
            Dispatcher.UIThread.RunJobs();
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    async Task<string> Export(bool xml)
    {
        using var target = new MemoryStream();
        target.SetLength(200_000);
        target.Position = 10;
        await workspace.ExportAsync(target, xml);
        var bytes = target.ToArray();
        Require(bytes.Length > 0 && bytes[0] != 0 && bytes[^1] != 0, "Export did not replace the existing output.");
        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    async Task VerifySavedSettings()
    {
        var lastPath = workspace.AssemblyPath;
        var lastLog = await Export(xml: false);
        workspace.ClearCategoryFilters();
        workspace.MatchAll = true;
        var network = workspace.Categories.Single(category => category.Name == "Network");
        var quarantined = workspace.Categories.Single(category => category.Name == "Quarantined");
        var panel = window.FindControl<CategoryPanel>("CategoriesPanel")!;
        var box = panel.FindControl<TextBox>("CategorySearchBox")!;
        var categoryList = panel.GetVisualDescendants().OfType<ListBox>().Single();
        categoryList.MaxHeight = 72;
        window.UpdateLayout();
        var scrollBar = categoryList.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
        var scrollLeft = scrollBar.TranslatePoint(default, panel)!.Value.X;
        var outHeading = panel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Out");
        var outButton = categoryList.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("mode") && Grid.GetColumn(b) == 4);
        var buttonRight = outButton.TranslatePoint(new Point(outButton.Bounds.Width, 0), panel)!.Value.X;
        var headingCenter = outHeading.TranslatePoint(new Point(outHeading.Bounds.Width / 2, 0), panel)!.Value.X;
        Require(scrollBar.Maximum > 0 && buttonRight < scrollLeft &&
            Math.Abs(buttonRight - outButton.Bounds.Width / 2 - headingCenter) <= 1,
            $"Category Out column misaligned: button right {buttonRight}, heading center {headingCenter}, scrollbar left {scrollLeft}.");
        categoryList.ClearValue(Avalonia.Layout.Layoutable.MaxHeightProperty);
        window.UpdateLayout();
        var originalTree = workspace.TestTree;
        var modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
        window.KeyPress(Key.F, modifiers, PhysicalKey.F, "f");
        window.KeyRelease(Key.F, modifiers, PhysicalKey.F, "f");
        Require(box.IsFocused, "Ctrl+Shift+F did not focus category search.");
        box.Text = "wOrK";
        Dispatcher.UIThread.RunJobs();
        Require(workspace.VisibleCategories.Single() == network && network.Highlight == "work" && network.TestCount == 3,
            "Category search should match substrings and count the entire assembly.");
        Button[] RowButtons() => panel.GetVisualDescendants().OfType<Button>()
            .Where(button => button.DataContext == network && button.IsEffectivelyVisible).ToArray();
        Tap(window, RowButtons()[0], new Point(8, 8));
        panel.FocusSearch();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Require(!workspace.HasCategorySearch && network.Favorite && workspace.VisibleCategories.First() == network &&
                ReferenceEquals(originalTree, workspace.TestTree), "Browsing categories changed the tree or lost the favorite.");
        Tap(window, RowButtons()[2], new Point(8, 8));
        Require(network.Excluded, "Exclude action failed.");
        Tap(window, RowButtons()[1], new Point(8, 8));
        quarantined.Included = true;
        quarantined.Excluded = true;
        workspace.CategoryTab = 1;
        Require(workspace.VisibleCategories.Single() == network && workspace.IncludedCount == 1, "Included tab mismatch.");
        workspace.CategoryTab = 2;
        Require(workspace.VisibleCategories.Single() == quarantined && workspace.ExcludedCount == 1, "Excluded tab mismatch.");
        workspace.CategoryTab = 0;
        Require(network.Included && !network.Excluded && quarantined.Excluded && !quarantined.Included,
            "A category should have only one active filter mode.");
        workspace.SortCategories();
        Require(workspace.VisibleCategories.Skip(1).Select(c => c.TestCount).SequenceEqual(
            workspace.Categories.Where(c => !c.Favorite).Select(c => c.TestCount).OrderDescending()),
            "Sorting by count should keep favorites first.");
        workspace.ClearCategoryMode(2);
        Require(workspace.ExcludedCount == 0 && workspace.IncludedCount == 1, "Clearing exclusions changed inclusions.");
        workspace.Categories.Single(category => category.Name == "Quarantined").Excluded = true;
        workspace.PresetName = "Workday";
        workspace.SavePreset();
        workspace.PresetName = "With exceptions";
        workspace.AdvancedRule = "cat == Network || cat == Quarantined";
        Dispatcher.UIThread.RunJobs();
        var lockedInclude = panel.GetVisualDescendants().OfType<Button>()
            .Single(b => b.DataContext is CategoryChoice { Name: "Network" } && b.Classes.Contains("included"));
        Require(!lockedInclude.IsEffectivelyEnabled &&
            window.TryFindResource("SuccessText", window.ActualThemeVariant, out var includedBrush) &&
            Equals(lockedInclude.GetVisualDescendants().OfType<PathIcon>().Single().Foreground, includedBrush),
            "A disabled category should retain its inclusion color.");
        workspace.SavePreset();
        workspace.Source.BuildRoot = "build-root";
        workspace.Source.LocalRoot = Path.GetDirectoryName(lastPath)!;
        workspace.ApplySourceMapping();

        await workspace.DiscoverAsync();
        Require(lastLog == await Export(xml: false), "Discovering tests replaced the last run export.");
        workspace.Search = "Writes";
        while (settingsStore.Load().AssemblySelections.GetValueOrDefault(lastPath)?.Search != "Writes")
            await Task.Delay(25, timeout.Token);

        workspace.AdvancedRule = "cat == Network && cat != Quarantined";
        var visibleCases = FindCases(workspace.TestTree).ToArray();
        foreach (var test in visibleCases)
            test.IsChecked = false;
        visibleCases[^1].IsChecked = true;
        var checkedName = visibleCases[^1].Name;

        var tabs = window.FindControl<TabControl>("DetailsTabs")!;
        tabs.SelectedIndex = 0;
        window.Width = 1130;
        window.Height = 715;
        Dispatcher.UIThread.RunJobs();
        var originalPanels = PanelMeasurements(window);
        var sourceToolbar = window.FindControl<Grid>("SourceToolbar")!;
        var sourceViewport = window.FindControl<Border>("SourceViewport")!;
        var toolbarHeight = sourceToolbar.Bounds.Height;
        var viewportHeight = sourceViewport.Bounds.Height;
        DragSplitter("WorkspaceSplitter", new Vector(80, 0));
        DragSplitter("ExplorerSplitter", new Vector(0, -60));
        DragSplitter("DetailSplitter", new Vector(0, -80));
        var expectedPanels = PanelMeasurements(window);
        Require(expectedPanels.Explorer > originalPanels.Explorer + 60 &&
            expectedPanels.Tests < originalPanels.Tests - 40 && expectedPanels.Details < originalPanels.Details - 60,
            "Dragging the splitters did not resize their panels.");
        Require(Math.Abs(toolbarHeight - sourceToolbar.Bounds.Height) <= 1 && sourceViewport.Bounds.Height > viewportHeight + 60,
            "Dragging the right splitter did not grow the source preview while leaving its toolbar at the same height.");
        var expectedSize = window.ClientSize;
        tabs.SelectedIndex = 1;
        window.Close();

        var restored = new Workspace(settingsStore);
        var restoredWindow = new MainWindow(restored, null);
        restoredWindow.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Require(expectedSize == restoredWindow.ClientSize, $"Window size was not restored: {restoredWindow.ClientSize}.");
            RequirePanelRatios(restoredWindow);
            Require(restoredWindow.ActualThemeVariant == ThemeVariant.Light &&
                Equals(restoredWindow.FindControl<ComboBox>("ColorThemePicker")?.SelectedItem, "Light"),
                "The chosen color theme was not restored on startup.");
            while (restored.IsBusy)
                await Task.Delay(25, timeout.Token);
            Require(restored.LoadedAssemblyPath == lastPath && restored.CanRun && restored.CanRunCheckedMatches,
                $"Startup did not restore the last assembly and selected tests. {restored.Status}");
            Require(restored.AssemblyPath == lastPath && restored.RecentAssemblies.Count == args.Length,
                "Recent assemblies were not restored.");
            Require(restored.Source.BuildRoot == "build-root" && restored.Source.LocalRoot == workspace.Source.LocalRoot,
                "Source path mapping was not restored.");
            RequireSelection();
            Require(!restored.ShowPreviousBuildBanner && restored.Progress is { Completed: 1, Passed: 1 } && restored.CanExportResult &&
                restored.CanExportLog && restored.RunOutput.Count > 0, $"Last run not restored. {restored.Status}");
            using var restoredLog = new MemoryStream();
            await restored.ExportAsync(restoredLog, xml: false);
            Require(Encoding.UTF8.GetString(restoredLog.ToArray()) == lastLog, "Restored log export changed.");

            Require(MainWindow.FormatRecentFileName(@"D:\Dev\branches\v26\IPWorksAuth\tests\cppbin\Debug64\tests.exe") ==
                    "tests.exe (IPWorksAuth)" &&
                MainWindow.FormatRecentFileName("IPWorksVoIP/Tests/CppBin/Release/Tests.exe") == "Tests.exe (IPWorksVoIP)" &&
                MainWindow.FormatRecentFileName(@"D:\Other\bin\Debug64\tests.exe") == "tests.exe" &&
                MainWindow.FormatRecentFileName(@"D:\Product\tests\cppbin\Debug64\Other.dll") == "Other.dll",
                "Recent should identify the product only for matching C++ test executables.");
            var recentPicker = restoredWindow.FindControl<ComboBox>("RecentAssemblyPicker") ??
                throw new InvalidOperationException("Could not find the recent assembly picker.");
            var recentButton = recentPicker.FindAncestorOfType<Grid>()!;
            Tap(restoredWindow, recentButton, new Point(13, 13));
            Require(recentPicker.IsDropDownOpen, "Clicking the Recent icon did not open the list.");
            Dispatcher.UIThread.RunJobs();
            var recentItem = (ComboBoxItem)recentPicker.ContainerFromIndex(0)!;
            var popupBorder = recentItem.FindAncestorOfType<Border>()!;
            var offset = popupBorder.TranslatePoint(default, recentButton)!.Value.X;
            Require(Math.Abs(offset) <= 1, $"Recent popup was offset by {offset} from its button.");
            Require(recentItem.Bounds.Width is > 0 and <= 540, $"Recent item is too wide: {recentItem.Bounds.Width}.");
            var labels = recentItem.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var pathLabel = labels.Single(t => t.Text == lastPath);
            Require(labels.Any(t => t.Text == Path.GetFileName(lastPath) && t.FontWeight == FontWeight.Bold &&
                    t.TextWrapping == TextWrapping.NoWrap) &&
                pathLabel.TextWrapping == TextWrapping.NoWrap && pathLabel.TextTrimming == TextTrimming.CharacterEllipsis &&
                Equals(ToolTip.GetTip(pathLabel.FindAncestorOfType<Grid>()!), lastPath),
                "Recent assemblies should fit on one line and show the full path on hover.");
            recentPicker.IsDropDownOpen = false;
            if (args.Length == 2)
            {
                var otherPath = restored.RecentAssemblies.Single(path => path != lastPath);
                recentPicker.SelectedItem = otherPath;
                while (restored.IsBusy)
                    await Task.Delay(25, timeout.Token);
                Require(restored.LoadedAssemblyPath == otherPath && restored.Search != "Writes" &&
                    restored.VisibleCategories.First() is { Name: "Network", Favorite: true },
                    $"Changing assemblies should share favorites but restore independent filters. {restored.Status}");
                restored.ToggleFavorite(restored.VisibleCategories.First());
                Require(!settingsStore.Load().FavoriteCategories.Contains("Network"), "Removing a star was not saved globally.");
                Require(restored.Progress is { Completed: 1, Passed: 1 } &&
                    restored.Progress.Tiles.Single().FullName.Contains("WritesAllOutput"),
                    "Switching assemblies did not restore the other assembly's result.");
                restored.SelectRunTile(restored.Progress.Tiles.Single());
                var output = string.Concat((restored.SelectedOutput ?? []).Select(row => row.Raw));
                Require(output.Contains("console-1") && output.Contains("trace-1") && !output.Contains("legacy-"),
                    "Per-test output did not follow the restored test.");
                recentPicker.SelectedItem = lastPath;
                while (restored.IsBusy)
                    await Task.Delay(25, timeout.Token);
                Require(restored.LoadedAssemblyPath == lastPath, restored.Status);
                var sharedCategory = restored.Categories.Single(c => c.Name == "Network");
                Require(!sharedCategory.Favorite, "Switching back restored a removed favorite.");
                restored.ToggleFavorite(sharedCategory);
                Require(restored.Progress.Tiles.Single().FullName.Contains("WritesOutput"),
                    "Switching back restored results from the wrong assembly.");
                RequireSelection();
            }

            restored.Search = "";
            restored.SelectedPreset = restored.Presets.Single(preset => preset.Name == "Workday");
            restored.ApplyPreset();
            Require(restored.MatchAll && restored.AdvancedRule.Length == 0 && FindCases(restored.TestTree).Count() == 2 &&
                restored.Categories.Single(category => category.Name == "Network").Mode == 1 &&
                restored.Categories.Single(category => category.Name == "Quarantined").Mode == 2,
                "The saved category preset was not applied.");
            restored.SelectedPreset = restored.Presets.Single(preset => preset.Name == "With exceptions");
            restored.ApplyPreset();
            Require(FindCases(restored.TestTree).Count() == 3, "The advanced preset did not preserve its rule.");
            restored.PresetName = "WORKDAY";
            restored.SavePreset();
            Require(restored.Presets.Count == 2 && restored.SelectedPreset?.Name == "WORKDAY",
                "Saving an existing preset name created a duplicate.");
            restoredWindow.Width = 1180;
            restoredWindow.Height = 760;
            Dispatcher.UIThread.RunJobs();
            RequirePanelRatios(restoredWindow);
            expectedSize = restoredWindow.ClientSize;
            restoredWindow.WindowState = WindowState.Maximized;
        }
        finally
        {
            restoredWindow.Close();
        }

        var maximizedWindow = new MainWindow(new Workspace(settingsStore), null);
        maximizedWindow.Show();
        try
        {
            Require(maximizedWindow.WindowState == WindowState.Maximized, "The maximized state was not restored.");
            maximizedWindow.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Require(maximizedWindow.ClientSize == expectedSize, "Maximizing the window discarded its normal size.");
            while (maximizedWindow.DataContext is Workspace { IsBusy: true })
                await Task.Delay(25, timeout.Token);
        }
        finally
        {
            maximizedWindow.Close();
        }

        void RequireSelection()
        {
            Require(restored.Search == "Writes" && restored.MatchAll &&
                restored.VisibleCategories.First() is { Name: "Network", Favorite: true } &&
                restored.AdvancedRule == "cat == Network && cat != Quarantined" &&
                restored.Categories.Single(category => category.Name == "Network").Mode == 1 &&
                restored.Categories.Single(category => category.Name == "Quarantined").Mode == 2,
                "The assembly's last search and category filters were not restored.");
            Require(FindCases(restored.TestTree).Where(test => test.IsChecked).Select(test => test.Name)
                .SequenceEqual([checkedName]), "The assembly's checked tests were not restored.");
        }

        void DragSplitter(string name, Vector offset)
        {
            var splitter = window.FindControl<GridSplitter>(name)!;
            var point = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            // Start just outside the visible gap to exercise the extended drag target.
            point += offset.X == 0 ? new Vector(0, 3) : new Vector(3, 0);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseMove(point + offset, RawInputModifiers.LeftMouseButton);
            window.MouseUp(point + offset, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        void RequirePanelRatios(MainWindow target)
        {
            var actual = PanelMeasurements(target);
            Require(Math.Abs(actual.Explorer / actual.Width - expectedPanels.Explorer / expectedPanels.Width) < 0.004 &&
                Math.Abs(actual.Tests / actual.LeftHeight - expectedPanels.Tests / expectedPanels.LeftHeight) < 0.004 &&
                Math.Abs(actual.Details / actual.RightHeight - expectedPanels.Details / expectedPanels.RightHeight) < 0.004,
                $"Panel proportions changed from {expectedPanels} to {actual}.");
        }

        static (double Explorer, double Width, double Tests, double LeftHeight, double Details, double RightHeight)
            PanelMeasurements(MainWindow target)
        {
            var columns = target.FindControl<Grid>("WorkspacePanels")!.ColumnDefinitions;
            var explorer = target.FindControl<Grid>("ExplorerPanels")!.RowDefinitions;
            var details = target.FindControl<Grid>("DetailPanels")!.RowDefinitions;
            return (columns[0].ActualWidth, columns[0].ActualWidth + columns[2].ActualWidth,
                explorer[0].ActualHeight, explorer[0].ActualHeight + explorer[2].ActualHeight,
                details[1].ActualHeight, details[1].ActualHeight + details[3].ActualHeight);
        }
    }
}, timeout.Token).WaitAsync(timeout.Token);

Console.WriteLine("Desktop checks passed.");

static IEnumerable<TestNode> FindCases(IEnumerable<TestNode> nodes) =>
    nodes.SelectMany(node => node.IsTest ? [node] : FindCases(node.Children));

static void Tap(Window window, Control target, Point position)
{
    Dispatcher.UIThread.RunJobs();
    var point = target.TranslatePoint(position, window)!.Value;
    window.MouseMove(point);
    window.MouseDown(point, MouseButton.Left);
    window.MouseUp(point, MouseButton.Left);
    Dispatcher.UIThread.RunJobs();
}

static void VerifyHeatmap(Window window, Workspace workspace)
{
    var progress = workspace.Progress;
    progress.Start(Enumerable.Range(1, 15329).Select(i => $"Test.{i}"));
    Dispatcher.UIThread.RunJobs();
    var strip = window.FindControl<RunSurface>("TestRunProgress")!;
    Require(progress.Groups.Count is > 1 and < 150 && progress.Groups.Sum(group => group.Count) == 15329,
        "The full run should fit in a single overview.");
    Tap(window, strip, new Point(5, 5));
    var map = window.FindControl<RunSurface>("Heatmap")!;
    Require(map.IsEffectivelyVisible && map.Bounds.Height > 0, "Clicking a group did not open the heatmap.");
    progress.TestFinished("Test.2", XElement.Parse("<test-case result='Failed'/>"), "42 ms");
    Dispatcher.UIThread.RunJobs();
    var failed = window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("RangeFailed")!;
    Require(failed.Content?.ToString() == "1 failed", "Open heatmap did not update.");
    Tap(window, failed, new Point(10, 10));
    Require(map.HighlightFailures, "The failure highlight did not toggle.");
    Tap(window, map, new Point(30, 10));
    Require(workspace.SelectedTitle == "Test.2" && workspace.SelectedDuration == "42 ms",
        "The heatmap did not select the clicked test.");
    Require(strip.SelectedCell == 0 && map.SelectedCell == 1, "Heatmap selection did not persist on the overview.");
    Tap(window, strip, new Point(5, 5));
    var scroll = window.FindControl<ScrollViewer>("HeatmapScroll")!;
    scroll.ScrollToEnd();
    Dispatcher.UIThread.RunJobs();
    Require(scroll.Offset.Y > 0, "Large heatmap did not scroll.");
    var last = progress.Groups[0].Count - 1;
    Tap(window, map, new Point(last % 16 * 20 + 10, map.Bounds.Height - 10));
    Require(workspace.SelectedTitle == $"Test.{last + 1}", "Wrong case after scrolling the heatmap.");
    Tap(window, strip, new Point(5, 5));
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Dispatcher.UIThread.RunJobs();
    Require(!Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(strip)!.IsOpen, "Escape left the heatmap open.");
    var point = strip.TranslatePoint(new Point(10, 10), window)!.Value;
    window.MouseMove(point);
    window.MouseDown(point, MouseButton.Right);
    window.MouseUp(point, MouseButton.Right);
    Dispatcher.UIThread.RunJobs();
    var menu = strip.FindAncestorOfType<Border>()!.ContextMenu!;
    Require(menu.IsOpen, "Right-click did not open the progress filter.");
    Tap(window, (MenuItem)menu.Items[0]!, new Point(20, 10));
    Require(progress.FailuresOnly && progress.DisplayTiles.Single().FullName == "Test.2" &&
        progress.Total == 15329 && progress.Completed == 1, "Failure filter changed run totals or lost the failed test.");
    progress.TestFinished("Test.1", XElement.Parse("<test-case result='Passed'/>"), "20 ms");
    progress.TestFinished("Test.7", XElement.Parse("<test-case result='Failed'/>"), "30 ms");
    progress.TestFinished("Test.7", XElement.Parse("<test-case result='Failed'/>"), "30 ms");
    Dispatcher.UIThread.RunJobs();
    Require(progress.Groups.Count == 2 && progress.Completed == 3, "Live failure filter counted a duplicate or passed result.");
    Tap(window, strip, new Point(strip.Bounds.Width - 5, 5));
    Require(workspace.SelectedTitle == "Test.7", "Filtered tile opened the wrong test.");
    Require(strip.SelectedCell == 1, "The failure-only selection used the unfiltered index.");
    progress.TestFinished("Test.7", XElement.Parse("<test-case result='Passed'/>"), "30 ms");
    progress.TestFinished("Test.2", XElement.Parse("<test-case result='Passed'/>"), "42 ms");
    Require(progress.NoResults && progress.Groups.Count == 0, "Corrected results left stale failures.");
    var failure = XElement.Parse("<test-case result='Failed'/>");
    for (var i = 0; i < 300; i++)
        progress.TestFinished($"Test.{1000 + i * 2}", failure, "18 ms");
    Dispatcher.UIThread.RunJobs();
    Require(progress.Groups.All(g => g.Count > 1 && g.Failed == g.Count), "Filtered groups included non-failures.");
    Tap(window, strip, new Point(5, 5));
    Tap(window, map, new Point(30, 10));
    Require(workspace.SelectedTitle == "Test.1002", "Filtered heatmap lost the original case mapping.");
    Tap(window, window.FindControl<Button>("ClearProgressFilter")!, new Point(10, 10));
    Require(!progress.FailuresOnly && progress.DisplayTiles.Count == 15329, "Could not return to the full overview.");
    progress.Filter = OutcomeFilter.Skipped;
    progress.TestFinished("Test.3", XElement.Parse("<test-case result='Skipped'/>"), "");
    Require(progress.DisplayTiles.Single().FullName == "Test.3", "Missing skipped result.");
    progress.TestFinished("Test.3", XElement.Parse("<test-case result='Skipped' label='Ignored'/>"), "");
    Require(progress.NoResults, "A corrected ignored result remained in Skipped.");
    progress.Filter = OutcomeFilter.Ignored;
    Require(progress.Groups.Single().Skipped == 1, "Ignored group count mismatch.");
    progress.Filter = OutcomeFilter.Other;
    progress.TestFinished("Test.4", XElement.Parse("<test-case result='Inconclusive'/>"), "");
    Require(progress.Groups.Single().Other == 1, "Other included unfinished tests.");
    progress.Filter = OutcomeFilter.All;
    progress.Clear();
}

static void VerifyLogStorage()
{
    string? path;
    using (var storage = new LogStorage())
    {
        var rows = new LogRows(storage);
        var start = new string('a', 255) + "😀\r";
        rows.Append(start);
        rows.Publish();
        var end = "\n\n" + new string('文', 600_000) + "end";
        rows.Append(end);
        rows.Publish();
        Require(string.Concat(rows.Rows.Select(row => row.Raw)) == start + end &&
            !rows.Rows.Any(row => row.Raw.Length > 0 && char.IsLowSurrogate(row.Raw[0])),
            "A split write damaged Unicode or line endings.");
        path = storage.FilePath;
        Require(path is not null && File.Exists(path), "Expected a temporary log file.");
    }
    Require(!File.Exists(path), "Closing the log did not clean up its temporary file.");
}

static void VerifyRunDifferences()
{
    static RunResult Test(string name, string outcome) => new(name, outcome, "");
    var rows = RunDifference.Compare(
        [Test("a", "Passed"), Test("b", "Failed"), Test("c", "Failed"), Test("d", "Passed"),
         Test("e", "Failed"), Test("f", "Failed"), Test("dup", "Failed"), Test("dup", "Passed")],
        [Test("b", "Passed"), Test("a", "Failed"), Test("c", "Failed"), Test("d", "Passed"),
         Test("e", "Stopped"), Test("g", "Failed"), Test("dup", "Passed")]);
    Require(rows[0].Change == "Regression" && rows[1].Change == "Fixed" &&
        rows.Single(r => r.FullName == "c").Change == "Still failed" &&
        rows.Single(r => r.FullName == "d").Change == "Unchanged" &&
        rows.Single(r => r.FullName == "e").Change == "Changed" &&
        rows.Single(r => r.FullName == "f").Change == "Only in A" &&
        rows.Single(r => r.FullName == "g").Change == "Only in B" &&
        rows.Count(r => r.Change == "Ambiguous") == 3, "Run comparison classified results incorrectly.");
    static RunResult Timed(decimal seconds) => new("Timed", "Passed", "", seconds);
    var slow = new RunDifference("Timed", Timed(2), Timed(3.5m), "Unchanged");
    var threshold = new SlowdownThreshold();
    Require(slow.DeltaSeconds == 1.5m && slow.DeltaPercent == 75 && threshold.Matches(slow) &&
        !threshold.Matches(slow with { After = Timed(3) }) &&
        !threshold.Matches(slow with { Before = Timed(0.1m), After = Timed(0.3m) }) &&
        !threshold.Matches(slow with { Before = Timed(10), After = Timed(12) }) &&
        (slow with { Before = Timed(0) }).DeltaPercent == null && (slow with { After = null }).DeltaSeconds == null,
        "Duration comparison ignored a threshold or divided by zero.");
    var fast = slow with { Before = Timed(10), After = Timed(6) };
    var missing = slow with { After = null };
    var sample = new[] { missing, fast, slow };
    Require(RunDifference.Sort(sample, "Largest increase").SequenceEqual([slow, fast, missing]) &&
        RunDifference.Sort(sample, "Smallest % first").SequenceEqual([fast, slow, missing]) &&
        (slow with { Slower = true }).Matches("Slowdowns") && !slow.Matches("Differences") &&
        rows.Count(r => r.Matches("Changed outcomes")) == 3, "Comparison sorting or filtering lost its scope.");
    var failure = new RunResult("x", "Failed", "", 1, "First", "one\ntwo");
    var changed = RunDifference.Compare([failure], [failure with { Message = "Second", Stack = "one\nextra\ntwo" }]).Single();
    var aligned = FailureLine.Align(failure.Stack, changed.After!.Stack).ToArray();
    Require(changed.Matches("New reason") && changed.Matches("New stack") && changed.Matches("Still failed") &&
        changed.Matches("Differences") &&
        aligned is [{ Changed: false }, { Before: "", After: "extra", Changed: true }, { Changed: false }],
        "A new error or inserted frame was not aligned correctly.");
}

static void VerifySkippedGroups()
{
    var root = new TestNode("Root");
    var group = new TestNode("Fixture", parent: root);
    Require(!root.AllSkipped, "An empty group was marked skipped.");
    root.AddCase(false);
    root.AddCase(false);
    group.AddCase(false);
    var first = new TestNode("A", new TestCase("A", "Fixture.A", [], []), parent: group);
    var second = new TestNode("B", new TestCase("B", "B", [], []), parent: root);
    first.Outcome = "Skipped";
    Require(group is { Outcome: "Skipped", ShowOutcomeIcon: true } && !root.ShowOutcomeIcon,
        "An unrun sibling should prevent the root from being skipped.");
    second.Outcome = "Skipped";
    Require(root is { Outcome: "Skipped", ShowOutcomeIcon: true }, "Nested skips did not reach the root.");
    first.Outcome = "Passed";
    Require(root.Outcome == "" && !root.ShowOutcomeIcon, "Mixed results retained the skipped state.");
    first.Outcome = "Failed";
    Require(root.Outcome == "Failed", "A failure was hidden by a skipped sibling.");
    first.Outcome = "Skipped";
    Require(root.AllSkipped, "Corrected results did not restore the skipped state.");
}

static void VerifyProgressGroups()
{
    var progress = new RunProgress();
    foreach (var (milliseconds, expected) in new[]
    {
        (5_600, $"{5.6:0.0} s"), (59_999, $"{59.9:0.0} s"), (60_000, "1m 00s"),
        (1_005_000, "16m 45s"), (3_600_000, "1h 00m 00s"), (90_125_000, "25h 02m 05s")
    })
    {
        progress.Restore([], TimeSpan.FromMilliseconds(milliseconds));
        Require(progress.Summary.EndsWith(" · " + expected, StringComparison.Ordinal),
            $"Incorrect elapsed time for {milliseconds} ms: {progress.Summary}");
    }
    var discovered = Enumerable.Range(1, 27).Select(index => new XElement("test-case",
        new XAttribute("id", index), new XAttribute("name", $"Case {index}"), new XAttribute("fullname", "Same.Name"))).ToArray();
    progress.Start(Enumerable.Repeat("Same.Name", discovered.Length));
    progress.SetDiscoveredCases(discovered);
    progress.TestFinished("Same.Name", Result(26, "Passed"), "5 ms");
    progress.FitWidth(140);
    progress.TestFinished("Same.Name", Result(13, "Failed"), "9 ms");
    progress.TestFinished("Same.Name", Result(13, "Failed"), "9 ms");
    Require(progress.Groups.Count == 10 && progress.Completed == 2 && progress.Groups[^1].Passed == 1 &&
        progress.Groups.Sum(group => group.Failed) == 1 && progress.Tiles[13].Outcome == "Failed",
        "Duplicate names or repeated results changed group counts.");
    progress.FitWidth(14);
    Require(progress.Groups.Single() is { Failed: 1, Passed: 1, Filled: 2 } &&
        Equals(progress.Groups[0].Fill, RunTile.ColorFor("Failed")), "Failed test was lost during aggregation.");
    progress.TestFinished("Same.Name", Result(13, "Skipped"), "9 ms");
    Require(progress.Groups[0] is { Failed: 0, Skipped: 1 } && progress.Completed == 2,
        "A corrected result was counted twice.");
    progress.FitWidth(600);
    Require(progress.Groups.Count == 27 && progress.Groups[13].Skipped == 1, "Resize lost a test.");
    progress.Start(Enumerable.Range(0, 100000).Select(i => $"Case.{i}"));
    progress.TestFinished("Case.99999", XElement.Parse("<test-case result='Failed'/>"), "1 ms");
    Require(progress.Groups[^1].Failed == 1 && progress.Groups.Sum(group => group.Count) == 100000,
        "A large run lost its last case.");
    progress.TestStarted("Case.0", new XElement("start-test"));
    progress.Finish("Stopped");
    Require(progress.Groups[0] is { Running: 0, Other: 1 } && progress.Tiles[1].Outcome == "Not run" &&
        progress.Completed == 1 && progress.Groups[^1].Failed == 1, "Stopping a large run changed its results.");

    XElement Result(int index, string outcome)
    {
        var result = new XElement(discovered[index]);
        result.SetAttributeValue("result", outcome);
        return result;
    }
}

static async Task VerifyUpdate(string baselinePath, string feedPath)
{
    var root = Directory.CreateTempSubdirectory("mynunit-updates-");
    try
    {
        var cache = root.CreateSubdirectory("packages");
        var feed = root.CreateSubdirectory("feed");
        var previous = VelopackAsset.FromNupkgNoChecksum(baselinePath);
        File.Copy(baselinePath, Path.Combine(cache.FullName, Path.GetFileName(baselinePath)));
        var updater = Path.Combine(root.FullName, "Update.exe");
        using (var package = ZipFile.OpenRead(baselinePath))
            package.GetEntry("lib/app/Squirrel.exe")!.ExtractToFile(updater);

        // Omit the full package so silent fallback cannot mask a broken delta.
        foreach (var file in new DirectoryInfo(feedPath).GetFiles()
            .Where(f => f.Name == "releases.win.json" || f.Name.EndsWith("-delta.nupkg")))
            file.CopyTo(Path.Combine(feed.FullName, file.Name));
        var locator = new TestVelopackLocator(previous.PackageId, previous.Version.ToString(), cache.FullName,
            root.FullName, root.FullName, updater, "win", localPackage: previous);
        var manager = new UpdateManager(new SimpleFileSource(feed), locator: locator);
        var updates = new AppUpdates(manager);
        await updates.CheckAsync(automatic: true);
        Require(updates.Available && !updates.Ready, $"Update discovery failed. {updates.Label} {updates.Hint}");
        await updates.DownloadAsync();
        Require(updates.Ready && !updates.CanAct(testing: true) && updates.CanAct(testing: false),
            $"Update staging or restart guard failed. {updates.Label} {updates.Hint}");
        var next = VelopackAsset.FromNupkgNoChecksum(cache.GetFiles("*-full.nupkg")
            .Single(f => f.Name != Path.GetFileName(baselinePath)).FullName);
        var restarted = new TestVelopackLocator(previous.PackageId, previous.Version.ToString(), cache.FullName,
            root.FullName, root.FullName, updater, "win", localPackage: next);
        var resumed = new AppUpdates(new UpdateManager(new SimpleFileSource(feed), locator: restarted));
        await resumed.CheckAsync(automatic: true);
        Require(resumed.Ready, "A downloaded update was lost after restart.");
        using var actual = ZipFile.OpenRead(Path.Combine(cache.FullName, next.FileName));
        using var expected = ZipFile.OpenRead(Path.Combine(feedPath, next.FileName));
        foreach (var entry in expected.Entries.Where(e => e.FullName.StartsWith("lib/app/")))
        {
            var staged = actual.GetEntry(entry.FullName);
            Require(staged != null && staged.Length == entry.Length && staged.Crc32 == entry.Crc32,
                $"Staged file mismatch: {entry.FullName}");
        }
        Console.WriteLine($"Verified delta update {previous.Version} -> {next.Version} and restart guard.");
    }
    finally
    {
        root.Delete(recursive: true);
    }
}

static void Require(bool success, string message)
{
    if (!success)
        throw new InvalidOperationException(message);
}

public static class SmokeAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { OverlayPopups = true });
}
