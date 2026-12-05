using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class MaterialEffectService
    {
        private static readonly ConditionalWeakTable<CoreDispatcher, Dictionary<string, MaterialBrush>> Brushes =
            new ConditionalWeakTable<CoreDispatcher, Dictionary<string, MaterialBrush>>();
        private static readonly ConditionalWeakTable<Window, WindowState> Windows =
            new ConditionalWeakTable<Window, WindowState>();
        private static MaterialAppearance _previewAppearance;

        private static bool SupportsCompositionBrush =>
            ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.XamlCompositionBrushBase") &&
            ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "CreateBackdropBrush");

        public static bool IsSupported => SupportsCompositionBrush || SupportsCompatibilityTexture;
        private static bool SupportsCompatibilityTexture => DeviceCompatibilityService.IsWindows10OrLaterDesktop || DeviceCompatibilityService.IsWindowsMobile;
        public static bool UsesCompatibilityTexture => UsesCompatibilityTextureFor(false);

        public static bool IsEnabled => IsEnabledFor(false);
        public static bool IsEnabledFor(bool sidebar)
        {
            var preview = _previewAppearance?.Sidebar == sidebar ? _previewAppearance : null;
            string kind = preview?.Kind ?? ServerConfig.GetMaterialKind(sidebar);
            if (kind == "off" || !IsKindSupported(kind) || IsHighContrastActive()) return false;
            string mode = sidebar && ServerConfig.HasExplicitMaterialKind(true) ? "on" : ServerConfig.GetMaterialEffectMode();
            return mode == "system" ? AreSystemEffectsEnabled() : mode != "off";
        }

        public static bool UsesCompatibilityTextureFor(bool sidebar) => IsEnabledFor(sidebar) &&
            UseCompatibilityTexture((_previewAppearance?.Sidebar == sidebar ? _previewAppearance : null)?.Kind ?? ServerConfig.GetMaterialKind(sidebar));
        public static bool ShouldOverrideNativeSurfaceFor(bool sidebar) => ShouldOverrideNativeSurface || sidebar && (ServerConfig.HasExplicitMaterialKind(true) || _previewAppearance?.Sidebar == true);

        public static bool ShouldOverrideNativeSurface => UiStyleService.IsCurrent || _previewAppearance?.Sidebar == false ||
            ServerConfig.HasExplicitMaterialKind() || ServerConfig.HasCustomMaterialAppearance(ServerConfig.GetMaterialKind()) || UsesCompatibilityTexture;

        public static bool IsKindSupported(string kind)
        {
            if (kind == "off") return true;
            return IsLiveKindSupported(kind) || SupportsCompatibilityTexture &&
                (kind == "acrylic" || kind == "native" || kind == "mica" || kind == "gaussian");
        }

        private static bool IsLiveKindSupported(string kind)
        {
            if (!SupportsCompositionBrush) return false;
            if (kind == "acrylic") return ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush");
            // Mobile can blur content within this application without a desktop/Helper source.
            if (DeviceCompatibilityService.IsWindowsMobile) return kind == "native" || kind == "gaussian";
            if (!DeviceCompatibilityService.UseDesktopWinUi) return false;
            if (kind == "native") return ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "CreateHostBackdropBrush");
            if (kind == "mica") return DeviceCompatibilityService.IsWindows11 &&
                ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "TryCreateBlurredWallpaperBackdropBrush");
            return kind == "gaussian" && DeviceCompatibilityService.IsWindows11 &&
                ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "CreateVisualSurface");
        }

        public static bool IsBlurAdjustable(string kind) =>
            (kind == "mica" || kind == "native" || kind == "gaussian") && IsLiveKindSupported(kind) && !UseCompatibilityTexture(kind);

        private static bool UseCompatibilityTexture(string kind) => SupportsCompatibilityTexture &&
            (!IsLiveKindSupported(kind) || !AreSystemEffectsEnabled() || !AreCompositionEffectsSupported());

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AreCompositionEffectsSupported()
        {
            try
            {
                return !ApiInformation.IsTypePresent("Windows.UI.Composition.CompositionCapabilities") ||
                    global::Windows.UI.Composition.CompositionCapabilities.GetForCurrentView().AreEffectsSupported();
            }
            catch { return false; }
        }

        public static bool IsSystemTransparencyEnabled => AreSystemEffectsEnabled();

        public static bool IsHighContrastActive()
        {
            var window = Window.Current;
            if (window == null) return false;
            return Windows.GetValue(window, key => new WindowState()).Accessibility.HighContrast;
        }

        public static void InitializeWindow()
        {
            var window = Window.Current;
            if (window == null) return;
            var state = Windows.GetValue(window, key => new WindowState());
            if (state.Subscribed || state.Closed) return;
            state.Subscribed = true;
            state.Changed = (sender, args) => DispatchRefresh(window, state);
            state.Accessibility.HighContrastChanged += state.Changed;
            if (ApiInformation.IsEventPresent("Windows.UI.ViewManagement.UISettings", "AdvancedEffectsEnabledChanged"))
            {
                state.SystemSettings = new UISettings();
                state.EffectsChanged = (sender, args) => DispatchRefresh(window, state);
                state.SystemSettings.AdvancedEffectsEnabledChanged += state.EffectsChanged;
            }
            window.Closed += Window_Closed;
        }

        public static Brush CreateMenuBrush(ElementTheme theme)
        {
            return CreateBrush(theme, false, .72);
        }

        public static Brush CreateWindowBrush(ElementTheme theme, Color baseColor, double tintOpacity)
        {
            return CreateBrush(theme, true, tintOpacity, baseColor);
        }

        public static Brush CreateSidebarBrush(ElementTheme theme, double tintOpacity)
        {
            return CreateBrush(theme, true, tintOpacity, sidebar: true);
        }

        private static Brush CreateBrush(ElementTheme theme, bool host, double tintOpacity, Color? color = null, bool sidebar = false)
        {
            InitializeWindow();
            host = host && !DeviceCompatibilityService.IsWindowsMobile;
            Color tint = color ?? (theme == ElementTheme.Dark
                ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243));
            string mode = ServerConfig.GetMaterialEffectMode();
            bool enabled = IsEnabledFor(sidebar);
            bool highContrast = IsHighContrastActive();
            bool systemTransparency = IsSystemTransparencyEnabled;
            bool mdl2 = UiStyleService.IsMdl2;
            var preview = _previewAppearance?.Sidebar == sidebar ? _previewAppearance : null;
            string kind = preview?.Kind ?? ServerConfig.GetMaterialKind(sidebar);
            bool compatibility = enabled && UseCompatibilityTexture(kind);
            double blur = preview?.Blur ?? ServerConfig.GetMaterialBlurAmount(kind, sidebar);
            double dimming = preview?.Dimming ?? ServerConfig.GetMaterialDimming(kind, sidebar);
            double defaultOpacity = tintOpacity;
            tintOpacity = 1 - (preview?.Transparency ?? ServerConfig.GetMaterialTransparency(kind, 1 - tintOpacity, sidebar));
            // Appearance values update the existing GPU graph. Only source or
            // accessibility/policy changes require a different brush.
            string key = sidebar + ":" + kind + ":" + theme + ":" + mdl2 + ":" + host + ":" + mode + ":" + enabled + ":" + compatibility + ":" + highContrast + ":" + systemTransparency + ":" + tint + ":" + defaultOpacity;
            var dispatcher = Window.Current?.Dispatcher;
            if (dispatcher == null) return new SolidColorBrush(tint);
            var cache = Brushes.GetValue(dispatcher, ignored => new Dictionary<string, MaterialBrush>());
            if (cache.TryGetValue(key, out MaterialBrush existing))
            {
                var material = existing.Brush as ForcedBackdropBrush;
                if (material != null && material.NeedsReconnect)
                {
                    cache.Remove(key);
                    DiagnosticLog.Write("material", "source-rebuild-needed");
                    DisposeMaterial(existing);
                }
                else
                {
                    if (enabled) UpdateMaterialBrush(existing, tintOpacity, blur, dimming);
                    return existing.Brush;
                }
            }

            Brush brush;
            if (highContrast)
                brush = BackgroundPersonalizationService.GetThemePageBrush() ?? new SolidColorBrush(tint);
            else if (!enabled)
                brush = new SolidColorBrush(tint);
            else if (compatibility)
                brush = CompatibleMaterialRenderer.Create(tint, tintOpacity, dimming);
            else if (kind == "acrylic")
                brush = CreateAcrylicBrush(DimTint(tint, dimming), tintOpacity, host && !DeviceCompatibilityService.IsWindowsMobile);
            else
                brush = CreateForcedBrush(tint, tintOpacity, host, blur, dimming, kind);

            if (cache.Count >= 128) cache.Clear();
            cache[key] = new MaterialBrush(kind, tint, brush, compatibility, sidebar);
            return brush;
        }

        private static void DisposeMaterial(MaterialBrush entry)
        {
            var disposable = entry?.Brush as IDisposable;
            if (disposable != null) disposable.Dispose();
        }

        // Optional XAML/Win2D types stay behind the capability check and in isolated methods.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Brush CreateForcedBrush(Color tint, double opacity, bool host, double blur, double dimming, string kind)
        {
            return DeviceCompatibilityService.IsWindowsMobile
                ? new ForcedBackdropBrush(tint, opacity, false, blur, dimming, "app")
                : new ForcedBackdropBrush(tint, opacity, host, blur, dimming, kind);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UpdateMaterialBrush(MaterialBrush entry, double opacity, double blur, double dimming)
        {
            if (entry.Compatibility)
            {
                CompatibleMaterialRenderer.Update(entry.Brush, entry.Tint, opacity, dimming);
                return;
            }
            var material = entry.Brush as ForcedBackdropBrush;
            if (material != null) material.UpdateAppearance(opacity, blur, dimming);
            else if (entry.Kind == "acrylic" && ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush"))
                UpdateAcrylicBrush(entry.Brush, DimTint(entry.Tint, dimming), opacity);
        }

        public static void PreviewAppearance(double blur, double transparency, double dimming) =>
            PreviewAppearance(ServerConfig.GetMaterialKind(), blur, transparency, dimming);

        public static void PreviewAppearance(string kind, double blur, double transparency, double dimming, bool sidebar = false)
        {
            if (!ServerConfig.IsValidMaterialKind(kind)) return;
            _previewAppearance = new MaterialAppearance(kind, blur, transparency, dimming, sidebar);
            foreach (CoreApplicationView view in CoreApplication.Views)
            {
                if (view.Dispatcher.HasThreadAccess) ApplyAppearancePreview();
                else _ = view.Dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, ApplyAppearancePreview);
            }
        }

        public static void CompleteAppearancePreview()
        {
            _previewAppearance = null;
            RefreshAllWindows();
        }

        private static void ApplyAppearancePreview()
        {
            var window = Window.Current;
            var preview = _previewAppearance;
            if (window == null || preview == null || !IsSupported) return;
            var state = Windows.GetValue(window, key => new WindowState());
            if (state.Closed) return;
            if (!state.Previewing || state.PreviewKind != preview.Kind || state.PreviewSidebar != preview.Sidebar)
            {
                state.Previewing = true;
                state.PreviewKind = preview.Kind;
                state.PreviewSidebar = preview.Sidebar;
                RefreshCurrentWindow();
                return;
            }
            Dictionary<string, MaterialBrush> cache;
            if (Brushes.TryGetValue(window.Dispatcher, out cache))
                foreach (MaterialBrush entry in cache.Values)
                    if (entry.Kind == preview.Kind && entry.Sidebar == preview.Sidebar) UpdateMaterialBrush(entry, 1 - preview.Transparency, preview.Blur, preview.Dimming);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Brush CreateAcrylicBrush(Color tint, double opacity, bool host)
        {
            return new AcrylicBrush
            {
                BackgroundSource = host ? AcrylicBackgroundSource.HostBackdrop : AcrylicBackgroundSource.Backdrop,
                TintColor = tint,
                TintOpacity = opacity,
                FallbackColor = tint
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void UpdateAcrylicBrush(Brush brush, Color tint, double opacity)
        {
            var acrylic = brush as AcrylicBrush;
            if (acrylic == null) return;
            acrylic.TintColor = tint;
            acrylic.TintOpacity = opacity;
            acrylic.FallbackColor = tint;
        }

        private static Color DimTint(Color tint, double dimming)
        {
            double factor = 1 - Math.Max(0, Math.Min(1, dimming));
            return Color.FromArgb(tint.A, (byte)(tint.R * factor), (byte)(tint.G * factor), (byte)(tint.B * factor));
        }

        private static bool AreSystemEffectsEnabled()
        {
            if (!ApiInformation.IsPropertyPresent("Windows.UI.ViewManagement.UISettings", "AdvancedEffectsEnabled"))
                return true;
            try
            {
                var window = Window.Current;
                if (window == null) return false;
                var state = Windows.GetValue(window, key => new WindowState());
                if (state.SystemSettings == null) state.SystemSettings = new UISettings();
                return state.SystemSettings.AdvancedEffectsEnabled;
            }
            catch { return false; }
        }

        public static void RefreshAllWindows()
        {
            foreach (CoreApplicationView view in CoreApplication.Views)
            {
                if (view.Dispatcher.HasThreadAccess) RefreshCurrentWindow();
                else _ = view.Dispatcher.TryRunAsync(CoreDispatcherPriority.Low, RefreshCurrentWindow);
            }
        }

        private static void DispatchRefresh(Window window, WindowState state)
        {
            if (state.Closed) return;
            _ = window.Dispatcher.TryRunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (!state.Closed && ReferenceEquals(Window.Current, window)) RefreshCurrentWindow();
            });
        }

        private static void RefreshCurrentWindow()
        {
            var window = Window.Current;
            if (window == null || Windows.GetValue(window, key => new WindowState()).Closed) return;
            if (_previewAppearance == null) Windows.GetValue(window, key => new WindowState()).Previewing = false;
            Windows11VisualStyleService.RefreshElement(window.Content);
            BackgroundPersonalizationService.RefreshForSystemEffectsChange();
            PointerLightService.RefreshCurrentWindow();
        }

        private static void Window_Closed(object sender, CoreWindowEventArgs args)
        {
            var window = sender as Window;
            if (window == null) return;
            var state = Windows.GetValue(window, key => new WindowState());
            state.Closed = true;
            state.Accessibility.HighContrastChanged -= state.Changed;
            if (state.SystemSettings != null && state.EffectsChanged != null)
                state.SystemSettings.AdvancedEffectsEnabledChanged -= state.EffectsChanged;
            window.Closed -= Window_Closed;
            Brushes.Remove(window.Dispatcher);
        }

        private sealed class WindowState
        {
            internal readonly AccessibilitySettings Accessibility = new AccessibilitySettings();
            internal UISettings SystemSettings;
            internal TypedEventHandler<AccessibilitySettings, object> Changed;
            internal TypedEventHandler<UISettings, object> EffectsChanged;
            internal bool Subscribed;
            internal bool Closed;
            internal bool Previewing;
            internal string PreviewKind;
            internal bool PreviewSidebar;
        }

        private sealed class MaterialBrush
        {
            internal readonly string Kind;
            internal readonly Color Tint;
            internal readonly Brush Brush;
            internal readonly bool Compatibility, Sidebar;
            internal MaterialBrush(string kind, Color tint, Brush brush, bool compatibility, bool sidebar) { Kind = kind; Tint = tint; Brush = brush; Compatibility = compatibility; Sidebar = sidebar; }
        }

        private sealed class MaterialAppearance
        {
            internal readonly string Kind;
            internal readonly double Blur, Transparency, Dimming;
            internal readonly bool Sidebar;
            internal MaterialAppearance(string kind, double blur, double transparency, double dimming, bool sidebar)
            {
                Kind = kind;
                Sidebar = sidebar;
                Blur = double.IsNaN(blur) || double.IsInfinity(blur) ? 30 : Math.Max(0, Math.Min(100, blur));
                Transparency = double.IsNaN(transparency) || double.IsInfinity(transparency) ? .32 : Math.Max(0, Math.Min(1, transparency));
                Dimming = double.IsNaN(dimming) || double.IsInfinity(dimming) ? 0 : Math.Max(0, Math.Min(1, dimming));
            }
        }
    }
}
