# MyNUnit

MyNUnit is a desktop runner for NUnit tests. Open a compiled test assembly, choose which tests to run, and inspect failures alongside source code and console output.

## Get started on Windows

1. Open [GitHub Releases](https://github.com/martinzzrrxx/mynunit/releases/latest) and download **MyNUnit-Setup.exe** for Windows x64 when available.
2. Run the installer and open **MyNUnit** from the Start menu. For a portable copy or an older release, extract the entire self-contained ZIP and launch `MyNUnit.Desktop.exe`. Keep both runner folders beside the executable.
3. Click **Browse…** and select your test DLL from its build output folder. Keep `nunit.framework.dll` and the other test dependencies in that folder.
4. Once discovery finishes, check a test or group in **Test Explorer** and click **▶ Run**.

The desktop app includes its own .NET 10 runtime. Tests run in a separate process and need a compatible runtime on your machine.

| Test assembly | Runtime required |
| --- | --- |
| NUnit 3 targeting .NET 6 or later | A .NET runtime compatible with the test assembly and its dependencies |
| NUnit 2.6.4 targeting .NET Framework 4.8 | .NET Framework 4.8 on Windows |

The NUnit 2 runner loads each test assembly in a separate AppDomain. It uses the test DLL's directory as the application base and working directory, and reads configuration from `<assembly>.dll.config` when present.

## Update MyNUnit

The installed Windows app checks GitHub Releases at startup. Click **Check for updates** in the status bar to check again. When an update is available, click **Update to v…** to download it. Choose **Restart & update** when you are ready. Restart is disabled during discovery and test runs. Save any results or logs you need before restarting.

The portable ZIP uses manual updates. To switch to in-app updates, close the portable app and run the installer once. Both editions use the same settings at `%LOCALAPPDATA%\MyNUnit\settings.json`. The installer uses a separate directory. Only the updater needs the release JSON and `.nupkg` files.

## Choose what to run

Use **Search tests** to narrow the tree. Check a group to select all matching tests in that group, or right-click a test or group to run it directly.

Cases with the same full NUnit name keep their original names. You can check, run, and review each row separately. An exact `test` rule matches all occurrences of the name. Exported NUnit XML keeps the original names and IDs.

MyNUnit distinguishes identically named cases from the same method by discovery order before filtering. If that order changes, history may refer to a different input in a later build. Use distinct names when comparing those inputs across builds.

When you check a whole group, **Reload** also selects new tests added to that group. Checking tests individually, unchecking a member, or checking only a filtered subset keeps the selection limited to specific tests.

**Run uses the checked tests that match the current filters.** If none of the matching tests are checked, it runs **all matching tests**. Hover over the button to check the scope before starting.

During discovery or execution, the Run button changes to **Stop**. Use **Rerun failed** to retry failures from the last run.

### Filter by category

- Press **Ctrl+Shift+F** to search category names. Press **Esc** to clear the search. Searching and switching between **All**, **Included**, and **Excluded** only change the category list.
- Click **+** to include a category or **−** to exclude it. Click the same button again to clear the choice. Exclusions take priority.
- Choose **Match: Any** to accept any included category or **Match: All** to require every included category. With no inclusions, only exclusions apply.
- Star frequently used categories to pin them. Click **Tests** to sort by test count across the assembly. Use **Presets** to save and reuse filter combinations.
- During a run, you can switch between **All**, **Included** and **Excluded**, search and sort categories, and view the advanced rule. Editing is available again when the run ends.

For exceptions to the usual exclusion rules, open **Rule…**. For example, this rule runs network tests outside quarantine, plus every smoke test, including quarantined smoke tests.

```text
(cat == Network && cat != Quarantined) || cat == Smoke
```

An active rule overrides the category buttons. Click **Rule active ×** to return to your previous choices.

## Follow a run and inspect failures

The progress bar shows completion and elapsed time. Hover over a tile for details or click it to select the corresponding test. For large runs, click a grouped tile to open a live heatmap of individual tests.

If an access violation or unhandled .NET exception terminates the runner during a test, MyNUnit keeps completed results and starts a fresh process for the remaining tests. Fixture setup may run again. Tests in progress at the time of the crash are marked as failed because the runner cannot identify which parallel test caused the crash. The log, XML export, and history cover the entire run. If no test was known to be running, MyNUnit stops to avoid repeating the crash.

Use the dropdown beside the test search box to filter the explorer, progress bar, and heatmap by the latest run. Choose **All**, **Failed**, **Ignored**, **Passed**, **Skipped** (other skipped tests), or **Other** (remaining results, such as inconclusive tests). Search and category filters still apply to the explorer. **Run** uses the matching tests. Select **All** or clear the filter on the progress bar to reset the outcome filter.

Select a failed test to inspect its duration, error message, stack trace, and output. When available, MyNUnit also shows the error code and HRESULT. Click the file name and line number above the source preview to open the stack trace. Choose a frame to highlight its source line, or drag across the text to copy it. If the build machine used a different source directory, open **Path mapping…**, enter the build and local source roots, and click **Apply mapping**.

## Copy logs and export results

**Run output** shows the full console and trace log. Select a test to see its own output. Use **Ctrl+A** and **Ctrl+C** or the right-click menu to copy log entries. Large logs use temporary storage that MyNUnit cleans up on the next run or when you close the app.

Use **Export last run** on the top toolbar to save NUnit XML or the complete run log. Both exports cover the entire last run, regardless of the selected test or progress filter. After stopping a run, you can still export the log collected so far. XML export requires a final report.

## Reopen or reload an assembly

MyNUnit reopens the last assembly at startup. Use **Recent** to switch assemblies. Star a category to pin it across all assemblies that use the same category name, including capitalization. Removing a star also applies everywhere. Each assembly keeps its own search text, category filters, checked tests, selected test, and expanded or collapsed groups. Clearing a search restores the tree layout you used before searching. The app also remembers your theme, window size, and panel layout.

Reopening the same build restores its last run, including progress, durations, failures, output, and available exports. Assemblies with the same file name in different folders have separate histories.

If a newer archive cannot be read, MyNUnit tries the next readable run and shows the restored time in the status bar. Damaged archives remain in History for review or deletion. A readable run with no matching tests stops the search.

After a rebuild, a banner identifies results from the previous build. Choose **Dismiss** to hide the banner without clearing the results. It appears again the next time MyNUnit restores results from a previous build.

MyNUnit restores only tests whose full names are unique in both the saved run and the current assembly. New or renamed tests appear as unrun. Removed tests are excluded from progress and **Rerun failed**. The run log, elapsed time, and exports still describe the original run. Starting a new run clears the banner and replaces the displayed results.

After a rebuild, click **Reload** in the red **Test Assembly changed** banner to refresh the test list. MyNUnit keeps your filters and any checked tests that still exist. Reloading does not start a run.

## Run history and comparisons

Right-click a test in the explorer and choose **View test history** to see its saved results for the current assembly path. The list shows the newest result first. Select a point on the duration chart to locate its run, or select a row to highlight its point. Double-click a row to open the saved details and output for that test.

**Switches** counts transitions between passed and failed. **Current streak** counts consecutive passes or failures ending with the latest completed result. Other outcomes remain in the list and do not break a streak or affect the pass rate. Runs without the exact, case-sensitive test name are omitted. Duplicate matches and unreadable archives are counted separately and excluded.

Choose **All**, **Failed** or **Passed** under **Duration** to filter just the chart. The chart and average use passes and failures with recorded NUnit durations, including zero. Points are equally spaced, oldest first. The time labels show the first and last visible run starts in local time, falling back to the archive time if the start is unavailable.

Open **History** to see the **Run History** tab with saved runs for the loaded assembly, newest first. Double-click a run or right-click it and choose **View results** to search its tests, inspect failures and stack traces, or read test and run output without replacing the current run. Stopped runs retain the results collected before cancellation.

Use **Set baseline** to pin a reference run for this assembly. **Clear baseline** returns to comparing each new run with the preceding run. The main window shows regressions (passed → failed), fixes (failed → passed), and tests that failed in both runs. Click a count to narrow the test tree within the current filters, then choose **Clear** to return. When the displayed run is itself the baseline, the next run starts automatic comparison.

To compare any two runs, right-click each in turn and choose **Use as A** for the reference and **Use as B** for the comparison. **Swap** reverses the direction. These choices leave the pinned baseline unchanged. **Differences** includes outcome changes, changed failure details, slowdowns and unmatched cases. **All tests** includes unchanged cases too.

### Inspect failures and timing

Double-click a row with a failure in either run, or right-click it and choose **Compare failure**. The two columns align matching message and stack lines and highlight differences. **Still failed** includes all repeated failures. **New reason** filters repeated failures with different messages or error codes, and **New stack** finds changed stack traces. A change in the text does not necessarily mean the underlying cause changed.

Time differences use the original NUnit durations. **B − A** is positive when B took longer. **Change %** uses A as the denominator and is unavailable for a zero baseline. Choose a time or percentage sort order to rank the changes. **Slowdowns** requires two passing results and both increases to exceed the limits in **Thresholds** (defaults of 50% and 1 second). Choose **Apply** to save these limits across restarts.

Comparisons use case-sensitive full test names. Tests missing from one run appear under **Only in A** or **Only in B**, which can happen after a partial rerun. Duplicate names appear as **Ambiguous**. Skipped, stopped, interrupted and unrun cases never count as fixes or regressions.

Right-click a saved run and choose **Edit name and notes** to annotate it without changing its timestamp. Hover over the name to read the notes. Use Ctrl or Shift to select multiple runs, then press **Delete** or choose **Delete…** from the context menu. Review the list and size before confirming permanent deletion. A pinned baseline is excluded until you clear it.

**Storage** shows the number and combined size of archives and notes for the current assembly path. By default, saving a run keeps the latest 50 runs plus the pinned baseline if it is older. Set the limit to 0 for unlimited history. Applying a limit prompts for confirmation if any existing runs would be removed. Subsequent saves clean up automatically.

Archives include potentially sensitive logs. On Windows, MyNUnit stores them under `%LOCALAPPDATA%\MyNUnit\LastRuns`, including the last archive saved by older versions. Manually exported files are stored separately and are unaffected by cleanup.

### Flaky Tests

In **History**, select the **Flaky Tests** tab to find tests in the current assembly that both passed and failed across the last 20 saved runs. Choose the last 10, 20, 50 or all runs. The range counts assembly runs, including partial runs. Only passed and failed results with a unique, case-sensitive full name count toward each test's statistics. Skipped, missing and interrupted results do not break a streak. A change across builds can also cause a test to appear here, so check the history before concluding that it is unreliable.

The list starts with the most switches. Click any column header to sort, then click it again to reverse the order. The arrow marks the current direction. **Current streak** sorts by the number of consecutive passes or failures. Double-click a row to inspect the test's full saved history.

### Performance

In **History**, select **Performance** to compare test durations across the last 10, 20, 50 or all saved runs. The default is 20. Each row covers a current test with a unique full name and at least one timed pass. Failed, skipped, missing and ambiguous results are excluded. A recorded time of zero counts.

The slowest averages appear first. Search by test name or click a column header to sort. Hover over a header for a definition. **Median** shows the middle duration after sorting, averaging the middle two for an even count. **Total** adds the time spent on that test across its timed passes.

**Trend** shows timed passes from oldest to newest, with a separate scale for each test. Higher points mean slower passes. Hover over a point for its duration or click the header to sort by the most recent passing time. Double-click a row to see the full test history.

## Run from the command line

From the extracted folder, use PowerShell to discover tests or run a filtered set without opening the desktop app. Replace the example path with your test DLL and use a new event file for each command.

```powershell
$runner = '.\Runner\MyNUnit.Runner.dll'
$assembly = 'C:\Tests\Example.Tests.dll'

dotnet $runner discover $assembly --events discovery.jsonl
dotnet $runner run $assembly --include Network --exclude Quarantined --events run.jsonl
```

For NUnit 2.6.4, replace `dotnet $runner` with `.\LegacyRunner\MyNUnit.LegacyRunner.exe`. Exit codes are `0` for success, `1` for test failures, `2` for a runner error, and `3` for no matching tests.
