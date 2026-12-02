using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rabisco.Services;
using Windows.UI;

namespace Rabisco.Theming;

/// <summary>
/// Paleta do tema ativo. Cada tema define só o fundo e o texto; as demais cores (superfícies,
/// textos secundários, traços) são misturas dessas duas.
/// </summary>
public sealed record SyntaxColors(Color Comment, Color Keyword, Color Function, Color String, Color Punctuation);

public static class ThemePalette
{
    private static AppTheme? _appliedTheme;
    private static AppTheme? _cachedBrushTheme;
    private static SolidColorBrush? _backgroundBrush;
    private static SolidColorBrush? _inkBrush;
    private static SolidColorBrush? _inkFaintBrush;
    private static SolidColorBrush? _surfaceBrush;
    private static SolidColorBrush? _keywordBrush;
    private static readonly Dictionary<string, SolidColorBrush> AppBrushes = new();

    public static SolidColorBrush TransparentBrush { get; } = new(Colors.Transparent);

    private static (uint Background, uint Ink) ColorsFor(AppTheme theme) => theme switch
    {
        // Rosa: ameixa escura com texto rosa-claro.
        AppTheme.CrtRose => (0x1E1520, 0xF5DCE8),
        // Midnight: azul-ardósia profundo (estilo Tokyo Night / Linear) com texto azul-gelo.
        AppTheme.Midnight => (0x111622, 0xDCE7FF),
        // Clássico: quase preto quente com texto creme.
        _ => (0x1C1A19, 0xE8DCC4),
    };

    public static Color Background => Hex(ColorsFor(AppSettings.Theme).Background);

    public static Color Ink => Hex(ColorsFor(AppSettings.Theme).Ink);

    /// <summary>Cores do destaque de código nas notas.</summary>
    public static SyntaxColors Syntax => AppSettings.Theme switch
    {
        AppTheme.CrtRose => new(
            Comment: Hex(0xA98BA6),     // malva acinzentado
            Keyword: Hex(0xFF4FA0),     // rosa choque
            Function: Hex(0xC9A0FF),    // lilás
            String: Hex(0xFFC9A3),      // pêssego
            Punctuation: Hex(0x7FD8D0)),// água-marinha suave
        AppTheme.Midnight => new(
            Comment: Hex(0x6E80A0),     // ardósia fria
            Keyword: Hex(0x38BDF8),     // ciano elétrico
            Function: Hex(0x818CF8),    // índigo luminoso
            String: Hex(0x34D399),      // menta esmeralda
            Punctuation: Hex(0x2DD4BF)),// turquesa
        _ => new(
            Comment: Hex(0x8FA37E),
            Keyword: Hex(0xFF5A3C),
            Function: Hex(0xFFA040),
            String: Hex(0xF2DC6E),
            Punctuation: Hex(0x3FBF9A)),
    };

    /// <summary>Fundo de cards, menus e caixas: o fundo levemente puxado para a cor do texto.</summary>
    public static Color Surface => Mix(Background, Ink, 0.07);

    public static Color InkDim => Mix(Ink, Background, 0.25);

    public static Color InkFaint => Mix(Ink, Background, 0.45);

    public static SolidColorBrush BackgroundBrush
    {
        get
        {
            EnsureBrushes();
            return _backgroundBrush!;
        }
    }

    public static SolidColorBrush InkBrush
    {
        get
        {
            EnsureBrushes();
            return _inkBrush!;
        }
    }

    public static SolidColorBrush InkFaintBrush
    {
        get
        {
            EnsureBrushes();
            return _inkFaintBrush!;
        }
    }

    public static SolidColorBrush SurfaceBrush
    {
        get
        {
            EnsureBrushes();
            return _surfaceBrush!;
        }
    }

    public static SolidColorBrush KeywordBrush
    {
        get
        {
            EnsureBrushes();
            return _keywordBrush!;
        }
    }

    /// <summary>Cor de destaque dos cards (faixa lateral, brilho): a cor do texto do tema. Lido via x:Bind.</summary>
    public static SolidColorBrush AccentBrush => InkBrush;

    private static void EnsureBrushes()
    {
        var theme = AppSettings.Theme;
        if (_cachedBrushTheme == theme && _backgroundBrush is not null)
        {
            return;
        }

        _cachedBrushTheme = theme;
        var background = Background;
        var ink = Ink;
        var inkFaint = InkFaint;
        var surface = Surface;
        var keyword = Syntax.Keyword;

        if (_backgroundBrush is null)
        {
            _backgroundBrush = new SolidColorBrush(background);
            _inkBrush = new SolidColorBrush(ink);
            _inkFaintBrush = new SolidColorBrush(inkFaint);
            _surfaceBrush = new SolidColorBrush(surface);
            _keywordBrush = new SolidColorBrush(keyword);
        }
        else
        {
            _backgroundBrush.Color = background;
            _inkBrush!.Color = ink;
            _inkFaintBrush!.Color = inkFaint;
            _surfaceBrush!.Color = surface;
            _keywordBrush!.Color = keyword;
        }
    }

    /// <summary>Aplica a paleta uma única vez por tema no ResourceDictionary global do aplicativo.</summary>
    public static void EnsureApplicationResources()
    {
        var theme = AppSettings.Theme;
        if (_appliedTheme == theme)
        {
            return;
        }

        _appliedTheme = theme;
        EnsureBrushes();
        SetResources(Application.Current.Resources);
    }

    /// <summary>Repinta os controles do WinUI dentro de <paramref name="resources"/> com a paleta do tema.</summary>
    public static void SetResources(ResourceDictionary resources)
    {
        var background = Background;
        var ink = Ink;
        var surface = Surface;

        Brush(resources, "TextFillColorPrimaryBrush", ink);
        Brush(resources, "TextFillColorSecondaryBrush", InkDim);
        Brush(resources, "TextFillColorTertiaryBrush", InkFaint);
        Brush(resources, "TextFillColorDisabledBrush", Mix(ink, background, 0.6));
        Brush(resources, "AccentTextFillColorPrimaryBrush", ink);
        Brush(resources, "TextOnAccentFillColorPrimaryBrush", background);

        Brush(resources, "CardBackgroundFillColorDefaultBrush", surface);
        Brush(resources, "CardStrokeColorDefaultBrush", WithAlpha(ink, 0x33));
        Brush(resources, "DividerStrokeColorDefaultBrush", WithAlpha(ink, 0x30));

        Brush(resources, "ControlFillColorDefaultBrush", surface);
        Brush(resources, "ControlFillColorSecondaryBrush", WithAlpha(ink, 0x22));
        Brush(resources, "ControlFillColorTertiaryBrush", WithAlpha(ink, 0x16));
        Brush(resources, "ControlFillColorInputActiveBrush", background);
        Brush(resources, "ControlStrokeColorDefaultBrush", WithAlpha(ink, 0x55));
        Brush(resources, "ControlStrongStrokeColorDefaultBrush", WithAlpha(ink, 0x99));
        Brush(resources, "SubtleFillColorSecondaryBrush", WithAlpha(ink, 0x1C));
        Brush(resources, "SubtleFillColorTertiaryBrush", WithAlpha(ink, 0x10));

        Brush(resources, "AccentFillColorDefaultBrush", ink);
        Brush(resources, "AccentFillColorSecondaryBrush", WithAlpha(ink, 0xE6));
        Brush(resources, "AccentFillColorTertiaryBrush", WithAlpha(ink, 0xCC));

        // Os controles trocam a cor do texto em hover/clique/seleção/foco com recursos próprios
        // (que apontam para o branco/preto do tema do sistema): fixa todos na cor do tema.
        string[] states = ["", "PointerOver", "Pressed", "Selected", "SelectedPointerOver", "SelectedPressed", "Focused"];
        foreach (var control in new[]
        {
            "ListViewItem", "ListBoxItem", "ComboBoxItem", "MenuFlyoutItem", "MenuFlyoutSubItem", "ToggleMenuFlyoutItem",
            "RadioMenuFlyoutItem", "Button", "ToggleButton", "RepeatButton", "SplitButton", "CheckBox", "RadioButton",
            "TextControl", "ComboBox", "AutoSuggestBoxSuggestionsList",
        })
        {
            foreach (var state in states)
            {
                Brush(resources, control + "Foreground" + state, ink);
            }
        }

        // Botão de destaque: texto na cor do fundo, sobre o preenchimento na cor do texto.
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            Brush(resources, "AccentButtonForeground" + state, background);
        }

        Brush(resources, "FlyoutPresenterBackground", surface);
        Brush(resources, "MenuFlyoutPresenterBackground", surface);
        Brush(resources, "MenuFlyoutPresenterBorderBrush", WithAlpha(ink, 0x55));
    }

    private static void Brush(ResourceDictionary resources, string key, Color color)
    {
        if (ReferenceEquals(resources, Application.Current.Resources))
        {
            if (AppBrushes.TryGetValue(key, out var cached))
            {
                cached.Color = color;
            }
            else
            {
                var created = new SolidColorBrush(color);
                AppBrushes[key] = created;
                resources[key] = created;
            }

            return;
        }

        resources[key] = new SolidColorBrush(color);
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        byte Channel(byte a, byte b) => (byte)(a + (b - a) * amount);
        return ColorHelper.FromArgb(0xFF, Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    private static Color WithAlpha(Color color, byte alpha) => ColorHelper.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Hex(uint rgb) =>
        ColorHelper.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
