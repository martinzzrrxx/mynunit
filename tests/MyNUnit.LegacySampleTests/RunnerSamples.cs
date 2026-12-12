using System;
using System.Diagnostics;
using NUnit.Framework;
using Win32Exception = System.ComponentModel.Win32Exception;

namespace MyNUnit.LegacySampleTests;

[TestFixture]
[Category("Legacy")]
public sealed class RunnerSamples
{
    [TestCase(1)]
    [TestCase(2)]
    [Category("Network")]
    public void WritesOutput(int value)
    {
        Console.WriteLine($"legacy-stdout-{value}");
        Console.Error.WriteLine($"legacy-stderr-{value}");
        Trace.WriteLine($"legacy-trace-{value}");
    }

    [Test]
    [Category("Network")]
    [Category("Quarantined")]
    public void ExcludedFromNetworkRun() => Assert.Fail("Excluded case");

    [Test]
    [Category("ErrorCodes")]
    public void ThrowsNativeError() => throw new Win32Exception(12345, "legacy native error");

    [Test]
    [Category("ErrorCodes")]
    public void FailsAfterHandledError()
    {
        Assert.Throws<Win32Exception>(ThrowsNativeError);
        Assert.Fail("Legacy assertion after handled error");
    }

    [Test]
    [Category("LongRunning")]
    public void WritesTraceBeforeWaiting()
    {
        Trace.WriteLine("legacy cancellation marker");
        System.Threading.Thread.Sleep(TimeSpan.FromSeconds(30));
    }
}

[TestFixture]
[Category("SetupFailure")]
public sealed class BrokenFixture
{
    [TestFixtureSetUp]
    public void Setup() => throw new InvalidOperationException("Fixture setup failed.");

    [Test]
    public void RequiresSetup() => Assert.Fail("The test body should not run.");
}
