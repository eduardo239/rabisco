using Microsoft.UI.Xaml;
using Rabisco.Services;

namespace Rabisco.Theming;

/// <summary>Faz uma janela seguir o tema escolhido no app (um dos 6 temas de fundo e texto).</summary>
public static class WindowTheme
{
    /// <param name="onChanged">Chamado depois de cada troca de tema, para a janela repintar o que é manual.</param>
    public static void Attach(Window window, FrameworkElement root, Action? onChanged = null)
    {
        void Apply(object? sender, EventArgs e) =>
            window.DispatcherQueue.TryEnqueue(() =>
            {
                Update(root, refresh: true);
                onChanged?.Invoke();
            });

        Update(root, refresh: false);
        AppSettings.ThemeChanged += Apply;
        window.Closed += (_, _) => AppSettings.ThemeChanged -= Apply;
    }

    private static void Update(FrameworkElement root, bool refresh)
    {
        var target = AppSettings.Theme.ToElementTheme();

        ThemePalette.SetResources(root.Resources);

        // Vários temas compartilham o mesmo ElementTheme: sem uma troca de tema real o WinUI
        // não reavalia os {ThemeResource}, então passa rapidamente pelo tema oposto.
        if (refresh && root.RequestedTheme == target)
        {
            root.RequestedTheme = target == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
        }

        root.RequestedTheme = target;
    }
}
