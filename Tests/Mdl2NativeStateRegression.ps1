[CmdletBinding()]
param([switch]$VerifySensitivity, [string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
if (-not $CompilerPath) {
    $taskVswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    $taskVs = & $taskVswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    if (-not $taskVs) { throw 'Visual Studio MSBuild installation not found' }
    $CompilerPath = Join-Path $taskVs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
$taskWork = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-mdl2-native-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($taskWork)
$taskVisual = Join-Path $taskRoot 'CX RAI/Services/Windows11VisualStyleService.cs'
$taskMaterial = Join-Path $taskRoot 'CX RAI/Services/MaterialEffectService.cs'
$taskResolver = Join-Path $taskRoot 'CX RAI/Services/ThemeCompatibilityService.cs'
$taskDoubles = Join-Path $PSScriptRoot 'MicaSurfaceRuntimeHarness.Doubles.cs'
$taskDriver = @'
using System;
using CX_RAI.Services;
using CX_RAI.Models;
using MicaSurfaceHarness;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace CX_RAI.Services
{
    internal sealed class ForcedBackdropBrush : Brush
    {
        public ForcedBackdropBrush(Color tint, double opacity, bool host, double blur, double dimming, string kind) { }
        internal bool NeedsReconnect => false;
        internal bool UpdateAppearance(double opacity, double blur, double dimming) { return true; }
    }
}
internal static class Mdl2NativeStateRunner
{
    private static int assertions;
    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private static Brush Solid(byte value) { return new SolidColorBrush(Color.FromArgb(255, value, value, value)); }
    private static void NativeState(int build)
    {
        bool legacy = build == 14393;
        ServerConfig.MaterialEffectMode = "system";
        ServerConfig.MaterialKind = null;
        ServerConfig.CustomMaterialAppearance = false;
        UISettings.EffectsEnabled = true;
        UiStyleService.IsMdl2 = true;
        DeviceCompatibilityService.UseDesktopWinUi = true;
        DeviceCompatibilityService.WindowsBuildNumber = build;
        ApiInformation.ActualThemeSupported = !legacy;
        ApiInformation.ActualThemeEventSupported = !legacy;
        ApiInformation.CompositionBrushSupported = !legacy;
        ApiInformation.AcrylicSupported = !legacy;
        BackgroundPersonalizationService.Reset();
        var nativePage = Solid(255);
        var nativeRoot = Solid(252);
        var root = new Frame { RequestedTheme = ElementTheme.Light, StyleBackground = nativeRoot };
        var page = new Page { ActualTheme = ElementTheme.Light, StyleBackground = nativePage };
        root.Content = page;
        TestTree.AddChild(root, page);
        var window = new Window { Content = root };
        Window.Current = window;
        Windows11VisualStyleService.InitializeWindow(root);
        Assert(!Windows11VisualStyleService.IsSupported && !Windows11VisualStyleService.IsEnabled,
            "MDL2 entered the Current visual pipeline");
        Assert(ReferenceEquals(page.Background, nativePage) && !page.LocalBackground,
            "MDL2 native page theme resource was overwritten");
        Assert(ReferenceEquals(root.Background, nativeRoot) && !root.LocalBackground,
            "MDL2 native root theme resource was overwritten");
        foreach (Control control in new Control[] { new Button(), new TextBox(), new PasswordBox(), new ComboBox(),
            new AutoSuggestBox(), new CheckBox(), new ToggleSwitch(), new ListViewItem(), new Windows.UI.Xaml.Controls.Primitives.ToggleButton() })
        {
            var nativeBackground = Solid(240);
            var nativeBorder = Solid(90);
            control.StyleBackground = nativeBackground;
            control.SetStyleValue(Control.BorderBrushProperty, nativeBorder);
            control.SetStyleValue(Control.BorderThicknessProperty, new Thickness(2));
            var template = new Border { BorderThickness = new Thickness(2), BorderBrush = nativeBorder };
            TestTree.AddChild(control, template);
            TestTree.AddChild(page, control);
            Windows11VisualStyleService.StyleRoundedControl(control);
            Windows11VisualStyleService.StyleTextInput(control);
            if (control is CheckBox checkBox) Windows11VisualStyleService.StyleCheckBox(checkBox);
            Windows11VisualStyleService.RefreshElement(control);
            Assert(control.BorderThickness.Left == 2 && template.BorderThickness.Left == 2 && control.CornerRadius.TopLeft == 0,
                "MDL2 native input border or template geometry was overwritten");
            Assert(ReferenceEquals(control.Background, nativeBackground) && !control.LocalBackground &&
                ReferenceEquals(control.BorderBrush, nativeBorder) && control.ReadLocalValue(Control.BorderThicknessProperty) == DependencyProperty.UnsetValue,
                "MDL2 native control resources were replaced by local values");
            control.SetStyleValue(Control.BorderThicknessProperty, new Thickness(3));
            template.BorderThickness = new Thickness(3);
            Assert(control.BorderThickness.Left == 3 && template.BorderThickness.Left == 3 && control.ApplyTemplateCalls == 0,
                "MDL2 native focus state was intercepted or forced template creation");
            Assert(!legacy || control.ActualThemeReadCount == 0, "MDL2 14393 control read an optional theme getter");
        }
        var popupBrush = Solid(250);
        var presenter = new FlyoutPresenter { StyleBackground = popupBrush, BorderThickness = new Thickness(1), Padding = new Thickness(12) };
        var presenterPart = new Border { BorderThickness = new Thickness(1), StyleBackground = popupBrush };
        TestTree.AddChild(presenter, presenterPart);
        Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
        Windows11VisualStyleService.StyleCompactMenuPresenter(presenter);
        Assert((legacy ? presenter.Background is CompatibleTextureBrush && presenter.LocalBackground :
                ReferenceEquals(presenter.Background, popupBrush) && !presenter.LocalBackground) &&
            presenter.BorderThickness.Left == 1 && presenter.Padding.Left == 12 && presenterPart.BorderThickness.Left == 1,
            "MDL2 native popup state was overwritten");
        Assert(presenter.ApplyTemplateCalls == 0 && presenter.Tag == null, "MDL2 native popup was tagged or retemplated");
        var menu = new MenuFlyout();
        var item = new MenuFlyoutItem { StyleBackground = popupBrush, BorderThickness = new Thickness(1) };
        menu.Items.Add(item);
        Windows11VisualStyleService.StyleMenuFlyout(menu);
        menu.RaiseOpened();
        Assert(ReferenceEquals(item.Background, popupBrush) && !item.LocalBackground && item.BorderThickness.Left == 1 && item.CornerRadius.TopLeft == 0,
            "MDL2 native menu item states were overwritten");
        var markdownHeader = new Grid { CornerRadius = new CornerRadius(2) };
        var markdownPanel = new Grid();
        markdownPanel.Children.Add(markdownHeader);
        var markdown = new Border { Tag = "MarkdownCodeSurface", StyleBackground = popupBrush,
            CornerRadius = new CornerRadius(3), Child = markdownPanel };
        Windows11VisualStyleService.StyleMarkdownCard(markdown);
        Assert(markdown.CornerRadius.TopLeft == 3 && markdownHeader.CornerRadius.TopLeft == 2 &&
            ReferenceEquals(markdown.Background, popupBrush) && !markdown.LocalBackground,
            "MDL2 Markdown entered the Current card styling path");
        var bubbleBrush = Solid(225);
        var bubble = new Border { StyleBackground = bubbleBrush, CornerRadius = new CornerRadius(10) };
        Windows11VisualStyleService.StyleUserMessageBubble(bubble);
        TestTree.AddChild(page, bubble);
        Assert(bubble.CornerRadius.TopLeft == 0 && ReferenceEquals(bubble.Background, bubbleBrush) && !bubble.LocalBackground,
            "MDL2 user bubble must only receive square geometry");
        var nextPageBrush = Solid(245);
        var nextPage = new Page { StyleBackground = nextPageBrush };
        root.RaiseNavigated(nextPage);
        var darkThemeBrush = Solid(0);
        page.StyleBackground = darkThemeBrush;
        page.RaiseActualThemeChanged();
        Windows11VisualStyleService.RefreshElement(root);
        Windows11VisualStyleService.Refresh();
        window.Dispatcher.Drain();
        Assert(ReferenceEquals(page.Background, darkThemeBrush) && !page.LocalBackground &&
            ReferenceEquals(nextPage.Background, nextPageBrush) && !nextPage.LocalBackground,
            "MDL2 native theme changes or cached navigation were overwritten");
        Assert(ReferenceEquals(bubble.Background, bubbleBrush) && !bubble.LocalBackground,
            "MDL2 refresh recolored a native user bubble");
        Assert(!legacy || root.ActualThemeReadCount + page.ActualThemeReadCount + presenter.ActualThemeReadCount + bubble.ActualThemeReadCount + nextPage.ActualThemeReadCount == 0,
            "MDL2 14393 path read an optional theme getter");
        if (legacy) Assert(page.ActualThemeHandlerCount == 0, "MDL2 14393 subscribed to an optional theme event");
        ServerConfig.MaterialEffectMode = "on";
        UISettings.EffectsEnabled = false;
        Assert(MaterialEffectService.IsEnabled && MaterialEffectService.CreateMenuBrush(ElementTheme.Dark) is CompatibleTextureBrush,
            "MDL2 explicit On did not retain app-local compatibility material");
        ServerConfig.MaterialEffectMode = "system";
        Assert(!MaterialEffectService.IsEnabled && MaterialEffectService.CreateMenuBrush(ElementTheme.Dark) is SolidColorBrush,
            "MDL2 system mode ignored disabled system transparency");
        ServerConfig.MaterialEffectMode = "on";
        UISettings.EffectsEnabled = true;
        Brush material = MaterialEffectService.CreateMenuBrush(ElementTheme.Dark);
        Assert(!(material is ForcedBackdropBrush), "MDL2 material used forced composition");
        Assert(legacy ? material is CompatibleTextureBrush : material is AcrylicBrush,
            "MDL2 did not use native Acrylic or the old-system compatible texture");
        Assert(!(MaterialEffectService.CreateWindowBrush(ElementTheme.Dark, Color.FromArgb(255,32,32,32), .68) is ForcedBackdropBrush),
            "MDL2 window material used forced composition");
        foreach (var accessibility in AccessibilitySettings.Instances) accessibility.HighContrast = true;
        Assert(!MaterialEffectService.IsEnabled && ReferenceEquals(MaterialEffectService.CreateMenuBrush(ElementTheme.Dark), BackgroundPersonalizationService.ThemePageBrush),
            "MDL2 high contrast did not use the native system palette");
        foreach (var accessibility in AccessibilitySettings.Instances) accessibility.HighContrast = false;
        window.RaiseClosed();
        window.Dispatcher.Drain();
        Window.Current = null;
        Console.WriteLine("PASS: MDL2 native-state build=" + build + "; cumulative assertions=" + assertions);
    }
    private static int Main()
    {
        NativeState(14393);
        NativeState(19041);
        NativeState(22631);
        Console.WriteLine("LIMIT: production visual/material code with native-state doubles; no compositor pixels or installed-device acceptance");
        return 0;
    }
}
'@
$taskDriverPath = Join-Path $taskWork 'Mdl2NativeStateRunner.cs'
[IO.File]::WriteAllText($taskDriverPath, $taskDriver, [Text.UTF8Encoding]::new($false))
function BuildMdl2Runner([string]$VisualSource, [string]$MaterialSource, [string]$Executable) {
    & $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror /define:REAL_MATERIAL_POLICY "/out:$Executable" $taskDoubles $VisualSource $MaterialSource $taskResolver $taskDriverPath
    if ($LASTEXITCODE -ne 0) { throw "MDL2 native-state compilation failed: $taskWork" }
}
$taskExe = Join-Path $taskWork 'Mdl2NativeStateRegression.exe'
BuildMdl2Runner $taskVisual $taskMaterial $taskExe
& $taskExe
if ($LASTEXITCODE -ne 0) { throw "MDL2 native-state runtime failed: $taskWork" }
if ($VerifySensitivity) {
    $taskPageGuard = [regex]::Match([IO.File]::ReadAllText($taskVisual), 'private static void ApplyWindows11Background\(Page page\)\s*\{\s*if \(UiStyleService.IsMdl2\) return;').Value
    if (-not $taskPageGuard) { throw 'MDL2 page ownership guard not found' }
    $taskPopupGuard = [regex]::Match([IO.File]::ReadAllText($taskVisual), 'public static void StyleFlyoutPresenter\(Control presenter\)\s*\{\s*if \(presenter == null\) return;\s*if \(UiStyleService.IsMdl2\)\s*\{\s*ApplyNativePresenterMaterial\(presenter\);\s*return;\s*\}').Value
    if (-not $taskPopupGuard) { throw 'MDL2 native presenter material-only guard not found' }
    $taskMutations = @(
        @{ Name = 'native-page-overwrite'; Source = $taskVisual; From = $taskPageGuard; To = $taskPageGuard.Replace('if (UiStyleService.IsMdl2) return;', ''); Expected = 'MDL2 native page theme resource was overwritten' },
        @{ Name = 'native-popup-overwrite'; Source = $taskVisual; From = $taskPopupGuard; To = $taskPopupGuard.Replace('if (UiStyleService.IsMdl2)', 'if (UiStyleService.IsMdl2 && presenter == null)'); Expected = 'MDL2 native popup state was overwritten' },
        @{ Name = 'markdown-style-overwrite'; Source = $taskVisual; From = 'if (UiStyleService.IsMdl2 || card == null)'; To = 'if (card == null)'; Expected = 'MDL2 Markdown entered the Current card styling path' },
        @{ Name = 'forced-mdl2-composition'; Source = $taskMaterial; From = 'else if (kind == "acrylic")'; To = 'else if (kind == "never")'; Expected = 'MDL2 material used forced composition' },
        @{ Name = 'ignore-system-transparency'; Source = $taskMaterial; From = 'return mode == "system" ? AreSystemEffectsEnabled() : mode != "off";'; To = 'return mode != "off";'; Expected = 'MDL2 system mode ignored disabled system transparency' }
    )
    foreach ($taskMutation in $taskMutations) {
        $taskOriginal = [IO.File]::ReadAllText($taskMutation.Source)
        if (-not $taskOriginal.Contains($taskMutation.From)) { throw "MDL2 mutation anchor missing: $($taskMutation.Name)" }
        $taskMutantSource = Join-Path $taskWork ($taskMutation.Name + '.cs')
        [IO.File]::WriteAllText($taskMutantSource, $taskOriginal.Replace($taskMutation.From, $taskMutation.To), [Text.UTF8Encoding]::new($false))
        $taskMutantExe = Join-Path $taskWork ($taskMutation.Name + '.exe')
        if ($taskMutation.Source -eq $taskVisual) { BuildMdl2Runner $taskMutantSource $taskMaterial $taskMutantExe }
        else { BuildMdl2Runner $taskVisual $taskMutantSource $taskMutantExe }
        $taskStderr = Join-Path $taskWork ($taskMutation.Name + '.stderr.log')
        $taskProcess = Start-Process -FilePath $taskMutantExe -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskWork ($taskMutation.Name + '.stdout.log')) -RedirectStandardError $taskStderr
        if (-not $taskProcess.WaitForExit(30000)) { $taskProcess.Kill(); throw "MDL2 mutation timeout: $($taskMutation.Name)" }
        $taskProcess.WaitForExit()
        if ($taskProcess.ExitCode -eq 0 -or -not [IO.File]::ReadAllText($taskStderr).Contains($taskMutation.Expected)) {
            throw "MDL2 mutation was not rejected by its intended assertion: $($taskMutation.Name)"
        }
        Write-Output "PASS MDL2 negative control: $($taskMutation.Name)"
    }
}
