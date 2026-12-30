using System.Text.Json;
using System.Xml.Linq;
using MyNUnit.Runner;

if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine("""
        MyNUnit.Runner <discover|run> <assembly.dll> --events <file>
          [--test <full-name>] [--test-list <json-file>]
          [--include <category>] [--exclude <category>] [--match-all]
        Repeat --test, --include or --exclude to specify multiple values.
        """);
    return 0;
}

try
{
    var options = RunnerOptions.Parse(args);
    using var events = new StreamWriter(
        new FileStream(options.EventPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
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
        var runner = new NUnitSession(options.AssemblyPath);
        using var trace = runner.CaptureTrace((message, id) => WriteEvent("trace", text: message, testId: id));
        var filter = options.CreateFilter();
        runner.LoadTests();
        var discovery = runner.Explore(options.Cases == null ? filter : "<filter/>");
        if (options.Cases is { } cases)
        {
            var ids = cases.Resolve(discovery, options.Requested);
            if (ids.Length > 0)
            {
                filter = new XElement("filter", new XElement("or", ids.Select(id => new XElement("id", id))))
                    .ToString(SaveOptions.DisableFormatting);
                discovery = runner.Explore(filter);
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

        using var capture = runner.CaptureFailureCodes();
        var result = runner.Run(xml =>
        {
            if (capture is not null && xml.StartsWith("<test-case", StringComparison.Ordinal))
            {
                var test = XElement.Parse(xml);
                if (capture.CompleteTest(test) is { } code)
                    WriteEvent("failure-code", testId: (string?)test.Attribute("id"), error: code);
            }
            WriteEvent("nunit-event", xml);
        }, filter);
        WriteEvent("result", result);
        var outcome = (string?)XElement.Parse(result).Attribute("result");
        return outcome == "Failed" ? 1 : 0;
    }
    catch (Exception exception)
    {
        WriteEvent("runner-error", text: exception.ToString());
        Console.Error.WriteLine(exception.Message);
        return 2;
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
