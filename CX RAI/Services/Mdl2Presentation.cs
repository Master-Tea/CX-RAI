using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace CX_RAI.Services
{
    internal static class Mdl2Presentation
    {
        internal static void ApplyTextStyle(TextBlock text, string key)
        {
            if (!UiStyleService.IsMdl2 || text == null) return;
            text.ClearValue(TextBlock.FontSizeProperty);
            text.ClearValue(TextBlock.FontWeightProperty);
            text.Style = (Style)Application.Current.Resources[key];
        }

        internal static void ApplyFlatSection(Border surface)
        {
            if (!UiStyleService.IsMdl2 || surface == null) return;
            surface.Background = null;
            surface.BorderThickness = new Thickness(0);
            surface.CornerRadius = new CornerRadius(0);
            surface.Padding = new Thickness(0, 12, 0, 12);
        }
    }
}
