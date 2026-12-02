using Microsoft.UI.Xaml;

namespace Rabisco.Theming;

/// <summary>Os temas do app, com paleta própria e destaque de código.</summary>
public enum AppTheme
{
    Crt,
    CrtRose,
    Midnight,
}

public static class AppThemeExtensions
{
    /// <summary>Tema base do WinUI usado por baixo (os temas são repintados por cima dele). Todos são escuros.</summary>
    public static ElementTheme ToElementTheme(this AppTheme theme) => ElementTheme.Dark;
}
