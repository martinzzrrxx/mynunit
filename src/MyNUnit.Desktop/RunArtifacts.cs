using System.Globalization;
using System.Xml.Linq;

namespace MyNUnit.Desktop;

internal sealed class RunArtifacts : IDisposable
{
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly string logPath = Path.Combine(Path.GetTempPath(), $"mynunit-{Guid.NewGuid():N}.log");
    private StreamWriter? writer;
    private bool complete;
    private XDocument? result;

    public bool HasResult => result is not null;
    public XDocument? Report => result;
    public bool HasLog { get; private set; }
    public string? LogError { get; private set; }
    public string FileStem { get; }

    public RunArtifacts(string assemblyPath, int testCount)
    {
        FileStem = $"{Path.GetFileNameWithoutExtension(assemblyPath)}-{started.ToLocalTime():yyyyMMdd-HHmmss}";
        try
        {
            writer = new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose));
            HasLog = true;
            Append($"Assembly: {assemblyPath}{Environment.NewLine}Started: {started:O}{Environment.NewLine}" +
                $"Selected cases: {testCount}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogError = exception.Message;
        }
    }

    public RunArtifacts(string fileStem, XDocument? report, Stream? log)
    {
        FileStem = fileStem;
        result = report;
        complete = true;
        if (log is null)
            return;
        try
        {
            writer = new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose));
            log.CopyTo(writer.BaseStream);
            writer.Flush();
            HasLog = true;
        }
        catch
        {
            CloseWriter();
            throw;
        }
    }

    public void Append(string text)
    {
        if (complete)
            return;
        try
        {
            writer?.Write(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogError = exception.Message;
            CloseWriter();
        }
    }

    public void Complete(string status)
    {
        Append($"{Environment.NewLine}Finished: {DateTimeOffset.UtcNow:O}{Environment.NewLine}{status}{Environment.NewLine}");
        complete = true;
        try { writer?.Flush(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogError ??= exception.Message;
        }
    }

    public void RecordResult(XElement report)
    {
        if (report.Name == "test-run")
        {
            result = new XDocument(new XElement(report));
            return;
        }

        var cases = report.Descendants("test-case").ToArray();
        var ended = DateTimeOffset.UtcNow;
        result = new XDocument(new XElement("test-run",
            new XAttribute("id", "1"),
            new XAttribute("name", FileStem),
            Attribute("testcasecount", cases.Length),
            Attribute("total", cases.Length),
            Attribute("result", "Inconclusive"),
            Attribute("passed", Count("Passed")),
            Attribute("failed", Count("Failed")),
            Attribute("skipped", Count("Skipped")),
            Attribute("inconclusive", Count("Inconclusive")),
            Attribute("asserts", cases.Sum(test => (long?)test.Attribute("asserts") ?? 0)),
            Attribute("start-time", started.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
            Attribute("end-time", ended.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
            Attribute("duration", (ended - started).TotalSeconds),
            new XElement(report)));

        XAttribute Attribute(string name, object fallback) =>
            report.Attribute(name) is { } attribute ? new XAttribute(attribute) : new XAttribute(name, fallback);
        int Count(string outcome) => cases.Count(test => (string?)test.Attribute("result") == outcome);
    }

    public Task WriteResultAsync(Stream target)
    {
        var report = result ?? throw new InvalidOperationException("This run has no final NUnit result.");
        // History keeps independent case names. External NUnit consumers expect the original names.
        if (report.Descendants("test-case").Attributes("mynunit-original").Any())
        {
            report = new XDocument(report);
            foreach (var marker in report.Descendants("test-case").Attributes("mynunit-original").ToArray())
            {
                marker.Parent!.SetAttributeValue("fullname", marker.Value);
                marker.Remove();
            }
        }
        return report.SaveAsync(target, SaveOptions.None, CancellationToken.None);
    }

    public async Task WriteLogAsync(Stream target)
    {
        if (!HasLog)
            throw new InvalidOperationException("This run has no log.");

        await using var source = File.Open(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await source.CopyToAsync(target);
    }

    private void CloseWriter()
    {
        var openWriter = writer;
        writer = null;
        try
        {
            openWriter?.Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogError ??= exception.Message;
        }
    }

    public void Dispose()
    {
        CloseWriter();
        HasLog = false;
        try
        {
            File.Delete(logPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup can fail if another process still has the temporary log open.
        }
    }
}
