using System;
using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    // QA-only isolated stand-in for the production BackgroundPersonalizationService.
    // It intentionally exposes only the six members referenced by the linked
    // Windows11VisualStyleService and never touches real user files or data.
    internal static class BackgroundPersonalizationService
    {
        private static bool _customActive;
        private static Brush _customBrush;
        private static bool _showBackgroundInHeader;
        private static Brush _themePageBrush;

        public static int RefreshHeaderCalls;
        public static int TryGetBrushCalls;
        public static int IsCustomActiveCalls;
        public static int ShouldShowBackgroundInHeaderCalls;

        public static bool IsCustomActive()
        {
            IsCustomActiveCalls++;
            return _customActive;
        }

        public static bool TryGetBrush(out Brush brush)
        {
            TryGetBrushCalls++;
            if (_customActive && _customBrush != null)
            {
                brush = _customBrush;
                return true;
            }
            brush = null;
            return false;
        }

        public static bool IsRootPage(Page page)
        {
            if (page == null) return false;
            string marker = page.Tag as string;
            return string.Equals(marker, "HarnessRootPage", StringComparison.Ordinal);
        }

        public static bool ShouldShowBackgroundInHeader(FrameworkElement element)
        {
            ShouldShowBackgroundInHeaderCalls++;
            if (!_customActive || !_showBackgroundInHeader) return false;
            if (element != null && string.Equals(element.Name, "HeaderOptOut", StringComparison.Ordinal)) return false;
            return true;
        }

        public static Brush TransparentBrush
        {
            get { return new SolidColorBrush(Windows.UI.Colors.Transparent); }
        }

        public static Brush GetThemePageBrush()
        {
            if (_themePageBrush == null)
                _themePageBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32));
            return _themePageBrush;
        }

        public static void RefreshHeaderSurfaces(DependencyObject root)
        {
            RefreshHeaderCalls++;
            if (root == null) return;

            // Mirror the production contract: fixed header surfaces are re-applied
            // whenever the service refreshes a visible tree.
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                DependencyObject element = stack.Pop();
                var frameworkElement = element as FrameworkElement;
                if (frameworkElement != null &&
                    frameworkElement.Tag is string tag &&
                    string.Equals(tag, "PageHeaderSurface", StringComparison.Ordinal))
                {
                    Brush semantic = null;
                    var border = frameworkElement as Border;
                    if (border != null) semantic = border.Background;
                    Windows11VisualStyleService.SetPageHeaderBackground(frameworkElement, semantic);
                }

                int count = VisualTreeHelper.GetChildrenCount(element);
                for (int i = 0; i < count; i++) stack.Push(VisualTreeHelper.GetChild(element, i));
            }
        }

        public static void QaReset()
        {
            _customActive = false;
            _customBrush = null;
            _showBackgroundInHeader = false;
            RefreshHeaderCalls = 0;
            TryGetBrushCalls = 0;
            IsCustomActiveCalls = 0;
            ShouldShowBackgroundInHeaderCalls = 0;
        }

        public static void QaConfigureCustom(bool active, Brush brush, bool showBackgroundInHeader)
        {
            _customActive = active;
            _customBrush = brush;
            _showBackgroundInHeader = showBackgroundInHeader;
        }
    }
}
