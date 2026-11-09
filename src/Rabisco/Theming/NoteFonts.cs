using Microsoft.UI.Xaml.Media;

namespace Rabisco.Theming;

/// <summary>Fontes disponíveis para o texto das notas (Google Fonts, licença OFL, em Assets/Fonts).</summary>
public static class NoteFonts
{
    public sealed record Option(string Key, string Name, FontFamily Family, double DefaultSize);

    public const string DefaultKey = "IndieFlower";
    public const double MinSize = 10;
    public const double MaxSize = 48;

    // O tamanho padrão compensa o tamanho visual de cada fonte (Caveat é bem menor que as serifadas).
    public static IReadOnlyList<Option> All { get; } =
    [
        Create("IndieFlower", "Indie Flower", "Indie_Flower/IndieFlower-Regular.ttf#Indie Flower", 18),
        Create("Caveat", "Caveat", "Caveat/static/Caveat-Regular.ttf#Caveat", 22),
        Create("PlaywriteITTrad", "Playwrite IT Trad", "Playwrite_IT_Trad/static/PlaywriteITTrad-Regular.ttf#Playwrite IT Trad", 14),
        Create("EBGaramond", "EB Garamond", "EB_Garamond/static/EBGaramond-Regular.ttf#EB Garamond", 18),
        Create("IBMPlexSerif", "IBM Plex Serif", "IBM_Plex_Serif/IBMPlexSerif-Regular.ttf#IBM Plex Serif", 15),
        Create("NotoSerif", "Noto Serif", "Noto_Serif/static/NotoSerif-Regular.ttf#Noto Serif", 15),
        Create("IBMPlexMono", "IBM Plex Mono", "IBM_Plex_Mono/IBMPlexMono-Regular.ttf#IBM Plex Mono", 14),
        Create("SpaceMono", "Space Mono", "Space_Mono/SpaceMono-Regular.ttf#Space Mono", 14),
        Create("GeistMono", "Geist Mono", "Geist_Mono/static/GeistMono-Regular.ttf#Geist Mono", 15),
    ];

    public static Option Get(string? key) =>
        All.FirstOrDefault(option => option.Key == key) ?? All[0];

    // Se a fonte não carregar, o WinUI cai para Segoe UI.
    private static Option Create(string key, string name, string resource, double defaultSize) =>
        new(key, name, new FontFamily($"ms-appx:///Assets/Fonts/{resource}, Segoe UI"), defaultSize);
}
