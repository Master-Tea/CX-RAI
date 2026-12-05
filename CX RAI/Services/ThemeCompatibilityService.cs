using System;
using System.Runtime.CompilerServices;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    public static class ThemeCompatibilityService
    {
        public static ElementTheme GetElementTheme(FrameworkElement element)
        {
            if (element != null && ApiInformation.IsPropertyPresent("Windows.UI.Xaml.FrameworkElement", "ActualTheme"))
            {
                try
                {
                    ElementTheme actual = ReadActualTheme(element);
                    if (actual != ElementTheme.Default) return actual;
                }
                catch (Exception) { }
            }

            ElementTheme requested;
            if (TryGetRequestedTheme(element, out requested)) return requested;
            if (TryGetRequestedTheme(Window.Current?.Content, out requested)) return requested;
            return Application.Current?.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        }

        // ActualTheme arrived after WP10's 14393 contract. Keep its invocation isolated.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ElementTheme ReadActualTheme(FrameworkElement element)
        {
            return element.ActualTheme;
        }

        private static bool TryGetRequestedTheme(DependencyObject element, out ElementTheme theme)
        {
            for (int depth = 0; element != null && depth < 128; depth++)
            {
                var framework = element as FrameworkElement;
                if (framework != null && framework.RequestedTheme != ElementTheme.Default)
                {
                    theme = framework.RequestedTheme;
                    return true;
                }

                DependencyObject parent = framework?.Parent;
                if (parent == null)
                {
                    try { parent = VisualTreeHelper.GetParent(element); }
                    catch (Exception) { }
                }
                if (ReferenceEquals(parent, element)) break;
                element = parent;
            }
            theme = ElementTheme.Default;
            return false;
        }
    }
}
