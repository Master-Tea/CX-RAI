[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$resolver = Join-Path $root 'CX RAI/Services/ThemeCompatibilityService.cs'
$visual = Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs'
if (-not $CompilerPath) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'vswhere missing; provide -CompilerPath to a Roslyn csc.exe' }
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    if (-not $vs) { throw 'Visual Studio MSBuild installation not found' }
    $CompilerPath = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
if (-not (Test-Path -LiteralPath $CompilerPath)) { throw "Roslyn compiler missing: $CompilerPath" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-theme-compat-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$driverPath = Join-Path $work 'ThemeCompatibilityRunner.cs'
$exe = Join-Path $work 'ThemeCompatibilityRegression.exe'
$driver = @'
using System;
using CX_RAI.Services;
using MicaSurfaceHarness;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

internal static class ThemeCompatibilityRunner
{
    private static int assertions;
    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void ExpectTheme(FrameworkElement element, ElementTheme expected, string message)
    {
        Assert(ThemeCompatibilityService.GetElementTheme(element) == expected, message);
        if (!ApiInformation.ActualThemeSupported)
            Assert(element == null || element.ActualThemeReadCount == 0, "14393 touched the optional ActualTheme getter: " + message);
    }
    private static void RequestedThemeFallbacks()
    {
        ApiInformation.ActualThemeSupported = false;
        ApiInformation.ActualThemeEventSupported = false;
        Application.Current.RequestedTheme = ApplicationTheme.Dark;
        var root = new Frame { RequestedTheme = ElementTheme.Light };
        Window.Current = new Window { Content = root };
        var local = new Border { RequestedTheme = ElementTheme.Dark };
        ExpectTheme(local, ElementTheme.Dark, "Explicit element theme must take precedence over window/app");
        var logicalParent = new Border { RequestedTheme = ElementTheme.Light };
        var logicalChild = new Border { Parent = logicalParent };
        ExpectTheme(logicalChild, ElementTheme.Light, "Logical ancestor theme was lost");
        var visualParent = new Border { RequestedTheme = ElementTheme.Dark };
        var visualChild = new Border();
        TestTree.AddChild(visualParent, visualChild);
        ExpectTheme(visualChild, ElementTheme.Dark, "Visual ancestor theme was lost");
        ExpectTheme(new Border(), ElementTheme.Light, "Detached popup must use requested window theme");
        ExpectTheme(null, ElementTheme.Light, "Null element must use requested window theme");
        root.RequestedTheme = ElementTheme.Default;
        ExpectTheme(new Border(), ElementTheme.Dark, "Application dark theme fallback was lost");
        Application.Current.RequestedTheme = ApplicationTheme.Light;
        ExpectTheme(new Border(), ElementTheme.Light, "Application light theme fallback was lost");
        Window.Current = null;
        ExpectTheme(new Border(), ElementTheme.Light, "Missing window should still resolve application theme");
        var first = new Border();
        var second = new Border { Parent = first };
        first.Parent = second;
        ExpectTheme(first, ElementTheme.Light, "Malformed ancestor cycle must terminate with app fallback");
        Assert(root.ActualThemeReadCount == 0 && logicalParent.ActualThemeReadCount == 0 && visualParent.ActualThemeReadCount == 0,
            "14393 fallback read ActualTheme on an ancestor");
    }
    private static void Shared14393UiPaths()
    {
        UiStyleService.IsMdl2 = true;
        DeviceCompatibilityService.UseDesktopWinUi = false;
        DeviceCompatibilityService.WindowsBuildNumber = 14393;
        BackgroundPersonalizationService.Reset();
        var root = new Frame { RequestedTheme = ElementTheme.Light };
        var nativePage = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
        var page = new Page { StyleBackground = nativePage };
        root.Content = page;
        TestTree.AddChild(root, page);
        var window = new Window { Content = root };
        Window.Current = window;
        Windows11VisualStyleService.InitializeWindow(root);
        Assert(page.ActualThemeHandlerCount == 0, "14393 subscribed to unavailable ActualThemeChanged");
        Assert(ReferenceEquals(page.Background, nativePage) && !page.LocalBackground,
            "14393 visual initialization replaced its native theme resource");
        var nativePopup = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 250, 250, 250));
        var presenter = new FlyoutPresenter { StyleBackground = nativePopup };
        var presenterSurface = new Border { CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(2) };
        TestTree.AddChild(presenter, presenterSurface);
        Windows11VisualStyleService.StyleFlyoutPresenter(presenter);
        Assert(ReferenceEquals(presenter.Background, nativePopup) && !presenter.LocalBackground,
            "14393 visual styling replaced its native popup resource");
        var input = new TextBox { BorderThickness = new Thickness(2) };
        var inputSurface = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(2) };
        TestTree.AddChild(page, input);
        TestTree.AddChild(input, inputSurface);
        var nativeBubble = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 230, 230));
        var bubble = new Border { Background = nativeBubble, CornerRadius = new CornerRadius(10) };
        TestTree.AddChild(page, bubble);
        Windows11VisualStyleService.StyleUserMessageBubble(bubble);
        Assert(ReferenceEquals(bubble.Background, nativeBubble) && bubble.CornerRadius.TopLeft == 0,
            "14393 MDL2 bubble must only receive square geometry");
        var lightBrush = bubble.Background;
        root.RequestedTheme = ElementTheme.Dark;
        Windows11VisualStyleService.RefreshElement(root);
        Assert(input.BorderThickness.Left == 2 && inputSurface.BorderThickness.Left == 2 &&
            input.ApplyTemplateCalls == 0 && presenter.ApplyTemplateCalls == 0,
            "14393 MDL2 must preserve native borders and avoid template creation");
        Assert(ReferenceEquals(lightBrush, bubble.Background), "14393 MDL2 visual refresh recolored a bubble");
        var nextPage = new Page { RequestedTheme = ElementTheme.Dark, StyleBackground = nativePage };
        root.RaiseNavigated(nextPage);
        Assert(nextPage.ActualThemeHandlerCount == 0 && ReferenceEquals(nextPage.Background, nativePage) && !nextPage.LocalBackground,
            "14393 navigation touched optional theme event or failed prepaint");
        Assert(root.ActualThemeReadCount == 0 && page.ActualThemeReadCount == 0 && presenter.ActualThemeReadCount == 0 &&
            bubble.ActualThemeReadCount == 0 && nextPage.ActualThemeReadCount == 0,
            "A shared 14393 visual path invoked ActualTheme");
        window.RaiseClosed();
        window.Dispatcher.Drain();
        Window.Current = null;
    }
    private static void ModernThemeContract()
    {
        UiStyleService.IsMdl2 = false;
        CX_RAI.Models.ServerConfig.Windows11MicaEffectEnabled = false;
        ApiInformation.ActualThemeSupported = true;
        ApiInformation.ActualThemeEventSupported = true;
        var element = new Border { ActualTheme = ElementTheme.Light, RequestedTheme = ElementTheme.Dark };
        ExpectTheme(element, ElementTheme.Light, "Modern ActualTheme must reflect effective theme before requested fallback");
        Assert(element.ActualThemeReadCount == 1, "Modern theme resolver bypassed ActualTheme");
        element.ActualTheme = ElementTheme.Default;
        ExpectTheme(element, ElementTheme.Dark, "Default ActualTheme did not fall back to explicit theme");
        DeviceCompatibilityService.UseDesktopWinUi = true;
        DeviceCompatibilityService.WindowsBuildNumber = 22631;
        var page = new Page { ActualTheme = ElementTheme.Light };
        var root = new Frame { Content = page };
        var window = new Window { Content = root };
        Window.Current = window;
        Windows11VisualStyleService.InitializeWindow(root);
        Assert(page.ActualThemeHandlerCount == 1, "Supported theme changes were not observed");
        Windows11VisualStyleService.InitializeWindow(root);
        Assert(page.ActualThemeHandlerCount == 1, "Theme observation was duplicated");
        var lightBrush = page.Background;
        page.ActualTheme = ElementTheme.Dark;
        page.RaiseActualThemeChanged();
        Assert(page.Background is SolidColorBrush && !ReferenceEquals(lightBrush, page.Background),
            "Supported theme event did not refresh the page palette");
        window.RaiseClosed();
        window.Dispatcher.Drain();
        Window.Current = null;
    }
    private static int Main()
    {
        RequestedThemeFallbacks();
        Shared14393UiPaths();
        ModernThemeContract();
        Console.WriteLine("PASS: compiled production theme resolver and shared UI paths; assertions=" + assertions);
        Console.WriteLine("LIMIT: optional API doubles model WP14393/modern contracts, not physical-device or compositor acceptance");
        return 0;
    }
}
'@
[IO.File]::WriteAllText($driverPath, $driver, [Text.UTF8Encoding]::new($false))
$sourceHashes = @($resolver, $visual) | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
Write-Output "Artifacts: $work"
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$exe" (Join-Path $PSScriptRoot 'MicaSurfaceRuntimeHarness.Doubles.cs') $resolver $visual $driverPath
if ($LASTEXITCODE -ne 0) { throw "Theme compatibility compilation failed: $work" }
& $exe
if ($LASTEXITCODE -ne 0) { throw "Theme compatibility runtime failed: $work" }
$resolverSource = Get-Content -Raw -Encoding UTF8 -LiteralPath $resolver
$visualSource = Get-Content -Raw -Encoding UTF8 -LiteralPath $visual
if ($visualSource.Contains('control.IsLoaded') -or $visualSource.Contains('control.ApplyTemplate(')) {
    throw 'Shared legacy visual styling must neither call optional IsLoaded nor force template creation'
}
if ($resolverSource -notmatch '(?s)IsPropertyPresent\("Windows.UI.Xaml.FrameworkElement", "ActualTheme"\).*?ReadActualTheme\(element\)' -or
    $resolverSource -notmatch '(?s)MethodImpl\(MethodImplOptions.NoInlining\).*?private static ElementTheme ReadActualTheme') {
    throw 'Optional ActualTheme must retain its property guard and isolated invocation'
}
$chat = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
if ($chat.Contains('row.ActualTheme') -or
    -not $chat.Contains('bool isDark = ThemeCompatibilityService.GetElementTheme(row) == ElementTheme.Dark;')) {
    throw 'Attach-menu hover and touch feedback must use the legacy-compatible theme resolver'
}
$chatSources = @(Get-ChildItem -LiteralPath (Join-Path $root 'CX RAI/Views') -Filter 'ChatPage*.cs' -File |
    ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join [Environment]::NewLine
$menuCalls = [regex]::Matches($chatSources, '\b(?:MaterialEffectService|Windows11VisualStyleService)\.CreateMenuBrush\s*\(')
$resolvedMenuCalls = [regex]::Matches($chatSources, '\b(?:MaterialEffectService|Windows11VisualStyleService)\.CreateMenuBrush\s*\(\s*ThemeCompatibilityService\.GetElementTheme\(this\)\s*\)')
if ($menuCalls.Count -eq 0 -or $resolvedMenuCalls.Count -ne $menuCalls.Count -or
    -not $chatSources.Contains('CreateUserMessageBrush(ThemeCompatibilityService.GetElementTheme(this))')) {
    throw 'New shared skill menus and user bubble must use the minimum-version theme resolver'
}
$appearance = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'CX RAI/Views/ChatPage.Appearance.cs')
if (-not $chat.Contains('UpdateSkillSuggestionFrame(fromMenu);') -or
    $chat -notmatch '(?s)ReferenceEquals\(sender, _skillSuggestionFlyout\).*?UpdateSkillSuggestionFrame\(true\);\s*Windows11VisualStyleService.StyleFlyoutPresenter\(FindSkillSuggestionPresenter\(\)\)' -or
    $appearance -notmatch '(?s)SkillSuggestionSurface.Background = inFlyout\s*\? new SolidColorBrush\(Windows.UI.Colors.Transparent\)\s*:\s*MaterialEffectService.CreateMenuBrush\(ThemeCompatibilityService.GetElementTheme\(this\)\)' -or
    $visualSource -notmatch '(?s)public static void StyleFlyoutPresenter\(Control presenter\)\s*\{\s*if \(presenter == null\) return;\s*if \(UiStyleService.IsMdl2\)\s*\{\s*ApplyNativePresenterMaterial\(presenter\);\s*return;' -or
    $visualSource -notmatch '(?s)private static void ApplyNativePresenterMaterial\(Control presenter\).*?if \(MaterialEffectService.ShouldOverrideNativeSurface\)\s*presenter.Background = MaterialEffectService.CreateMenuBrush\(ThemeCompatibilityService.GetElementTheme\(presenter\)\)') {
    throw 'Skill popup must keep one native presenter surface, with only explicit MDL2 material overriding its background and inline suggestions resolving the theme'
}
$project = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'CX RAI/CX RAI.csproj')
if (-not $project.Contains('Compile Include="Services\ThemeCompatibilityService.cs"')) { throw 'Theme resolver is not included in the production project' }
$afterHashes = @($resolver, $visual) | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
if (($sourceHashes -join ':') -ne ($afterHashes -join ':')) { throw 'Production theme source changed during regression' }
'PASS: guarded optional theme calls, ChatPage integration and project inclusion contracts'
