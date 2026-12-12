using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using MyNUnit.Runner;
using NUnit.Core;
using NUnit.Engine.Drivers;

namespace MyNUnit.LegacyRunner;

internal sealed class LegacyEvents(Action<string, string, string?> output,
    Action<XElement> report, Action<Exception> error) : EventListener
{
    // The NUnit 2 runner sends the callbacks serially through its event pump.
    private string? activeTestId;

    public void RunStarted(string name, int testCount) { }
    public void RunFinished(TestResult result) { }
    public void RunFinished(Exception exception) => error(exception);
    public void UnhandledException(Exception exception) => error(exception);

    public void TestStarted(TestName testName)
    {
        activeTestId = Id(testName);
        report(new XElement("start-test", new XAttribute("id", activeTestId),
            new XAttribute("fullname", testName.FullName), new XAttribute("name", testName.Name)));
    }

    public void TestFinished(TestResult result)
    {
        activeTestId = null;
        ReportResult(result);
    }

    public void SuiteStarted(TestName testName) { }
    public void SuiteFinished(TestResult result) => ReportResult(result);

    public void TestOutput(TestOutput testOutput)
    {
        var kind = testOutput.Type switch
        {
            TestOutputType.Trace => "trace",
            TestOutputType.Error => "test-stderr",
            _ => "test-stdout"
        };
        output(kind, testOutput.Text, activeTestId);
    }

    private void ReportResult(TestResult result) => report(XElement.Parse(result.ToXml(false).OuterXml));

    private static string Id(TestName name) => string.Format(CultureInfo.InvariantCulture, "{0}-{1}", name.RunnerID, name.TestID);

    public static FailureCodeCapture? CaptureFailureCodes()
    {
        var message = FindFormatter("BuildMessage");
        var stack = FindFormatter("BuildStackTrace");
        return message is null || stack is null ? null : new FailureCodeCapture(
            () => TestExecutionContext.CurrentContext.CurrentTest?.TestName is { } name ? Id(name) : null,
            message, stack);
    }

    private static Func<Exception, string>? FindFormatter(string name) =>
        typeof(TestResult).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
            ?.CreateDelegate(typeof(Func<Exception, string>)) as Func<Exception, string>;
}
