using System.Globalization;
using System.Text.RegularExpressions;

namespace MyNUnit.Desktop;

internal sealed record SourceFrame(string BuildPath, int Line)
{
    public string Label => $"{BuildPath.Replace('\\', '/').Split('/')[^1]}:{Line}";
}

internal sealed record SourceLine(int Number, string Text, bool IsTarget);

internal sealed partial class SourcePreview : Bindable
{
    private SourceFrame? selectedFrame;
    private string? previousStack;
    private string? localFile;
    private string message = "Select a failed test with a source location.";

    public IReadOnlyList<SourceFrame> Frames { get; private set; } = [];
    public IReadOnlyList<SourceLine> Lines { get; private set; } = [];
    public string BuildRoot { get; set; } = "";
    public string LocalRoot { get; set; } = "";
    public bool CanOpen => localFile is not null;
    public string? LocalFile => localFile;
    public string Message { get => message; private set => Set(ref message, value); }

    public SourceFrame? SelectedFrame
    {
        get => selectedFrame;
        set
        {
            if (Set(ref selectedFrame, value))
                Load();
        }
    }

    public void SetStack(string? stack)
    {
        if (previousStack == stack)
            return;

        previousStack = stack;
        Frames = stack is null ? [] : FramePattern().Matches(stack)
            .Select(match => int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var line) && line > 0 ? new SourceFrame(match.Groups["path"].Value, line) : null)
            .OfType<SourceFrame>().Distinct().ToArray();
        Notify(nameof(Frames));
        SelectedFrame = Frames.FirstOrDefault(frame => File.Exists(Resolve(frame.BuildPath))) ?? Frames.FirstOrDefault();
    }

    public void Load()
    {
        localFile = null;
        Lines = [];
        try
        {
            if (SelectedFrame is not { } frame)
            {
                Message = "No source location for the selected test.";
                return;
            }

            var file = Resolve(frame.BuildPath);
            if (file is null || !File.Exists(file))
            {
                Message = $"Source unavailable at {frame.BuildPath}:{frame.Line}. Set a source path mapping to locate it.";
                return;
            }

            const int context = 5;
            var first = Math.Max(1, frame.Line - context);
            Lines = File.ReadLines(file).Skip(first - 1).Take(frame.Line - first + context + 1)
                .Select((text, index) => new SourceLine(first + index, text, first + index == frame.Line)).ToArray();
            localFile = file;
            Message = Lines.Any(line => line.IsTarget) ? $"{file}:{frame.Line}" : $"Line {frame.Line} is unavailable in {file}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = exception.Message;
        }
        finally
        {
            Notify(nameof(Lines));
            Notify(nameof(CanOpen));
        }
    }

    public void ReportOpenFailure(string message) => Message = message;

    private string? Resolve(string path)
    {
        var normalized = path.Replace('\\', '/');
        var prefix = BuildRoot.Trim().Replace('\\', '/').TrimEnd('/');
        var local = LocalRoot.Trim();
        var windowsPath = (normalized.Length > 1 && normalized[1] == ':') ||
            normalized.StartsWith("//", StringComparison.Ordinal);
        var comparison = windowsPath ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (prefix.Length > 0 && Path.IsPathFullyQualified(local) &&
            normalized.StartsWith(prefix + "/", comparison))
        {
            var parts = normalized[(prefix.Length + 1)..].Split('/');
            if (parts.Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':')))
                return null;
            return Path.Combine(local, Path.Combine(parts));
        }

        return !normalized.StartsWith("//", StringComparison.Ordinal) && Path.IsPathFullyQualified(path) ? path : null;
    }

    [GeneratedRegex(@"^\s*at [^\r\n]+ in (?<path>[^\r\n]+):line (?<line>\d+)[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex FramePattern();
}
