using System.Text.Json;

namespace Rabisco.Services;

/// <summary>
/// Conteúdo de um cartão de imagem: nome do arquivo guardado (ver <see cref="ImageStore"/>) e o nome que o
/// usuário deu ao cartão. Cartões antigos guardavam só o nome do arquivo, texto puro; ainda são lidos.
/// </summary>
public sealed record ImageCardData(string File, string Name)
{
    public const int MaxNameLength = 60;

    public static ImageCardData Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return new ImageCardData(string.Empty, string.Empty);
        }

        if (content.StartsWith('{'))
        {
            try
            {
                var data = JsonSerializer.Deserialize(content, AppJsonContext.Default.ImageCardData);
                if (data is not null)
                {
                    return new ImageCardData(data.File ?? string.Empty, data.Name ?? string.Empty);
                }
            }
            catch (JsonException)
            {
                // Cai no formato antigo abaixo.
            }
        }

        return new ImageCardData(content.Trim(), string.Empty);
    }

    public string Serialize() => JsonSerializer.Serialize(this, AppJsonContext.Default.ImageCardData);
}
