using Windows.UI.Xaml;
namespace CX_RAI.Services
{
    internal static class DeviceCompatibilityService { internal static bool IsWindowsMobile => false; }
    internal static class UiText
    {
        internal static string Get(string simplified, string english, string traditional) => english;
    }
    internal static class AppThemeService { internal static bool IsDarkThemeActive() => false; }
    // This renderer QA keeps its existing Current appearance; full-page QA covers MDL2.
    internal static class UiStyleService
    {
        internal static bool IsMdl2 => false;
        internal static bool IsCurrent => true;
    }
    internal static class Windows11VisualStyleService
    {
        internal static void StyleMarkdownCard(Windows.UI.Xaml.Controls.Border card) => card.CornerRadius = new CornerRadius(10);
        internal static void StyleRoundedControl(Windows.UI.Xaml.Controls.Control control)
        {
            if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius"))
                control.CornerRadius = new CornerRadius(8);
        }
    }
    internal static class ThemeCompatibilityService
    {
        internal static ElementTheme GetElementTheme(FrameworkElement element)
        {
            for (DependencyObject current = element; current != null; current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
                if (current is FrameworkElement candidate && candidate.RequestedTheme != ElementTheme.Default) return candidate.RequestedTheme;
            return ElementTheme.Light;
        }
    }
}
namespace CX_RAI.Models
{
    internal static class ServerConfig
    {
        internal static string Scope = "offline-qa|account-a";
        internal static string GetCacheScope() => Scope;
        internal static bool Get14393CompatibilityModeEnabled() => false;
    }
}
