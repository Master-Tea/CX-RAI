[CmdletBinding()]
param(
    [switch]$CoreOnly,
    [switch]$VerifySensitivity,
    [string]$CompilerPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs'
$themeResolver = Join-Path $root 'CX RAI/Services/ThemeCompatibilityService.cs'
$doubles = Join-Path $PSScriptRoot 'MicaSurfaceRuntimeHarness.Doubles.cs'
if (-not $CompilerPath) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'vswhere missing; provide -CompilerPath to a Roslyn csc.exe' }
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    if (-not $vs) { throw 'Visual Studio MSBuild installation not found' }
    $CompilerPath = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
if (-not (Test-Path -LiteralPath $CompilerPath)) { throw "Roslyn compiler missing: $CompilerPath" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-mica-runtime-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
# Exercise the delegated production drawer policy, retaining only platform brush doubles.
$taskBackground = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs') -Raw -Encoding UTF8
$taskOverlay = [regex]::Match($taskBackground, '(?s)        public static void ApplySidebarOverlayBackground\(Border surface\).*?(?=        /// <summary>)').Value.TrimEnd()
if (-not $taskOverlay) { throw 'Production drawer policy extraction failed' }
$taskDoubles = Get-Content -LiteralPath $doubles -Raw -Encoding UTF8
$taskDoubles = 'using CX_RAI.Models;' + [Environment]::NewLine + $taskDoubles
$taskDoubles = [regex]::Replace($taskDoubles, '(?s)        public static void ApplySidebarOverlayBackground\(Border surface\).*?(?=        public static void RefreshHeaderSurfaces)', $taskOverlay + [Environment]::NewLine)
$taskDoubles = $taskDoubles.Replace('public static bool IsCustomActive() { return CustomActive; }', 'private static readonly Brush BrightnessBaseBrush = new SolidColorBrush(Color.FromArgb(255,0,0,0)); private static Brush TransparentHeaderBrush => TransparentBrush; private static bool IsSidebarMaterialSupported => MaterialEffectService.IsKindSupported(CX_RAI.Models.ServerConfig.GetMaterialKind(true)); private static Brush GetOpaqueSurfaceBrush(FrameworkElement element) => ThemePageBrush; private static void SetElementBackgroundIfChanged(FrameworkElement element, Brush brush) { if (!ReferenceEquals(element.Background,brush)) element.Background=brush; } public static bool IsCustomActive() { return CustomActive; }')
$doubles = Join-Path $work 'PlatformDoublesWithProductionOverlay.cs'
[IO.File]::WriteAllText($doubles, $taskDoubles, [Text.UTF8Encoding]::new($false))
$driverPath = Join-Path $work 'MicaSurfaceRunner.cs'
$exe = Join-Path $work 'MicaSurfaceRegression.exe'
# Compile the complete production file verbatim. Doubles model dispatch/DP/tree
# behavior; they do not exercise Windows composition, GPU pixels or native styles.
$driver = @"
using System;
using System.Collections.Generic;
using CX_RAI.Models;
using CX_RAI.Services;
using MicaSurfaceHarness;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

internal static class MicaSurfaceRunner
{
    private static int assertions;
    private static int failures;
    private static int cases;
    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private static SolidColorBrush Solid(byte gray)
    {
        return new SolidColorBrush(Color.FromArgb(255, gray, gray, gray));
    }
    private static void Run(string name, Action test)
    {
        cases++;
        try { test(); Console.WriteLine("PASS: " + name); }
        catch (Exception error) { failures++; Console.Error.WriteLine("FAIL: " + name + " | " + error); }
    }
    private sealed class Fixture : IDisposable
    {
        internal readonly Frame Root = new Frame { ActualTheme = ElementTheme.Dark, Background = Solid(32) };
        internal readonly Page Page = new Page { ActualTheme = ElementTheme.Dark, Background = Solid(32) };
        internal readonly Frame Inner = new Frame { ActualTheme = ElementTheme.Dark };
        internal readonly Page Nested = new Page { ActualTheme = ElementTheme.Dark, Background = Solid(32) };
        internal readonly Border Header = new Border { ActualTheme = ElementTheme.Dark, Tag = "PageHeaderSurface", Background = Solid(32) };
        internal readonly Button Button = new Button { ActualTheme = ElementTheme.Dark, StyleBackground = Solid(48) };
        internal readonly Border Reply = new Border { ActualTheme = ElementTheme.Dark, Background = Solid(48) };
        internal readonly Window Window = new Window();
        internal readonly Brush InitialRootBackground;
        internal Fixture()
        {
            UiStyleService.IsMdl2 = false;
            InitialRootBackground = Root.Background;
            ServerConfig.Windows11VisualEffectsEnabled = true;
            ServerConfig.Windows11MicaEffectEnabled = true;
            ServerConfig.Windows11MicaOpacityMode = "medium";
            DeviceCompatibilityService.UseDesktopWinUi = true;
            DeviceCompatibilityService.WindowsBuildNumber = 22631;
            BackgroundPersonalizationService.Reset();
            Window.Current = Window;
            Window.Content = Root;
            Root.Content = Page;
            Inner.Content = Nested;
            TestTree.AddChild(Root, Page);
            TestTree.AddChild(Page, Inner);
            TestTree.AddChild(Inner, Nested);
            TestTree.AddChild(Page, Header);
            TestTree.AddChild(Page, Button);
            TestTree.AddChild(Page, Reply);
            BackgroundPersonalizationService.RootPage = Page;
            Windows11VisualStyleService.InitializeWindow(Root);
        }
        internal void RefreshAndDrain()
        {
            Window.Current = Window;
            Windows11VisualStyleService.Refresh();
            Window.Dispatcher.Drain();
        }
        public void Dispose()
        {
            Window.RaiseClosed();
            Window.Dispatcher.Drain();
            if (ReferenceEquals(Window.Current, Window)) Window.Current = null;
            BackgroundPersonalizationService.Reset();
        }
    }
    private static int HostBackdropCount(DependencyObject node)
    {
        int count = 0;
        var element = node as FrameworkElement;
        if (element != null)
        {
            var acrylic = element.Background as AcrylicBrush;
            if (acrylic != null && acrylic.IsHostBackdrop) count++;
            foreach (var child in element.VisualChildren) count += HostBackdropCount(child);
        }
        return count;
    }
    private static void CompactMenus()
    {
        using (var f = new Fixture())
        {
            var content = new Border { Tag = "CompactMenuSurface", Background = Solid(32), BorderThickness = new Thickness(1) };
            var presenter = new FlyoutPresenter { Content = content, Background = Solid(48), BorderThickness = new Thickness(2), Padding = new Thickness(12) };
            var templateRoot = new Border { Background = Solid(48), BorderThickness = new Thickness(2) };
            TestTree.AddChild(presenter, templateRoot);
            TestTree.AddChild(templateRoot, content);
            f.Window.OpenPopups.Add(new Windows.UI.Xaml.Controls.Primitives.Popup { Child = presenter });
            Counters.Reset();
            Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
            Assert(Counters.PopupQueries == 0, "Styling compact popup content recursively enumerated open menus");
            Assert(presenter.Tag as string == "CompactMenuPresenter", "Compact content was not recognized by ordinary popup styling");
            Assert(((SolidColorBrush)presenter.Background).Color.A == 0 && presenter.BorderThickness.Left == 0 && presenter.Padding.Left == 0,
                "Compact presenter adds another background, border or padding");
            Assert(((SolidColorBrush)templateRoot.Background).Color.A == 0 && templateRoot.BorderThickness.Left == 0,
                "Compact native template adds a second surface");
            templateRoot.BorderThickness = new Thickness(2);
            Assert(templateRoot.BorderThickness.Left == 0, "Native popup visual state restored an extra border");
            Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
            Assert(content.BorderThickness.Left == 1 && ((SolidColorBrush)content.Background).Color.A == 255,
                "Compact content lost its single themed surface");
        }
    }
    private static void MarkdownCards()
    {
        using (var f = new Fixture())
        {
            var codeBackground = Solid(30);
            var header = new Grid();
            var panel = new Grid();
            panel.Children.Add(header);
            var code = new Border { Tag = "MarkdownCodeSurface", Background = codeBackground, BorderThickness = new Thickness(1), Child = panel };
            Windows11VisualStyleService.StyleMarkdownCard(code);
            Assert(code.CornerRadius.TopLeft == 10 && header.CornerRadius.TopLeft == 9 && header.CornerRadius.BottomLeft == 0,
                "Code card/header did not share rounded top corners");
            Assert(ReferenceEquals(code.Background, codeBackground) && code.BorderThickness.Left == 1,
                "Code boundary lost its independent contrasting surface");
            ServerConfig.Windows11VisualEffectsEnabled = false;
            Windows11VisualStyleService.StyleMarkdownCard(code);
            Assert(code.CornerRadius.TopLeft == 10 && header.CornerRadius.TopLeft == 9,
                "Legacy preference changed the frozen Current card geometry before restart");
            Assert(ReferenceEquals(code.Background, codeBackground) && code.BorderThickness.Left == 1,
                "Legacy preference changed the Current code contrast or outline");
        }
    }
    private static void NativeMarkdownCards()
    {
        using (var f = new Fixture())
        {
            UiStyleService.IsMdl2 = true;
            var darkTheme = Solid(30);
            var nativeOutline = Solid(100);
            var header = new Grid();
            var panel = new Grid();
            panel.Children.Add(header);
            var code = new Border { Tag = "MarkdownCodeSurface", StyleBackground = darkTheme,
                BorderBrush = nativeOutline, BorderThickness = new Thickness(1), Child = panel };
            Windows11VisualStyleService.StyleMarkdownCard(code);
            Assert(code.CornerRadius.TopLeft == 0 && header.CornerRadius.TopLeft == 0,
                "MDL2 code and header must retain their native square geometry");
            Assert(ReferenceEquals(code.Background, darkTheme) && !code.LocalBackground &&
                ReferenceEquals(code.BorderBrush, nativeOutline) && code.BorderThickness.Left == 1,
                "MDL2 Markdown styling replaced the native theme surface or outline");
            var lightTheme = Solid(240);
            code.StyleBackground = lightTheme;
            Windows11VisualStyleService.StyleMarkdownCard(code);
            Assert(ReferenceEquals(code.Background, lightTheme) && !code.LocalBackground,
                "MDL2 Markdown background no longer follows its ThemeResource setter");
            code.CornerRadius = new CornerRadius(3);
            header.CornerRadius = new CornerRadius(2);
            Windows11VisualStyleService.StyleMarkdownCard(code);
            Assert(code.CornerRadius.TopLeft == 3 && header.CornerRadius.TopLeft == 2,
                "MDL2 direct Markdown styling bypassed its early return and wrote geometry");
        }
    }
    private static void RootOwnership()
    {
        using (var f = new Fixture())
        {
            Assert(f.Root.Background is AcrylicBrush, "InitializeWindow did not install Acrylic on Window.Current.Content Frame");
            Windows11VisualStyleService.StyleAssistantReplyBubble(f.Reply);
            f.RefreshAndDrain();
            Assert(Windows11VisualStyleService.OwnsWindowBackground, "Service did not report root ownership");
            Assert(HostBackdropCount(f.Root) == 1, "Ordinary tree must contain exactly one HostBackdrop surface");
            Assert(((SolidColorBrush)f.Page.Background).Color.A == 0 && ((SolidColorBrush)f.Nested.Background).Color.A == 0,
                "Cached/nested pages must reveal root material");
            Assert(f.Button.Background is SolidColorBrush && f.Reply.Background is SolidColorBrush,
                "Controls/replies must use tint layers without independent backdrops");
        }
    }
    private static void FloatingSidebarUnderlay()
    {
        using (var f = new Fixture())
        {
            var floating = new Grid { ActualTheme = ElementTheme.Dark, Tag = "PageHeaderSurface", Background = Solid(32) };
            var image = new Border();
            var underlay = new Border { ActualTheme = ElementTheme.Dark, Tag = "SidebarOverlaySurface", Background = Solid(32), Child = image };
            TestTree.AddChild(f.Page, floating);
            TestTree.AddChild(floating, underlay);
            TestTree.AddChild(underlay, image);
            foreach (bool mica in new[] { true, false })
            foreach (bool custom in new[] { false, true })
            {
                ServerConfig.Windows11MicaEffectEnabled = mica;
                BackgroundPersonalizationService.CustomActive = custom;
                BackgroundPersonalizationService.CustomBrush = custom ? new ImageBrush() : null;
                BackgroundPersonalizationService.HeaderShouldShow = custom;
                f.RefreshAndDrain();
                Windows11VisualStyleService.RefreshElement(floating);
                if (custom)
                {
                    Assert(underlay.Background is SolidColorBrush && ((SolidColorBrush)underlay.Background).Color.A == 255 && ReferenceEquals(image.Background, BackgroundPersonalizationService.CustomBrush),
                        "Floating custom image needs its own opaque brightness base");
                }
                else if (mica)
                {
                    Assert(underlay.Background is AcrylicBrush && ReferenceEquals(underlay.Background, MaterialEffectService.CreateSidebarBrush(ElementTheme.Dark, 1 - ServerConfig.GetSidebarAcrylicTransparency())) && !ReferenceEquals(underlay.Background, f.Root.Background),
                        "Floating sidebar did not retain its independent cached host material");
                    Assert(((SolidColorBrush)image.Background).Color.A == 0, "Previous image obscures the restored material");
                }
                else
                {
                    Assert(underlay.Background is SolidColorBrush && ((SolidColorBrush)underlay.Background).Color.A == 255,
                        "Effects-off drawer must remain opaque");
                }
            }
            ServerConfig.Windows11MicaEffectEnabled = true;
            BackgroundPersonalizationService.CustomActive = false;
            BackgroundPersonalizationService.HeaderShouldShow = false;
            underlay.Visibility = Visibility.Collapsed;
            f.RefreshAndDrain();
            Assert(HostBackdropCount(f.Root) == 1, "Hidden drawer allocated another active host backdrop");
            underlay.Visibility = Visibility.Visible;
            Windows11VisualStyleService.RefreshElement(floating);
            Assert(underlay.Background is AcrylicBrush, "Reopened drawer kept its opaque fallback");
            var cached = underlay.Background;
            for (int i = 0; i < 100; i++) Windows11VisualStyleService.RefreshElement(floating);
            Assert(ReferenceEquals(cached, underlay.Background), "Reopening allocated/replaced unchanged drawer material");
            var accessibility = Windows.UI.ViewManagement.AccessibilitySettings.Instances[Windows.UI.ViewManagement.AccessibilitySettings.Instances.Count - 1];
            accessibility.HighContrast = true;
            accessibility.RaiseHighContrastChanged();
            f.RefreshAndDrain();
            Assert(underlay.Background is SolidColorBrush && ((SolidColorBrush)underlay.Background).Color.A == 255,
                "High contrast must not keep acrylic on the drawer");
        }
    }
    private static void RefreshCoalescing()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain(); // Warm the full tree before measuring repeated requests.
            Brush original = f.Root.Background;
            int assignments = f.Root.BackgroundAssignments;
            Counters.Reset();
            for (int i = 0; i < 1000; i++) Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 1, "1000 Refresh calls must queue exactly one callback");
            Assert(Counters.VisualTreeQueries == 0, "Refresh scanned synchronously before dispatcher drain");
            f.Window.Dispatcher.Drain();
            Assert(f.Window.Dispatcher.PendingCount == 0, "Refresh queued a repaint loop");
            Assert(ReferenceEquals(original, f.Root.Background), "Repeated refresh replaced the cached root brush");
            Assert(f.Root.BackgroundAssignments == assignments, "Unchanged root was reassigned");
            Assert(Counters.VisualTreeQueries > 0, "Drain did not execute the production visual tree pass");
            Assert(Counters.VisualTreeQueries <= 12, "Coalesced refresh scanned the small tree multiple times");
            Console.WriteLine("METRIC: refreshRequests=1000 callbacks=1 visualTreeQueries=" + Counters.VisualTreeQueries + " rootAssignments=0");
        }
    }
    private static void CustomBlackOwnership()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            var black = new SolidColorBrush(Colors.Black);
            BackgroundPersonalizationService.CustomActive = true;
            BackgroundPersonalizationService.CustomBrush = new ImageBrush();
            f.Root.Background = black; // Simulate newer brightness base owned by the image service.
            int assignments = f.Root.BackgroundAssignments;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(black, f.Root.Background), "Removing material overwrote the newer black image base");
            Assert(f.Root.BackgroundAssignments == assignments, "Custom root was needlessly reassigned");
            Assert(!Windows11VisualStyleService.OwnsWindowBackground, "Material kept ownership while custom background active");
            Assert(ReferenceEquals(f.Page.Background, BackgroundPersonalizationService.CustomBrush), "Root page did not receive the image");
            f.RefreshAndDrain();
            Assert(ReferenceEquals(black, f.Root.Background), "Repeated custom refresh overwrote black");
        }
    }
    private static void CloseWithPendingRefresh()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 1, "Missing pending callback before close");
            Brush brush = f.Root.Background;
            f.Window.RaiseClosed();
            Counters.Reset();
            f.Window.Dispatcher.Drain();
            Assert(Counters.VisualTreeQueries == 0 && Counters.PopupQueries == 0, "Closed window's pending callback scanned UI");
            Assert(Counters.BrushAssignments == 0 && ReferenceEquals(brush, f.Root.Background), "Closed callback changed material");
            Assert(f.Window.Dispatcher.PendingCount == 0, "Closed callback queued more work");
        }
    }
    private static void StyleOwnedRestoration()
    {
        using (var f = new Fixture())
        {
            var control = f.Button;
            var oldForeground = Solid(220);
            var oldBorder = Solid(90);
            control.SetStyleValue(Control.ForegroundProperty, oldForeground);
            control.SetStyleValue(Control.BorderBrushProperty, oldBorder);
            control.CornerRadius = new CornerRadius(3);
            f.RefreshAndDrain();
            Assert(control.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue,
                "Material did not apply a local tint override");
            var newBackground = Solid(240);
            var newForeground = Solid(20);
            var newBorder = Solid(120);
            control.StyleBackground = newBackground;
            control.SetStyleValue(Control.ForegroundProperty, newForeground);
            control.SetStyleValue(Control.BorderBrushProperty, newBorder);
            ServerConfig.Windows11VisualEffectsEnabled = false;
            ServerConfig.Windows11MicaEffectEnabled = false;
            f.RefreshAndDrain();
            Assert(control.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue &&
                control.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue &&
                control.ReadLocalValue(Control.BorderBrushProperty) == DependencyProperty.UnsetValue,
                "Style-owned brushes were frozen as local values instead of ClearValue");
            Assert(ReferenceEquals(control.Background, newBackground) && ReferenceEquals(control.Foreground, newForeground) &&
                ReferenceEquals(control.BorderBrush, newBorder), "Disable restored stale style/theme brushes");
            Assert(control.CornerRadius.TopLeft == 8 && control.BorderThickness.Left == 0,
                "The retired visual-effect preference changed the frozen Current geometry");
            var laterBackground = Solid(15);
            control.StyleBackground = laterBackground;
            Assert(ReferenceEquals(control.Background, laterBackground), "Native style no longer responds after cleanup");
        }
    }
    private static void ExplicitLocalRestoration()
    {
        using (var f = new Fixture())
        {
            var background = Solid(65);
            var foreground = Solid(215);
            var border = Solid(95);
            f.Button.Background = background;
            f.Button.Foreground = foreground;
            f.Button.BorderBrush = border;
            f.Button.BorderThickness = new Thickness(2);
            var explicitNull = new TextBox { Background = null, Foreground = null, BorderBrush = null };
            TestTree.AddChild(f.Page, explicitNull);
            f.RefreshAndDrain();
            Assert(!ReferenceEquals(f.Button.Background, background), "Local fixture never received material");
            ServerConfig.Windows11VisualEffectsEnabled = false;
            ServerConfig.Windows11MicaEffectEnabled = false;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(f.Button.ReadLocalValue(Control.BackgroundProperty), background) &&
                ReferenceEquals(f.Button.ReadLocalValue(Control.ForegroundProperty), foreground) &&
                ReferenceEquals(f.Button.ReadLocalValue(Control.BorderBrushProperty), border),
                "Explicit local brushes were not restored exactly");
            Assert(f.Button.BorderThickness.Left == 0, "Rounded buttons must stay borderless when Win11 effects are off");
            Assert(explicitNull.ReadLocalValue(Control.BackgroundProperty) == null &&
                explicitNull.ReadLocalValue(Control.ForegroundProperty) == null &&
                explicitNull.ReadLocalValue(Control.BorderBrushProperty) == null,
                "Explicit null was confused with UnsetValue");
        }
    }
    private static void TemplateCacheAndCleanup()
    {
        using (var f = new Fixture())
        {
            var borderBrush = Solid(99);
            var first = new Border { CornerRadius = new CornerRadius(2), BorderBrush = borderBrush };
            f.Button.Template = new ControlTemplate();
            TestTree.AddChild(f.Button, first);
            f.RefreshAndDrain();
            Assert(first.CornerRadius.TopLeft == 8 && first.BorderThickness.Left == 0, "Template surface never received borderless material geometry");
            Assert(f.Button.ApplyTemplateCalls == 0, "Visual refresh forced native template creation");
            f.RefreshAndDrain();
            Assert(f.Button.ApplyTemplateCalls == 0, "Repeated visual refresh forced native template creation");
            f.Button.VisualChildren.Clear();
            var secondBrush = Solid(80);
            var second = new Border { CornerRadius = new CornerRadius(4), BorderBrush = secondBrush };
            TestTree.AddChild(f.Button, second);
            f.Button.Template = new ControlTemplate();
            f.RefreshAndDrain();
            Assert(f.Button.ApplyTemplateCalls == 0 && second.CornerRadius.TopLeft == 8,
                "Template replacement failed to invalidate cached root");
            f.Button.VisualChildren.Clear();
            var third = new Border { CornerRadius = new CornerRadius(6) };
            TestTree.AddChild(f.Button, third);
            f.Button.RaiseLoaded();
            Assert(f.Button.ApplyTemplateCalls == 0 && third.CornerRadius.TopLeft == 8,
                "Loaded did not rediscover the native template without forcing layout");
            ServerConfig.Windows11VisualEffectsEnabled = false;
            f.RefreshAndDrain();
            Assert(third.CornerRadius.TopLeft == 8 && third.BorderThickness.Left == 0,
                "The retired visual-effect preference changed the frozen Current template geometry");
        }
    }

    private static void HiddenAndUnrealizedControlsDeferTemplateWork()
    {
        using (var f = new Fixture())
        {
            var hiddenRoot = new Grid { Visibility = Visibility.Collapsed };
            var hiddenButton = new Button { BorderThickness = new Thickness(2) };
            var hiddenSurface = new Border { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(2) };
            hiddenButton.Template = new ControlTemplate();
            var unloadedInput = new TextBox { BorderThickness = new Thickness(2) };
            var unloadedSurface = new Border { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(2) };
            unloadedInput.Template = new ControlTemplate();
            TestTree.AddChild(hiddenRoot, hiddenButton);
            TestTree.AddChild(hiddenButton, hiddenSurface);
            TestTree.AddChild(f.Page, hiddenRoot);
            TestTree.AddChild(f.Page, unloadedInput);

            f.RefreshAndDrain();
            Assert(hiddenButton.ApplyTemplateCalls == 0 && hiddenSurface.CornerRadius.TopLeft == 3 &&
                hiddenSurface.BorderThickness.Left == 2 && hiddenButton.BorderThickness.Left == 2,
                "Collapsed subtree forced native control template work");
            Assert(unloadedInput.ApplyTemplateCalls == 0 && unloadedSurface.CornerRadius.TopLeft == 3 &&
                unloadedSurface.BorderThickness.Left == 2,
                "Unrealized control forced native control template work");

            hiddenRoot.Visibility = Visibility.Visible;
            f.RefreshAndDrain();
            Assert(hiddenButton.ApplyTemplateCalls == 0 && hiddenSurface.CornerRadius.TopLeft == 8 &&
                hiddenSurface.BorderThickness.Left == 0,
                "Visible loaded control did not receive normal template styling");

            TestTree.AddChild(unloadedInput, unloadedSurface);
            unloadedInput.RaiseLoaded();
            Assert(unloadedInput.ApplyTemplateCalls == 0 && unloadedSurface.CornerRadius.TopLeft == 8 &&
                unloadedSurface.BorderThickness.Left == 0,
                "Loaded event did not retry deferred template styling");
        }
    }

    private static void ThinControlOutlines()
    {
        using (var f = new Fixture())
        {
            var input = new TextBox { Background = Solid(45), BorderThickness = new Thickness(2) };
            var combo = new ComboBox { Background = Solid(45), BorderThickness = new Thickness(3) };
            var icon = new Button { Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
            var inputBorder = new Border { BorderThickness = new Thickness(2), BorderBrush = Solid(90) };
            TestTree.AddChild(f.Page, input);
            TestTree.AddChild(f.Page, combo);
            TestTree.AddChild(f.Page, icon);
            TestTree.AddChild(input, inputBorder);
            foreach (bool mica in new[] { true, false })
            {
                ServerConfig.Windows11MicaEffectEnabled = mica;
                f.RefreshAndDrain();
                Assert(input.BorderThickness.Left == 0 && input.BorderThickness.Bottom == 0 && combo.BorderThickness.Left == 0,
                    "Rounded inputs must be borderless independently of Mica");
                Assert(inputBorder.BorderThickness.Left == 0 && inputBorder.BorderThickness.Bottom == 0,
                    "Native template retained an input outline");
                input.BorderThickness = new Thickness(2);
                inputBorder.BorderThickness = new Thickness(3);
                Assert(input.BorderThickness.Left == 0 && inputBorder.BorderThickness.Left == 0,
                    "Hover/focus visual states restored an outline");
                Assert(icon.BorderThickness.Left == 0, "Borderless icon/menu buttons gained an outline");
            }
            ServerConfig.Windows11VisualEffectsEnabled = false;
            f.RefreshAndDrain();
            Assert(input.BorderThickness.Left == 0 && combo.BorderThickness.Left == 0 && inputBorder.BorderThickness.Left == 0,
                "Disabling Win11 effects must not restore rectangular outlines");
            var accessibility = Windows.UI.ViewManagement.AccessibilitySettings.Instances[Windows.UI.ViewManagement.AccessibilitySettings.Instances.Count - 1];
            accessibility.HighContrast = true;
            f.RefreshAndDrain();
            Assert(input.BorderThickness.Left == 2 && combo.BorderThickness.Left == 3,
                "High contrast must restore native accessible input geometry");
        }
    }
    private static void HighContrastAndTheme()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            Brush material = f.Root.Background;
            var accessibility = Windows.UI.ViewManagement.AccessibilitySettings.Instances[
                Windows.UI.ViewManagement.AccessibilitySettings.Instances.Count - 1];
            var system = new SolidColorBrush(Color.FromArgb(255, 10, 200, 20));
            BackgroundPersonalizationService.ThemePageBrush = system;
            accessibility.HighContrast = true;
            accessibility.RaiseHighContrastChanged();
            Assert(f.Window.Dispatcher.PendingCount == 1, "High contrast notification did not dispatch refresh");
            f.Window.Dispatcher.Drain();
            Assert(!Windows11VisualStyleService.OwnsWindowBackground && HostBackdropCount(f.Root) == 0,
                "High contrast left an Acrylic surface active");
            Assert(ReferenceEquals(f.Page.Background, system) && ReferenceEquals(f.Header.Background, system),
                "High contrast did not use the supplied system palette brush");
            accessibility.HighContrast = false;
            accessibility.RaiseHighContrastChanged();
            f.Window.Dispatcher.Drain();
            Assert(ReferenceEquals(material, f.Root.Background), "Leaving high contrast recreated the cached root brush");
            f.Root.ActualTheme = f.Page.ActualTheme = f.Header.ActualTheme = ElementTheme.Light;
            f.Page.RaiseActualThemeChanged();
            f.Window.Dispatcher.Drain();
            var light = f.Root.Background as AcrylicBrush;
            Assert(light != null && light.TintColor.R == 243 && !ReferenceEquals(material, light),
                "Light view reused stale dark tint");
            ServerConfig.Windows11MicaEffectEnabled = false;
            f.RefreshAndDrain();
            Assert(((SolidColorBrush)f.Page.Background).Color.R == 243 && ((SolidColorBrush)f.Header.Background).Color.R == 243,
                "Disabled material restored stale dark/transparent page or header");
        }
    }
    private static void DispatchFailureRecovery()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            f.Window.Dispatcher.ThrowOnDispatch = true;
            Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 0, "Failed dispatch queued work");
            f.Window.Dispatcher.ThrowOnDispatch = false;
            Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 1, "Failed dispatch left RefreshScheduled stuck");
            VisualTreeHelper.ThrowOnNextQuery = true;
            f.Window.Dispatcher.Drain();
            Assert(!VisualTreeHelper.ThrowOnNextQuery && f.Window.Dispatcher.PendingCount == 0,
                "Callback exception was not consumed or caused a retry loop");
            // A thrown tree pass must release its per-pass configuration snapshot.
            ServerConfig.Windows11MicaEffectEnabled = false;
            Counters.Reset();
            f.RefreshAndDrain();
            Assert(Counters.VisualTreeQueries > 1 && !(f.Root.Background is AcrylicBrush),
                "Transient callback failure prevented a later pass or leaked material settings");
        }
    }
    private static void CloseCleansSubscriptionsAndTimer()
    {
        using (var f = new Fixture())
        {
            var accessibility = Windows.UI.ViewManagement.AccessibilitySettings.Instances[
                Windows.UI.ViewManagement.AccessibilitySettings.Instances.Count - 1];
            var menu = new MenuFlyout();
            var submenu = new MenuFlyoutSubItem();
            menu.Items.Add(submenu);
            Windows11VisualStyleService.StyleMenuFlyout(menu);
            int timerCount = DispatcherTimer.Instances.Count;
            for (int i = 0; i < 100; i++) submenu.RaisePointerEntered();
            Assert(DispatcherTimer.Instances.Count == timerCount + 1, "Submenu allocated a timer per hover");
            var timer = DispatcherTimer.Instances[DispatcherTimer.Instances.Count - 1];
            Assert(timer.Running && accessibility.HandlerCount == 1 && f.Window.ActivatedHandlerCount == 1,
                "Fixture did not subscribe/activate timer");
            f.Window.RaiseClosed();
            Assert(!timer.Running && accessibility.HandlerCount == 0 && f.Window.ActivatedHandlerCount == 0 &&
                f.Window.ClosedHandlerCount == 0, "Close failed to remove window/accessibility handlers or stop timer");
            Counters.Reset();
            accessibility.RaiseHighContrastChanged();
            f.Window.RaiseActivated(Windows.UI.Core.CoreWindowActivationState.CodeActivated);
            timer.RaiseTick(); // Even an already-dispatched timer tick must obey Closed.
            int closedTimerCount = DispatcherTimer.Instances.Count;
            submenu.RaisePointerEntered();
            Assert(DispatcherTimer.Instances.Count == closedTimerCount, "Late hover recreated closed-view timer");
            Assert(f.Window.Dispatcher.PendingCount == 0 && Counters.PopupQueries == 0,
                "Detached accessibility/activation/timer work touched a closed window");
        }
    }
    private static void RootReplacement()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            var original = Solid(77);
            var replacement = new Frame { Background = original };
            f.Window.Content = replacement;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(f.Root.Background, f.InitialRootBackground), "Detached old root retained its host backdrop");
            Assert(replacement.Background is AcrylicBrush, "Replacement root did not own material");
            ServerConfig.Windows11MicaEffectEnabled = false;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(replacement.Background, original), "Replacement root restored the old root background");
            var newerBase = Solid(42);
            ServerConfig.Windows11MicaEffectEnabled = true;
            f.RefreshAndDrain();
            replacement.Background = newerBase;
            f.Window.Content = f.Root;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(replacement.Background, newerBase), "Root switch overwrote another owner's newer background");
        }
    }
    private static void LateClosedRefresh()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            f.Window.RaiseClosed();
            Counters.Reset();
            Windows11VisualStyleService.Refresh();
            Windows11VisualStyleService.InitializeWindow(f.Root);
            f.Window.Dispatcher.Drain();
            Assert(f.Window.ClosedHandlerCount == 0 && f.Window.ActivatedHandlerCount == 0,
                "Late initialization resurrected closed-window subscriptions");
            Assert(Counters.VisualTreeQueries == 0 && f.Window.Dispatcher.PendingCount == 0,
                "Late refresh scanned a closed window");
        }
    }
    private static void AsyncDispatchRecovery()
    {
        using (var f = new Fixture())
        {
            f.RefreshAndDrain();
            f.Window.Dispatcher.RejectDispatch = true;
            Windows11VisualStyleService.Refresh();
            f.Window.Dispatcher.RejectDispatch = false;
            Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 1, "Dispatcher rejection stuck refresh guard");
            f.Window.Dispatcher.Drain();
            f.Window.Dispatcher.FaultAsync = true;
            Windows11VisualStyleService.Refresh();
            f.Window.Dispatcher.FaultAsync = false;
            Windows11VisualStyleService.Refresh();
            Assert(f.Window.Dispatcher.PendingCount == 1, "Async dispatcher failure stuck refresh guard");
            f.Window.Dispatcher.Drain();
        }
    }
    private static void SettingsIconReuse()
    {
        using (var f = new Fixture())
        {
            var icon = new FontIcon { Tag = "memory", ActualTheme = ElementTheme.Light };
            TestTree.AddChild(f.Page, icon);
            f.RefreshAndDrain();
            var brush = icon.Foreground;
            Counters.Reset();
            for (int i = 0; i < 1000; i++) Windows11VisualStyleService.Refresh();
            f.Window.Dispatcher.Drain();
            Assert(ReferenceEquals(brush, icon.Foreground) && Counters.SolidBrushCreations == 0,
                "Unchanged settings icon allocated/replaced its brush");
            icon.ActualTheme = ElementTheme.Dark;
            f.RefreshAndDrain();
            Assert(!ReferenceEquals(brush, icon.Foreground), "Icon cache ignored actual view theme");
            icon.ActualTheme = ElementTheme.Light;
            f.RefreshAndDrain();
            Assert(ReferenceEquals(brush, icon.Foreground), "Icon theme round-trip did not reuse view brush");
        }
    }
    private static void StaMaterialOwnership()
    {
        var brushes = new Brush[2];
        for (int i = 0; i < 2; i++)
        {
            int index = i;
            Exception failure = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var f = new Fixture())
                    {
                        var icon = new FontIcon { Tag = "memory", ActualTheme = ElementTheme.Light };
                        TestTree.AddChild(f.Page, icon);
                        f.RefreshAndDrain();
                        Assert(System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA,
                            "View test is not STA");
                        Assert(f.Root.Background.OwnerThreadId == System.Threading.Thread.CurrentThread.ManagedThreadId &&
                            icon.Foreground.OwnerThreadId == System.Threading.Thread.CurrentThread.ManagedThreadId,
                            "Material brush crossed view threads");
                        brushes[index] = icon.Foreground;
                    }
                }
                catch (Exception error) { failure = error; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert(thread.Join(6000), "STA material view timed out");
            if (failure != null) throw failure;
        }
        Assert(!ReferenceEquals(brushes[0], brushes[1]), "Different STA views shared an icon brush");
    }
    public static int Main(string[] args)
    {
        Run("root owns the sole ordinary Acrylic surface", RootOwnership);
        Run("Markdown cards round their header without weakening code contrast", MarkdownCards);
        Run("MDL2 Markdown keeps native theme, outline and geometry ownership", NativeMarkdownCards);
        Run("floating sidebar follows cached material, image, contrast and reopen state", FloatingSidebarUnderlay);
        Run("1000 Refresh calls coalesce and preserve brush identity", RefreshCoalescing);
        Run("custom background preserves the newer black root", CustomBlackOwnership);
        Run("close prevents pending refresh from scanning", CloseWithPendingRefresh);
        if (args.Length == 0 || args[0] != "--core-only")
        {
            Run("style-owned brushes are cleared and track current styles", StyleOwnedRestoration);
            Run("explicit local and null values are restored", ExplicitLocalRestoration);
            Run("template cache invalidates and material geometry cleans up", TemplateCacheAndCleanup);
            Run("collapsed and unrealized controls never force template work", HiddenAndUnrealizedControlsDeferTemplateWork);
            Run("rounded controls stay borderless across Mica/native visual states; high contrast restores native geometry", ThinControlOutlines);
            Run("compact popups own exactly one content surface and outline", CompactMenus);
            Run("high contrast and theme changes use current palette", HighContrastAndTheme);
            Run("dispatcher and callback failures allow the next real refresh", DispatchFailureRecovery);
            Run("rejected/asynchronously failed dispatch releases refresh guard", AsyncDispatchRecovery);
            Run("late refresh cannot resurrect a closed window", LateClosedRefresh);
            Run("root replacement releases only the material it owns", RootReplacement);
            Run("settings icons reuse brushes across refresh and theme round-trips", SettingsIconReuse);
            Run("material caches stay on their owning STA view", StaMaterialOwnership);
            Run("close detaches subscriptions and stops the shared submenu timer", CloseCleansSubscriptionsAndTimer);
        }
        Console.WriteLine("RESULT: " + (cases - failures) + "/" + cases + " cases passed; assertions=" + assertions + "; failures=" + failures);
        Console.WriteLine("LIMIT: deterministic doubles, no native UWP compositor or installed-client acceptance");
        return failures == 0 ? 0 : 1;
    }
}
"@
[IO.File]::WriteAllText($driverPath, $driver, [Text.UTF8Encoding]::new($false))
$hash = (Get-FileHash -LiteralPath $service -Algorithm SHA256).Hash
Write-Output "Production service: $service"
Write-Output "Production SHA256: $hash"
Write-Output "Artifacts: $work"
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$exe" $doubles $service $themeResolver $driverPath
if ($LASTEXITCODE -ne 0) { throw "Roslyn compilation failed; inspect $work" }
$runArguments = @()
if ($CoreOnly) { $runArguments = @('--core-only') }
& $exe @runArguments
if ($LASTEXITCODE -ne 0) { throw "Material runtime regression failed; inspect $work" }
if ((Get-FileHash -LiteralPath $service -Algorithm SHA256).Hash -ne $hash) { throw 'Production source changed during regression' }
# Optional negative controls affect temporary copies only, never production.
# Each deliberately broken policy must fail its intended behavioral assertion.
if ($VerifySensitivity) {
    $productionText = [IO.File]::ReadAllText($service)
    $mutations = @(
        @{
            Name = 'opaque-drawer-with-mica'
            From = '            BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface);' + [Environment]::NewLine + '        }'
            To = '            SetHeaderBackground(surface, GetThemePageBrush(surface.ActualTheme));' + [Environment]::NewLine + '        }'
            Expected = 'Floating sidebar did not retain its independent cached host material'
        },
        @{
            Name = 'transparent-drawer'
            From = '            BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface);' + [Environment]::NewLine + '        }'
            To = '            SetHeaderBackground(surface, GetTransparentBrush());' + [Environment]::NewLine + '        }'
            Expected = 'Floating sidebar did not retain its independent cached host material'
        },
        @{
            Name = 'no-custom-drawer-base'
            From = '                BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface);' + [Environment]::NewLine + '                return;'
            To = '                return;'
            Expected = 'Floating custom image needs its own opaque brightness base'
        },
        @{
            Name = 'extra-page-acrylic'
            From = 'IsMicaEnabled ? GetTransparentBrush() : GetThemePageBrush(ThemeCompatibilityService.GetElementTheme(page))'
            To = 'IsMicaEnabled ? CreatePageAcrylicBrush(page.ActualTheme, GetPageColor(page.ActualTheme)) : GetThemePageBrush(ThemeCompatibilityService.GetElementTheme(page))'
            Expected = 'Ordinary tree must contain exactly one HostBackdrop surface'
        },
        @{
            Name = 'no-refresh-coalescing'
            From = 'if (state.Closed || state.RefreshScheduled) return;'
            To = 'if (state.Closed) return;'
            Expected = '1000 Refresh calls must queue exactly one callback'
        },
        @{
            Name = 'overwrite-custom-black'
            From = 'if (ReferenceEquals(frame.Background, state.AppliedRootBackground))'
            To = 'if (true)'
            Expected = 'Removing material overwrote the newer black image base'
        },
        @{
            Name = 'scan-after-close'
            From = 'if (state.Closed || !ReferenceEquals(Window.Current, window)) return;'
            To = 'if (!ReferenceEquals(Window.Current, window)) return;'
            Expected = "Closed window's pending callback scanned UI"
        },
        @{
            Name = 'no-rejected-dispatch-release'
            From = 'if (!accepted) state.RefreshScheduled = false;'
            To = 'if (!accepted) { }'
            Expected = 'Dispatcher rejection stuck refresh guard'
        },
        @{
            Name = 'no-root-lease-release'
            From = 'state.RootFrame.Background = state.OriginalRootBackground;'
            To = '{ }'
            Expected = 'Detached old root retained its host backdrop'
        },
        @{
            Name = 'no-settings-icon-cache'
            From = 'return GetCachedBrush("settings-icon:" + category + ":" + theme, () => CreateSettingsIconBrush(category, theme));'
            To = 'return CreateSettingsIconBrush(category, theme);'
            Expected = 'Unchanged settings icon allocated/replaced its brush'
        },
        @{
            Name = 'scan-collapsed-tree'
            From = 'if (element is FrameworkElement hidden && hidden.Visibility == Visibility.Collapsed)' + [Environment]::NewLine + '                        continue;'
            To = ''
            Expected = 'Collapsed subtree forced native control template work'
        },
        @{
            Name = 'force-template-during-refresh'
            From = 'templateState.Root = FindTemplateSurfaceBorder(control);'
            To = 'control.ApplyTemplate(); templateState.Root = FindTemplateSurfaceBorder(control);'
            Expected = 'Visual refresh forced native template creation'
        }
    )
    foreach ($mutation in $mutations) {
        if (-not $productionText.Contains($mutation.From)) { throw "Mutation anchor missing: $($mutation.Name)" }
        $mutantSource = Join-Path $work ($mutation.Name + '.cs')
        $mutantExe = Join-Path $work ($mutation.Name + '.exe')
        [IO.File]::WriteAllText($mutantSource, $productionText.Replace($mutation.From, $mutation.To), [Text.UTF8Encoding]::new($false))
        & $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$mutantExe" $doubles $mutantSource $themeResolver $driverPath
        if ($LASTEXITCODE -ne 0) { throw "Mutation compilation failed: $($mutation.Name)" }
        $stdout = Join-Path $work ($mutation.Name + '.stdout.log')
        $stderr = Join-Path $work ($mutation.Name + '.stderr.log')
        $process = Start-Process -FilePath $mutantExe -ArgumentList '--all' -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        if (-not $process.WaitForExit(30000)) {
            $process.Kill() # Only this regression executable created above.
            throw "Mutation runner timeout: $($mutation.Name)"
        }
        $process.WaitForExit()
        if ($process.ExitCode -eq 0 -or -not [IO.File]::ReadAllText($stderr).Contains($mutation.Expected)) {
            throw "Mutation was not detected by its intended assertion: $($mutation.Name); inspect $stderr"
        }
        Write-Output "PASS negative control: $($mutation.Name) rejected by its intended behavioral assertion"
    }
}
if ((Get-FileHash -LiteralPath $service -Algorithm SHA256).Hash -ne $hash) { throw 'Production source changed during regression' }
