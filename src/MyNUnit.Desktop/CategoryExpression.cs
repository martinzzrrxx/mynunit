using System.Text.RegularExpressions;

namespace MyNUnit.Desktop;

internal sealed partial class CategoryExpression(string expression)
{
    private int position;

    public Func<TestCase, bool> Parse()
    {
        var filter = ReadOr();
        if (position != expression.Length)
            throw Error("Unexpected token");
        return filter;
    }

    private Func<TestCase, bool> ReadOr()
    {
        var filter = ReadAnd();
        while (Take("||"))
        {
            var left = filter;
            var right = ReadAnd();
            filter = test => left(test) || right(test);
        }
        return filter;
    }

    private Func<TestCase, bool> ReadAnd()
    {
        var filter = ReadTerm();
        while (Take("&&"))
        {
            var left = filter;
            var right = ReadTerm();
            filter = test => left(test) && right(test);
        }
        return filter;
    }

    private Func<TestCase, bool> ReadTerm()
    {
        if (Take("!"))
        {
            var nested = ReadTerm();
            return test => !nested(test);
        }
        if (Take("("))
        {
            var nested = ReadOr();
            if (!Take(")"))
                throw Error("Expected ')'");
            return nested;
        }

        var field = ReadValue();
        if (field is not ("cat" or "test"))
            throw Error("Expected 'cat' or 'test'");
        var negate = Take("!=");
        if (!negate && !Take("=="))
            throw Error("Expected '==' or '!='");
        var value = ReadValue();
        return field == "cat"
            ? test => test.Categories.Contains(value) != negate
            : test => (test.NUnitFullName == value) != negate;
    }

    private bool Take(string text)
    {
        SkipSpace();
        if (!expression.AsSpan(position).StartsWith(text, StringComparison.Ordinal))
            return false;
        position += text.Length;
        return true;
    }

    private string ReadValue()
    {
        SkipSpace();
        var match = TokenPattern().Match(expression, position);
        if (!match.Success)
            throw Error("Expected a name or a quoted value");
        position += match.Length;
        return match.Groups["quoted"].Success
            ? match.Groups["quoted"].Value.Replace("\\\"", "\"").Replace("\\\\", "\\")
            : match.Value;
    }

    private void SkipSpace()
    {
        while (position < expression.Length && char.IsWhiteSpace(expression[position]))
            position++;
    }

    private FormatException Error(string message) => new($"{message} at character {position + 1}.");

    [GeneratedRegex("""\G(?:"(?<quoted>(?:[^"\\]|\\["\\])*)"|[^\s()&|!="]+)""")]
    private static partial Regex TokenPattern();
}
