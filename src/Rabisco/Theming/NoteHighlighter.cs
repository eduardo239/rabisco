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

    public static void Apply(RichEditTextDocument document, Color ink, bool dark)
    {
        document.GetText(TextGetOptions.None, out var text);

        var marker = dark ? Hex(0xF0B866) : Hex(0xB5651D);
        var heading = dark ? Hex(0xFFD28A) : Hex(0x7A3E12);
        var code = dark ? Hex(0x8FD6C0) : Hex(0x2F6B5A);
        var quote = dark ? Hex(0xBDB3A6) : Hex(0x6B6258);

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
