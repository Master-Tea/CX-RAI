using Windows.UI.Xaml;

namespace MicaNativeHarness.Stubs
{
    internal enum BrushKind
    {
        Null,
        Solid,
        Acrylic,
        Image,
        Other
    }

    internal static class HarnessTypeNames
    {
        public static string ThemeName(ElementTheme theme)
        {
            if (theme == ElementTheme.Dark) return "dark";
            if (theme == ElementTheme.Light) return "light";
            return "default";
        }
    }
}