using Microsoft.UI.Xaml;

namespace Rabisco.Theming;

/// <summary>Os 6 temas do app: três escuros e três claros, cada um definido por fundo e cor de texto.</summary>
public enum AppTheme
{
    Forest,
    Amber,
    Graphite,
    Mint,
    Butter,
    Mist,
}

public static class AppThemeExtensions
{
    /// <summary>Tema base do WinUI usado por baixo (os temas são repintados por cima dele).</summary>
    public static ElementTheme ToElementTheme(this AppTheme theme) => theme.IsDark() ? ElementTheme.Dark : ElementTheme.Light;

    public static bool IsDark(this AppTheme theme) => theme <= AppTheme.Graphite;
}
