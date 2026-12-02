using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Rabisco.Theming;

/// <summary>
/// Camada de "monitor antigo" por cima da janela: scanlines finas e bordas escurecidas.
/// Vale para todos os temas (todos são CRT) e não recebe cliques.
/// </summary>
public sealed class CrtOverlay : Grid
{
    public CrtOverlay()
    {
        IsHitTestVisible = false;

        // Scanlines vetoriais (centenas de LineGeometry por janela a cada resize) desabilitadas para
        // evitar custo de layout/rasterização; mantém apenas a vinheta leve de bordas escurecidas.
        Children.Add(new Rectangle { Fill = CreateVignette() });
    }

    private static RadialGradientBrush CreateVignette()
    {
        var vignette = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.75,
            RadiusY = 0.75,
        };
        vignette.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 0.55 });
        vignette.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x80, 0, 0, 0), Offset = 1 });
        return vignette;
    }
}
