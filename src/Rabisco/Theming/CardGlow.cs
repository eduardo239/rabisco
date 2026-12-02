using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Shapes;
using Rabisco.Models;

namespace Rabisco.Theming;

/// <summary>
/// Brilho colorido em volta do card (na cor da nota) que acende no hover. Usa um DropShadow da
/// Composition com a máscara de um Rectangle arredondado que fica atrás do conteúdo do card.
/// </summary>
public static class CardGlow
{
    private const float BlurRadius = 14f;
    private const float RestOpacity = 0f;
    private const float HoverOpacity = 0.85f;

    private sealed class State
    {
        public required SpriteVisual Visual { get; init; }
        public required DropShadow Shadow { get; init; }
        public required ScalarKeyFrameAnimation ShowAnimation { get; init; }
        public required ScalarKeyFrameAnimation HideAnimation { get; init; }
        public double LastWidth { get; set; }
        public double LastHeight { get; set; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Rectangle, State> States = new();

    public static void Show(Grid card) => Animate(card, show: true);

    public static void Hide(Grid card) => Animate(card, show: false);

    private static void Animate(Grid card, bool show)
    {
        var host = card.Children.OfType<Rectangle>().FirstOrDefault();
        if (host is null || host.ActualWidth <= 0)
        {
            return;
        }

        var state = States.GetValue(host, Create);
        var width = host.ActualWidth;
        var height = host.ActualHeight;
        if (width != state.LastWidth || height != state.LastHeight)
        {
            state.LastWidth = width;
            state.LastHeight = height;
            state.Visual.Size = new Vector2((float)width, (float)height);
            state.Shadow.Mask = host.GetAlphaMask();
        }

        state.Shadow.Color = ThemePalette.Ink;
        state.Shadow.StartAnimation(nameof(DropShadow.Opacity), show ? state.ShowAnimation : state.HideAnimation);
    }

    private static State Create(Rectangle host)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.BlurRadius = BlurRadius;
        shadow.Offset = Vector3.Zero;
        shadow.Opacity = RestOpacity;

        var visual = compositor.CreateSpriteVisual();
        visual.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(host, visual);

        var showAnim = compositor.CreateScalarKeyFrameAnimation();
        showAnim.InsertKeyFrame(1f, HoverOpacity);
        showAnim.Duration = TimeSpan.FromMilliseconds(140);

        var hideAnim = compositor.CreateScalarKeyFrameAnimation();
        hideAnim.InsertKeyFrame(1f, RestOpacity);
        hideAnim.Duration = TimeSpan.FromMilliseconds(220);

        return new State
        {
            Visual = visual,
            Shadow = shadow,
            ShowAnimation = showAnim,
            HideAnimation = hideAnim,
        };
    }
}
