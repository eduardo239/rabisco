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
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Rectangle, State> States = new();

    public static void Show(Grid card) => Animate(card, HoverOpacity);

    public static void Hide(Grid card) => Animate(card, RestOpacity);

    private static void Animate(Grid card, float target)
    {
        var host = card.Children.OfType<Rectangle>().FirstOrDefault();
        if (host is null || host.ActualWidth <= 0)
        {
            return;
        }

        var state = States.GetValue(host, Create);
        state.Visual.Size = new Vector2((float)host.ActualWidth, (float)host.ActualHeight);
        state.Shadow.Mask = host.GetAlphaMask();

        if (card.DataContext is Note note)
        {
            state.Shadow.Color = NotePalette.AccentBrush(note.Color).Color;
        }

        var compositor = state.Visual.Compositor;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1f, target);
        animation.Duration = TimeSpan.FromMilliseconds(target > RestOpacity ? 140 : 220);
        state.Shadow.StartAnimation(nameof(DropShadow.Opacity), animation);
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

        return new State { Visual = visual, Shadow = shadow };
    }
}
