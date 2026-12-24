using System.ComponentModel;
using System.Diagnostics;

namespace MyNUnit.Desktop;

internal sealed class ProcessUsage : Bindable, IDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private readonly Process process = Process.GetCurrentProcess();
    private long? lastSampleTimestamp;
    private TimeSpan? lastCpuTime;
    private string cpuText = "CPU —";
    private string ramText = "RAM —";

    public string CpuText { get => cpuText; private set => Set(ref cpuText, value); }
    public string RamText { get => ramText; private set => Set(ref ramText, value); }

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
            CpuText = $"CPU {cpu}";
            RamText = $"RAM {memoryMiB:N0} MiB";
            lastCpuTime = cpuTime;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            lastCpuTime = null;
            CpuText = "CPU —";
            RamText = "RAM —";
        }
    }

    public void Dispose() => process.Dispose();
}
