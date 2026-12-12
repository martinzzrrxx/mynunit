using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using MyNUnit.Desktop;

if (args.Length is < 1 or > 2)
    throw new ArgumentException("Specify the modern sample DLL and, on Windows, the optional legacy sample DLL.");

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
await using var session = HeadlessUnitTestSession.StartNew(typeof(SmokeAppBuilder));
await session.Dispatch<int>(async () =>
{
    var workspace = new Workspace();
    var window = new MainWindow(workspace, null);
    window.Show();
    try
    {
        await VerifySuite(args[0], "WritesAllOutput", "FailsWithSourceLocation", "sample failure",
            ["console-1", "error-1", "trace-1"], expectCode: false);
        if (args.Length == 2)
            await VerifySuite(args[1], "WritesOutput", "ThrowsNativeError", "legacy native error",
                ["legacy-stdout-1", "legacy-stderr-1", "legacy-trace-1"], expectCode: true);
    }
    finally
    {
        window.Close();
    }
    return 0;

    async Task VerifySuite(string path, string passing, string failing, string message, string[] markers, bool expectCode)
    {
        workspace.Search = "";
        workspace.AdvancedRule = "";
        workspace.AssemblyPath = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.dll");
        await workspace.DiscoverAsync();
        Require(!workspace.CanRun && workspace.Status.Contains("not found", StringComparison.OrdinalIgnoreCase),
            $"The missing assembly did not produce a usable error. {workspace.Status}");

        workspace.AssemblyPath = path;
        await workspace.DiscoverAsync();
        Require(workspace.CanRun, workspace.Status);

        workspace.AdvancedRule = "(cat == Network && cat != Quarantined) || cat == Quarantined";
        Require(FindCases(workspace.TestTree).Count() == 3, "The category exception did not restore the quarantined case.");
        workspace.AdvancedRule = "cat == Network && cat != Quarantined";
        var shownTests = window.FindControl<TreeView>("Tests")?.ItemsSource;
        Require(ReferenceEquals(shownTests, workspace.TestTree), "The explorer did not bind to the filtered tree.");
        var cases = FindCases(workspace.TestTree).ToArray();
        Require(cases.Length == 2 && cases.All(test => test.Name.StartsWith(passing, StringComparison.Ordinal)),
            "The advanced rule should retain only the two parameterized cases.");

        var selected = cases.Single(test => test.Name == $"{passing}(1)");
        selected.IsChecked = true;
        await workspace.RunSelectedAsync();
        Require(workspace.Status == "1 completed · 0 failed" && selected.Outcome == "Passed",
            $"The selected test did not pass. {workspace.Status}");
        Require(markers.All(marker => workspace.ConsoleText.Contains(marker, StringComparison.Ordinal)),
            "The run lost Console or Trace output.");

        workspace.AdvancedRule = "";
        workspace.Search = failing;
        var failure = FindCases(workspace.TestTree).Single();
        workspace.SelectedNode = failure;
        await workspace.RunMatchedAsync();
        var detail = window.FindControl<TextBox>("FailureDetails")?.Text ?? "";
        Require(failure.Outcome == "Failed" && detail.Contains(message, StringComparison.Ordinal), "The failure detail was not shown.");
        Require(!expectCode || detail.Contains("Error code: 12345", StringComparison.Ordinal),
            "The failure detail did not contain the legacy error code.");
        Require(workspace.Source.Lines.Any(line => line.IsTarget), "The source preview did not load the failed line.");

        await workspace.RerunFailedAsync();
        Require(workspace.Status == "1 completed · 1 failed" && failure.Outcome == "Failed",
            $"Rerun failed did not return a fresh result. {workspace.Status}");

        workspace.Search = "RequiresSetup";
        var setup = FindCases(workspace.TestTree).Single();
        workspace.SelectedNode = setup;
        await workspace.RunMatchedAsync();
        Require(setup.Outcome == "Failed" && workspace.SelectedDetail.Contains("Fixture setup failed.", StringComparison.Ordinal)
            && workspace.Source.Lines.Any(line => line.IsTarget && line.Text.Contains("Fixture setup failed.", StringComparison.Ordinal)),
            "The failed fixture's cause or source line was lost.");

        if (!expectCode)
        {
            workspace.Search = "ExitsBeforeReportingResult";
            var interrupted = FindCases(workspace.TestTree).Single();
            await workspace.RunMatchedAsync();
            Require(interrupted.Outcome == "Interrupted" &&
                workspace.Status == "Runner exited before returning the result report (exit code 0).",
                $"An early exit was not reported as an interruption. {workspace.Status}");
        }

        workspace.Search = expectCode ? "WritesTraceBeforeWaiting" : "WaitsAfterWritingTrace";
        var waiting = FindCases(workspace.TestTree).Single();
        var pending = workspace.RunMatchedAsync();
        var marker = expectCode ? "legacy cancellation marker" : "sample running";
        while (workspace.IsBusy && !workspace.ConsoleText.Contains(marker, StringComparison.Ordinal))
            await Task.Delay(30, timeout.Token);
        Require(workspace.IsBusy, $"The long-running test finished before its Trace appeared. {workspace.Status}");
        workspace.Stop();
        await pending;
        Require(waiting.Outcome == "Stopped" && workspace.CanRun && workspace.ConsoleText.Contains(marker, StringComparison.Ordinal),
            $"The tool did not recover cleanly from cancellation. {workspace.Status}");

        workspace.Search = $"{passing}(1)";
        await workspace.RunMatchedAsync();
        Require(workspace.Status == "1 completed · 0 failed",
            $"The next run after cancellation did not pass. {workspace.Status}");
    }
}, timeout.Token).WaitAsync(timeout.Token);

Console.WriteLine("Desktop checks passed.");

static IEnumerable<TestNode> FindCases(IEnumerable<TestNode> nodes) =>
    nodes.SelectMany(node => node.IsTest ? [node] : FindCases(node.Children));

static void Require(bool success, string message)
{
    if (!success)
        throw new InvalidOperationException(message);
}

public static class SmokeAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
