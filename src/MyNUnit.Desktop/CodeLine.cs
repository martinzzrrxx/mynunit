using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace MyNUnit.Desktop;

internal sealed partial class CodeLine : SelectableTextBlock
{
    public static readonly StyledProperty<SourceLine?> LineProperty =
        AvaloniaProperty.Register<CodeLine, SourceLine?>(nameof(Line));

    public SourceLine? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != LineProperty)
            return;

        Inlines = new InlineCollection();
        if (Line is not { } line)
            return;
        var offset = 0;
        if (line.IsCSharp)
        {
            foreach (Match token in Tokens().Matches(line.Text))
            {
                if (token.Index > offset)
                    Inlines.Add(new Run(line.Text[offset..token.Index]));
                var run = new Run(token.Value);
                var resource = token.Groups["comment"].Success ? "CodeComment" :
                    token.Groups["literal"].Success ? "CodeString" :
                    token.Groups["number"].Success ? "CodeNumber" :
                    token.Groups["keyword"].Success ? "CodeKeyword" : "CodeType";
                run.Bind(TextElement.ForegroundProperty, new DynamicResourceExtension(resource));
                Inlines.Add(run);
                offset = token.Index + token.Length;
            }
        }
        if (offset < line.Text.Length)
            Inlines.Add(new Run(line.Text[offset..]));
    }

    [GeneratedRegex("""
        (?<comment>//.*|/\*.*?\*/)
        |(?<literal>@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')
        |(?<number>\b\d+(?:\.\d+)?\b)
        |(?<keyword>\b(?:using|namespace|class|public|private|internal|protected|static|readonly|override|void|bool|string|int|double|var|new|return|throw|try|catch|finally|if|else|foreach|in|for|while|async|await|null|true|false|this|is|as|out|ref|const|sealed|base)\b)
        |\b[A-Z]\w*(?=[.\s(<])
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Tokens();
}
