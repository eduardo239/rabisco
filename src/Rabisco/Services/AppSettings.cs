using System.Text.Json;
using Microsoft.UI.Xaml;
using Rabisco.Theming;

namespace Rabisco.Services;

/// <summary>Preferências globais, guardadas em settings.json ao lado do banco de notas.</summary>
public static class AppSettings
{
    internal sealed record Data(string? Font, Dictionary<string, double>? FontSizes, bool? SpellCheck = null, string? Theme = null, bool? LineNumbers = null, WindowBounds? MainWindow = null);

    /// <summary>Posição e tamanho de uma janela, em pixels físicos.</summary>
    public sealed record WindowBounds(int X, int Y, int Width, int Height);

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rabisco",
        "settings.json");

    private static readonly Data Loaded = Load();
    private static string _fontKey = NoteFonts.Get(Loaded.Font).Key;
    private static readonly Dictionary<string, double> FontSizes = Loaded.FontSizes ?? new();
    private static bool _spellCheck = Loaded.SpellCheck ?? true;
    private static bool _lineNumbers = Loaded.LineNumbers ?? false;
    private static WindowBounds? _mainWindowBounds = Loaded.MainWindow;
    // Temas de versões antigas (Forest, Graphite, Mint...) não existem mais e caem no padrão.
    private static AppTheme _theme = Enum.TryParse<AppTheme>(Loaded.Theme, out var theme) && Enum.IsDefined(theme) ? theme : AppTheme.Crt;

    /// <summary>Disparado quando a fonte ativa ou o tamanho dela muda.</summary>
    public static event EventHandler? FontChanged;

    /// <summary>Disparado quando o corretor de texto é ligado ou desligado.</summary>
    public static event EventHandler? SpellCheckChanged;

    /// <summary>Disparado quando a numeração de linhas das notas é ligada ou desligada.</summary>
    public static event EventHandler? LineNumbersChanged;

    /// <summary>Disparado quando o tema do app muda.</summary>
    public static event EventHandler? ThemeChanged;

    public static AppTheme Theme
    {
        get => _theme;
        set
        {
            if (_theme == value)
            {
                return;
            }

            _theme = value;
            Save();
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public static bool SpellCheck
    {
        get => _spellCheck;
        set
        {
            if (_spellCheck == value)
            {
                return;
            }

            _spellCheck = value;
            Save();
            SpellCheckChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Mostra a numeração das linhas nas notas de texto.</summary>
    public static bool LineNumbers
    {
        get => _lineNumbers;
        set
        {
            if (_lineNumbers == value)
            {
                return;
            }

            _lineNumbers = value;
            Save();
            LineNumbersChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Última posição e tamanho da lista de notas (null até a primeira vez que ela é fechada).</summary>
    public static WindowBounds? MainWindowBounds
    {
        get => _mainWindowBounds;
        set
        {
            if (_mainWindowBounds == value)
            {
                return;
            }

            _mainWindowBounds = value;
            Save();
        }
    }

    public static string FontKey
    {
        get => _fontKey;
        set
        {
            if (_fontKey == value)
            {
                return;
            }

            _fontKey = value;
            Save();
            FontChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Tamanho de uma fonte; cada fonte guarda o seu.</summary>
    public static double GetFontSize(string key) =>
        FontSizes.TryGetValue(key, out var size)
            ? Math.Clamp(size, NoteFonts.MinSize, NoteFonts.MaxSize)
            : NoteFonts.Get(key).DefaultSize;

    public static void SetFontSize(string key, double size)
    {
        size = Math.Clamp(size, NoteFonts.MinSize, NoteFonts.MaxSize);
        if (size == GetFontSize(key))
        {
            return;
        }

        FontSizes[key] = size;
        Save();
        FontChanged?.Invoke(null, EventArgs.Empty);
    }

    private static Data Load()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJsonContext.Default.Data) ?? new Data(null, null);
        }
        catch (Exception)
        {
            // Sem arquivo ou arquivo inválido: usa os padrões.
            return new Data(null, null);
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var data = new Data(_fontKey, FontSizes, _spellCheck, _theme.ToString(), _lineNumbers, _mainWindowBounds);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, AppJsonContext.Default.Data));
        }
        catch (IOException)
        {
            // Preferência não salva não deve derrubar o app.
        }
    }
}
