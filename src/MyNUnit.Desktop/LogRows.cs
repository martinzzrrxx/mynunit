using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Collections;

namespace MyNUnit.Desktop;

// All output views from one run share one file. Offsets are bytes in unmodified UTF-16.
internal sealed class LogStorage : IDisposable
{
    private const int MemoryLimit = 1024 * 1024;
    private readonly object gate = new();
    private Stream data = new MemoryStream();
    private long end;
    private bool spillFailed;
    private bool disposed;
    internal string? FilePath => (data as FileStream)?.Name;

    public LogRow Write(ReadOnlySpan<char> text)
    {
        lock (gate)
        {
            if (disposed)
                return new LogRow(string.Empty);
            if (data is MemoryStream memory && !spillFailed && end + text.Length * 2 > MemoryLimit)
            {
                FileStream? file = null;
                try
                {
                    file = new FileStream(Path.Combine(Path.GetTempPath(), $"mynunit-{Guid.NewGuid():N}.rows"),
                        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete,
                        64 * 1024, FileOptions.DeleteOnClose);
                    memory.WriteTo(file);
                    data = file;
                    memory.Dispose();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    file?.Dispose();
                    spillFailed = true;
                }
            }
            var offset = end;
            if (data.Position != offset)
                data.Position = offset;
            data.Write(MemoryMarshal.AsBytes(text));
            end = data.Position;
            return new LogRow(this, offset, text.Length);
        }
    }

    public string Read(long offset, int length)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (data.Position != offset)
                data.Position = offset;
            return string.Create(length, data, static (chars, stream) =>
                stream.ReadExactly(MemoryMarshal.AsBytes(chars)));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            data.Dispose();
        }
    }
}

internal sealed class LogRow
{
    private readonly LogStorage? storage;
    private readonly long offset;
    private readonly int length;
    private readonly string? liveText;

    public LogRow(string text) => liveText = text;
    public LogRow(LogStorage storage, long offset, int length) =>
        (this.storage, this.offset, this.length) = (storage, offset, length);

    public string Raw => liveText ?? storage!.Read(offset, length);
    public string Text
    {
        get
        {
            try { return Raw.TrimEnd('\r', '\n'); }
            catch (ObjectDisposedException) { return ""; } // A recycled row from the previous run.
        }
    }
}

// Only completed display rows are indexed. Keep a short unfinished line for writes
// split across runner events. Wrapping a long line never adds a newline to the log.
internal sealed class LogRows(LogStorage storage)
{
    private const int SegmentLength = 256;
    private readonly List<LogRow> pending = [];
    private readonly StringBuilder fragment = new();
    private bool partialShown;
    private bool dirty;
    public AvaloniaList<LogRow> Rows { get; } = [];

    public void Append(ReadOnlySpan<char> text)
    {
        lock (pending)
        {
            dirty = true;
            while (!text.IsEmpty)
            {
                var take = Math.Min(text.Length, SegmentLength - fragment.Length);
                var newline = text[..take].IndexOf('\n');
                if (newline >= 0)
                    take = newline + 1;
                fragment.Append(text[..take]);
                text = text[take..];
                if (newline < 0 && fragment.Length < SegmentLength)
                    continue;
                var keep = fragment[^1] == '\r' || char.IsHighSurrogate(fragment[^1]) ? 1 : 0;
                var count = fragment.Length - keep;
                pending.Add(storage.Write(fragment.ToString(0, count)));
                fragment.Remove(0, count);
            }
        }
    }

    // Publish a batch on the UI thread, without holding a producer lock during layout.
    public void Publish()
    {
        LogRow[] batch;
        bool partial;
        lock (pending)
        {
            if (!dirty)
                return;
            partial = fragment.Length != 0;
            if (partial)
                pending.Add(new LogRow(fragment.ToString()));
            batch = pending.ToArray();
            pending.Clear();
            dirty = false;
        }
        var start = 0;
        if (partialShown)
            Rows[^1] = batch[start++];
        if (batch.Length > start)
            Rows.AddRange(start == 0 ? batch : batch[start..]);
        partialShown = partial;
    }
}
