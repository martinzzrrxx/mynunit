using System.Diagnostics;
using NUnit.Framework;
using Win32Exception = System.ComponentModel.Win32Exception;

namespace MyNUnit.SampleTests;

[TestFixture]
public sealed class RepeatedNames
{
    [TestCase(1, TestName = "SameCase")]
    [TestCase(2, TestName = "SameCase")]
    public void Check(int value)
    {
        Console.WriteLine($"case-{value}");
        if (value == 2)
            Assert.Fail("second case failed");
    }
}

[TestFixture]
[NonParallelizable]
public sealed class UnhandledExceptionRecovery
{
    [Test, Order(1)]
    public void A_Completed() { }

    [Test, Order(2)]
    public void B_BackgroundException()
    {
        var worker = new Thread(() =>
            throw new InvalidOperationException("Remote host disconnected during SSL negotiation."));
        worker.Start();
        worker.Join();
    }

    [Test, Order(3)]
    public void C_Continue() { }
}

[TestFixture]
public sealed class AccessViolationRecovery
{
    [Test, Order(1)]
    public void A_Before() { }

    [Test, Order(2)]
    public void B_Crash()
    {
        // Simulate a Windows access violation without corrupting process memory.
        Environment.Exit(unchecked((int)0xC0000005));
    }

    [Test, Order(3)]
    public void C_After() { }
}

[TestFixture]
[Category("Smoke")]
[Parallelizable(ParallelScope.All)]
public sealed class RunnerSamples
{
    private static IEnumerable<int> OutputCases()
    {
        yield return 1;
        yield return 2;
        // The reload smoke test changes discovery only in its temporary copy.
        if (File.Exists(typeof(RunnerSamples).Assembly.Location + ".extra-case"))
            yield return 3;
    }

    [TestCaseSource(nameof(OutputCases))]
    [Category("Network")]
    public async Task WritesAllOutput(int value)
    {
        await Task.Yield();
        Console.WriteLine($"console-{value}");
        Console.Error.WriteLine($"error-{value}");
        Trace.WriteLine($"trace-{value}");
        Trace.TraceInformation($"trace-info-{value}");
        TestContext.Out.WriteLine($"context-out-{value}");
        TestContext.Progress.WriteLine($"progress-{value}");
    }

    [Test]
    [Category("Quarantined")]
    [Category("Network")]
    public void FailsWithSourceLocation() =>
        Assert.That(41, Is.EqualTo(42), "sample failure");

    [Test]
    [Category("Skip")]
    [Ignore("sample skip")]
    public void Skips() { }

    [Test]
    [Category("LongRunning")]
    public async Task WaitsAfterWritingTrace()
    {
        Trace.WriteLine("sample running");
        await Task.Delay(TimeSpan.FromSeconds(30));
    }

    [Test]
    public void WritesLongRunLog()
    {
        Trace.WriteLine("first log marker");
        for (var i = 0; i < 20_000; i++)
            Trace.WriteLine($"burst {i:D5} - output from a busy test");
        Trace.WriteLine("last trace marker");
        Console.WriteLine(new string('L', 1_000_000));
        Console.WriteLine("last console marker");
    }
}

[TestFixture]
public sealed class UncategorizedSamples
{
    [Test]
    public void Passes() => Assert.Pass();
}

[TestFixture]
public sealed class CustomErrorSamples
{
    private sealed class SampleException : Exception
    {
        public int Code => 4567;
    }

    [Test, Category("CustomCode")]
    public void ReportsCustomCode() => throw new SampleException();
}

[TestFixture]
[Category("ErrorCodes")]
public sealed class FailureCodeSamples
{
    [Test]
    public void ReportsThrownCode() => throw new Win32Exception(12345, "native sample error");

    [Test]
    public void IgnoresCaughtCodeBeforeFailedAssertion()
    {
        Assert.Throws<Win32Exception>(ReportsThrownCode);
        Assert.Fail("assertion after a handled native exception");
    }
}

[TestFixture]
[Category("SetupFailure")]
public sealed class BrokenFixture
{
    [OneTimeSetUp]
    public void Setup() => throw new InvalidOperationException("Fixture setup failed.");

    [Test]
    public void RequiresSetup() => Assert.Fail("The test body should not run.");
}

[TestFixture]
[Category("ProcessExit")]
public sealed class ExitingFixture
{
    [OneTimeTearDown]
    public void FinishFixture()
    {
        Thread.Sleep(1200);
        Trace.WriteLine("fixture cleanup completed");
    }

    [Test]
    public void LeavesForegroundThreadAlive()
    {
        // Simulate a library that forgets to shut down a worker after the test returns.
        new Thread(() => Thread.Sleep(TimeSpan.FromSeconds(15))) { IsBackground = false }.Start();
        Console.WriteLine("foreground worker still alive");
    }

    [Test]
    public void ExitsBeforeReportingResult()
    {
        TestContext.Progress.WriteLine("Exiting before the final report.");
        Environment.Exit(0);
    }
}
