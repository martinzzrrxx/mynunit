using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Xml.Linq;

namespace MyNUnit.Runner;

internal sealed record FailureCode(string ExceptionType, int Code, int HResult);

internal sealed class FailureCodeCapture : IDisposable
{
    private const int CandidateLimit = 32;
    private readonly Func<string?> getTestId;
    private readonly Func<Exception, string> formatMessage;
    private readonly Func<Exception, string> formatStack;
    private readonly ConcurrentDictionary<string, List<Exception>> candidates = new(StringComparer.Ordinal);

    [ThreadStatic]
    private static bool insideObserver;

    public FailureCodeCapture(Func<string?> getTestId, Func<Exception, string> formatMessage, Func<Exception, string> formatStack)
    {
        this.getTestId = getTestId;
        this.formatMessage = formatMessage;
        this.formatStack = formatStack;
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
    }

    public FailureCode? CompleteTest(XElement result)
    {
        if (result.Name != "test-case" || (string?)result.Attribute("id") is not { } id ||
            !candidates.TryRemove(id, out var exceptions))
            return null;

        var message = result.Element("failure")?.Element("message")?.Value;
        var stack = result.Element("failure")?.Element("stack-trace")?.Value;
        if ((string?)result.Attribute("label") != "Error" || stack is null || string.IsNullOrWhiteSpace(stack) || message is null)
            return null;

        lock (exceptions)
        {
            if (exceptions.Count >= CandidateLimit)
                return null;

            FailureCode? reported = null;
            foreach (var exception in exceptions)
            {
                var code = Match(exception, message, stack);
                if (code is null)
                    continue;
                if (reported is not null && reported != code)
                    return null;
                reported = code;
            }
            return reported;
        }
    }

    private FailureCode? Match(Exception exception, string message, string stack)
    {
        try
        {
            if (Normalize(formatMessage(exception)) != Normalize(message) ||
                Normalize(formatStack(exception)) != Normalize(stack))
                return null;

            var type = exception.GetType();
            var number = exception is Win32Exception native ? native.NativeErrorCode :
                type.GetProperty("Code")?.GetValue(exception) as int?;
            return number is { } code ? new FailureCode(type.FullName ?? type.Name, code, exception.HResult) : null;
        }
        catch (Exception)
        {
            return null; // Diagnostics must leave the NUnit result intact.
        }
    }

    private void OnFirstChance(object? sender, FirstChanceExceptionEventArgs args)
    {
        var exception = args.Exception;
        if (insideObserver)
            return;

        insideObserver = true;
        try
        {
            // Inspect metadata only. Read the property after matching the final NUnit failure.
            if (exception is not Win32Exception)
            {
                var property = exception.GetType().GetProperty("Code");
                if (property?.PropertyType != typeof(int) || property.GetGetMethod() is not { IsStatic: false } ||
                    property.GetIndexParameters().Length != 0)
                    return;
            }
            if (getTestId() is not { } id)
                return;
            var exceptions = candidates.GetOrAdd(id, static _ => []);
            lock (exceptions)
            {
                if (exceptions.Count < CandidateLimit && !exceptions.Any(candidate => ReferenceEquals(candidate, exception)))
                    exceptions.Add(exception);
            }
        }
        catch (Exception)
        {
            // First-chance observers run inside exception dispatch and cannot propagate errors.
        }
        finally
        {
            insideObserver = false;
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();

    public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
}
