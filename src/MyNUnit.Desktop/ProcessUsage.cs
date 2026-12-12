using System.ComponentModel;
using System.Diagnostics;

namespace MyNUnit.Desktop;

internal sealed class ProcessUsage : Bindable, IDisposable
{
    private const string Unavailable = "CPU — · RAM —";
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private readonly Process process = Process.GetCurrentProcess();
    private long? lastSampleTimestamp;
    private TimeSpan? lastCpuTime;
    private string text = Unavailable;

    public string Text { get => text; private set => Set(ref text, value); }

    public void Sample()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var elapsed = lastSampleTimestamp is { } previous ? Stopwatch.GetElapsedTime(previous, timestamp) : TimeSpan.Zero;
        if (lastSampleTimestamp.HasValue && elapsed < SampleInterval)
            return;
        lastSampleTimestamp = timestamp;

        try
        {
            process.Refresh();
            var cpuTime = process.TotalProcessorTime;
            var cpu = lastCpuTime is { } previousCpuTime
                ? $"{Math.Clamp((cpuTime - previousCpuTime).TotalSeconds / elapsed.TotalSeconds / Environment.ProcessorCount, 0, 1):P1}"
                : "—";
            var memoryMiB = process.WorkingSet64 / (1024.0 * 1024);
            Text = $"CPU {cpu} · RAM {memoryMiB:N0} MiB";
            lastCpuTime = cpuTime;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            lastCpuTime = null;
            Text = Unavailable;
        }
    }

    public void Dispose() => process.Dispose();
}
