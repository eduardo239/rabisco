using System.Globalization;

namespace Rabisco.Models;

/// <summary>Uma data marcada num cartão de calendário.</summary>
public sealed record CalendarEvent(DateOnly Date, string Title);

/// <summary>
/// Os eventos de um calendário ficam no <see cref="Note.Content"/>, uma linha por evento
/// ("2026-11-05|Aniversário"); assim a busca, o banco e o preview funcionam sem mudanças.
/// </summary>
public static class CalendarEvents
{
    public const string DateFormat = "yyyy-MM-dd";

    public static List<CalendarEvent> Parse(string content)
    {
        var events = new List<CalendarEvent>();
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var separator = line.IndexOf('|');
            if (separator > 0 &&
                DateOnly.TryParseExact(line[..separator], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                events.Add(new CalendarEvent(date, line[(separator + 1)..].Trim()));
            }
        }

        return events;
    }

    public static string Serialize(IEnumerable<CalendarEvent> events) =>
        string.Join(
            '\n',
            events
                .OrderBy(e => e.Date)
                .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(e => $"{e.Date.ToString(DateFormat, CultureInfo.InvariantCulture)}|{e.Title}"));

    public static string Key(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
