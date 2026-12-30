using System.Text.Json;
using System.Xml.Linq;
using MyNUnit.LegacyRunner;
using MyNUnit.Runner;
using NUnit.Core;
using NUnit.Engine.Drivers;

if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
{
    Console.WriteLine("MyNUnit.LegacyRunner <discover|run> <NUnit 2 assembly.dll> --events <file>");
    return 0;
}

try
{
    if (AppDomain.CurrentDomain.IsDefaultAppDomain())
    {
        var assembly = Path.GetFullPath(args[1]);
        if (!File.Exists(assembly))
            throw new FileNotFoundException("Test assembly was not found.", assembly);

        // ASP.NET host proxies must resolve their types from the test assembly's directory.
        // Keep the event listener and exception capture in that same domain.
        var setup = new AppDomainSetup
        {
            ApplicationBase = Path.GetDirectoryName(assembly),
            ConfigurationFile = assembly + ".config",
            // Preserve .NET 4.8 stack traces with portable PDB source locations.
            TargetFrameworkName = AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName
        };
        var domain = AppDomain.CreateDomain("test-domain-" + Path.GetFileName(assembly), null, setup);
        try
        {
            return domain.ExecuteAssembly(typeof(Program).Assembly.Location, args);
        }
        finally
        {
            AppDomain.Unload(domain);
        }
    }

    var options = RunnerOptions.Parse(args);
    using var events = new StreamWriter(new FileStream(options.EventPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
    {
        AutoFlush = true
    };

    void WriteEvent(string kind, string? xml = null, string? text = null, string? testId = null, FailureCode? error = null)
    {
        xml = options.Cases?.Apply(xml) ?? xml;
        var line = JsonSerializer.Serialize(new { kind, xml, text, testId, error });
        lock (events)
        {
            events.WriteLine(line);
        }
    }

    try
    {
        Directory.SetCurrentDirectory(Path.GetDirectoryName(options.AssemblyPath)!);
        var runner = new RemoteTestRunner(1);
        try
        {
            if (!runner.Load(new TestPackage(options.AssemblyPath)) || runner.Test is null)
                throw new InvalidOperationException("NUnit 2 could not find tests in the assembly.");
            if (runner.Test.RunState == RunState.NotRunnable)
                throw new InvalidOperationException(runner.Test.IgnoreReason ?? "NUnit 2 could not load the test assembly.");

            var filter = NUnit2FrameworkDriver.CreateNUnit2TestFilter(options.CreateFilter());
            var discovery = runner.Test.ToXml(options.Cases == null ? filter : TestFilter.Empty).OuterXml;
            if (options.Cases is { } cases)
            {
                var ids = cases.Resolve(discovery, options.Requested);
                if (ids.Length > 0)
                {
                    var selected = new NUnit.Core.Filters.OrFilter();
                    foreach (var id in ids)
                    {
                        var parts = id.Split('-');
                        selected.Add(new NUnit.Core.Filters.IdFilter(int.Parse(parts[0]), TestID.Parse(parts[1])));
                    }
                    filter = selected;
                    discovery = runner.Test.ToXml(filter).OuterXml;
                }
            }
            WriteEvent("discovery", discovery, text: System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);

            if (options.Command == "discover")
                return 0;
            if (!XElement.Parse(discovery).Descendants("test-case").Any())
            {
                WriteEvent("no-tests", text: "No test cases match the selection.");
                return 3;
            }

            using var capture = LegacyEvents.CaptureFailureCodes();
            var listener = new LegacyEvents(
                (kind, text, testId) => WriteEvent(kind, text: text, testId: testId),
                result =>
                {
                    if (capture?.CompleteTest(result) is { } code)
                        WriteEvent("failure-code", testId: (string?)result.Attribute("id"), error: code);
                    WriteEvent("nunit-event", result.ToString(SaveOptions.DisableFormatting));
                },
                exception => WriteEvent("runner-error", text: exception.ToString()));
            var outcome = runner.Run(listener, filter, tracing: true, logLevel: LoggingThreshold.Off);
            WriteEvent("result", outcome.ToXml(true).OuterXml);
            return outcome.IsFailure || outcome.IsError || outcome.ResultState == ResultState.NotRunnable ? 1 : 0;
        }
        finally
        {
            runner.Unload();
        }
    }
    catch (Exception exception)
    {
        WriteEvent("runner-error", text: exception.ToString());
        return 2;
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
