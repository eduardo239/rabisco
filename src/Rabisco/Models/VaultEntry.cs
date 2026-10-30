namespace Rabisco.Models;

/// <summary>
/// Uma credencial do cofre. Só os dados não secretos (app/site e usuário) ficam aqui;
/// a senha fica criptografada à parte, indexada pelo <see cref="Id"/>.
/// </summary>
public sealed record VaultEntry(string Id, string Site, string User);

/// <summary>Lista de entradas guardada no <see cref="Note.Content"/>, uma por linha: "id⇥site⇥usuário".</summary>
public static class VaultEntries
{
    private const char Separator = '\t';

    public static List<VaultEntry> Parse(string content)
    {
        var entries = new List<VaultEntry>();
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var parts = line.Split(Separator);
            if (parts.Length == 3 && parts[0].Length > 0)
            {
                entries.Add(new VaultEntry(parts[0], parts[1], parts[2]));
            }
        }

        return entries;
    }

    public static string Serialize(IEnumerable<VaultEntry> entries) =>
        string.Join('\n', entries.Select(e => $"{e.Id}{Separator}{Clean(e.Site)}{Separator}{Clean(e.User)}"));

    // Tabulações e quebras de linha quebrariam o formato.
    public static string Clean(string value) =>
        value.Replace(Separator, ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
