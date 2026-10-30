namespace Rabisco.Models;

/// <summary>Um item de um cartão de lista de tarefas.</summary>
public sealed record ChecklistItem(bool Done, string Text);

/// <summary>
/// Os itens ficam no <see cref="Note.Content"/>, uma linha por item ("[ ] comprar pão", "[x] pagar conta"):
/// assim a busca, o banco e o preview funcionam sem mudanças.
/// </summary>
public static class ChecklistItems
{
    public static List<ChecklistItem> Parse(string content)
    {
        var items = new List<ChecklistItem>();
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (line.Length >= 3 && line[0] == '[' && line[2] == ']' && (line[1] == ' ' || line[1] == 'x'))
            {
                items.Add(new ChecklistItem(line[1] == 'x', line[3..].Trim()));
            }
        }

        return items;
    }

    public static string Serialize(IEnumerable<ChecklistItem> items) =>
        string.Join('\n', items.Select(i => $"[{(i.Done ? 'x' : ' ')}] {i.Text}"));
}
