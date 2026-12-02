using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Windows.UI;

namespace Rabisco.Theming;

/// <summary>
/// Destaca a sintaxe estilo markdown (#, ##, -, *, 1., >, **negrito**, `código`) dentro do editor,
/// sem alterar o texto: só a formatação de caracteres muda, então o conteúdo salvo continua puro.
/// </summary>
public static partial class NoteHighlighter
{
    [GeneratedRegex(@"^ {0,3}(#{1,6})[ \t]")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^\s*([-*+]|\d+[.)])[ \t]")]
    private static partial Regex ListPattern();

    [GeneratedRegex(@"^\s*>")]
    private static partial Regex QuotePattern();

    [GeneratedRegex(@"\*\*[^*\r]+\*\*")]
    private static partial Regex BoldPattern();

    [GeneratedRegex(@"`[^`\r]+`")]
    private static partial Regex CodePattern();

    // Única passada por linha para tokens de código: comentários e strings vêm primeiro e consomem o trecho inteiro.
    [GeneratedRegex(@"(?<=^|\s)//.*|/\*.*?(?:\*/|$)|""[^""\r]*""|^\s*#\w+|\b(?:if|else|while|for|foreach|do|switch|case|default|break|continue|return|goto|try|catch|finally|throw|new|delete|class|struct|enum|interface|namespace|using|import|from|include|public|private|protected|static|const|readonly|virtual|override|async|await|var|let|function|def|lambda|int|long|short|float|double|char|bool|byte|string|void|auto|true|false|null|nullptr|None|True|False|this|self)\b|\b[A-Za-z_]\w*(?=\s*\()|\b\d+(?:\.\d+)?\b|[{}()\[\];]|->|&&|\|\||[!=<>]=?")]
    private static partial Regex CodeTokenPattern();

    private static readonly FrozenSet<string> Keywords = new[]
    {
        "if", "else", "while", "for", "foreach", "do", "switch", "case", "default", "break", "continue", "return",
        "goto", "try", "catch", "finally", "throw", "new", "delete", "class", "struct", "enum", "interface",
        "namespace", "using", "import", "from", "include", "public", "private", "protected", "static", "const",
        "readonly", "virtual", "override", "async", "await", "var", "let", "function", "def", "lambda",
        "int", "long", "short", "float", "double", "char", "bool", "byte", "string", "void", "auto",
        "true", "false", "null", "nullptr", "None", "True", "False", "this", "self",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> KeywordLookup =
        Keywords.GetAlternateLookup<ReadOnlySpan<char>>();

    public static void Apply(RichEditTextDocument document, Color ink)
    {
        document.GetText(TextGetOptions.None, out var text);
        ApplyRange(document, text, ink, 0, text.Length);
    }

    /// <summary>Reaplica o realce apenas no intervalo [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>) de <paramref name="text"/>.</summary>
    public static void ApplyRange(RichEditTextDocument document, string text, Color ink, int rangeStart, int rangeEnd)
    {
        var span = text.AsSpan();
        rangeStart = Math.Clamp(rangeStart, 0, span.Length);
        rangeEnd = Math.Clamp(rangeEnd, rangeStart, span.Length);

        var syntax = ThemePalette.Syntax;
        var marker = syntax.Keyword;
        var heading = syntax.Function;
        var code = syntax.String;
        var quote = syntax.Comment;

        document.BatchDisplayUpdates();
        try
        {
            var resetEnd = rangeStart == 0 && rangeEnd == span.Length ? TextConstants.MaxUnitCount : rangeEnd;
            var reset = document.GetRange(rangeStart, resetEnd).CharacterFormat;
            reset.ForegroundColor = ink;
            reset.Bold = FormatEffect.Off;
            reset.Italic = FormatEffect.Off;

            var pos = rangeStart;
            while (pos <= rangeEnd)
            {
                var relEnd = span[pos..].IndexOf('\r');
                var lineLen = relEnd < 0 ? span.Length - pos : relEnd;
                if (lineLen > 0)
                {
                    var line = span.Slice(pos, lineLen);
                    if (!HighlightLine(document, line, pos, marker, heading, code, quote))
                    {
                        HighlightCode(document, line, pos, syntax);
                    }
                }

                if (relEnd < 0)
                {
                    break;
                }

                pos += lineLen + 1;
                if (pos >= rangeEnd && pos > rangeStart)
                {
                    break;
                }
            }
        }
        finally
        {
            document.ApplyDisplayUpdates();
        }
    }

    // Retorna true se a linha inteira foi tratada (título ou citação) e não precisa do realce de código.
    private static bool HighlightLine(
        RichEditTextDocument document, ReadOnlySpan<char> line, int start, Color marker, Color heading, Color code, Color quote)
    {
        if (line.IndexOf('#') >= 0)
        {
            foreach (var m in HeadingPattern().EnumerateMatches(line))
            {
                Format(document, start, start + line.Length, heading, bold: true);
                var hashesStart = line[..m.Length].IndexOf('#');
                var hashesEnd = hashesStart;
                while (hashesEnd < m.Length && line[hashesEnd] == '#')
                {
                    hashesEnd++;
                }

                Format(document, start + hashesStart, start + hashesEnd, marker, bold: true);
                return true;
            }
        }

        if (line.IndexOf('>') >= 0 && QuotePattern().IsMatch(line))
        {
            Format(document, start, start + line.Length, quote, italic: true);
            return true;
        }

        foreach (var m in ListPattern().EnumerateMatches(line))
        {
            var markerStart = 0;
            while (markerStart < m.Length && char.IsWhiteSpace(line[markerStart]))
            {
                markerStart++;
            }

            var markerEnd = m.Length - 1;
            Format(document, start + markerStart, start + markerEnd, marker, bold: true);
            break;
        }

        if (line.Contains("**", StringComparison.Ordinal))
        {
            foreach (var m in BoldPattern().EnumerateMatches(line))
            {
                Format(document, start + m.Index, start + m.Index + m.Length, bold: true);
            }
        }

        if (line.IndexOf('`') >= 0)
        {
            foreach (var m in CodePattern().EnumerateMatches(line))
            {
                Format(document, start + m.Index, start + m.Index + m.Length, code);
            }
        }

        return false;
    }

    private static void HighlightCode(RichEditTextDocument document, ReadOnlySpan<char> line, int start, SyntaxColors syntax)
    {
        foreach (var m in CodeTokenPattern().EnumerateMatches(line))
        {
            var token = line.Slice(m.Index, m.Length);
            var first = token[0];
            Color color;

            if (first == '"')
            {
                color = syntax.String;
            }
            else if (first == '/')
            {
                color = syntax.Comment;
            }
            else if (first == '#' || char.IsWhiteSpace(first))
            {
                // PreprocessorPattern (^\s*#\w+) pode começar com espaço em branco.
                color = syntax.Keyword;
            }
            else if (char.IsAsciiDigit(first))
            {
                color = syntax.String;
            }
            else if (char.IsAsciiLetter(first) || first == '_')
            {
                color = KeywordLookup.Contains(token) ? syntax.Keyword : syntax.Function;
            }
            else
            {
                color = syntax.Punctuation;
            }

            Format(document, start + m.Index, start + m.Index + m.Length, color);
        }
    }

    private static void Format(
        RichEditTextDocument document, int from, int to, Color? color = null, bool bold = false, bool italic = false)
    {
        var format = document.GetRange(from, to).CharacterFormat;
        if (color is { } c)
        {
            format.ForegroundColor = c;
        }

        if (bold)
        {
            format.Bold = FormatEffect.On;
        }

        if (italic)
        {
            format.Italic = FormatEffect.On;
        }
    }
}
