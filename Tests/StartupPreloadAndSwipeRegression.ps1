param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$main = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
$cachePath = Join-Path $root 'CX RAI/Views/SettingsFrameCache.cs'
$gesturePath = Join-Path $root 'CX RAI/Services/SidebarSwipeGesture.cs'
$navigationPath = Join-Path $root 'CX RAI/Views/SettingsPageNavigation.cs'
$placeholderXamlPath = Join-Path $root 'CX RAI/Views/SettingsCachePlaceholderPage.xaml'
$placeholderCodePath = Join-Path $root 'CX RAI/Views/SettingsCachePlaceholderPage.xaml.cs'
$projectPath = Join-Path $root 'CX RAI/CX RAI.csproj'
function Require([bool]$condition, [string]$message) { if (!$condition) { throw $message } }
$settings = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsPage.xaml.cs'))
Require ($settings.Contains('button.PointerExited += SettingsTarget_CancelPointerIntent;') -and $settings.Contains('new PointerEventHandler(SettingsTarget_CancelPointerIntent), true') -and $settings.Contains('if (e.Pointer.IsInContact) return;') -and $main.Contains('CancelSettingsPagePreload() => _settingsCache?.CancelPagePreload()')) 'Settings hover must yield to mouse/touch press, pointer exit and real navigation'
foreach ($contract in @('Task.Delay(TimeSpan.FromSeconds(3), cancellationToken)', 'PreloadRecentSessionMessagesAsync(sessions, cancellationToken, canContinue)', 'ScheduleStartupPreload();', '_startupPreloadCancellation?.Cancel();', 'scope == ServerConfig.GetCacheScope()', 'SettingsFrameHost.Visibility != Visibility.Visible', 'PointerDeviceType.Touch', 'MainRoot.CapturePointer(e.Pointer)', 'From = SidebarTransform.TranslateX', 'From = SidebarOverlay.Opacity', 'SidebarSwipeState.Rejected')) {
    Require $main.Contains($contract) "Startup/swipe production integration missing: $contract"
}
Require ($main.Contains('private const int AnimationDurationMs = 250;') -and $main.Contains('new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3 }') -and $main.Contains('new ExponentialEase { EasingMode = EasingMode.EaseIn, Exponent = 3 }')) 'Existing sidebar settle animation contract changed'
foreach ($name in @('SettingsPage','SettingsGeneralPage','SettingsPersonalizationPage','SettingsAccountPage','SettingsCustomApiPage','SettingsMemoryPage','SettingsSkillPage','SettingsNotificationsPage','SettingsDesktopPage','SettingsStoragePage','SettingsServerPage','SettingsAboutPage','SettingsDevicesPage')) {
    $page = [IO.File]::ReadAllText((Join-Path $root "CX RAI/Views/$name.xaml.cs"))
    Require ($page.Contains('NavigationCacheMode = NavigationCacheMode.Enabled') -and $page.Contains('if (SettingsPageNavigation.IsPreloading) return;')) "Settings page must use bounded native caching and suppress preload effects: $name"
}
$cache = [IO.File]::ReadAllText($cachePath)
Require (!$cache.Contains('class SettingsCachePlaceholderPage')) 'Code-only navigation page must not bypass Release XAML activation metadata'
$placeholderXaml = [IO.File]::ReadAllText($placeholderXamlPath)
$placeholderCode = [IO.File]::ReadAllText($placeholderCodePath)
$project = [IO.File]::ReadAllText($projectPath)
Require ($placeholderXaml.Contains('x:Class="CX_RAI.Views.SettingsCachePlaceholderPage"') -and $placeholderXaml.Contains('<Grid Background="Transparent" />')) 'Settings cache placeholder must have a minimal transparent XAML page root'
Require ($placeholderCode.Contains('public sealed partial class SettingsCachePlaceholderPage : Page') -and $placeholderCode.Contains('InitializeComponent();')) 'Settings cache placeholder must be activated from its compiled XAML page'
Require ($project.Contains('<Compile Include="Views\SettingsCachePlaceholderPage.xaml.cs">') -and $project.Contains('<Page Include="Views\SettingsCachePlaceholderPage.xaml">') -and $project.Contains('<DependentUpon>SettingsCachePlaceholderPage.xaml</DependentUpon>')) 'Settings cache placeholder must be registered for generated XAML activation'
foreach ($contract in @('Frame.CacheSize = _capacity', 'DeviceCompatibilityService.IsWindowsMobile ? 3 : 8', 'PreloadSliceDelayMilliseconds = 180', 'Frame.Dispatcher.RunIdleAsync(args =>', 'page.NavigationCacheMode = NavigationCacheMode.Enabled', 'public void TrimInactiveMemory()', 'VerifyThreadAccess();', 'Frame.CacheSize = 0', 'new[] { "general", "personalization", "account" }')) {
    Require $cache.Contains($contract) "Settings cache safety contract missing: $contract"
}
Require (!$cache.Contains('.ApplyTemplate(') -and !$cache.Contains('.Measure(') -and !$cache.Contains('RunAsync(CoreDispatcherPriority.Low')) 'Settings preload must not force hidden native layout or use immediate dispatcher slices'
Require ($cache.Contains('generation == _preloadGeneration && !IsActive') -and $cache.Contains('!cancellationToken.IsCancellationRequested && canContinue()')) 'Settings preload must invalidate stale generations and recheck continuation criteria'
$account = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsAccountPage.xaml.cs'))
$constructor = [regex]::Match($account, 'public SettingsAccountPage\(\)[\s\S]*?protected override').Value
Require (!$constructor.Contains('LoadAccount();') -and !$constructor.Contains('RefreshMembershipAsync()')) 'Account preload must not start image/network side effects in its constructor'
Require ($account.Contains('private bool _isLoadingAccount = true;') -and $account.Contains('if (_isLoadingAccount || _isNavigatedAway || SettingsPageNavigation.IsPreloading)')) 'Account initialization controls need deferred-side-effect protection'
[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$scan = $xaml.SelectSingleNode('//*[@x:Name="ScanLoginButton"]', $ns)
$files = $xaml.SelectSingleNode('//*[@x:Name="FileLibraryButton"]', $ns)
Require ($scan.ParentNode -eq $files.ParentNode -and [int]$scan.GetAttribute('Grid.Column') + 1 -eq [int]$files.GetAttribute('Grid.Column')) 'Scanner must be immediately left of Files in the sidebar footer'
Require ($xaml.SelectSingleNode('//*[@x:Name="SettingsFrameHost"]', $ns).Visibility -eq 'Collapsed') 'Preloaded settings cannot become initially visible'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-preload-swipe-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name, [string[]]$sources, [bool]$expected) {
    $exe = Join-Path $work ($name + '.exe')
    & $csc /nologo /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') (Join-Path $PSScriptRoot 'StartupPreloadAndSwipeHarness.cs') $sources
    if ($LASTEXITCODE) { throw "Preload/swipe harness compile failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    Require (($code -eq 0) -eq $expected) "Preload/swipe unexpected result: $name $output"
    if ($expected) { $output } else { "PASS: caught preload/swipe mutation $name" }
}
$sources = @($cachePath, $gesturePath, $navigationPath)
Execute 'production' $sources $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('skip-attempt-guard', $cachePath, 'if (_preloadAttempts.Contains(pageType))', 'if (false)'),
        @('hover-reentry-loop', $cachePath, '_preloadAttempts.Contains(pageType) ||', ''),
        @('overwrite-user-navigation', $cachePath, 'return generation == _preloadGeneration && !IsActive &&', 'return !cancellationToken.IsCancellationRequested &&'),
        @('leak-last-page', $cachePath, 'if (!(Frame.Content is SettingsCachePlaceholderPage))', 'if (true)'),
        @('remove-idle-scheduling', $cachePath, 'Frame.Dispatcher.RunIdleAsync(args =>', 'Frame.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>'),
        @('remove-pressure-thread-guard', $cachePath, 'if (!Frame.Dispatcher.HasThreadAccess)', 'if (false)'),
        @('remove-paced-slices', $cachePath, 'PreloadSliceDelayMilliseconds = 180', 'PreloadSliceDelayMilliseconds = 0'),
        @('allow-vertical-steal', $gesturePath, '(dy >= DirectionThreshold && dy >= distance)', 'false'),
        @('remove-edge-gate', $gesturePath, 'x > EdgeWidth', 'false'),
        @('remove-translation-clamp', $gesturePath, 'Math.Max(-_width, Math.Min(0, (StartedOpen ? 0 : -_width) + dx))', '(StartedOpen ? 0 : -_width) + dx')
    )) {
        $source = [IO.File]::ReadAllText($mutation[1])
        Require $source.Contains($mutation[2]) "Mutation anchor missing: $($mutation[0])"
        $path = Join-Path $work ($mutation[0] + '.cs')
        [IO.File]::WriteAllText($path, $source.Replace($mutation[2], $mutation[3]), [Text.UTF8Encoding]::new($false))
        $changed = $sources | ForEach-Object { if ($_ -eq $mutation[1]) { $path } else { $_ } }
        Execute $mutation[0] $changed $false
    }
}
Write-Output "Harness evidence: $work"
Write-Output 'PASS: static startup lifecycle/page/placement integration and exact production cache/gesture runtime; no installed app or actual UWP touch timing was tested'
