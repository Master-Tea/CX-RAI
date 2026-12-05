using System;
using System.Collections.Generic;
using System.Reflection;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Markup;

namespace CX_RAI.Services
{
    public static class Mdl2ControlStyles
    {
        [ThreadStatic]
        private static Dictionary<string, Style> _systemStyles;

        public static bool TryApplyReveal(Control control, string resourceKey)
        {
            if (!UiStyleService.IsMdl2 || control == null ||
                !ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.RevealBrush")) return false;

            object resource;
            if (!control.Resources.TryGetValue(resourceKey, out resource) &&
                !(Application.Current?.Resources.TryGetValue(resourceKey, out resource) ?? false))
                resource = GetSystemStyle(resourceKey);
            var style = resource as Style;
            if (style == null || !style.TargetType.GetTypeInfo().IsAssignableFrom(control.GetType().GetTypeInfo())) return false;
            control.Style = style;
            return true;
        }

        private static Style GetSystemStyle(string resourceKey)
        {
            string target;
            switch (resourceKey)
            {
                case "ButtonRevealStyle": target = "Button"; break;
                case "AppBarButtonRevealStyle": target = "AppBarButton"; break;
                case "ListViewItemRevealStyle": target = "ListViewItem"; break;
                default: return null;
            }
            if (_systemStyles == null) _systemStyles = new Dictionary<string, Style>();
            if (_systemStyles.TryGetValue(resourceKey, out Style cached)) return cached;
            Style style = null;
            try
            {
                // StaticResource also searches the platform scope, beyond explicit app resources.
                style = (Style)XamlReader.Load(
                    "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='" +
                    target + "' BasedOn='{StaticResource " + resourceKey + "}'/>");
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[MDL2] Reveal resource unavailable: " + resourceKey + " " + error.HResult);
            }
            _systemStyles[resourceKey] = style;
            return style;
        }
    }
}
