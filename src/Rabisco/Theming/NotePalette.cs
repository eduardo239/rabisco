using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rabisco.Models;
using Rabisco.Services;
using Windows.UI;

namespace Rabisco.Theming;

public static class NotePalette
{
    private sealed record Swatch(
        string Name,
        Color Accent,
        Color LightBody,
        Color LightHeader,
        Color DarkBody,
        Color DarkHeader);

    private static readonly Dictionary<NoteColor, Swatch> Swatches = new()
    {
        [NoteColor.Yellow] = new("Manteiga", Hex(0xE9B44C), Hex(0xFFF0C2), Hex(0xFAE29A), Hex(0x3B3220), Hex(0x5C4A1C)),
        [NoteColor.Green]  = new("Sálvia",   Hex(0x8FBF9F), Hex(0xE0EFE3), Hex(0xC8E2CE), Hex(0x24332A), Hex(0x2F5240)),
        [NoteColor.Pink]   = new("Rosé",     Hex(0xE67E9A), Hex(0xFBDDE5), Hex(0xF6C4D2), Hex(0x3A252C), Hex(0x612F42)),
        [NoteColor.Purple] = new("Lavanda",  Hex(0x9B8CF0), Hex(0xE8E3FF), Hex(0xD3CBFA), Hex(0x2D2943), Hex(0x4A3F80)),
        [NoteColor.Blue]   = new("Oceano",   Hex(0x5FB4D4), Hex(0xDAEFF7), Hex(0xBFE3F0), Hex(0x213440), Hex(0x275A70)),
        [NoteColor.Gray]   = new("Areia",    Hex(0xBFA990), Hex(0xF2EBE1), Hex(0xE5D9C8), Hex(0x2E2A26), Hex(0x4A4137)),
        [NoteColor.Ice]    = Pair("Gelo",     0xE2FDFF, 0x5465FF),
        [NoteColor.Clay]   = Pair("Argila",   0xEDBFB7, 0x6E9887),
        [NoteColor.Moss]   = Pair("Musgo",    0xB5BFA1, 0x25171A),
        [NoteColor.Mint]   = Pair("Menta",    0xE9FFF9, 0x40434E),
        [NoteColor.Lime]   = Pair("Limão",    0xF0F3BD, 0x4C5B61),
        [NoteColor.Silver] = Pair("Prata",    0xC5C5C5, 0x2C423F),
    };

    // Par claro/escuro: o cabeçalho é o corpo levemente escurecido (claro) ou clareado (escuro).
    private static Swatch Pair(string name, uint light, uint dark) =>
        new(name, Hex(light), Hex(light), Mix(Hex(light), 0x000000, 0.08), Hex(dark), Mix(Hex(dark), 0xFFFFFF, 0.10));

    private static Color Mix(Color from, uint toRgb, double amount)
    {
        var to = Hex(toRgb);
        byte Channel(byte a, byte b) => (byte)(a + (b - a) * amount);
        return Color.FromArgb(0xFF, Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    private static readonly Dictionary<NoteColor, SolidColorBrush> AccentBrushes = new();

    /// <summary>As 6 cores oferecidas no seletor (as demais seguem válidas em notas já existentes).</summary>
    public static IReadOnlyList<NoteColor> Pickable { get; } =
        [NoteColor.Yellow, NoteColor.Green, NoteColor.Pink, NoteColor.Purple, NoteColor.Blue, NoteColor.Gray];

    /// <summary>Esconde do seletor as cores que não estão entre as 6 oferecidas.</summary>
    public static void FilterSwatches(Panel panel)
    {
        foreach (var button in panel.Children.OfType<Button>())
        {
            if (button.Tag is not NoteColor color)
            {
                continue;
            }

            button.Visibility = Pickable.Contains(color) ? Visibility.Visible : Visibility.Collapsed;
            if (button.Content is Border swatch)
            {
                swatch.BorderThickness = new Thickness(0);
                swatch.CornerRadius = new CornerRadius(14);
            }
        }
    }

    public static string DisplayName(NoteColor color) => Swatches[color].Name;

    public static Color Body(NoteColor color, bool dark) =>
        dark ? Swatches[color].DarkBody : Swatches[color].LightBody;

    public static Color Header(NoteColor color, bool dark) =>
        dark ? Swatches[color].DarkHeader : Swatches[color].LightHeader;

    // Cor do texto: a do tema ativo.
    public static Color Ink(bool dark) => ThemePalette.Ink;

    private static Color Accent(NoteColor color) => Swatches[color].Accent;

    // Usada via x:Bind na lista de notas e no seletor de cor.
    public static SolidColorBrush AccentBrush(NoteColor color)
    {
        if (!AccentBrushes.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(Accent(color));
            AccentBrushes[color] = brush;
        }

        return brush;
    }

    private static Color Hex(uint rgb) =>
        ColorHelper.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
