using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Rabisco.Services;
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

    // ---- Destaque de código estilo terminal ----

    [GeneratedRegex(@"\b(if|else|while|for|foreach|do|switch|case|default|break|continue|return|goto|try|catch|finally|throw|new|delete|class|struct|enum|interface|namespace|using|import|from|include|public|private|protected|static|const|readonly|virtual|override|async|await|var|let|function|def|lambda|int|long|short|float|double|char|bool|byte|string|void|auto|true|false|null|nullptr|None|True|False|this|self)\b")]
    private static partial Regex KeywordPattern();

    [GeneratedRegex(@"\b[A-Za-z_]\w*(?=\s*\()")]
    private static partial Regex FunctionPattern();

    [GeneratedRegex(@"^\s*#\w+")]
    private static partial Regex PreprocessorPattern();

    [GeneratedRegex(@"\b\d+(\.\d+)?\b")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"[{}()\[\];]|->|&&|\|\||[!=<>]=?")]
    private static partial Regex PunctuationPattern();

    [GeneratedRegex(@"""[^""\r]*""")]
    private static partial Regex StringPattern();

    // "//" só no começo da linha ou depois de espaço, para não pegar "https://".
    [GeneratedRegex(@"(?<=^|\s)//.*|/\*.*?(\*/|$)")]
    private static partial Regex CommentPattern();

    public static void Apply(RichEditTextDocument document, Color ink)
    {
        document.GetText(TextGetOptions.None, out var text);

        var syntax = ThemePalette.Syntax;
        var marker = syntax.Keyword;
        var heading = syntax.Function;
        var code = syntax.String;
        var quote = syntax.Comment;

        document.BatchDisplayUpdates();
        try
        {
            var all = document.GetRange(0, TextConstants.MaxUnitCount).CharacterFormat;
            all.ForegroundColor = ink;
            all.Bold = FormatEffect.Off;
            all.Italic = FormatEffect.Off;

            var start = 0;
            foreach (var line in text.Split('\r'))
            {
                HighlightLine(document, line, start, marker, heading, code, quote);
                HighlightCode(document, line, start, syntax);

                start += line.Length + 1;
            }
        }
        finally
        {
            document.ApplyDisplayUpdates();
        }
    }

    private static void HighlightLine(
        RichEditTextDocument document, string line, int start, Color marker, Color heading, Color code, Color quote)
    {
        if (line.Length == 0)
        {
            return;
        }

        if (HeadingPattern().Match(line) is { Success: true } h)
        {
            Format(document, start, start + line.Length, heading, bold: true);
            Format(document, start + h.Groups[1].Index, start + h.Groups[1].Index + h.Groups[1].Length, marker, bold: true);
            return;
        }

        if (QuotePattern().IsMatch(line))
        {
            Format(document, start, start + line.Length, quote, italic: true);
            return;
        }

        if (ListPattern().Match(line) is { Success: true } l)
        {
            Format(document, start + l.Groups[1].Index, start + l.Groups[1].Index + l.Groups[1].Length, marker, bold: true);
        }

        foreach (Match m in BoldPattern().Matches(line))
        {
            Format(document, start + m.Index, start + m.Index + m.Length, bold: true);
        }

        foreach (Match m in CodePattern().Matches(line))
        {
            Format(document, start + m.Index, start + m.Index + m.Length, code);
        }
    }

    // A ordem importa: cada passo pinta por cima do anterior (strings e comentários vencem o resto).
    private static void HighlightCode(RichEditTextDocument document, string line, int start, SyntaxColors syntax)
    {
        if (line.Length == 0)
        {
            return;
        }

        void Paint(Regex pattern, Color color)
        {
            foreach (Match m in pattern.Matches(line))
            {
                Format(document, start + m.Index, start + m.Index + m.Length, color);
            }
        }

        Paint(PunctuationPattern(), syntax.Punctuation);
        Paint(NumberPattern(), syntax.String);
        Paint(FunctionPattern(), syntax.Function);
        Paint(KeywordPattern(), syntax.Keyword);
        Paint(PreprocessorPattern(), syntax.Keyword);
        Paint(StringPattern(), syntax.String);
        Paint(CommentPattern(), syntax.Comment);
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

    private static Color Hex(uint rgb) =>
        Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
