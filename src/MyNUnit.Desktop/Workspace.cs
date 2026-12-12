using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Avalonia.Threading;

namespace MyNUnit.Desktop;

internal sealed class Workspace : Bindable
{
    private readonly HashSet<string> checkedTests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> testOutput = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunnerErrorCode> failureCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> startedTests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TestNode> visibleTests = new(StringComparer.Ordinal);
    private readonly StringBuilder runLog = new();
    private readonly DispatcherTimer refreshTimer;
    private TestCase[] catalog = [];
    private TestCase[] matches = [];
    private string? loadedAssembly;
    private CancellationTokenSource? operation;
    private string assemblyPath = "";
    private string search = "";
    private bool matchAll;
    private string advancedRule = "";
    private TestNode? selectedNode;
    private string status = "Open a test assembly to discover its tests.";
    private string filterError = "";
    private string consoleText = "";

    public Workspace()
    {
        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        refreshTimer.Tick += (_, _) => RefreshLog();
        refreshTimer.Start();
    }

    public string AssemblyPath
    {
        get => assemblyPath;
        set
        {
            if (Set(ref assemblyPath, value))
                RefreshControls();
        }
    }
    public string Search { get => search; set { if (Set(ref search, value)) ApplyFilter(); } }
    public bool MatchAll { get => matchAll; set { if (Set(ref matchAll, value)) ApplyFilter(); } }
    public string AdvancedRule { get => advancedRule; set { if (Set(ref advancedRule, value)) ApplyFilter(); } }
    public IReadOnlyList<CategoryChoice> Categories { get; private set; } = [];
    public SourcePreview Source { get; } = new();
    public IReadOnlyList<TestNode> TestTree { get; private set; } = [];
    public string Counts => $"{matches.Length:N0} of {catalog.Length:N0} cases · {SelectedCases().Length:N0} selected";
    public bool IsBusy => operation is not null;
    public bool CanEdit => !IsBusy;
    public bool CanRun => !IsBusy && loadedAssembly == AssemblyPath && matches.Length > 0;
    public bool CanRunSelected => CanRun && SelectedCases().Length > 0;
    public bool CanRerun => !IsBusy && loadedAssembly == AssemblyPath && results.Values.Any(IsFailed);
    public string Status { get => status; private set => Set(ref status, value); }
    public string FilterError { get => filterError; private set => Set(ref filterError, value); }
    public string ConsoleText { get => consoleText; private set => Set(ref consoleText, value); }

    public TestNode? SelectedNode
    {
        get => selectedNode;
        set
        {
            if (!Set(ref selectedNode, value))
                return;
            Notify(nameof(SelectedTitle));
            Notify(nameof(SelectedDetail));
            UpdateSource();
        }
    }

    public string SelectedTitle => SelectedNode?.Case?.Name ?? "Test details";

    public string SelectedDetail
    {
        get
        {
            if (SelectedNode?.Case is not { } test)
                return "Select a test case to view its categories, outcome and output.";

            var text = new StringBuilder(test.FullName);
            if (test.Categories.Count > 0)
                text.AppendLine().Append("Categories: ").AppendJoin(", ", test.Categories.Order());
            if (!results.TryGetValue(test.FullName, out var result))
            {
                if (startedTests.TryGetValue(test.FullName, out var runningId) && testOutput.TryGetValue(runningId, out var liveOutput))
                    Append(liveOutput.ToString());
                else
                    Append("No result in this run.");
                return text.ToString();
            }

            text.AppendLine().AppendLine().Append((string?)result.Attribute("result"));
            if (result.Attribute("duration") is { } elapsed)
                text.Append(" · ").Append(elapsed.Value).Append(" s");
            if ((string?)result.Attribute("id") is { } resultId && failureCodes.TryGetValue(resultId, out var error))
                Append($"{error.ExceptionType}{Environment.NewLine}Error code: {error.Code} · HRESULT 0x{error.HResult:X8}");
            var message = result.Element("failure")?.Element("message")?.Value ?? result.Element("reason")?.Element("message")?.Value;
            Append(message);
            var fixtureMessage = FixtureFailure(result)?.Element("message")?.Value;
            if (!string.IsNullOrWhiteSpace(fixtureMessage) && !(message?.Contains(fixtureMessage, StringComparison.Ordinal) ?? false))
                Append(fixtureMessage);
            Append(FailureStack(result));
            Append(result.Element("output")?.Value);
            if ((string?)result.Attribute("id") is { } id && testOutput.TryGetValue(id, out var output))
                Append(output.ToString());
            return text.ToString();

            void Append(string? section)
            {
                if (!string.IsNullOrWhiteSpace(section))
                    text.AppendLine().AppendLine().Append(section.TrimEnd());
            }
        }
    }

    public async Task DiscoverAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(AssemblyPath))
            return;

        string path;
        try
        {
            path = ResolveAssembly(AssemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = exception.Message;
            return;
        }

        TestCase[]? newCatalog = null;
        var completed = await ExecuteAsync(path, null, entry =>
        {
            if (entry is { Kind: "discovery", Xml: { } xml })
                newCatalog = TestCatalog.Read(xml);
        });
        if (!completed || newCatalog is null)
            return;

        if (loadedAssembly != path)
        {
            checkedTests.Clear();
            results.Clear();
            testOutput.Clear();
            startedTests.Clear();
            failureCodes.Clear();
            UpdateSource();
        }
        loadedAssembly = path;
        AssemblyPath = path;
        catalog = newCatalog;
        checkedTests.IntersectWith(catalog.Select(test => test.FullName));
        var filters = Categories.ToDictionary(category => category.Name, category => category.Mode);
        Categories = catalog.SelectMany(test => test.Categories).Distinct(StringComparer.Ordinal).Order()
            .Select(name => new CategoryChoice(name, filters.GetValueOrDefault(name), ApplyFilter)).ToArray();
        Notify(nameof(Categories));
        ApplyFilter();
        Status = $"Discovered {catalog.Length:N0} test cases.";
    }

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

    public Task RunMatchedAsync() => RunAsync(matches.Select(test => test.FullName).ToArray());

    public Task RunSelectedAsync() => RunAsync(SelectedCases());

    public Task RerunFailedAsync() => RunAsync(results.Where(pair => IsFailed(pair.Value)).Select(pair => pair.Key).ToArray());

    public void Stop() => operation?.Cancel();

    public void Close()
    {
        refreshTimer.Stop();
        Stop();
    }

    private string[] SelectedCases() => matches.Where(test => checkedTests.Contains(test.FullName))
        .Select(test => test.FullName).ToArray();

    private async Task RunAsync(string[] names)
    {
        if (loadedAssembly is null || loadedAssembly != AssemblyPath || IsBusy || names.Length == 0)
            return;

        results.Clear();
        testOutput.Clear();
        startedTests.Clear();
        failureCodes.Clear();
        UpdateSource();
        foreach (var node in visibleTests.Values)
            node.Outcome = "";
        Notify(nameof(SelectedDetail));
        var suiteFailed = false;
        var completed = await ExecuteAsync(loadedAssembly, names, entry =>
        {
            if (entry is { Kind: "nunit-event", Xml: { } eventXml })
            {
                var node = XElement.Parse(eventXml);
                if (node.Name == "start-test" && (string?)node.Attribute("fullname") is { } started &&
                    (string?)node.Attribute("id") is { } id)
                {
                    startedTests[started] = id;
                    if (visibleTests.TryGetValue(started, out var row))
                        row.Outcome = "Running";
                }
                else if (node.Name == "test-case" && (string?)node.Attribute("fullname") is { } name)
                {
                    RecordResult(name, node);
                    Notify(nameof(SelectedDetail));
                    if (SelectedNode?.Case?.FullName == name)
                        UpdateSource();
                }
                else if (node.Name == "test-output")
                {
                    AppendTestOutput((string?)node.Attribute("testid"), node.Value);
                    AppendLog(node.Value);
                }
            }
            else if (entry is { Kind: "trace", Text: { } trace })
            {
                AppendTestOutput(entry.TestId, trace);
                AppendLog("[Trace] " + trace);
            }
            else if (entry is { Kind: "test-stdout" or "test-stderr", Text: { } output })
            {
                AppendTestOutput(entry.TestId, output);
                AppendLog(output);
            }
            else if (entry is { Kind: "failure-code", TestId: { } testId, Error: { } error })
            {
                failureCodes[testId] = error;
            }
            else if (entry is { Kind: "result", Xml: { } resultXml })
            {
                var report = XElement.Parse(resultXml);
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
        });
        foreach (var node in visibleTests.Values.Where(node => node.Outcome == "Running"))
            node.Outcome = Status.StartsWith("Stopped", StringComparison.Ordinal) ? "Stopped" : "Interrupted";
        if (completed)
        {
            var failed = results.Values.Count(IsFailed);
            Status = suiteFailed && failed == 0 ? $"Suite failed · {results.Count:N0} cases reported" :
                $"{results.Count:N0} completed · {failed:N0} failed";
        }
        RefreshControls();
    }

    private void RecordResult(string name, XElement node)
    {
        if (!results.ContainsKey(name))
        {
            AppendLog($"{node.Attribute("result")?.Value}  {name}{Environment.NewLine}");
            if (node.Element("output") is { } output)
                AppendLog(output.Value);
        }
        results[name] = node;
        if (visibleTests.TryGetValue(name, out var row))
            row.Outcome = (string?)node.Attribute("result") ?? "";
    }

    private async Task<bool> ExecuteAsync(string assembly, string[]? names, Action<RunnerEvent> onEvent)
    {
        using var stop = new CancellationTokenSource();
        operation = stop;
        var runnerError = "";
        var stderr = "";
        var receivedReport = false;
        var expectedReport = names is null ? "discovery" : "result";
        runLog.Clear();
        RefreshLog();
        Status = names is null ? "Discovering tests…" : $"Running {names.Length:N0} cases…";
        RefreshControls();
        try
        {
            var path = Path.GetFullPath(assembly.Trim());
            var code = await RunnerProcess.ExecuteAsync(path, names, async entry =>
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (entry.Kind is "runner-error" or "stdout" or "stderr" or "no-tests")
                        AppendLog(entry.Text ?? "");
                    if (entry.Kind is "runner-error" or "no-tests")
                        runnerError = entry.Text?.Split('\n', 2)[0].Trim() ?? "";
                    if (entry.Kind == "stderr" && stderr.Length == 0 && !string.IsNullOrWhiteSpace(entry.Text))
                        stderr = entry.Text.Trim();
                    onEvent(entry);
                    if (entry.Kind == expectedReport && entry.Xml is not null)
                        receivedReport = true;
                });
            }, stop.Token);
            if (code == 0 || (names is not null && code == 1))
            {
                if (receivedReport)
                    return true;

                Status = $"Runner exited before returning the {expectedReport} report (exit code {code}).";
                return false;
            }
            Status = runnerError.Length > 0 ? runnerError : stderr.Length > 0 ? stderr : $"Runner exited with code {code}.";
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
            operation = null;
            RefreshLog();
            RefreshControls();
        }
        return false;
    }

    private void ApplyFilter()
    {
        FilterError = "";
        try
        {
            var include = Categories.Where(category => category.Mode == 1).Select(category => category.Name).ToArray();
            var exclude = Categories.Where(category => category.Mode == 2).Select(category => category.Name).ToArray();
            var filter = string.IsNullOrWhiteSpace(AdvancedRule)
                ? new Func<TestCase, bool>(test => !exclude.Any(test.Categories.Contains) &&
                    (include.Length == 0 || (MatchAll ? include.All(test.Categories.Contains) : include.Any(test.Categories.Contains))))
                : new CategoryExpression(AdvancedRule).Parse();
            var query = Search.Trim();
            matches = catalog.Where(test => test.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) && filter(test))
                .ToArray();
        }
        catch (FormatException exception)
        {
            matches = [];
            FilterError = exception.Message;
        }

        var roots = new List<TestNode>();
        var groups = new Dictionary<string, TestNode>(StringComparer.Ordinal);
        visibleTests.Clear();
        foreach (var test in matches)
        {
            var siblings = roots;
            foreach (var group in test.Groups)
            {
                if (!groups.TryGetValue(group.Path, out var node))
                {
                    node = new TestNode(group.Name) { IsExpanded = matches.Length <= 150 };
                    siblings.Add(node);
                    groups.Add(group.Path, node);
                }
                siblings = node.Children;
            }
            var leaf = new TestNode(test.Name, test, checkedTests.Contains(test.FullName), isChecked =>
            {
                if (isChecked)
                    checkedTests.Add(test.FullName);
                else
                    checkedTests.Remove(test.FullName);
                RefreshControls();
            });
            if (results.TryGetValue(test.FullName, out var result))
                leaf.Outcome = (string?)result.Attribute("result") ?? "";
            visibleTests[test.FullName] = leaf;
            siblings.Add(leaf);
        }

        TestTree = roots;
        Notify(nameof(TestTree));
        RefreshControls();
    }

    private void AppendTestOutput(string? id, string text)
    {
        if (id is null)
            return;
        if (!testOutput.TryGetValue(id, out var output))
            testOutput[id] = output = new StringBuilder();
        output.Append(text);
    }

    private void UpdateSource()
    {
        var stack = SelectedNode?.Case is { } test && results.TryGetValue(test.FullName, out var result)
            ? FailureStack(result) : null;
        Source.SetStack(stack);
    }

    private static XElement? FixtureFailure(XElement test) => IsFailed(test)
        ? test.Ancestors("test-suite").Where(suite => (string?)suite.Attribute("site") is "SetUp" or "TearDown" or "Parent")
            .Select(suite => suite.Element("failure")).FirstOrDefault(failure => failure is not null)
        : null;

    private static string? FailureStack(XElement test)
    {
        var stack = test.Element("failure")?.Element("stack-trace")?.Value;
        return string.IsNullOrWhiteSpace(stack) ? FixtureFailure(test)?.Element("stack-trace")?.Value : stack;
    }

    private void AppendLog(string text)
    {
        const int limit = 96_000;
        runLog.Append(text);
        if (runLog.Length > limit)
            runLog.Remove(0, runLog.Length - limit);
        logChanged = true;
    }

    private bool logChanged;

    private void RefreshLog()
    {
        if (!logChanged && runLog.Length != 0)
            return;
        ConsoleText = runLog.ToString();
        if (logChanged && IsBusy)
            Notify(nameof(SelectedDetail));
        logChanged = false;
    }

    private void RefreshControls()
    {
        Notify(nameof(Counts));
        Notify(nameof(IsBusy));
        Notify(nameof(CanEdit));
        Notify(nameof(CanRun));
        Notify(nameof(CanRunSelected));
        Notify(nameof(CanRerun));
    }

    private static bool IsFailed(XElement result) => (string?)result.Attribute("result") == "Failed";
}

internal sealed class TestNode(string name, TestCase? test = null, bool selected = false, Action<bool>? selectionChanged = null)
    : Bindable
{
    private bool isChecked = selected;
    private bool isExpanded;
    private string outcome = "";
    public string Name { get; } = name;
    public TestCase? Case { get; } = test;
    public bool IsTest => Case is not null;
    public bool IsExpanded { get => isExpanded; set => Set(ref isExpanded, value); }
    public string Outcome { get => outcome; set => Set(ref outcome, value); }
    public List<TestNode> Children { get; } = [];
    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (Set(ref isChecked, value))
                selectionChanged?.Invoke(value);
        }
    }
}

internal sealed class CategoryChoice(string name, int mode, Action changed) : Bindable
{
    private int selection = mode;
    public string Name { get; } = name;
    public int Mode
    {
        get => selection;
        set
        {
            if (value >= 0 && Set(ref selection, value))
                changed();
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
