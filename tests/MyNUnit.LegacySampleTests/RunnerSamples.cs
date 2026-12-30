using System;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Win32Exception = System.ComponentModel.Win32Exception;

namespace MyNUnit.LegacySampleTests;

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
public sealed class UnhandledExceptionRecovery
{
    [Test]
    public void A_Completed() { }

    [Test]
    public void B_BackgroundException()
    {
        var worker = new System.Threading.Thread(() =>
            throw new InvalidOperationException("Remote host disconnected during SSL negotiation."));
        worker.Start();
        worker.Join();
    }

    [Test]
    public void C_Continue() { }
}

[TestFixture]
public sealed class AccessViolationRecovery
{
    [Test]
    public void A_Before() { }

    [Test]
    public void B_Crash()
    {
        // Simulate a Windows access violation without corrupting process memory.
        Environment.Exit(unchecked((int)0xC0000005));
    }

    [Test]
    public void C_After() { }
}

[TestFixture]
[Category("Legacy")]
public sealed class RunnerSamples
{
    [Test]
    public void UsesTestAssemblyDomain()
    {
        var domain = AppDomain.CurrentDomain;
        var assembly = typeof(RunnerSamples).Assembly.Location;
        var directory = Path.GetDirectoryName(assembly);
        Assert.IsFalse(domain.IsDefaultAppDomain());
        Assert.AreEqual(directory, domain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        Assert.AreEqual(directory, Directory.GetCurrentDirectory());
        Assert.AreEqual(assembly + ".config", domain.SetupInformation.ConfigurationFile);
        Assert.AreEqual("legacy-sample", ConfigurationManager.AppSettings["TestDomainMarker"]);
        Assert.AreEqual(".NETFramework,Version=v4.8", domain.SetupInformation.TargetFrameworkName);
    }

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
