using System;
using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace CX_RAI.Services
{
    internal static class MaterialSymbols
    {
        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>
        {
            { "\uE8A5", "description" }, { "\uEB9F", "image" }, { "\uEA86", "extension" },
            { "\uE945", "psychology" }, { "\uE774", "language" }, { "\uE7F8", "computer" },
            { "\uE74D", "compress" }, { "\uE9D2", "autorenew" }, { "\uE80A", "table_chart" },
            { "\uE786", "slideshow" }, { "\uE946", "info" }, { "\uE7F4", "desktop_windows" }, { "\uE8A9", "table_chart" },
            { "\uE756", "terminal" }, { "\uE72B", "arrow_back" }, { "\uE8F2", "smart_toy" }
        };

        internal static FrameworkElement Create(string glyph, Brush foreground, double size = 18)
        {
            if (!Symbols.TryGetValue(glyph ?? string.Empty, out string name)) name = "extension";
            // Only packaged upstream path data enters XamlReader; no model/user SVG is evaluated.
            var path = (Path)XamlReader.Load("<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"" +
                MaterialSymbolPaths.Data[name] + "\" Stretch=\"Uniform\"/>");
            path.Fill = foreground;
            return new Viewbox { Width = size, Height = size, Child = path, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        }
    }
}
