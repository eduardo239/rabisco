using Microsoft.UI.Xaml;
using Rabisco.Services;

namespace Rabisco.Theming;

/// <summary>Faz uma janela seguir a preferência de tema do app (sistema, claro ou escuro).</summary>
public static class WindowTheme
{
    public static void Attach(Window window, FrameworkElement root)
    {
        void Apply(object? sender, EventArgs e) =>
            window.DispatcherQueue.TryEnqueue(() => root.RequestedTheme = AppSettings.Theme);

        root.RequestedTheme = AppSettings.Theme;
        AppSettings.ThemeChanged += Apply;
        window.Closed += (_, _) => AppSettings.ThemeChanged -= Apply;
    }
}
