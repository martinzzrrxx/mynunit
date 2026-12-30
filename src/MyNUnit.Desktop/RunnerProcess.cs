using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MyNUnit.Desktop;

internal sealed record RunnerErrorCode(string ExceptionType, int Code, int HResult);

internal sealed record RunnerEvent(string Kind, string? Xml = null, string? Text = null, string? TestId = null,
    RunnerErrorCode? Error = null);

internal static class RunnerProcess
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(1);

    public static async Task<int> ExecuteAsync(string assembly, string[]? tests, bool identifyCases,
        Func<RunnerEvent, Task> report, CancellationToken cancellationToken)
    {
        var legacy = UsesNUnit2(assembly);
        if (legacy && !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The NUnit 2 / .NET Framework Runner requires Windows.");

        var worker = legacy
            ? Path.Combine(AppContext.BaseDirectory, "LegacyRunner", "MyNUnit.LegacyRunner.exe")
            : Path.Combine(AppContext.BaseDirectory, "Runner", "MyNUnit.Runner.dll");
        if (!File.Exists(worker))
            throw new FileNotFoundException("The NUnit Runner could not be found.", worker);

        var directory = Directory.CreateTempSubdirectory("mynunit-");
        var eventPath = Path.Combine(directory.FullName, "events.jsonl");
        var testList = Path.Combine(directory.FullName, "tests.json");
        try
        {
            var start = CreateStartInfo(assembly, worker, eventPath, tests is not null, legacy);
            if (identifyCases)
                start.ArgumentList.Add("--identify-cases");
            if (tests is not null)
            {
                await File.WriteAllTextAsync(testList, JsonSerializer.Serialize(tests), cancellationToken);
                start.ArgumentList.Add("--test-list");
                start.ArgumentList.Add(testList);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The Runner could not start.");
            using var stop = cancellationToken.Register(() => Stop(process));
            using var drain = new CancellationTokenSource();
            var stdout = ForwardLinesAsync(process.StandardOutput, "stdout", report, drain.Token);
            var stderr = ForwardLinesAsync(process.StandardError, "stderr", report, drain.Token);
            try
            {
                var forcedExit = await ReadEventsAsync(process, eventPath, report, tests is null ? "discovery" : "result");
                await process.WaitForExitAsync();
                cancellationToken.ThrowIfCancellationRequested();
                // A runner stopped after a complete report has no meaningful native exit code.
                return forcedExit ? 0 : process.ExitCode;
            }
            finally
            {
                Stop(process);
                // A surviving child may still hold an inherited stdout/stderr handle.
                drain.CancelAfter(ShutdownGrace);
                await Task.WhenAll(stdout, stderr);
            }
        }
        finally
        {
            File.Delete(testList);
            File.Delete(eventPath);
            directory.Delete();
        }
    }

    private static bool UsesNUnit2(string assembly)
    {
        var framework = Path.Combine(Path.GetDirectoryName(assembly)!, "nunit.framework.dll");
        return File.Exists(framework) && AssemblyName.GetAssemblyName(framework).Version?.Major == 2;
    }

    private static ProcessStartInfo CreateStartInfo(string assembly, string worker, string eventPath, bool run, bool legacy)
    {
        var start = new ProcessStartInfo
        {
            FileName = legacy ? worker : FindDotnet(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (!legacy)
        {
            var config = Path.ChangeExtension(assembly, ".runtimeconfig.json");
            if (!File.Exists(config))
            {
                var candidates = Directory.GetFiles(Path.GetDirectoryName(assembly)!, "*.TestHarness.runtimeconfig.json");
                if (candidates.Length == 1)
                    config = candidates[0];
            }
            if (File.Exists(config))
            {
                start.ArgumentList.Add("exec");
                start.ArgumentList.Add("--runtimeconfig");
                start.ArgumentList.Add(config);
            }
            start.ArgumentList.Add(worker);
        }
        foreach (var option in new[] { run ? "run" : "discover", assembly, "--events", eventPath })
            start.ArgumentList.Add(option);
        return start;
    }

    private static string FindDotnet()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
            return configured;
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        var fileName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (root is not null && File.Exists(Path.Combine(root, fileName)))
            return Path.Combine(root, fileName);
        if (OperatingSystem.IsMacOS() && File.Exists("/usr/local/share/dotnet/dotnet"))
            return "/usr/local/share/dotnet/dotnet";
        return fileName;
    }

    private static async Task<bool> ReadEventsAsync(Process process, string path, Func<RunnerEvent, Task> report,
        string finalKind)
    {
        var forcedExit = false;
        while (!File.Exists(path) && !process.HasExited)
            await Task.Delay(40).ConfigureAwait(false);
        if (!File.Exists(path))
            return false;

        using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var buffer = new char[8192];
        var line = new StringBuilder();
        while (true)
        {
            var exited = process.HasExited;
            var count = await reader.ReadAsync(buffer).ConfigureAwait(false);
            if (count == 0)
            {
                if (exited)
                    return forcedExit;
                await Task.Delay(40).ConfigureAwait(false);
                continue;
            }

            var start = 0;
            for (var index = 0; index < count; index++)
            {
                if (buffer[index] != '\n')
                    continue;
                line.Append(buffer, start, index - start);
                var entry = JsonSerializer.Deserialize<RunnerEvent>(line.ToString(), JsonOptions);
                if (entry is not null)
                {
                    await report(entry).ConfigureAwait(false);
                    if (entry.Kind == finalKind && entry.Xml is not null && !process.HasExited)
                        forcedExit = await FinishRunnerAsync(process).ConfigureAwait(false);
                }
                line.Clear();
                start = index + 1;
            }
            line.Append(buffer, start, count - start);
        }
    }

    // Start the grace period only after NUnit has finished teardown and delivered its final report.
    private static async Task<bool> FinishRunnerAsync(Process process)
    {
        using var grace = new CancellationTokenSource(ShutdownGrace);
        try
        {
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException) when (grace.IsCancellationRequested)
        {
            // A foreground thread left behind by a test may keep the runner alive.
            // Only stop the runner itself, not other processes launched by the tests.
            try
            {
                process.Kill();
                return true;
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                return false;
            }
        }
    }

    private static async Task ForwardLinesAsync(StreamReader stream, string kind, Func<RunnerEvent, Task> report,
        CancellationToken drain)
    {
        try
        {
            while (await stream.ReadLineAsync(drain).AsTask().WaitAsync(drain).ConfigureAwait(false) is { } line)
                await report(new RunnerEvent(kind, Text: line + Environment.NewLine)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (drain.IsCancellationRequested)
        {
            // Stop waiting for EOF after the runner itself is gone.
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
    }
}
