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

    public static async Task<int> ExecuteAsync(string assembly, string[]? tests,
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
            if (tests is not null)
            {
                await File.WriteAllTextAsync(testList, JsonSerializer.Serialize(tests), cancellationToken);
                start.ArgumentList.Add("--test-list");
                start.ArgumentList.Add(testList);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("The Runner could not start.");
            using var stop = cancellationToken.Register(() => Stop(process));
            try
            {
                var stdout = ForwardLinesAsync(process.StandardOutput, "stdout", report);
                var stderr = ForwardLinesAsync(process.StandardError, "stderr", report);
                await Task.WhenAll(ReadEventsAsync(process, eventPath, report), stdout, stderr);
                await process.WaitForExitAsync();
                cancellationToken.ThrowIfCancellationRequested();
                return process.ExitCode;
            }
            finally
            {
                Stop(process);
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

    private static async Task ReadEventsAsync(Process process, string path, Func<RunnerEvent, Task> report)
    {
        while (!File.Exists(path) && !process.HasExited)
            await Task.Delay(40).ConfigureAwait(false);
        if (!File.Exists(path))
            return;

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
                    return;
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
                    await report(entry).ConfigureAwait(false);
                line.Clear();
                start = index + 1;
            }
            line.Append(buffer, start, count - start);
        }
    }

    private static async Task ForwardLinesAsync(StreamReader stream, string kind, Func<RunnerEvent, Task> report)
    {
        while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
            await report(new RunnerEvent(kind, Text: line + Environment.NewLine)).ConfigureAwait(false);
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
