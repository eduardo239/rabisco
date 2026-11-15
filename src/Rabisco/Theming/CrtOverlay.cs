using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Rabisco.Services;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Rabisco.Theming;

/// <summary>
/// Camada de "monitor antigo" por cima da janela: scanlines finas e bordas escurecidas.
/// Vale para todos os temas (todos são CRT) e não recebe cliques.
/// </summary>
public sealed class CrtOverlay : Grid
{
    private const double LineSpacing = 3;

    private readonly Path _scanlines = new()
    {
        Stroke = new SolidColorBrush(ColorHelper.FromArgb(0x30, 0, 0, 0)),
        StrokeThickness = 1,
    };

    public CrtOverlay()
    {
        IsHitTestVisible = false;

        var vignette = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.75,
            RadiusY = 0.75,
        };
        vignette.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 0.55 });
        vignette.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0x80, 0, 0, 0), Offset = 1 });

        Children.Add(_scanlines);
        Children.Add(new Rectangle { Fill = vignette });

        SizeChanged += (_, e) => DrawScanlines(e.NewSize);
    }

    // Um único Path com todas as linhas: bem mais leve que um elemento por linha.
    private void DrawScanlines(Size size)
    {
        var group = new GeometryGroup();
        for (var y = 0.5; y < size.Height; y += LineSpacing)
        {
            group.Children.Add(new LineGeometry { StartPoint = new Point(0, y), EndPoint = new Point(size.Width, y) });
        }

        _scanlines.Data = group;
    }
}
