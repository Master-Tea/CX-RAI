using System;
using System.Collections.Generic;
using System.Text;
using CX_RAI.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;

namespace CX_RAI.Helpers
{
    internal static class Mdl2ThemeResources
    {
        [ThreadStatic]
        private static Dictionary<Tuple<Style, string>, Style> _styles;
        [ThreadStatic]
        private static Dictionary<Style, Style> _baseStyles;

        internal static T Apply<T>(T element, string property, string resource) where T : FrameworkElement
        {
            return UiStyleService.IsMdl2 ? Apply(element, new[] { property, resource }) : element;
        }

        internal static T Apply<T>(T element, string firstProperty, string firstResource, string secondProperty, string secondResource) where T : FrameworkElement
        {
            return UiStyleService.IsMdl2
                ? Apply(element, new[] { firstProperty, firstResource, secondProperty, secondResource })
                : element;
        }

        internal static T Apply<T>(T element, params string[] propertiesAndResources) where T : FrameworkElement
        {
            if (!UiStyleService.IsMdl2) return element;
            if (!element.Dispatcher.HasThreadAccess)
                throw new InvalidOperationException("Theme styles must be assigned on the element's UI thread.");
            if (propertiesAndResources.Length == 0 || propertiesAndResources.Length % 2 != 0)
                throw new ArgumentException("Theme assignments require property and resource pairs.");

            if (_styles == null) _styles = new Dictionary<Tuple<Style, string>, Style>();
            if (_baseStyles == null) _baseStyles = new Dictionary<Style, Style>();
            string target = TargetName(element);
            Style original = element.Style;
            if (original != null && _baseStyles.TryGetValue(original, out Style baseStyle)) original = baseStyle;
            string signature = target + "|" + string.Join("|", propertiesAndResources);
            var key = Tuple.Create(original, signature);
            if (!_styles.TryGetValue(key, out Style style))
            {
                var xaml = new StringBuilder("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='");
                xaml.Append(target).Append("'>");
                for (int index = 0; index < propertiesAndResources.Length; index += 2)
                {
                    xaml.Append("<Setter Property='").Append(propertiesAndResources[index]);
                    xaml.Append("' Value='{ThemeResource ").Append(propertiesAndResources[index + 1]).Append("}'/>");
                }
                xaml.Append("</Style>");
                // XAML owns the resource expressions; assigning a Brush here would freeze its theme.
                style = (Style)XamlReader.Load(xaml.ToString());
                if (original != null) style.BasedOn = original;
                _styles.Add(key, style);
                _baseStyles.Add(style, original);
            }

            element.Style = style;
            for (int index = 0; index < propertiesAndResources.Length; index += 2)
                element.ClearValue(BrushProperty(element, propertiesAndResources[index]));
            return element;
        }

        private static string TargetName(FrameworkElement element)
        {
            if (element is Border) return "Border";
            if (element is TextBlock) return "TextBlock";
            if (element is RichTextBlock) return "RichTextBlock";
            if (element is Grid) return "Grid";
            if (element is StackPanel) return "StackPanel";
            if (element is FontIcon) return "FontIcon";
            if (element is Button) return "Button";
            throw new ArgumentException("Unsupported dynamic theme element: " + element.GetType().Name);
        }

        private static DependencyProperty BrushProperty(FrameworkElement element, string property)
        {
            switch (property)
            {
                case "Background":
                    if (element is Border) return Border.BackgroundProperty;
                    if (element is Panel) return Panel.BackgroundProperty;
                    if (element is Control) return Control.BackgroundProperty;
                    break;
                case "BorderBrush":
                    if (element is Border) return Border.BorderBrushProperty;
                    if (element is Grid) return Grid.BorderBrushProperty;
                    if (element is Control) return Control.BorderBrushProperty;
                    break;
                case "Foreground":
                    if (element is TextBlock) return TextBlock.ForegroundProperty;
                    if (element is RichTextBlock) return RichTextBlock.ForegroundProperty;
                    if (element is IconElement) return IconElement.ForegroundProperty;
                    if (element is Control) return Control.ForegroundProperty;
                    break;
            }
            throw new ArgumentException("Unsupported dynamic theme property: " + property);
        }
    }
}
