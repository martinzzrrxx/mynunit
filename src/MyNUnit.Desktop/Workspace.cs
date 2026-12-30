using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Collections;
using Avalonia.Styling;
using Avalonia.Threading;

namespace MyNUnit.Desktop;

internal sealed partial class Workspace : Bindable
{
    private static readonly StringComparer AssemblyPaths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly HashSet<string> checkedTests = new(StringComparer.Ordinal);
    private readonly HashSet<string> checkedGroups = new(StringComparer.Ordinal);
    private Dictionary<string, bool> groupExpansion = [];
    private Dictionary<string, bool> searchExpansion = [];
    private Dictionary<string, XElement> results = new(StringComparer.Ordinal);
    private Dictionary<string, LogRows> testOutput = new(StringComparer.Ordinal);
    private Dictionary<string, RunnerErrorCode> failureCodes = new(StringComparer.Ordinal);
    private readonly RunHistory history;
    private bool savingRun;
    private readonly Dictionary<string, string> startedTests = new(StringComparer.Ordinal);
    private Dictionary<string, TestNode> visibleTests = new(StringComparer.Ordinal);
    private readonly object outputLock = new();
    private LogStorage storage = new();
    private LogRows runLog;
    private LogRows? selectedOutput;
    private readonly DispatcherTimer refreshTimer;
    private readonly SettingsStore settingsStore;
    private readonly Dictionary<string, int> categoryModes = new(StringComparer.Ordinal);
    private RunArtifacts? lastRun;
    private Dictionary<string, AssemblySelection> savedSelections = new(AssemblyPaths);
    private DateTime? selectionSaveDue;
    private string[] recentAssemblies = [];
    private CategoryPreset[] presets = [];
    private CategoryPreset? selectedPreset;
    private string presetName = "";
    private TestCase[] catalog = [];
    private Dictionary<string, string> originalNames = new(StringComparer.Ordinal);
    internal string DisplayName(string key) => originalNames.GetValueOrDefault(key, key);
    private TestCase[] matches = [];
    private string? loadedAssembly;
    private AssemblyMonitor? assemblyMonitor;
    private CancellationTokenSource? operation;
    private string assemblyPath = "";
    private string colorTheme = "System";
    private string search = "";
    private bool matchAll;
    private string advancedRule = "";
    private TestNode? selectedNode;
    private TestNode? outsideFilter;
    private bool outcomeFilterDirty;
    private string? hiddenSelection;
    public bool NoMatchingResults => (Progress.IsFiltered || HasComparisonFilter) && matches.Length == 0 && outsideFilter is null;
    private string status = "Open a test assembly to discover its tests.";
    private string filterError = "";
    private bool showPreviousBuildBanner;
    public bool ShowPreviousBuildBanner
    {
        get => showPreviousBuildBanner;
        private set => Set(ref showPreviousBuildBanner, value);
    }

    public void DismissPreviousBuildBanner() => ShowPreviousBuildBanner = false;

    public Workspace(SettingsStore? settingsStore = null)
    {
        runLog = new LogRows(storage);
        this.settingsStore = settingsStore ?? SettingsStore.ForCurrentUser();
        history = new RunHistory(this.settingsStore.HistoryDirectory);
        try
        {
            var settings = this.settingsStore.Load();
            favorites.UnionWith(settings.FavoriteCategories);
            Slowdown = settings.Slowdown;
            recentAssemblies = settings.RecentAssemblies;
            savedSelections = new(settings.AssemblySelections, AssemblyPaths);
            presets = settings.Presets;
            assemblyPath = recentAssemblies.FirstOrDefault() ?? "";
            Source.BuildRoot = settings.BuildRoot;
            Source.LocalRoot = settings.LocalRoot;
            WindowLayout = settings.WindowLayout;
            if (ColorThemes.Contains(settings.ColorTheme))
                colorTheme = settings.ColorTheme;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Status = $"Could not read settings. {exception.Message}";
        }
        Usage.Sample();
        Progress.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(RunProgress.Filter) && !IsDiscovering)
                RefreshOutcomeFilter();
        };
        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        refreshTimer.Tick += async (_, _) =>
        {
            RefreshLog();
            Progress.Tick();
            if (outcomeFilterDirty)
                RefreshOutcomeFilter();
            Usage.Sample();
            if (loadedAssembly is not null && selectionSaveDue <= DateTime.UtcNow)
                SaveSelection();
            if (assemblyMonitor is { } monitor)
            {
                var changed = monitor.Changed;
                await monitor.CheckAsync();
                if (assemblyMonitor == monitor && changed != monitor.Changed)
                    Notify(nameof(ShowAssemblyChange));
            }
        };
        refreshTimer.Start();
    }

    public string AssemblyPath
    {
        get => assemblyPath;
        set
        {
            if (Set(ref assemblyPath, value))
            {
                Notify(nameof(AssemblyFileName));
                RefreshControls();
            }
        }
    }
    public string AssemblyFileName => Path.GetFileName(AssemblyPath.Trim().Trim('"'));
    public WindowLayout? WindowLayout { get; private set; }
    public IReadOnlyList<string> ColorThemes { get; } = ["System", "Light", "Dark"];
    public string ColorTheme
    {
        get => colorTheme;
        set
        {
            if (!ColorThemes.Contains(value) || !Set(ref colorTheme, value))
                return;

            Notify(nameof(ColorThemeVariant));
            SaveSettings(settings => settings with { ColorTheme = value });
        }
    }
    public ThemeVariant ColorThemeVariant => ColorTheme switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
    public string WindowTitle => loadedAssembly is null ? "MyNUnit" : $"MyNUnit   /   {LoadedAssemblyName}";
    public string LoadedAssemblyName => Path.GetFileName(loadedAssembly) ?? "";
    public string RunnerRuntime { get; private set; } = "";
    public string RunnerRuntimeHint { get; private set; } = "";

    internal static string FormatRunnerRuntime(string runtime)
    {
        const string prefix = ".NET Framework ";
        return runtime.StartsWith(prefix, StringComparison.Ordinal) &&
            Version.TryParse(runtime.AsSpan(prefix.Length), out var version)
            ? prefix + version.ToString(2) : runtime;
    }

    public string? LoadedAssemblyPath => loadedAssembly;
    public bool ShowAssemblyChange => CanEdit && assemblyMonitor?.Changed == true;

    public string Search
    {
        get => search;
        set
        {
            if (!Set(ref search, value))
                return;
            searchExpansion.Clear();
            UpdateFilterSelection();
        }
    }
    public bool MatchAll { get => matchAll; set { if (Set(ref matchAll, value)) UpdateFilterSelection(); } }
    public string AdvancedRule { get => advancedRule; set { if (Set(ref advancedRule, value)) UpdateFilterSelection(); } }
    public bool HasAdvancedRule => !string.IsNullOrWhiteSpace(AdvancedRule);
    public IReadOnlyList<string> RecentAssemblies => recentAssemblies;
    public IReadOnlyList<CategoryPreset> Presets => presets;
    public string PresetName { get => presetName; set => Set(ref presetName, value); }
    public CategoryPreset? SelectedPreset
    {
        get => selectedPreset;
        set
        {
            if (!Set(ref selectedPreset, value))
                return;
            if (value is not null)
                PresetName = value.Name;
            Notify(nameof(CanApplyPreset));
        }
    }
    public bool CanApplyPreset => SelectedPreset is not null && CanEdit;
    public IReadOnlyList<CategoryChoice> Categories { get; private set; } = [];
    public SourcePreview Source { get; } = new();
    public IReadOnlyList<TestNode> TestTree { get; private set; } = [];
    public AvaloniaList<TestNode> ExplorerRows { get; private set; } = [];

    // Flatten expanded branches so the viewport can recycle rows across group boundaries.
    private static IEnumerable<TestNode> ExpandedRows(IEnumerable<TestNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node.IsExpanded)
                foreach (var child in ExpandedRows(node.Children))
                    yield return child;
        }
    }

    public void ToggleGroup(TestNode group) => ToggleGroup(group, remember: true);

    private void ToggleGroup(TestNode group, bool remember)
    {
        var index = ExplorerRows.IndexOf(group);
        if (index < 0 || group.IsTest)
            return;
        group.IsExpanded = !group.IsExpanded;
        if (remember && !Progress.IsFiltered && !HasComparisonFilter && group.Group is { } suite)
        {
            var expansion = string.IsNullOrWhiteSpace(Search) ? groupExpansion : searchExpansion;
            expansion[suite.Path] = group.IsExpanded;
            ScheduleSelectionSave();
        }
        var start = index + 1;
        if (group.IsExpanded)
            ExplorerRows.InsertRange(start, ExpandedRows(group.Children).ToArray());
        else
        {
            var end = start;
            while (end < ExplorerRows.Count && ExplorerRows[end].Depth > group.Depth)
                end++;
            ExplorerRows.RemoveRange(start, end - start);
        }
    }
    public string Counts
    {
        get
        {
            var count = matches.Length == catalog.Length ? $"{matches.Length:N0} tests" : $"{matches.Length:N0} of {catalog.Length:N0}";
            var checkedCount = matches.Count(test => checkedTests.Contains(test.FullName));
            return checkedCount == 0 ? count : $"{count} · {checkedCount:N0} checked";
        }
    }
    public bool IsBusy => operation is not null || savingRun;
    public bool IsDiscovering { get; private set; }
    public bool CanEdit => !IsBusy;
    public bool CanRun => !IsBusy && loadedAssembly == AssemblyPath && matches.Length > 0;
    public bool CanRunOrStop => operation != null || CanRun;
    public string RunOrStopLabel => savingRun ? "Saving the last run" : IsBusy ? "Stop the active run or discovery" :
        CanRunCheckedMatches ? "Run checked tests matching the current filters" : "Run all tests matching the current filters";
    public bool CanRunCheckedMatches => CanRun && matches.Any(test => checkedTests.Contains(test.FullName));
    public bool CanRerun => !IsBusy && loadedAssembly == AssemblyPath && results.Values.Any(IsFailed);
    public string Status { get => status; private set => Set(ref status, value); }
    public string FilterError
    {
        get => filterError;
        private set
        {
            if (Set(ref filterError, value))
                Notify(nameof(HasFilterError));
        }
    }
    public bool HasFilterError => FilterError.Length != 0;
    public AvaloniaList<LogRow> RunOutput => runLog.Rows;
    public AvaloniaList<LogRow>? SelectedOutput => selectedOutput?.Rows;
    public bool HasSelectedOutput => SelectedOutput?.Count > 0;
    internal string? LogStoragePath => storage.FilePath;
    public bool CanExportResult => !IsBusy && lastRun?.HasResult == true;
    public bool CanExportLog => !IsBusy && lastRun?.HasLog == true;
    public bool CanExportRun => CanExportResult || CanExportLog;
    public bool CanViewHistory => !IsBusy && loadedAssembly != null;
    public string ExportFileStem => lastRun?.FileStem ?? "MyNUnit";
    public RunProgress Progress { get; } = new();
    public ProcessUsage Usage { get; } = new();
    public AppVersionInfo AppVersion { get; } = AppVersionInfo.Current;

    public TestNode? SelectedNode
    {
        get => selectedNode;
        set
        {
            if (!Set(ref selectedNode, value))
                return;
            SyncProgressSelection();
            if (outsideFilter is not null && value != outsideFilter)
                Dispatcher.UIThread.Post(RemoveOutsideFilter);
            RefreshSelectedDetails();
        }
    }

    private void SyncProgressSelection() =>
        Progress.SelectedTile = SelectedNode?.Case is { } test ? Progress.FindCase(test.FullName) : null;

    private XElement? SelectedResult => Progress.SelectedTile is { } tile ? tile.Result :
        SelectedNode?.Case is { } test ? results.GetValueOrDefault(test.FullName) : null;
    private string SelectedKey => Progress.SelectedTile?.FullName ?? SelectedNode?.Case?.FullName ?? "";
    public string SelectedTitle => DisplayName(SelectedKey);
    public string SelectedOutcome => Progress.SelectedTile?.Outcome ?? SelectedNode?.Outcome ?? "";
    public string SelectedDuration => Progress.SelectedTile?.Duration ?? SelectedNode?.Duration ?? "";
    public bool HasFailure => SelectedResult is { } result && IsFailed(result);
    public bool HasSelectedTest => Progress.SelectedTile is not null || SelectedNode?.IsTest == true;

    public void SelectRunTile(RunTile tile, bool reveal = true)
    {
        if (!visibleTests.TryGetValue(tile.FullName, out var node))
        {
            // Reveal an excluded result without changing saved filters or runnable matches.
            var test = catalog.FirstOrDefault(item => item.FullName == tile.FullName);
            if (test is not null)
            {
                if (outsideFilter is not null)
                    ExplorerRows.Remove(outsideFilter);
                node = outsideFilter = new TestNode(test.Name, test) { OutsideFilter = true, Outcome = tile.Outcome };
                ExplorerRows.Add(node);
                Notify(nameof(NoMatchingResults));
            }
        }
        else if (reveal)
        {
            var ancestors = new Stack<TestNode>();
            for (var parent = node.Parent; parent is not null; parent = parent.Parent)
                if (!parent.IsExpanded)
                    ancestors.Push(parent);
            foreach (var parent in ancestors)
                ToggleGroup(parent, remember: false);
        }
        SelectedNode = node;
        // A progress click can distinguish cases with identical full names by runner ID.
        if (Progress.SelectedTile != tile)
        {
            Progress.SelectedTile = tile;
            RefreshSelectedDetails();
        }
    }

    private void RemoveOutsideFilter()
    {
        if (outsideFilter is not null && SelectedNode != outsideFilter)
        {
            ExplorerRows.Remove(outsideFilter);
            outsideFilter = null;
            Notify(nameof(NoMatchingResults));
        }
    }

    private void RefreshSelectedDetails()
    {
        Notify(nameof(SelectedTitle));
        Notify(nameof(HasSelectedTest));
        Notify(nameof(SelectedDetail));
        RefreshSelectedOutput();
        UpdateSource();
    }

    public string SelectedDetail
    {
        get
        {
            var tile = Progress.SelectedTile;
            var test = SelectedNode?.Case;
            if (tile is not null && test?.FullName != tile.FullName)
                test = catalog.FirstOrDefault(item => item.FullName == tile.FullName);
            var fullName = tile?.FullName ?? test?.FullName;
            if (fullName is null)
                return "Select a test case to view its categories, outcome and output.";

            var result = SelectedResult;
            var failed = result is not null && IsFailed(result);
            var text = new StringBuilder();
            if (failed)
            {
                var message = ResultMessage(result!);
                if (message.Length > 0)
                    text.AppendLine(message).AppendLine();
            }
            text.Append(DisplayName(fullName));
            if (test is not null && test.Categories.Count > 0)
                text.AppendLine().Append("Categories: ").AppendJoin(", ", test.Categories.Order());
            if (result is null)
            {
                if (tile is not null)
                    Append(tile.Outcome);
                else if (!startedTests.ContainsKey(fullName))
                    Append("No result in this run.");
                return text.ToString();
            }

            text.AppendLine().AppendLine().Append((string?)result.Attribute("result"));
            var duration = FormatTestDuration(result);
            if (duration.Length > 0)
                text.Append(" · ").Append(duration);
            if (!failed)
                Append(ResultMessage(result));
            Append(FailureStack(result));
            return text.ToString();

            void Append(string? section)
            {
                if (!string.IsNullOrWhiteSpace(section))
                    text.AppendLine().AppendLine().Append(section.TrimEnd());
            }
        }
    }

    private string ResultMessage(XElement result) => ResultMessage(result, failureCodes);

    internal static string ResultMessage(XElement result, Dictionary<string, RunnerErrorCode> failureCodes)
    {
        var parts = new List<string>();
        if ((string?)result.Attribute("id") is { } id && failureCodes.TryGetValue(id, out var error))
            parts.Add($"{error.ExceptionType}{Environment.NewLine}Error code: {error.Code} · HRESULT 0x{error.HResult:X8}");
        var message = result.Element("failure")?.Element("message")?.Value ?? result.Element("reason")?.Element("message")?.Value;
        if (!string.IsNullOrWhiteSpace(message))
            parts.Add(message.TrimEnd());
        var fixture = FixtureFailure(result)?.Element("message")?.Value;
        if (!string.IsNullOrWhiteSpace(fixture) && !(message?.Contains(fixture, StringComparison.Ordinal) ?? false))
            parts.Add(fixture.TrimEnd());
        return string.Join(Environment.NewLine, parts);
    }

    public async Task DiscoverAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(AssemblyPath))
            return;

        await ExecuteAsync(null, DiscoverCoreAsync);
    }

    private async Task<bool> DiscoverCoreAsync(CancellationToken token)
    {
        var input = AssemblyPath;
        // Capture the version before discovery so a rebuild during discovery is still detected.
        var (path, monitor) = await Task.Run(() =>
        {
            var resolved = ResolveAssembly(input);
            return (resolved, new AssemblyMonitor(resolved));
        }, token);
        token.ThrowIfCancellationRequested();
        FilterComparison(null);
        SaveSelection();
        string? report = null;
        var runtime = "";
        var completed = await RunAssemblyAsync(path, null, (entry, _) =>
        {
            if (entry is { Kind: "discovery", Xml: { } xml })
            {
                report = xml;
                runtime = entry.Text ?? "";
            }
        }, token);
        if (!completed || report is null)
            return false;

        var switching = !AssemblyPaths.Equals(loadedAssembly, path);
        var replaceRun = switching || monitor.Version != assemblyMonitor?.Version;
        var outcomeFilter = replaceRun ? OutcomeFilter.All : Progress.Filter;
        var saved = switching ? savedSelections.GetValueOrDefault(path) : null;
        var selection = saved ?? (switching && loadedAssembly is not null ? AssemblySelection.Empty : CurrentSelection());
        // The runner has exited. Results remain read-only until discovery releases the busy state.
        RunHistory.Snapshot? restored = null;
        string? restoreError = null;
        var (newCatalog, explorer, counts) = await Task.Run(() =>
        {
            var tests = TestCatalog.Read(report);
            token.ThrowIfCancellationRequested();
            selection = selection.ResolveGroups(tests);
            var categoryTotals = tests.SelectMany(test => test.Categories)
                .CountBy(name => name, StringComparer.Ordinal).ToArray();
            if (replaceRun)
            {
                try { restored = history.Load(path, monitor.Version, tests, token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    restoreError = ex.Message;
                }
            }
            try
            {
                return (tests, BuildExplorer(tests, selection, replaceRun ? restored?.Results : results, token, outcomeFilter),
                    categoryTotals);
            }
            catch
            {
                restored?.Dispose();
                throw;
            }
        }, token);
        if (token.IsCancellationRequested)
            restored?.Dispose();
        token.ThrowIfCancellationRequested();

        var selectedName = switching ? saved?.SelectedTest : SelectedKey;
        if (switching)
        {
            selectionSaveDue = null;
            groupExpansion = new(selection.GroupExpansion);
            searchExpansion = new(selection.SearchExpansion);
            CategorySearch = "";
            CategoryTab = 0;
            Set(ref search, selection.Search, nameof(Search));
            SetCategoryFilters(selection.MatchAll, selection.AdvancedRule, selection.Include, selection.Exclude);
        }
        checkedGroups.Clear();
        checkedGroups.UnionWith(selection.CheckedGroups);
        checkedTests.Clear();
        checkedTests.UnionWith(selection.CheckedTests);
        if (replaceRun)
        {
            SelectedNode = null;
            lastRun?.Dispose();
            storage.Dispose();
            lastRun = restored?.Artifacts;
            ShowPreviousBuildBanner = restored?.PreviousBuild == true;
            storage = restored?.Storage ?? new LogStorage();
            runLog = restored?.Log ?? new LogRows(storage);
            testOutput = restored?.Output ?? new(StringComparer.Ordinal);
            results = restored?.Results ?? new(StringComparer.Ordinal);
            failureCodes = restored?.Codes ?? new(StringComparer.Ordinal);
            startedTests.Clear();
            Progress.Filter = OutcomeFilter.All;
            hiddenSelection = null;
            Progress.Restore(restored?.Tiles ?? [], restored?.Elapsed ?? TimeSpan.Zero);
            Notify(nameof(RunOutput));
            RefreshSelectedDetails();
        }
        loadedAssembly = path;
        assemblyMonitor = monitor;
        RunnerRuntime = FormatRunnerRuntime(runtime);
        RunnerRuntimeHint = $"{runtime}{Environment.NewLine}{path}";
        Notify(nameof(RunnerRuntime));
        Notify(nameof(RunnerRuntimeHint));
        Notify(nameof(LoadedAssemblyName));
        Notify(nameof(WindowTitle));
        Notify(nameof(LoadedAssemblyPath));
        AssemblyPath = path;
        catalog = newCatalog;
        originalNames = catalog.Where(t => t.OriginalName != null).ToDictionary(t => t.FullName, t => t.NUnitFullName, StringComparer.Ordinal);
        categoryCounts = counts;
        checkedTests.IntersectWith(catalog.Select(test => test.FullName));
        RefreshCategories();
        ShowExplorer(explorer);
        if (selectedName is { Length: > 0 })
        {
            if (Progress.FindCase(selectedName) is { } tile && Progress.Filter.Matches(tile.Result))
                SelectRunTile(tile, reveal: false);
            else
                SelectedNode = visibleTests.GetValueOrDefault(selectedName);
        }
        Status = $"Discovered {catalog.Length:N0} test cases.";
        if (restored != null)
        {
            Status += restored.SkippedArchives > 0
                ? $" Skipped {restored.SkippedArchives} unreadable archive(s). Restored {restored.Entry}:"
                : " Last run:";
            Status += $" {Progress.Completed:N0} completed · {Progress.Failed:N0} failed";
        }
        if (restoreError != null)
            Status += $" Could not restore last run: {restoreError}";
        if (replaceRun)
            await UpdateComparisonAsync(restored?.Entry);
        SaveSettings(settings => settings with
        {
            RecentAssemblies = settings.RecentAssemblies.Prepend(path).Distinct(AssemblyPaths).Take(10).ToArray()
        });
        return true;
    }

    public void SavePreset()
    {
        var name = PresetName.Trim();
        if (name.Length == 0)
        {
            Status = "Enter a name for the category preset.";
            return;
        }
        if (FilterError.Length > 0)
        {
            Status = "Correct the advanced rule before saving the preset.";
            return;
        }

        var preset = new CategoryPreset(name, MatchAll, AdvancedRule, CategoryNames(1), CategoryNames(2));
        if (SaveSettings(settings => settings with
        {
            Presets = settings.Presets.Where(item => !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                .Append(preset).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray()
        }, refreshPresets: true))
        {
            SelectedPreset = preset;
            Status = $"Saved category preset \"{name}\".";
        }
    }

    public void ApplyPreset()
    {
        if (SelectedPreset is not { } preset)
            return;

        SetCategoryFilters(preset.MatchAll, preset.AdvancedRule, preset.Include, preset.Exclude);
        RefreshCategories();
        UpdateFilterSelection();
        Status = $"Applied category preset \"{preset.Name}\".";
    }

    public void ClearCategoryFilters()
    {
        SetCategoryFilters(false, "", [], []);
        CategoryTab = 0;
        RefreshCategories();
        UpdateFilterSelection();
    }

    private void SetCategoryFilters(bool requireAll, string rule, string[] include, string[] exclude)
    {
        categoryModes.Clear();
        foreach (var name in include)
            categoryModes[name] = 1;
        foreach (var name in exclude)
            categoryModes[name] = 2;
        Set(ref matchAll, requireAll, nameof(MatchAll));
        Set(ref advancedRule, rule, nameof(AdvancedRule));
    }

    private void UpdateFilterSelection()
    {
        ApplyFilter();
        ScheduleSelectionSave();
    }

    private void ScheduleSelectionSave() => selectionSaveDue = DateTime.UtcNow.AddMilliseconds(350);

    private void SaveSelection()
    {
        if (loadedAssembly is not { } path)
            return;
        selectionSaveDue = null;

        var selection = CurrentSelection() with
        {
            CheckedTests = checkedTests.Order(StringComparer.Ordinal).ToArray(),
            CheckedGroups = checkedGroups.Order(StringComparer.Ordinal).ToArray(),
            SelectedTest = SelectedKey
        };
        SaveSettings(settings =>
        {
            var selections = new Dictionary<string, AssemblySelection>(settings.AssemblySelections, AssemblyPaths);
            selections[path] = selection;
            return settings with { AssemblySelections = selections };
        });
    }

    public void ApplySourceMapping()
    {
        Source.Load();
        if (SaveSettings(settings => settings with { BuildRoot = Source.BuildRoot, LocalRoot = Source.LocalRoot }))
            Status = "Saved the source path mapping.";
    }

    public void SaveWindowLayout(WindowLayout layout)
    {
        if (layout != WindowLayout && SaveSettings(settings => settings with { WindowLayout = layout }))
            WindowLayout = layout;
    }

    private bool SaveSettings(Func<DesktopSettings, DesktopSettings> update, bool refreshPresets = false)
    {
        try
        {
            var settings = settingsStore.Update(update);
            if (!favorites.SetEquals(settings.FavoriteCategories))
            {
                favorites.Clear();
                favorites.UnionWith(settings.FavoriteCategories);
                foreach (var category in Categories)
                    category.Favorite = favorites.Contains(category.Name);
                FilterCategories();
            }
            savedSelections = new(settings.AssemblySelections, AssemblyPaths);
            if (!recentAssemblies.SequenceEqual(settings.RecentAssemblies, StringComparer.Ordinal))
            {
                recentAssemblies = settings.RecentAssemblies;
                Notify(nameof(RecentAssemblies));
            }
            if (refreshPresets)
            {
                presets = settings.Presets;
                Notify(nameof(Presets));
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Status = $"Could not save settings. {exception.Message}";
            return false;
        }
    }

    private string[] CategoryNames(int mode) => categoryModes.Where(pair => pair.Value == mode).Select(pair => pair.Key)
        .Order(StringComparer.Ordinal).ToArray();

    private static string ResolveAssembly(string input)
    {
        var path = Path.GetFullPath(input.Trim().Trim('"'));
        if (Directory.Exists(path))
        {
            var candidates = Directory.EnumerateFiles(path)
                .Where(file => file.EndsWith(".Test.dll", StringComparison.OrdinalIgnoreCase) ||
                               file.EndsWith(".Tests.dll", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (candidates.Length == 1)
                return candidates[0];
            throw new IOException(candidates.Length == 0 ? "No .Test.dll or .Tests.dll was found in this folder." :
                "This folder contains several test assemblies. Choose a DLL.");
        }

        const string harnessSuffix = ".TestHarness";
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.EndsWith(harnessSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var assembly = Path.Combine(Path.GetDirectoryName(path)!, $"{stem[..^harnessSuffix.Length]}.Test.dll");
            if (File.Exists(assembly))
                return assembly;
        }
        return path;
    }

    public Task RunMatchedAsync() => RunAsync(matches.Select(test => test.FullName).ToArray(), "Matching tests");

    public Task RunNodeAsync(TestNode node) => RunAsync(CaseNames(node).Where(visibleTests.ContainsKey).ToArray(), node.Name);

    private static IEnumerable<string> CaseNames(TestNode node) => node.Case is { } test
        ? [test.FullName] : node.Children.SelectMany(CaseNames);

    public Task RunCheckedMatchesAsync() => RunAsync(CheckedMatches(), "Checked tests");

    public Task RerunFailedAsync() => RunAsync(results.Where(pair => IsFailed(pair.Value)).Select(pair => pair.Key).ToArray(),
        "Rerun failed", includeFilters: false);

    public void Stop() => operation?.Cancel();

    public void Close()
    {
        refreshTimer.Stop();
        assemblyMonitor = null;
        Usage.Dispose();
        SaveSelection();
        Stop();
        lock (outputLock)
        {
            lastRun?.Dispose();
            lastRun = null;
            storage.Dispose();
        }
    }

    public Task ExportAsync(Stream target, bool xml)
    {
        if ((xml ? !CanExportResult : !CanExportLog) || lastRun is not { } run)
            throw new InvalidOperationException("There is no completed export of this type.");

        if (target.CanSeek)
        {
            target.Position = 0;
            target.SetLength(0);
        }
        return xml ? run.WriteResultAsync(target) : run.WriteLogAsync(target);
    }

    public void ReportExport(string message) => Status = message;

    private string[] CheckedMatches() => matches.Where(test => checkedTests.Contains(test.FullName))
        .Select(test => test.FullName).ToArray();

    private async Task RunAsync(string[] names, string scope, bool includeFilters = true)
    {
        if (loadedAssembly is null || loadedAssembly != AssemblyPath || IsBusy || names.Length == 0)
            return;

        if (includeFilters)
        {
            if (Search.Length > 0) scope += $" · Search: {Search}";
            if (HasAdvancedRule) scope += $" · Rule: {AdvancedRule}";
            else
            {
                var included = CategoryNames(1);
                var excluded = CategoryNames(2);
                if (included.Length > 0) scope += $" · Include {(MatchAll ? "all" : "any")}: {string.Join(", ", included)}";
                if (excluded.Length > 0) scope += $" · Exclude: {string.Join(", ", excluded)}";
            }
            if (Progress.IsFiltered) scope += $" · {Progress.Filter}";
            if (HasComparisonFilter) scope += $" · {ComparisonFilter}";
        }
        FilterComparison(null);
        await UpdateComparisonAsync(null);
        lastRun?.Dispose();
        ShowPreviousBuildBanner = false;
        var artifacts = new RunArtifacts(loadedAssembly, names.Length);
        lastRun = artifacts;
        Progress.SelectedTile = null;
        if (SelectedNode?.OutsideFilter == true)
            SelectedNode = null;
        RemoveOutsideFilter();
        Progress.Start(names, originalNames);
        SyncProgressSelection();
        results.Clear();
        if (Progress.IsFiltered)
            RefreshOutcomeFilter();
        startedTests.Clear();
        failureCodes.Clear();
        foreach (var node in visibleTests.Values)
        {
            node.Outcome = "";
            node.SetDuration(null);
        }
        RefreshSelectedDetails();
        var suiteFailed = false;
        void HandleRunEvent(RunnerEvent entry, XElement? parsed)
        {
            if (entry is { Kind: "discovery", Xml: { } discovery })
            {
                var selected = Progress.SelectedTile;
                Progress.SetDiscoveredCases(XElement.Parse(discovery).Descendants("test-case"));
                if (selected is not null || SelectedNode?.Case is not null)
                {
                    if (selected is not null)
                        Progress.SelectedTile = Progress.FindCase(selected.FullName);
                    else
                        SyncProgressSelection();
                    RefreshSelectedDetails();
                }
            }
            else if (entry.Kind == "nunit-event" && parsed is { } node)
            {
                if (node.Name == "start-test" && (string?)node.Attribute("fullname") is { } started)
                {
                    Progress.TestStarted(started, node);
                    if ((string?)node.Attribute("id") is { } id)
                        startedTests[started] = id;
                    if (visibleTests.TryGetValue(started, out var row))
                        row.Outcome = "Running";
                    if (Progress.SelectedTile?.FullName == started || SelectedNode?.Case?.FullName == started)
                        RefreshSelectedDetails();
                }
                else if (node.Name == "test-case" && (string?)node.Attribute("fullname") is { } name)
                {
                    RecordResult(name, node);
                    if (SelectedNode?.Case?.FullName == name || Progress.SelectedTile?.FullName == name)
                        RefreshSelectedDetails();
                }
            }
            else if (entry is { Kind: "failure-code", TestId: { } testId, Error: { } error })
            {
                failureCodes[testId] = error;
                AppendLog($"{error.ExceptionType} · Error code: {error.Code} · HRESULT 0x{error.HResult:X8}{Environment.NewLine}");
            }
            else if (entry.Kind == "result" && parsed is { } report)
            {
                Progress.StopTiming();
                artifacts.RecordResult(report);
                suiteFailed = IsFailed(report);
                foreach (var test in report.Descendants("test-case"))
                {
                    if ((string?)test.Attribute("fullname") is { } name)
                        RecordResult(name, test);
                }
                foreach (var suite in report.DescendantsAndSelf("test-suite").Where(suite =>
                    (string?)suite.Attribute("site") != "Child" && suite.Element("failure")?.Element("message") is not null))
                {
                    AppendLog($"{suite.Attribute("fullname")?.Value}: {suite.Element("failure")?.Element("message")?.Value}{Environment.NewLine}");
                }
                Notify(nameof(SelectedDetail));
                UpdateSource();
            }
        }
        var completed = await ExecuteAsync(names, token => RunAssemblyAsync(loadedAssembly, names, HandleRunEvent, token));
        var unfinishedOutcome = Status.StartsWith("Stopped", StringComparison.Ordinal) ? "Stopped" : "Interrupted";
        Progress.Finish(unfinishedOutcome);
        if (outcomeFilterDirty)
            RefreshOutcomeFilter();
        foreach (var node in visibleTests.Values.Where(node => node.Outcome == "Running"))
            node.Outcome = unfinishedOutcome;
        RefreshSelectedDetails();
        if (completed)
        {
            var failed = results.Values.Count(IsFailed);
            Status = suiteFailed && failed == 0 ? $"Suite failed · {results.Count:N0} cases reported" :
                $"{results.Count:N0} completed · {failed:N0} failed";
        }
        artifacts.Complete(Status);
        if (artifacts.LogError is { } logError)
            Status += $" · Log capture incomplete: {logError}";
        try
        {
            if (assemblyMonitor is { } monitor)
            {
                foreach (var rows in testOutput.Values)
                    rows.Publish();
                var version = monitor.Changed ? "" : monitor.Version ?? "";
                var saved = await Task.Run(() => history.SaveAsync(loadedAssembly, version, artifacts, Progress, failureCodes, runLog, testOutput, scope));
                try { await Task.Run(() => history.ApplyRetention(loadedAssembly)); }
                catch (Exception ex) { Status += $" · History cleanup failed: {ex.Message}"; }
                await UpdateComparisonAsync(saved);
            }
        }
        catch (Exception ex)
        {
            Status += $" · Could not save last run: {ex.Message}";
        }
        finally
        {
            savingRun = false;
        }
        RefreshControls();
    }

    private void LogResult(XElement node, HashSet<string> logged)
    {
        if ((string?)node.Attribute("fullname") is not { } name || !logged.Add((string?)node.Attribute("id") ?? name))
            return;
        var duration = FormatTestDuration(node);
        var elapsed = duration.Length > 0 ? $" · {duration}" : "";
        AppendLog($"{node.Attribute("result")?.Value}  {DisplayName(name)}{elapsed}{Environment.NewLine}");
        if (node.Element("output") is { } output)
            AppendLog(output.Value, (string?)node.Attribute("id") ?? name);
        if (node.Element("failure")?.Element("message") is { } message)
            AppendLog(message.Value + Environment.NewLine);
        if (node.Element("failure")?.Element("stack-trace") is { } stack)
            AppendLog(stack.Value + Environment.NewLine);
    }

    private void RecordResult(string name, XElement node)
    {
        var seconds = DurationSeconds(node);
        // Batch membership changes on the UI timer. The final report can repeat every live result.
        if (Progress.Filter.Matches(node) != Progress.Filter.Matches(results.GetValueOrDefault(name)))
            outcomeFilterDirty = true;
        results[name] = node;
        if (visibleTests.TryGetValue(name, out var row))
        {
            row.Outcome = (string?)node.Attribute("result") ?? "";
            row.SetDuration(seconds);
        }
        Progress.TestFinished(name, node, seconds is { } value ? FormatSeconds(value) : "");
    }

    internal static decimal? DurationSeconds(XElement result) =>
        ParseDuration((string?)result.Attribute("duration"));

    internal static decimal? ParseDuration(string? value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var seconds) && seconds >= 0 && seconds <= (decimal)TimeSpan.MaxValue.TotalSeconds ? seconds : null;

    private static string FormatTestDuration(XElement result)
    {
        if (DurationSeconds(result) is not { } seconds)
            return "";
        return FormatSeconds(seconds);
    }

    internal static string FormatSeconds(decimal seconds)
    {
        if (seconds >= 1)
            return $"{seconds:0.00} s";
        var milliseconds = seconds * 1000;
        return milliseconds is > 0 and < 0.01m ? $"<{0.01:0.00} ms" : $"{milliseconds:0.##} ms";
    }

    private async Task<bool> ExecuteAsync(string[]? names, Func<CancellationToken, Task<bool>> action)
    {
        using var stop = new CancellationTokenSource();
        operation = stop;
        IsDiscovering = names is null;
        if (!IsDiscovering || lastRun is null)
        {
            testOutput.Clear();
            storage.Dispose();
            storage = new LogStorage();
            runLog = new LogRows(storage);
            Notify(nameof(RunOutput));
            RefreshSelectedOutput();
        }
        Status = names is null ? "Discovering tests…" : $"Running {names.Length:N0} cases…";
        RefreshControls();
        try
        {
            return await action(stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Status = "Stopped. Logs received before cancellation are available.";
        }
        catch (Exception exception)
        {
            Status = exception.Message;
            AppendLog(exception.ToString());
        }
        finally
        {
            savingRun = names is not null;
            operation = null;
            IsDiscovering = false;
            RefreshLog();
            RefreshControls();
        }
        return false;
    }

    private async Task<bool> RunAssemblyAsync(string path, string[]? names, Action<RunnerEvent, XElement?> onEvent, CancellationToken token)
    {
        var runnerError = "";
        var stderr = "";
        var receivedReport = false;
        var expectedReport = names is null ? "discovery" : "result";
        var logged = new HashSet<string>(StringComparer.Ordinal);
        var accessViolation = false;
        var fatalHeader = false;
        var diagnostics = new StringBuilder();
        XElement[]? previous = null;
        async Task ReceiveAsync(RunnerEvent entry)
        {
            if (entry.Kind is "stderr" or "runner-error" &&
                entry.Text?.Contains("AccessViolationException", StringComparison.Ordinal) == true)
                accessViolation = true;
            // A replacement runner discovers only its remaining subset. Keep the original progress tiles.
            if (previous != null && entry.Kind == "discovery")
                return;
            // These streams can produce thousands of messages between UI frames.
            if (entry.Kind is "stdout" or "stderr" or "trace" or "test-stdout" or "test-stderr")
            {
                var text = entry.Text ?? "";
                if (entry.Kind == "stderr")
                {
                    if (stderr.Length == 0 && !string.IsNullOrWhiteSpace(text))
                        stderr = text.Trim();
                    // Keep a bounded stderr tail for localized CLR errors. When the header is
                    // recognizable, discard unrelated lines that preceded the exception.
                    if (text.TrimStart().StartsWith("Unhandled Exception:", StringComparison.OrdinalIgnoreCase) ||
                        text.TrimStart().StartsWith("Unhandled exception.", StringComparison.OrdinalIgnoreCase))
                    {
                        fatalHeader = true;
                        diagnostics.Clear();
                    }
                    const int limit = 64 * 1024;
                    if (!fatalHeader && diagnostics.Length + text.Length > limit)
                        diagnostics.Clear();
                    diagnostics.Append(text, 0, Math.Min(text.Length, limit - diagnostics.Length));
                }
                AppendLog(text, entry.TestId, entry.Kind == "trace");
                return;
            }
            var parsed = (entry.Kind is "nunit-event" or "result") && entry.Xml is not null
                ? XElement.Parse(entry.Xml) : null;
            if (parsed?.Name == "test-output")
            {
                AppendLog(parsed.Value, (string?)parsed.Attribute("testid"));
                return;
            }
            // NUnit can attach all console output to the result instead of streaming it.
            if (parsed?.Name == "test-case")
                LogResult(parsed, logged);
            else if (entry.Kind == "result" && parsed is not null)
                foreach (var test in parsed.Descendants("test-case"))
                    LogResult(test, logged);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (entry.Kind is "runner-error" or "no-tests")
                    AppendLog(entry.Text ?? "");
                if (entry.Kind is "runner-error" or "no-tests")
                    runnerError = entry.Text?.Split('\n', 2)[0].Trim() ?? "";
                if (previous != null && entry.Kind == "result" && parsed != null)
                    parsed = RecoveredReport(previous, parsed);
                onEvent(entry, parsed);
                if (entry.Kind == expectedReport && entry.Xml is not null)
                    receivedReport = true;
            });
        }

        int code;
        while (true)
        {
            var identifyCases = names == null || (originalNames.Count > 0 && names.Any(originalNames.ContainsKey));
            code = await Task.Run(() => RunnerProcess.ExecuteAsync(path, names, identifyCases, ReceiveAsync, token), token);
            token.ThrowIfCancellationRequested();
            const int statusAccessViolation = unchecked((int)0xC0000005);
            const int clrException = unchecked((int)0xE0434352);
            const int aborted = 134; // SIGABRT on Unix
            if (names == null || receivedReport || code == 0)
                break;

            var violation = code == statusAccessViolation || accessViolation;
            // A normal runner error, an early exit and a user cancellation must not restart tests.
            if (!violation && code != clrException && !(code == aborted && fatalHeader))
                break;
            var reason = violation ? "access violation" : "unhandled exception";
            var diagnostic = fatalHeader || code == clrException ? diagnostics.ToString() : "";
            if (!RecordRunnerCrash(code, violation, diagnostic, logged, onEvent))
            {
                Status = $"Runner exited with an {reason} before an active test could be identified.";
                AppendLog(Status + Environment.NewLine);
                return false;
            }

            previous = Progress.Tiles.Select(t => t.Result).OfType<XElement>().ToArray();
            var remaining = Progress.Tiles.Where(t => t.Result == null).Select(t => t.FullName).ToArray();
            if (remaining.Length == 0)
            {
                onEvent(new RunnerEvent("result"), RecoveredReport(previous, null));
                return true;
            }
            // Never restart a completed case or loop on an unchanged selection.
            if (remaining.Length >= names.Length || remaining.Any(results.ContainsKey))
            {
                Status = $"Cannot safely resume after an {reason} because test names are ambiguous.";
                return false;
            }
            names = remaining;
            Status = $"Restarting runner after {reason} · {names.Length:N0} cases remaining…";
            AppendLog(Status + Environment.NewLine);
            runnerError = stderr = "";
            accessViolation = false;
            fatalHeader = false;
            diagnostics.Clear();
        }
        if (code == 0 || (names is not null && code == 1))
        {
            if (receivedReport)
                return true;

            Status = $"Runner exited before returning the {expectedReport} report (exit code {code}).";
            return false;
        }
        Status = runnerError.Length > 0 ? runnerError : stderr.Length > 0 ? stderr : $"Runner exited with code {code}.";
        return false;
    }

    private bool RecordRunnerCrash(int code, bool violation, string diagnostic, HashSet<string> logged,
        Action<RunnerEvent, XElement?> onEvent)
    {
        var active = Progress.Tiles.Where(t => t.Outcome == "Running").ToArray();
        var message = violation
            ? $"Runner exited with an access violation (AccessViolationException, exit code 0x{code:X8})."
            : $"Runner exited with an unhandled exception (exit code 0x{code:X8}).";
        if (active.Length > 1)
            message += " Multiple tests were running. The faulting test could not be identified.";
        // Standard error is plain text and may contain control characters illegal in NUnit XML.
        var clean = new StringBuilder();
        foreach (var rune in diagnostic.EnumerateRunes())
            if (!rune.IsBmp || System.Xml.XmlConvert.IsXmlChar((char)rune.Value))
                clean.Append(rune);
        var lines = clean.ToString().Trim().Split('\n', 2);
        if (lines[0].Length > 0)
            message = lines[0].TrimEnd() + Environment.NewLine + message;
        foreach (var tile in active)
        {
            var original = originalNames.GetValueOrDefault(tile.FullName);
            var failure = new XElement("test-case",
                original == null ? null : new XAttribute("mynunit-original", original),
                tile.Id == null ? null : new XAttribute("id", tile.Id),
                new XAttribute("name", tile.Name), new XAttribute("fullname", tile.FullName),
                new XAttribute("result", "Failed"), new XAttribute("label", "Error"),
                new XElement("failure", new XElement("message", message),
                    lines.Length == 2 ? new XElement("stack-trace", lines[1].TrimEnd()) : null));
            LogResult(failure, logged);
            onEvent(new RunnerEvent("nunit-event"), failure);
        }
        return active.Length > 0;
    }

    private static XElement RecoveredReport(XElement[] previous, XElement? finalReport) =>
        new("test-suite", new XAttribute("type", "TestSuite"), new XAttribute("name", "Recovered run"),
            new XAttribute("result", "Failed"), new XAttribute("site", "Child"), previous, finalReport);

    private bool updatingGroup;

    public void CheckGroup(TestNode group)
    {
        updatingGroup = true;
        try
        {
            var check = group.CheckState != true;
            group.CheckDescendants(check);
            // A filtered subset must never silently select hidden tests on reload.
            if (check && group.Group is { } suite && suite.CaseCount == group.TestCount)
                checkedGroups.Add(suite.Path);
        }
        finally
        {
            updatingGroup = false;
            RefreshControls();
        }
    }

    private AssemblySelection CurrentSelection() =>
        new(Search, MatchAll, AdvancedRule, CategoryNames(1), CategoryNames(2), checkedTests.ToArray())
        {
            CheckedGroups = checkedGroups.ToArray(),
            GroupExpansion = new(groupExpansion),
            SearchExpansion = new(searchExpansion)
        };

    private void RefreshOutcomeFilter()
    {
        outcomeFilterDirty = false;
        var name = SelectedNode?.Case?.FullName ?? hiddenSelection;
        var tile = Progress.SelectedTile;
        ApplyFilter();
        hiddenSelection = null;
        if (name is null)
            return;
        if (visibleTests.TryGetValue(name, out var row))
        {
            if ((tile ?? Progress.FindCase(name)) is { } selected)
                SelectRunTile(selected, reveal: false);
            else
                SelectedNode = row;
        }
        else if (Progress.IsFiltered || HasComparisonFilter)
        {
            hiddenSelection = name;
            SelectedNode = null;
        }
    }

    private void ApplyFilter() => ShowExplorer(BuildExplorer(catalog, CurrentSelection(), results,
        outcomeFilter: Progress.Filter, comparison: comparisonNames));

    private sealed record Explorer(TestCase[] Matches, List<TestNode> Roots,
        Dictionary<string, TestNode> Leaves, AvaloniaList<TestNode> Rows, string Error);

    private Explorer BuildExplorer(TestCase[] tests, AssemblySelection selection,
        Dictionary<string, XElement>? previousResults, CancellationToken token = default, OutcomeFilter outcomeFilter = OutcomeFilter.All,
        HashSet<string>? comparison = null)
    {
        var query = selection.Search.Trim();
        var selected = selection.CheckedTests.ToHashSet(StringComparer.Ordinal);
        TestCase[] filtered;
        var error = "";
        try
        {
            var include = selection.Include;
            var exclude = selection.Exclude;
            var filter = string.IsNullOrWhiteSpace(selection.AdvancedRule)
                ? new Func<TestCase, bool>(test => (exclude.Length == 0 || !exclude.Any(test.Categories.Contains)) &&
                    (include.Length == 0 || (selection.MatchAll ? include.All(test.Categories.Contains) : include.Any(test.Categories.Contains))))
                : new CategoryExpression(selection.AdvancedRule).Parse();
            filtered = tests.Where(test =>
                (comparison == null || comparison.Contains(test.FullName)) &&
                (outcomeFilter == OutcomeFilter.All || outcomeFilter.Matches(previousResults?.GetValueOrDefault(test.FullName))) &&
                test.NUnitFullName.Contains(query, StringComparison.OrdinalIgnoreCase) && filter(test))
                .ToArray();
        }
        catch (FormatException exception)
        {
            filtered = [];
            error = exception.Message;
        }

        var roots = new List<TestNode>();
        var groups = new Dictionary<TestGroup, TestNode>();
        var revealMatches = query.Length > 0 && filtered.Length <= 150;
        var expansion = query.Length == 0 ? selection.GroupExpansion : selection.SearchExpansion;
        var leaves = new Dictionary<string, TestNode>(filtered.Length, StringComparer.Ordinal);
        foreach (var test in filtered)
        {
            token.ThrowIfCancellationRequested();
            var siblings = roots;
            TestNode? parent = null;
            var isChecked = selected.Contains(test.FullName);
            foreach (var group in test.Groups)
            {
                if (!groups.TryGetValue(group, out var node))
                {
                    node = new TestNode(group.Name, parent: parent)
                    {
                        Group = group,
                        IsExpanded = comparison != null || outcomeFilter != OutcomeFilter.All ||
                            expansion.GetValueOrDefault(group.Path, siblings == roots || revealMatches)
                    };
                    siblings.Add(node);
                    groups.Add(group, node);
                }
                parent = node;
                node.AddCase(isChecked);
                siblings = node.Children;
            }
            var leaf = new TestNode(test.Name, test, isChecked, value =>
            {
                if (value)
                    checkedTests.Add(test.FullName);
                else
                {
                    checkedTests.Remove(test.FullName);
                    foreach (var ancestor in test.Groups)
                        checkedGroups.Remove(ancestor.Path);
                }
                ScheduleSelectionSave();
                if (!updatingGroup)
                    RefreshControls();
            }, parent);
            if (previousResults is not null && previousResults.TryGetValue(test.FullName, out var result))
            {
                leaf.Outcome = (string?)result.Attribute("result") ?? "";
                leaf.SetDuration(DurationSeconds(result));
            }
            leaves[test.FullName] = leaf;
            siblings.Add(leaf);
        }

        return new(filtered, roots, leaves, new(ExpandedRows(roots)), error);
    }

    private void ShowExplorer(Explorer explorer)
    {
        matches = explorer.Matches;
        visibleTests = explorer.Leaves;
        TestTree = explorer.Roots;
        outsideFilter = null;
        ExplorerRows = explorer.Rows;
        FilterError = explorer.Error;
        Notify(nameof(HasAdvancedRule));
        Notify(nameof(ExplorerRows));
        Notify(nameof(NoMatchingResults));
        Notify(nameof(TestTree));
        RefreshControls();
    }

    private void RefreshSelectedOutput()
    {
        var id = (string?)SelectedResult?.Attribute("id") ?? Progress.SelectedTile?.Id ??
            startedTests.GetValueOrDefault(SelectedKey) ?? SelectedKey;
        LogRows? current;
        lock (outputLock)
            current = testOutput.GetValueOrDefault(id);
        var hadOutput = HasSelectedOutput;
        current?.Publish();
        if (current != selectedOutput)
        {
            selectedOutput = current;
            Notify(nameof(SelectedOutput));
        }
        if (hadOutput != HasSelectedOutput)
            Notify(nameof(HasSelectedOutput));
    }

    private void UpdateSource()
    {
        Notify(nameof(SelectedOutcome));
        Notify(nameof(SelectedDuration));
        Notify(nameof(HasFailure));
        Source.SetStack(SelectedResult is { } result ? FailureStack(result) : null);
    }

    private static XElement? FixtureFailure(XElement test) => IsFailed(test)
        ? test.Ancestors("test-suite").Where(suite => (string?)suite.Attribute("site") is "SetUp" or "TearDown" or "Parent")
            .Select(suite => suite.Element("failure")).FirstOrDefault(failure => failure is not null)
        : null;

    internal static string? FailureStack(XElement test)
    {
        var stack = test.Element("failure")?.Element("stack-trace")?.Value;
        return string.IsNullOrWhiteSpace(stack) ? FixtureFailure(test)?.Element("stack-trace")?.Value : stack;
    }

    private void AppendLog(string text, string? id = null, bool trace = false)
    {
        if (IsDiscovering && lastRun is not null)
            return;
        // Runner events, stdout and stderr are read concurrently.
        lock (outputLock)
        {
            if (id is not null)
            {
                if (!testOutput.TryGetValue(id, out var output))
                    testOutput[id] = output = new LogRows(storage);
                output.Append(text);
            }
            if (trace)
            {
                lastRun?.Append("[Trace] ");
                runLog.Append("[Trace] ");
            }
            lastRun?.Append(text);
            runLog.Append(text);
        }
    }

    private void RefreshLog()
    {
        runLog.Publish();
        if (HasSelectedTest)
            RefreshSelectedOutput();
    }

    private void RefreshControls()
    {
        Notify(nameof(Counts));
        Notify(nameof(IsBusy));
        Notify(nameof(IsDiscovering));
        Notify(nameof(ShowAssemblyChange));
        Notify(nameof(CanEdit));
        Notify(nameof(CanRun));
        Notify(nameof(CanRunOrStop));
        Notify(nameof(RunOrStopLabel));
        Notify(nameof(CanRunCheckedMatches));
        Notify(nameof(CanRerun));
        Notify(nameof(CanApplyPreset));
        Notify(nameof(CanExportResult));
        Notify(nameof(CanExportLog));
        Notify(nameof(CanExportRun));
        Notify(nameof(CanViewHistory));
        Notify(nameof(ExportFileStem));
    }

    private static bool IsFailed(XElement result) => (string?)result.Attribute("result") == "Failed";
}

internal sealed class TestNode(string name, TestCase? test = null, bool selected = false, Action<bool>? selectionChanged = null, TestNode? parent = null)
    : Bindable
{
    private bool isChecked = selected;
    private bool isExpanded;
    private string outcome = "";
    private decimal totalSeconds;
    private int timedCount;
    public string Name { get; } = name;
    public TestCase? Case { get; } = test;
    public TestGroup? Group { get; init; }
    public TestNode? Parent => parent;
    public int Depth { get; } = (parent?.Depth ?? -1) + 1;
    public Avalonia.Thickness Indent => new(Depth * 16, 0, 0, 0);
    public bool IsTest => Case is not null;
    public bool OutsideFilter { get; init; }
    public bool IsExpanded { get => isExpanded; set => Set(ref isExpanded, value); }
    public string Outcome
    {
        get => IsTest ? outcome : HasFailures ? "Failed" : AllPassed ? "Passed" : AllSkipped ? "Skipped" : "";
        set
        {
            var previous = outcome;
            if (Set(ref outcome, value))
            {
                Notify(nameof(DurationHint));
                parent?.UpdateResults(previous, value);
            }
        }
    }
    public string Duration => timedCount == 0 ? "" : Workspace.FormatSeconds(totalSeconds);
    public string DurationHint => IsTest ? Outcome :
        "Sum of child test times under the current filters, including failed tests.";

    // Replace the leaf's contribution when the final report repeats or corrects a live result.
    public void SetDuration(decimal? seconds)
    {
        var delta = seconds.GetValueOrDefault() - totalSeconds;
        var countDelta = (seconds.HasValue ? 1 : 0) - timedCount;
        if (delta == 0 && countDelta == 0)
            return;
        for (TestNode? node = this; node != null; node = node.Parent)
        {
            node.totalSeconds += delta;
            node.timedCount += countDelta;
            node.Notify(nameof(Duration));
        }
    }

    public List<TestNode> Children { get; } = [];
    private int checkedCount;
    private int passedCount;
    private int skippedCount;
    private int failedCount;
    public int TestCount { get; private set; }
    public bool AllPassed => TestCount > 0 && passedCount == TestCount;
    public bool AllSkipped => TestCount > 0 && skippedCount == TestCount;
    public bool HasFailures => failedCount > 0;
    public bool ShowOutcomeIcon => IsTest || Outcome.Length > 0;
    public string GroupCount => $"{failedCount:N0}/{TestCount:N0}";
    public bool? CheckState => checkedCount == 0 ? false : checkedCount == TestCount ? true : null;

    // A live event and the final report may both update the same test.
    private void UpdateResults(string previous, string current)
    {
        var wasPassed = AllPassed;
        var wasSkipped = AllSkipped;
        var hadFailures = HasFailures;
        if (previous == "Passed") passedCount--;
        if (current == "Passed") passedCount++;
        if (previous == "Skipped") skippedCount--;
        if (current == "Skipped") skippedCount++;
        if (previous == "Failed") failedCount--;
        if (current == "Failed") failedCount++;
        if (wasPassed != AllPassed)
            Notify(nameof(AllPassed));
        if (wasSkipped != AllSkipped)
            Notify(nameof(AllSkipped));
        if (hadFailures != HasFailures)
            Notify(nameof(HasFailures));
        if (wasPassed != AllPassed || wasSkipped != AllSkipped || hadFailures != HasFailures)
        {
            Notify(nameof(Outcome));
            Notify(nameof(ShowOutcomeIcon));
        }
        if (previous == "Failed" || current == "Failed")
            Notify(nameof(GroupCount));
        parent?.UpdateResults(previous, current);
    }

    public void AddCase(bool value)
    {
        TestCount++;
        if (value)
            checkedCount++;
    }

    public void CheckDescendants(bool value)
    {
        if (IsTest)
            IsChecked = value;
        else
            foreach (var child in Children)
                child.CheckDescendants(value);
    }

    private void UpdateCheckState(int delta)
    {
        var previous = CheckState;
        checkedCount += delta;
        if (previous != CheckState)
            Notify(nameof(CheckState));
        parent?.UpdateCheckState(delta);
    }

    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (Set(ref isChecked, value))
            {
                selectionChanged?.Invoke(value);
                parent?.UpdateCheckState(value ? 1 : -1);
            }
        }
    }
}

internal abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Notify(property);
        return true;
    }

    protected void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
