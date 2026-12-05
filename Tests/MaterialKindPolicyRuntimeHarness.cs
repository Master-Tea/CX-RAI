using System;
using CX_RAI.Services;
using CX_RAI.Models;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    internal sealed class ForcedBackdropBrush : Brush
    {
        internal readonly bool Host;
        internal readonly string Kind;
        internal double Opacity, Blur, Dimming;
        internal bool NeedsReconnect { get { return false; } }
        internal ForcedBackdropBrush(Color tint, double opacity, bool host, double blur, double dimming, string kind)
        { Host = host; Kind = kind; UpdateAppearance(opacity, blur, dimming); }
        internal bool UpdateAppearance(double opacity, double blur, double dimming)
        { Opacity = opacity; Blur = blur; Dimming = dimming; return true; }
    }
}

internal static class MaterialKindPolicyRunner
{
    private static int assertions;
    private static void Assert(bool condition, string message)
    { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static Brush WindowBrush() => MaterialEffectService.CreateWindowBrush(ElementTheme.Light, Color.FromArgb(255, 240, 240, 240), .68);
    private static void Select(string kind)
    {
        ServerConfig.MaterialKind = kind;
        ServerConfig.MaterialEffectMode = kind == "off" ? "off" : "on";
        ServerConfig.CustomMaterialAppearance = false;
    }
    public static int Main()
    {
        try { return Run(); }
        catch (Exception error) { Console.WriteLine("FAIL after " + assertions + " assertions: " + error); return 1; }
    }
    private static int Run()
    {
        var root = new Frame { ActualTheme = ElementTheme.Light };
        var window = new Window { Content = root };
        Window.Current = window;
        Windows.ApplicationModel.Core.CoreApplication.Views.Add(new Windows.ApplicationModel.Core.CoreApplicationView { Dispatcher = window.Dispatcher });
        MaterialEffectService.InitializeWindow();
        UISettings.EffectsEnabled = true;
        UiStyleService.IsMdl2 = true;
        ServerConfig.MaterialKind = null;
        ServerConfig.MaterialEffectMode = "on";
        ServerConfig.CustomMaterialAppearance = true;
        ServerConfig.MaterialBlurAmount = 99;
        ServerConfig.MaterialTransparency = .97;
        ServerConfig.MaterialDimming = .8;
        var defaultMenu = MaterialEffectService.CreateMenuBrush(ElementTheme.Light) as AcrylicBrush;
        Assert(defaultMenu != null && !defaultMenu.IsHostBackdrop && Math.Abs(defaultMenu.TintOpacity - .72) < .00001,
            "Default MDL2 inherited legacy Current parameters or lost native Acrylic");
        Assert(!MaterialEffectService.ShouldOverrideNativeSurface, "Default MDL2 overwrites its native popup resource");
        var nativePopup = new SolidColorBrush(Color.FromArgb(255, 25, 25, 25));
        var presenter = new ContentControl { ActualTheme = ElementTheme.Dark, StyleBackground = nativePopup,
            BorderThickness = new Thickness(2), Padding = new Thickness(12), CornerRadius = new CornerRadius(0) };
        Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
        Windows11VisualStyleService.StyleCompactMenuPresenter(presenter);
        Assert(ReferenceEquals(presenter.Background, nativePopup) && !presenter.LocalBackground,
            "Default native presenter received a local background");
        ServerConfig.SidebarAcrylicEnabled = false;
        Assert(!MaterialSidebarGateProbe.Side && !MaterialSidebarGateProbe.Overlay,
            "Default MDL2 ignored the explicitly disabled legacy sidebar");
        MaterialEffectService.PreviewAppearance("acrylic", 30, .78, .2);
        window.Dispatcher.Drain();
        Assert(MaterialSidebarGateProbe.Side && MaterialSidebarGateProbe.Overlay,
            "Legacy sidebar flag blocked the new Acrylic drag preview");
        MaterialEffectService.CompleteAppearancePreview(); window.Dispatcher.Drain();
        Assert(!MaterialSidebarGateProbe.Side && !MaterialSidebarGateProbe.Overlay,
            "Uncommitted preview overwrote the default legacy sidebar policy");
        ServerConfig.CustomMaterialAppearance = true;
        ServerConfig.MaterialAppearanceKind = "acrylic";
        Assert(MaterialSidebarGateProbe.Side && MaterialSidebarGateProbe.Overlay,
            "Saved Acrylic parameters remained blocked by the hidden legacy sidebar flag");
        ServerConfig.CustomMaterialAppearance = false;
        ServerConfig.MaterialAppearanceKind = null;
        Assert(!MaterialSidebarGateProbe.Side && !MaterialSidebarGateProbe.Overlay,
            "Reset did not restore the untouched legacy sidebar default");
        Select("native");
        Assert(MaterialSidebarGateProbe.Side && MaterialSidebarGateProbe.Overlay,
            "Explicit material remained blocked by the hidden legacy sidebar flag");
        Select("off");
        Assert(!MaterialSidebarGateProbe.Side && !MaterialSidebarGateProbe.Overlay,
            "Explicit off retained a sidebar material");
        ServerConfig.SidebarAcrylicEnabled = true;
        ServerConfig.MaterialKind = null;
        ServerConfig.MaterialEffectMode = "on";
        UiStyleService.IsMdl2 = false;
        ServerConfig.Windows11MicaEffectEnabled = false;
        Assert(!MaterialEffectService.IsEnabled && WindowBrush() is SolidColorBrush,
            "Current legacy Mica off was presented as an active material");
        Select("native");
        Assert(MaterialEffectService.IsEnabled && Windows11VisualStyleService.OwnsWindowBackground,
            "Reselecting a material could not override the hidden legacy Current switch");
        ServerConfig.Windows11MicaEffectEnabled = true;
        foreach (bool mdl2 in new[] { false, true })
        {
            UiStyleService.IsMdl2 = mdl2;
            foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian", "off" })
            {
                Select(kind);
                ServerConfig.CustomMaterialAppearance = true;
                ServerConfig.MaterialBlurAmount = 18.25;
                ServerConfig.MaterialTransparency = .81;
                ServerConfig.MaterialDimming = .42;
                Assert(MaterialEffectService.ShouldOverrideNativeSurface, "Explicit choice did not own native material");
                Brush brush = WindowBrush();
                if (kind == "off")
                {
                    Assert(!MaterialEffectService.IsEnabled && brush is SolidColorBrush, "Off retained a transparent material");
                    continue;
                }
                Assert(MaterialEffectService.IsKindSupported(kind), "Supported desktop kind was hidden: " + kind);
                Assert(MaterialEffectService.IsBlurAdjustable(kind) == (kind != "acrylic"), "Blur support is misleading: " + kind);
                Assert(ReferenceEquals(brush, WindowBrush()), "Unchanged material reallocated its brush: " + kind);
                if (kind == "acrylic")
                {
                    var acrylic = brush as AcrylicBrush;
                    Assert(acrylic != null && acrylic.IsHostBackdrop && Math.Abs(acrylic.TintOpacity - .19) < .00001,
                        "Acrylic was replaced by a forced compositor or lost tint opacity");
                    Assert(acrylic.TintColor.R == (byte)(240 * .58), "Acrylic dimming did not change the native tint");
                    ServerConfig.MaterialBlurAmount = 100;
                    Assert(ReferenceEquals(brush, WindowBrush()), "Acrylic radius created a fake Gaussian source");
                    ServerConfig.MaterialDimming = .25;
                    Assert(ReferenceEquals(brush, WindowBrush()) && acrylic.TintColor.R == 180,
                        "Acrylic tint preview replaced the native brush");
                }
                else
                {
                    var forced = brush as ForcedBackdropBrush;
                    Assert(forced != null && forced.Kind == kind && forced.Blur == 18.25 &&
                        Math.Abs(forced.Opacity - .19) < .00001 && forced.Dimming == .42,
                        "Selected source or independent parameters did not reach production material: " + kind);
                    foreach (double radius in new[] { 0, 29, 30, 99, 100 })
                    {
                        ServerConfig.MaterialBlurAmount = radius;
                        Assert(ReferenceEquals(brush, WindowBrush()) && forced.Kind == kind && forced.Blur == radius,
                            "Radius changed source or retained a stale graph: " + kind + "/" + radius);
                    }
                }
                if (mdl2)
                {
                    Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
                    Assert(!ReferenceEquals(presenter.Background, nativePopup), "Explicit MDL2 kind was saved but never painted");
                    Assert(presenter.BorderThickness.Left == 2 && presenter.Padding.Left == 12 && presenter.CornerRadius.TopLeft == 0,
                        "Material selection changed native presenter geometry");
                }
            }
        }
        UiStyleService.IsMdl2 = true;
        Select("native");
        ServerConfig.CustomMaterialAppearance = true;
        ServerConfig.MaterialBlurAmount = 30;
        var saved = (ForcedBackdropBrush)WindowBrush();
        MaterialEffectService.PreviewAppearance("native", 100, .937, .121);
        window.Dispatcher.Drain();
        Assert(ReferenceEquals(saved, WindowBrush()) && saved.Kind == "native" && saved.Blur == 100,
            "Preview radius switched Native to Mica");
        MaterialEffectService.PreviewAppearance("native", 0, .627, .264);
        Assert(saved.Blur == 0 && Math.Abs(saved.Opacity - .373) < .00001 && saved.Dimming == .264,
            "Continuous preview did not update the existing graph");
        Assert(ServerConfig.MaterialBlurAmount == 30, "Preview persisted while dragging");
        MaterialEffectService.PreviewAppearance("mica", 14, .5, .2);
        window.Dispatcher.Drain();
        var micaPreview = WindowBrush() as ForcedBackdropBrush;
        Assert(micaPreview != null && micaPreview.Kind == "mica" && !ReferenceEquals(saved, micaPreview), "Kind preview reused another source");
        Assert(saved.Kind == "native" && saved.Blur == 0, "Kind preview modified another kind's cached parameters");
        MaterialEffectService.CompleteAppearancePreview();
        window.Dispatcher.Drain();
        Assert(ReferenceEquals(saved, WindowBrush()) && saved.Blur == 30, "Completing preview failed to restore persisted kind and parameters");
        Select("acrylic");
        ServerConfig.CustomMaterialAppearance = true;
        ServerConfig.MaterialDimming = .3;
        var acrylicPreview = (AcrylicBrush)WindowBrush();
        MaterialEffectService.PreviewAppearance("acrylic", 99, .6, .5);
        window.Dispatcher.Drain();
        Assert(ReferenceEquals(acrylicPreview, WindowBrush()) && acrylicPreview.TintColor.R == 120 &&
            Math.Abs(acrylicPreview.TintOpacity - .4) < .00001, "MDL2 Acrylic preview lost the native brush or dimming");
        MaterialEffectService.CompleteAppearancePreview();
        window.Dispatcher.Drain();
        Select("native");
        ServerConfig.CustomMaterialAppearance = true;
        ServerConfig.MaterialBlurAmount = 30;
        ServerConfig.SidebarMaterialKind = "native";
        ServerConfig.SidebarBlur = 12;
        var contentMaterial = (ForcedBackdropBrush)WindowBrush();
        var sidebarMaterial = (ForcedBackdropBrush)MaterialEffectService.CreateSidebarBrush(ElementTheme.Light, .68);
        Assert(!ReferenceEquals(contentMaterial, sidebarMaterial) && contentMaterial.Blur == 30 && sidebarMaterial.Blur == 12,
            "Sidebar and content shared a cached brush or appearance");
        MaterialEffectService.PreviewAppearance("native", 44, .8, .1, true);
        window.Dispatcher.Drain();
        Assert(ReferenceEquals(sidebarMaterial, MaterialEffectService.CreateSidebarBrush(ElementTheme.Light, .68)) &&
            sidebarMaterial.Blur == 44 && contentMaterial.Blur == 30, "Sidebar preview mutated the content brush");
        MaterialEffectService.PreviewAppearance("native", 61, .7, .2, true);
        Assert(sidebarMaterial.Blur == 61 && contentMaterial.Blur == 30, "Repeated sidebar preview crossed the scope boundary");
        MaterialEffectService.CompleteAppearancePreview(); window.Dispatcher.Drain();
        Assert(ReferenceEquals(sidebarMaterial, MaterialEffectService.CreateSidebarBrush(ElementTheme.Light, .68)) && sidebarMaterial.Blur == 12,
            "Completing sidebar preview did not restore its own settings");
        Select("off");
        Assert(!MaterialEffectService.IsEnabled && MaterialEffectService.IsEnabledFor(true) && MaterialSidebarGateProbe.Side,
            "Turning content off also disabled the independently enabled sidebar");
        ServerConfig.SidebarMaterialKind = "off";
        Select("native");
        Assert(MaterialEffectService.IsEnabled && !MaterialEffectService.IsEnabledFor(true) && !MaterialSidebarGateProbe.Side,
            "Turning sidebar off also disabled content or retained sidebar blur");
        ServerConfig.SidebarMaterialKind = null;
        UiStyleService.IsMdl2 = false;
        foreach (string hex in new[] { "#7A7574", "#5D5A58", "#767676", "#4C4A48", "#4F6BED" })
        {
            var pure = new SolidColorBrush(Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16),
                Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16)));
            var swatch = new Button { Name = "AccentSwatch30", Background = pure, ActualTheme = ElementTheme.Dark };
            Windows11VisualStyleService.StyleRoundedControl(swatch);
            Assert(ReferenceEquals(swatch.Background, pure) && pure.Color.A == 255,
                "Accent swatch was tinted by the material: " + hex);
            Select("off"); Windows11VisualStyleService.StyleRoundedControl(swatch);
            Select("native"); Windows11VisualStyleService.StyleRoundedControl(swatch);
            Assert(ReferenceEquals(swatch.Background, pure), "Material refresh changed the swatch color: " + hex);
        }
        UiStyleService.IsMdl2 = true;
        foreach (string kind in new[] { "acrylic", "native", "mica", "gaussian" })
        {
            Select(kind);
            UISettings.EffectsEnabled = false;
            ServerConfig.MaterialEffectMode = "system";
            Assert(!MaterialEffectService.IsEnabled && WindowBrush() is SolidColorBrush, "Follow-system policy ignored transparency OFF: " + kind);
            ServerConfig.MaterialEffectMode = "on";
            Assert(MaterialEffectService.IsEnabled && MaterialEffectService.UsesCompatibilityTexture && WindowBrush() is CompatibleTextureBrush,
                "Explicit app effects did not use the reported texture fallback without system transparency: " + kind);
            UISettings.EffectsEnabled = true;
        }
        var accessibility = AccessibilitySettings.Instances[0];
        accessibility.HighContrast = true;
        Assert(!MaterialEffectService.IsEnabled && ReferenceEquals(WindowBrush(), BackgroundPersonalizationService.ThemePageBrush),
            "High contrast failed to restore the system palette");
        accessibility.HighContrast = false;
        Select("acrylic");
        ApiInformation.AcrylicSupported = false;
        Assert(MaterialEffectService.IsKindSupported("acrylic") && MaterialEffectService.UsesCompatibilityTexture && WindowBrush() is CompatibleTextureBrush,
            "Absent Acrylic did not use an explicitly reported compatibility texture");
        ApiInformation.AcrylicSupported = true;
        ApiInformation.CompositionBrushSupported = false;
        Assert(MaterialEffectService.IsEnabled && WindowBrush() is CompatibleTextureBrush, "14393 instantiated an optional composition brush instead of a basic texture");
        ApiInformation.CompositionBrushSupported = true;
        DeviceCompatibilityService.WindowsBuildNumber = 19041;
        Assert(MaterialEffectService.IsKindSupported("acrylic") && MaterialEffectService.IsKindSupported("native") &&
            MaterialEffectService.IsKindSupported("mica") && MaterialEffectService.IsKindSupported("gaussian"), "Win10 compatibility support matrix is inaccurate");
        DeviceCompatibilityService.IsWindowsMobile = true;
        foreach (string kind in new[] { "native", "gaussian" })
        {
            Select(kind);
            var appBlur = WindowBrush() as ForcedBackdropBrush;
            Assert(MaterialEffectService.IsKindSupported(kind) && MaterialEffectService.IsBlurAdjustable(kind) && appBlur != null &&
                appBlur.Kind == "app" && !appBlur.Host, "Manual Mobile blur must sample only this application: " + kind);
        }
        Select("acrylic");
        Assert(WindowBrush() is AcrylicBrush && !((AcrylicBrush)WindowBrush()).IsHostBackdrop, "Mobile Acrylic requested a desktop host source");
        ApiInformation.CompositionBrushSupported = false;
        Assert(MaterialEffectService.IsKindSupported("gaussian") && WindowBrush() is CompatibleTextureBrush && !MaterialEffectService.IsBlurAdjustable("gaussian"),
            "14393 manual selection must report a texture without claiming live blur");
        ApiInformation.CompositionBrushSupported = true;
        DeviceCompatibilityService.IsWindowsMobile = false;
        DeviceCompatibilityService.WindowsBuildNumber = 22631;
        ApiInformation.WallpaperSupported = false;
        Select("mica");
        Assert(MaterialEffectService.IsKindSupported("mica") && WindowBrush() is CompatibleTextureBrush, "Missing wallpaper API fell through to a misleading live source");
        ApiInformation.WallpaperSupported = true;
        ApiInformation.VisualSurfaceSupported = false;
        Select("gaussian");
        Assert(WindowBrush() is CompatibleTextureBrush && !MaterialEffectService.IsBlurAdjustable("gaussian"), "Missing visual-surface API admitted live Gaussian blur");
        ApiInformation.VisualSurfaceSupported = true;
        ApiInformation.HostBackdropSupported = false;
        Select("native");
        Assert(WindowBrush() is CompatibleTextureBrush, "Missing host API admitted native source");
        ApiInformation.HostBackdropSupported = true;
        Windows.UI.Composition.CompositionCapabilities.EffectsSupported = false;
        Assert(MaterialEffectService.UsesCompatibilityTexture && WindowBrush() is CompatibleTextureBrush && !MaterialEffectService.IsBlurAdjustable("native"),
            "Low-GPU/VM device created a live effect instead of a reported app-local texture");
        Windows.UI.Composition.CompositionCapabilities.EffectsSupported = true;
        var setting = UISettings.Instances[0];
        setting.RaiseChanged();
        Assert(window.Dispatcher.PendingCount > 0, "System changes did not schedule refresh");
        window.Dispatcher.Drain();
        window.RaiseClosed();
        Assert(setting.HandlerCount == 0 && accessibility.HandlerCount == 0, "Closed window leaked material policy listeners");
        int pending = window.Dispatcher.PendingCount;
        setting.RaiseChanged(); accessibility.RaiseHighContrastChanged();
        Assert(window.Dispatcher.PendingCount == pending, "Closed window accepted a late material refresh");
        Console.WriteLine("PASS: production explicit material policy, native Acrylic, no radius source switches, preview, platform and lifecycle; assertions=" + assertions);
        Console.WriteLine("LIMIT: compositor pixels and physical WP10 require the native harness/device");
        return 0;
    }
}
