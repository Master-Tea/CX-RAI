$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs')
foreach ($contract in @(
    'ModeDefault = "default"', 'ModeImage = "image"',
    '"RAI_BackgroundMode"', '"RAI_BackgroundBrightness"', '"RAI_BackgroundOpacity"',
    '"RAI_BackgroundBlurRadius"', '"RAI_BackgroundImageFile"',
    'GetBrightness', 'SetBrightness', 'ClampBrightness', 'LegacyOpacityKey',
    'values.ContainsKey(LegacyOpacityKey)', 'BrightnessBaseBrush', 'rootFrame.Background = BrightnessBaseBrush',
    'GetBackgroundBlurRadius', 'SetBackgroundBlurRadiusAsync', 'EnsureBlurredImageSourceAsync',
    'DecodeImagePixelsAsync', 'BitmapPixelFormat.Bgra8', 'BlurImagePixels', 'MaximumBackgroundBlurRadius = 24',
    'TryGetBrush', 'new ImageBrush', 'Opacity = brightness', 'Stretch = Stretch.UniformToFill',
    'MaterialEffectService.CreateSidebarBrush(ThemeCompatibilityService.GetElementTheme(element), 1 - ServerConfig.GetSidebarAcrylicTransparency())',
    'ExportToSyncJson', 'TryImportFromSyncJson', 'event EventHandler Changed',
    'ms-appdata:///local/', 'SetImageAsync', 'ClearImageAsync', 'DecodePixelWidth', 'File.Exists',
    '"PageHeaderSurface"', 'ApplyHeaderSurface', 'TransparentHeaderBrush', 'IsCustomActive',
    'IsSidebarAcrylicSupported', 'RegisterSidebarSurface', 'ApplySidebarSurface',
    'MaterialEffectService.IsKindSupported("acrylic")',
    'UiStyleService.IsMdl2 && DeviceCompatibilityService.UseDesktopWinUi', '!DeviceCompatibilityService.IsWindowsMobile',
    'SetSidebarAcrylicTransparency', 'RefreshSidebarAcrylicSurfacesForCurrentWindow',
    'SidebarSurface_ActualThemeChanged',
    'RegisterTitleBarSurface', 'ApplyTitleBarSurface', 'public static bool IsSidebarSurface',
    'public static bool IsTitleBarSurface', 'ShouldShowBackgroundInSidebar', 'ShouldShowBackgroundInTitleBar',
    'SetElementBackgroundIfChanged', 'SetElementBackgroundIfChanged(header, TransparentHeaderBrush)',
    'public static bool ShouldShowBackgroundInHeader',
    'RefreshHeaderSurfaces', 'CachedBackgroundBrush', 'CachedBackgroundKey', 'BrushCacheLock',
    'RefreshAllWindows', 'CoreApplication.Views', 'ScheduledRefreshes',
    'public static Brush GetThemePageBrush', 'state.Background is ImageBrush',
    'public static bool IsRootPage(Page page)', 'TransparentBrush',
    'PreloadImageSourceAsync', 'SetSourceAsync', 'GetOrCreateImageSource',
    'CachedImageSource', 'CachedImageSourceName', 'InvalidateImageSource',
    'ApplyWindowBaseBackground', 'Frame_ActualThemeChanged', 'ObservedBaseFrames',
    'DeleteOldImageFilesLaterAsync'))
{
    if (-not $service.Contains($contract)) { throw "Missing background service contract: $contract" }
}
if ($service.Contains('ModeColor') -or $service.Contains('"RAI_BackgroundColor"'))
{ throw 'Solid background color mode must stay removed; colors belong to the accent theme' }
if ($service.Contains('SidebarAcrylicMaximumBuildExclusive') -or
    $service -notmatch '(?s)public static bool IsSidebarAcrylicSupported\s*=>\s*UiStyleService\.IsMdl2\s*&&.*?!DeviceCompatibilityService\.IsWindowsMobile\s*&&.*?MaterialEffectService.IsKindSupported\("acrylic"\)' -or
    $service -notmatch '(?s)public static void ApplySidebarSurface\(FrameworkElement element\)' -or
    $service -match '(?s)public static void ApplySidebarSurface\(FrameworkElement element\)\s*\{\s*if \(Windows11VisualStyleService.IsSupported\)\s*return;')
{ throw 'Sidebar materials must support both desktop styles while preserving Mobile/old-system gates and one background owner' }
foreach ($method in @('IsCustomActive', 'TryGetBrush')) {
    if ($service -notmatch ('(?s)public static bool ' + $method + '\(.*?UiStyleService.IsMdl2 && MaterialEffectService.IsHighContrastActive\(\).*?return false;')) {
        throw "MDL2 high contrast must suppress the custom image in $method while preserving its saved preference"
    }
}
if ($service -notmatch '(?s)public static void RefreshForSystemEffectsChange\(\).*?RefreshAll\(\);.*?UiStyleService.IsMdl2 && IsCustomActive\(\).*?RefreshViewBackgroundAsync\(\)') {
    throw 'Exiting high contrast must prepare this MDL2 view saved blur after restoring its image preference'
}
if ($service -notmatch '(?s)public static Uri GetImageUri\(\).*?File.Exists.*?catch')
{ throw 'The background preview must safely ignore a missing saved image file' }
if ($service -notmatch '(?s)ApplyHeaderSurfacesInSubtree\(DependencyObject root\).*?ObserveFrame\(frame\);')
{ throw 'Loaded page scans must observe nested frames so later pages receive wallpaper surfaces' }
$windows11Deferrals = ([regex]::Matches($service, 'Windows11VisualStyleService\.IsSupported')).Count
if ($windows11Deferrals -lt 3)
{ throw 'The current Windows 11 presentation must keep a single owner for page/header backgrounds' }
$accent = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AccentColorService.cs')
foreach ($contract in @(
    '"RAI_CustomAccentColor"', 'public static readonly string[] Palette',
    '"SystemAccentColor"', '"SystemAccentColorLight1"', '"SystemAccentColorDark3"',
    '"SystemControlHighlightAccentBrush"', '"SystemControlHighlightListAccentLowBrush"',
    'SetAccent', 'ResetToSystem', 'GetCurrentAccentColor',
    'RefreshThemeResources', 'ExportToSyncJson', 'TryImportFromSyncJson', 'TryParseColor', 'ToHex',
    '"ToggleSwitchFillOn"', '"ToggleSwitchFillOnPointerOver"', '"ToggleSwitchStrokeOnPointerOver"',
    '"CheckBoxCheckBackgroundFillChecked"', '"RadioButtonOuterEllipseCheckedStroke"',
    '"SliderTrackValueFill"', '"TextControlBorderBrushFocused"', '"ListViewItemBackgroundSelected"'))
{
    if (-not $accent.Contains($contract)) { throw "Missing accent service contract: $contract" }
}
$config = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Models/ServerConfig.cs')
foreach ($contract in @('"RAI_SidebarAcrylicEnabled"', 'GetSidebarAcrylicEnabled', 'SetSidebarAcrylicEnabled',
    '"RAI_SidebarAcrylicTransparency"', 'GetSidebarAcrylicTransparency', 'SetSidebarAcrylicTransparency',
    '"RAI_BackgroundShowInSidebar"', 'GetBackgroundShowInSidebar', 'SetBackgroundShowInSidebar',
    '"RAI_BackgroundShowInTitleBar"', 'GetBackgroundShowInTitleBar', 'SetBackgroundShowInTitleBar',
    '"RAI_MobileStatusBarColor"', 'GetMobileStatusBarColor', 'SetMobileStatusBarColor', 'ResetMobileStatusBarColor',
    '"RAI_AppThemeMode"', 'GetAppThemeMode', 'SetAppThemeMode',
    '"RAI_UiStylePreference"', 'GetUiStylePreference', 'SetUiStylePreference'))
{
    if (-not $config.Contains($contract)) { throw "Missing personalization setting contract: $contract" }
}
$theme = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AppThemeService.cs')
foreach ($contract in @('ElementTheme.Light', 'ElementTheme.Dark', 'ElementTheme.Default',
    'ApplyToAllWindows', 'CoreApplication.Views', 'IsDarkThemeActive', 'ApplicationTheme.Dark'))
{
    if (-not $theme.Contains($contract)) { throw "Missing app theme contract: $contract" }
}
$mainXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.xaml')
$mainCode = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.xaml.cs')
if (-not $mainXaml.Contains('x:Name="SidebarFooter"') -or
    -not $mainCode.Contains('RegisterSidebarSurface(SidebarPanel)') -or
    -not $mainCode.Contains('RegisterSidebarSurface(SidebarFooter)') -or
    -not $mainCode.Contains('RegisterTitleBarSurface(TopBar)'))
{ throw 'The main sidebar, footer and title bar must register for the background surfaces' }
if (-not $mainCode.Contains('ServerConfig.GetMobileStatusBarColor()') -or
    -not $mainCode.Contains('RefreshMobileStatusBarTint()') -or
    -not $mainCode.Contains('if (!DeviceCompatibilityService.IsWindowsMobile)'))
{ throw 'The configurable system status bar color must remain mobile-only and refresh immediately' }
$desktopXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsDesktopPage.xaml')
$desktopCode = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsDesktopPage.xaml.cs')
if ($desktopXaml.Contains('SidebarAcrylicToggleSwitch') -or
    $desktopXaml.Contains('Windows11VisualEffectsToggleSwitch') -or
    $desktopXaml.Contains('Windows11MicaEffectToggleSwitch') -or
    $desktopXaml.Contains('Windows11MicaOpacityComboBox') -or
    $desktopCode.Contains('Windows11VisualEffectsToggleSwitch_Toggled') -or
    $desktopCode.Contains('SidebarAcrylicToggleSwitch_Toggled'))
{ throw 'Mica and Acrylic settings must be moved out of the desktop settings page' }
$generalXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsGeneralPage.xaml')
if ($generalXaml.Contains('SidebarAcrylicToggleSwitch'))
{ throw 'The sidebar transparency switch must live in personalization only' }
$project = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/CX RAI.csproj')
if (-not $project.Contains('Services\BackgroundPersonalizationService.cs') -or
    -not $project.Contains('Services\AccentColorService.cs') -or
    -not $project.Contains('Services\AppThemeService.cs') -or
    -not $project.Contains('Services\UiStylePolicy.cs') -or
    -not $project.Contains('Services\UiStyleService.cs'))
{ throw 'Background, accent and theme services must be compiled into the app' }
$app = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/App.xaml.cs')
$chatWindow = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatWindowService.cs')
if (-not $app.Contains('AccentColorService.EnsureInitialized()') -or
    -not $app.Contains('BackgroundPersonalizationService.Initialize(rootFrame)') -or
    -not $chatWindow.Contains('BackgroundPersonalizationService.Initialize(frame)'))
{ throw 'Every window must initialize accents and the background service' }
if (-not $app.Contains('AppThemeService.Apply(rootFrame)') -or
    -not $chatWindow.Contains('AppThemeService.Apply(frame)'))
{ throw 'Every window must apply the manual light/dark display mode' }
$visual = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs')
if (-not $visual.Contains('BackgroundPersonalizationService.TryGetBrush(out Brush customBackground)') -or
    -not $visual.Contains('BackgroundPersonalizationService.IsCustomActive()') -or
    -not $visual.Contains('BackgroundPersonalizationService.IsRootPage(page)') -or
    -not $visual.Contains('ShouldShowBackgroundInHeader') -or
    -not $visual.Contains('BackgroundPersonalizationService.GetThemePageBrush()') -or
    -not $visual.Contains('BackgroundPersonalizationService.RefreshHeaderSurfaces(root)'))
{ throw 'Mica page backgrounds and header surfaces must defer to the custom background and area switches' }
$headerDefers = ([regex]::Matches($visual, 'BackgroundPersonalizationService\.ShouldShowBackgroundInHeader')).Count
if ($headerDefers -lt 2)
{ throw 'Semantic header colors (title/temporary chat) must also defer to the image background' }
$page = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPersonalizationPage.xaml')
[void][xml]$page
foreach ($contract in @(
    'AppThemeModeComboBox', 'UiStyleComboBox', 'UiStyleCurrentText', 'UiStyleRestartText',
    'AccentPaletteGrid', 'ChooseCustomAccentButton', 'ResetAccentButton',
    'DesktopVisualEffectsPanel', 'Windows11VisualEffectsToggleSwitch', 'Windows11MicaEffectToggleSwitch',
    'Windows11MicaOpacityComboBox', 'SidebarAcrylicPanel', 'SidebarAcrylicToggleSwitch',
    'BackgroundImageToggleSwitch', 'BackgroundImagePreview', 'ChooseBackgroundImageButton',
    'RemoveBackgroundImageButton', 'BackgroundBrightnessSlider', 'BackgroundBlurSlider',
    'AcrylicTransparencyPanel', 'AcrylicTransparencySlider',
    'ShowBackgroundInSidebarCheckBox', 'ShowBackgroundInTitleBarCheckBox',
    'MobileStatusBarColorPanel', 'ChooseMobileStatusBarColorButton', 'ResetMobileStatusBarColorButton'))
{
    if (-not $page.Contains($contract)) { throw "Missing personalization control: $contract" }
}
if ($page.Contains('ColorPickerHost') -or $page.Contains('BackgroundModeComboBox'))
{ throw 'Custom accents must live in a secondary dialog and the background must stay image-only' }
$code = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPersonalizationPage.xaml.cs')
foreach ($contract in @(
    'ApiInformation.IsTypePresent("Windows.UI.Xaml.Controls.ColorPicker")',
    'new ContentDialog', 'ContentDialogButton.Primary',
    'AccentColorService.SetAccent', 'AccentColorService.ResetToSystem', 'UpdateAccentSelection',
    'AccentSwatch_Click', 'BackgroundImageToggleSwitch_Toggled',
    'BackgroundPersonalizationService.SetBrightness', 'BackgroundPersonalizationService.IsSidebarAcrylicSupported',
    'ServerConfig.GetSidebarAcrylicTransparency', 'BackgroundPersonalizationService.SetSidebarAcrylicTransparency',
    'LoadDesktopVisualEffectsSettings', 'Windows11VisualStyleService.IsSupported',
    'UiStyleService.SetPreference', 'UiStyleService.PreferenceRequiresRestart', 'ServerConfig.SetWindows11MicaEffectEnabled',
    'ServerConfig.SetWindows11MicaOpacityMode', 'ServerConfig.SetSidebarAcrylicEnabled',
    'BackgroundPersonalizationService.SetBackgroundBlurRadiusAsync', 'DispatcherTimer', 'ScheduleVisualSettingsCommit',
    'BackgroundPersonalizationService.SetImageAsync',
    'BackgroundAreasCheckBox_Changed', 'ServerConfig.SetBackgroundShowInSidebar',
    'ServerConfig.SetBackgroundShowInTitleBar', 'BackgroundPersonalizationService.RefreshAll()',
    'LoadMobileStatusBarColorSettings', 'DeviceCompatibilityService.IsWindowsMobile',
    'ServerConfig.SetMobileStatusBarColor', 'ServerConfig.ResetMobileStatusBarColor',
    'AppThemeModeComboBox_SelectionChanged', 'ServerConfig.SetAppThemeMode',
    'AppThemeService.ApplyToAllWindows'))
{
    if (-not $code.Contains($contract)) { throw "Missing personalization behavior: $contract" }
}
if ($code -notmatch 'MobileStatusBarColorPanel\.Visibility\s*=\s*DeviceCompatibilityService\.IsWindowsMobile\s*\?\s*Visibility\.Visible\s*:\s*Visibility\.Collapsed')
{ throw 'The status bar color controls must be hidden outside Windows Mobile' }
$styleHandler = [regex]::Match($code, '(?s)private void UiStyleComboBox_SelectionChanged\(.*?(?=        private void UpdateUiStyleStatus)').Value
if (-not $styleHandler -or -not $styleHandler.Contains('UiStyleService.SetPreference') -or
    $styleHandler.Contains('Refresh') -or $styleHandler.Contains('ApplyToAllWindows') -or
    $code.Contains('ServerConfig.SetWindows11VisualEffectsEnabled') -or
    $code -notmatch '(?s)if \(DeviceCompatibilityService.IsWindows11\)\s*UiStyleComboBox.Items.Add\(new ComboBoxItem \{ Tag = "current"' -or
    $page -notmatch '(?s)x:Name="Windows11VisualEffectsToggleSwitch".*?Visibility="Collapsed"')
{ throw 'The style selector must save a restart preference, keep Current exclusive to Windows 11, and replace the old live visual toggle' }
$materialPage = [xml]$page
$materialChoices = @($materialPage.SelectNodes('//*[@*[local-name()="Name"]="MaterialEffectModeComboBox"]/*[local-name()="ComboBoxItem"]'))
if (($materialChoices | ForEach-Object { $_.GetAttribute('Tag') }) -join ',' -cne 'acrylic,mica,native,gaussian,off')
{ throw 'The material selector must expose exactly the five independent material kinds' }
foreach ($contract in @('ServerConfig.GetMaterialKind(_materialSidebar)', 'ServerConfig.SetMaterialKind(kind, _materialSidebar)',
    'ServerConfig.GetMaterialBlurAmount(kind, _materialSidebar)', 'ServerConfig.GetMaterialTransparency(kind, .32, _materialSidebar)', 'ServerConfig.GetMaterialDimming(kind, _materialSidebar)',
    'ServerConfig.SetMaterialAppearance(_pendingMaterialKind', 'MaterialEffectService.IsKindSupported(kind)',
    'MaterialEffectService.IsBlurAdjustable(kind)', 'MaterialEffectService.PreviewAppearance(kind,',
    'ServerConfig.ResetMaterialAppearance(ServerConfig.GetMaterialKind(_materialSidebar), _materialSidebar)', 'System controlled',
    'Blur is off by default on Windows Phone; you can enable in-app blur manually.', 'Windows11VisualEffectsPanel.Visibility = Visibility.Collapsed',
    'SidebarAcrylicPanel.Visibility = Visibility.Collapsed', 'AcrylicTransparencyPanel.Visibility = Visibility.Collapsed')) {
    if (-not $code.Contains($contract)) { throw "Missing material selection behavior: $contract" }
}
if ($code -match '(?s)private void MaterialAppearanceSlider_ValueChanged.*?if \(_isLoadingDesktopVisualEffects \|\| !UiStyleService.IsCurrent\)' -or
    $code -match 'MaterialBlurSlider.Value >= (30|100)' -or
    $code -notmatch '(?s)private void MaterialEffectModeComboBox_SelectionChanged.*?CommitPendingMaterialAppearance\(\);\s*ServerConfig.SetMaterialKind\(kind, _materialSidebar\)')
{ throw 'Material sliders must work independently of appearance, preserve pending kind and never select a source from blur amount' }
$paletteBody = [regex]::Match($accent, '(?s)public static readonly string\[\] Palette\s*=\s*\{(.*?)\};').Groups[1].Value
$paletteCount = [regex]::Matches($paletteBody, 'DefaultAccentHex|"#[0-9A-F]{6}"').Count
if ($paletteCount -ne 40 -or $code -notmatch 'int columns = DeviceCompatibilityService.IsWindowsMobile \? 7 : 8;' -or
    -not $code.Contains('Name = "AccentSwatch" + index') -or
    -not $visual.Contains('control.Name?.StartsWith("AccentSwatch", StringComparison.Ordinal) == true'))
{ throw 'Accent palette must retain 40 opaque swatches with 8 desktop/7 mobile columns and avoid generic material tinting' }
if ($code -notmatch '(?s)BackgroundBrightnessSlider_ValueChanged.*?if \(_isLoadingBackground\)\s+return;\s+double percent.*?BackgroundBrightnessValueText\.Text' -or
    $code -notmatch '(?s)AcrylicTransparencySlider_ValueChanged.*?if \(_isLoadingBackground \|\| !BackgroundPersonalizationService\.IsSidebarAcrylicSupported\)\s+return;\s+double percent.*?AcrylicTransparencyValueText\.Text')
{ throw 'Slider initialization events must not access labels before page loading completes' }
$acrylicHandlerStart = $code.IndexOf('private void AcrylicTransparencySlider_ValueChanged')
$blurHandlerStart = $code.IndexOf('private void BackgroundBlurSlider_ValueChanged', $acrylicHandlerStart)
if ($acrylicHandlerStart -lt 0 -or $blurHandlerStart -lt 0 -or
    $code.Substring($acrylicHandlerStart, $blurHandlerStart - $acrylicHandlerStart).Contains('RefreshAll()'))
{ throw 'Acrylic slider updates must be debounced and avoid refreshing the full visual tree' }
$search = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SettingsSearchService.cs')
$personalizationEntries = ([regex]::Matches($search, '"personalization", typeof\(SettingsPersonalizationPage\)')).Count
if ($personalizationEntries -lt 8) { throw 'Accent and background settings must be registered in settings search' }
if (-not $search.Contains('"Brightness"') -or -not $search.Contains('"Blur"') -or
    -not $search.Contains('"Acrylic"') -or -not $search.Contains('"Gaussian"') -or
    -not $code.Contains('item.IsEnabled = MaterialEffectService.IsKindSupported(itemKind);'))
{ throw 'All material choices must be searchable and unsupported choices disabled by capability' }
$backup = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SettingsBackupService.cs')
if (-not $backup.Contains('RAI_BackgroundMode') -or -not $backup.Contains('RAI_BackgroundBrightness') -or
    -not $backup.Contains('RAI_BackgroundBlurRadius') -or -not $backup.Contains('RAI_SidebarAcrylicTransparency') -or
    -not $backup.Contains('RAI_CustomAccentColor') -or
    -not $backup.Contains('RAI_AppThemeMode') -or -not $backup.Contains('RAI_MobileStatusBarColor') -or
    -not $backup.Contains('RAI_UiStylePreference') -or -not $backup.Contains('UiStylePolicy.IsValidPreference') -or
    -not $backup.Contains('UiStylePolicy.NormalizePreference'))
{ throw 'Theme, accent and background settings must be documented in the settings backup' }
if ($page.Contains('x:Name="BackgroundOpacitySlider"') -or $page.Contains('x:Name="OpacityHeading"'))
{ throw 'The background slider must be presented as brightness, not opacity' }
'PASS: image brightness/blur, desktop visual effects in personalization with platform gates, dedicated memory page, debounced Acrylic, accent/theme and backup contracts; visual stress test remains required'
