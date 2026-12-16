namespace MyNUnit.Desktop;

// Poll the resolved file only. A build can replace the DLL or recreate its entire directory.
internal sealed class AssemblyMonitor(string path)
{
    private readonly record struct Stamp(DateTime Written, DateTime Created, long Length);
    private readonly Stamp? baseline = ReadStamp(path);
    private Stamp? previous;
    private long nextCheck;
    private bool checking;

    public bool Changed { get; private set; }
    public string? Version => baseline is { } stamp
        ? $"{stamp.Written.Ticks}-{stamp.Created.Ticks}-{stamp.Length}" : null;

    public async Task CheckAsync()
    {
        // Only successful discovery replaces this monitor and clears a pending warning.
        if (Changed || checking || Environment.TickCount64 < nextCheck)
            return;

        checking = true;
        try
        {
            var sample = await Task.Run(() => ReadStamp(path, baseline));
            Changed = sample.HasValue && sample == previous && sample != baseline;
            previous = sample;
        }
        finally
        {
            nextCheck = Environment.TickCount64 + 750;
            checking = false;
        }
    }

    private static Stamp? ReadStamp(string path, Stamp? baseline = null)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0)
                return null;
            var stamp = new Stamp(file.LastWriteTimeUtc, file.CreationTimeUtc, file.Length);
            if (baseline.HasValue && stamp != baseline)
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            }
            return stamp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
