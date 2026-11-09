using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Rabisco.Theming;

/// <summary>Aparência dos cards da lista. Lido via x:Bind (uma vez por item): a lista é recriada quando o tema muda.</summary>
public static class CardStyle
{
    public static CornerRadius Radius => new(8);

    public static double GlowRadius => 8;

    public static CornerRadius StripeRadius => new(7, 0, 0, 7);

    // O prompt "$" do antigo tema Terminal não existe mais.
    public static Visibility PromptVisibility => Visibility.Collapsed;

    public static Visibility KindIconVisibility(bool hasIcon) => hasIcon ? Visibility.Visible : Visibility.Collapsed;

    public static FontFamily Font => (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"];
}
