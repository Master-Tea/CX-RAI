param([string]$MetadataPath = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'CX RAI/CX RAI.csproj') -Raw -Encoding UTF8
$ns = [System.Xml.XmlNamespaceManager]::new($project.NameTable)
$ns.AddNamespace('m', 'http://schemas.microsoft.com/developer/msbuild/2003')
$page = $project.SelectSingleNode('//m:Page[@Include="Views\FileLibraryPage.xaml"]', $ns)
if ($null -eq $page -or $page.Generator -ne 'MSBuild:Compile') { throw 'File library must be compiled as a XAML Page for Frame activation' }
[xml]$view = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/FileLibraryPage.xaml') -Raw -Encoding UTF8
if ($view.DocumentElement.GetAttribute('Class','http://schemas.microsoft.com/winfx/2006/xaml') -ne 'CX_RAI.Views.FileLibraryPage') { throw 'Incorrect x:Class' }
$viewNs = [System.Xml.XmlNamespaceManager]::new($view.NameTable)
$viewNs.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$search = $view.SelectSingleNode('//*[@x:Name="Search"]', $viewNs)
$upload = $view.SelectSingleNode('//*[@x:Name="UploadButton"]', $viewNs)
$refresh = $view.SelectSingleNode('//*[@x:Name="RefreshButton"]', $viewNs)
if ($null -eq $search -or $null -eq $upload -or $null -eq $refresh) { throw 'Missing file page search/upload/refresh controls' }
if ($upload.ParentNode -ne $search.ParentNode -or $refresh.ParentNode -ne $search.ParentNode) { throw 'Upload and refresh must share the search row' }
foreach ($iconButton in @($upload, $refresh)) {
    $content = $iconButton.GetAttribute('Content')
    if ($content.Length -ne 1 -or [int][char]$content -lt 0xE000 -or [int][char]$content -gt 0xF8FF) { throw 'Upload and refresh must keep the icon only' }
}
$source = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/FileLibraryPage.cs') -Raw -Encoding UTF8
foreach ($contract in @('sealed partial class FileLibraryPage', 'InitializeComponent();', '"page_constructed"', '"page_opened"', '"load_completed"')) {
    if (-not $source.Contains($contract)) { throw "Missing activation/load contract: $contract" }
}
$commands = $view.SelectSingleNode('//*[@x:Name="Mdl2FileCommands"]', $viewNs)
if ($null -eq $commands -or $commands.GetAttribute('Grid.Row') -eq '1' -or
    $commands.GetAttribute('Visibility') -ne 'Collapsed' -or $commands.GetAttribute('IsDynamicOverflowEnabled') -ne 'True' -or
    $commands.GetAttribute('ClosedDisplayMode') -ne 'Compact' -or $commands.GetAttribute('DefaultLabelPosition') -ne 'Bottom') {
    throw 'Mobile file commands must start collapsed for the shared top bar and retain native overflow'
}
if ($commands.ParentNode.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') -ne 'FileLibraryRoot') {
    throw 'Mobile commands must retain a named XAML owner for explicit removal before shell mounting'
}
$rootRows = $commands.ParentNode.SelectNodes('./*[local-name()="Grid.RowDefinitions"]/*[local-name()="RowDefinition"]')
if ($rootRows.Count -gt 1) { throw 'The file page must not reserve a bottom command row after its bar moves to the shell' }
foreach ($action in @('Mdl2FileBackButton','Mdl2UploadButton','Mdl2RefreshButton')) {
    $appBarAction = $commands.SelectSingleNode('./*[local-name()="AppBarButton" and @x:Name="' + $action + '"]', $viewNs)
    if ($null -eq $appBarAction) { throw "Mobile file command must remain reachable: $action" }
    foreach ($fixedProperty in @('Style','Width','MinWidth','MaxWidth','Template')) {
        if ($appBarAction.HasAttribute($fixedProperty)) { throw "Native overflow must own $action $fixedProperty instead of inheriting fixed primary-button sizing" }
    }
    if ($source -match ([regex]::Escape($action) + '\.(Style|Width|MaxWidth)\s*=') -or
        $source.Contains('Mdl2ControlStyles.TryApplyReveal(' + $action + ', "AppBarButtonRevealStyle")')) {
        throw "Explicit primary AppBarButton styling prevents native overflow width adaptation: $action"
    }
}
foreach ($contract in @(
    'bool desktop = DeviceCompatibilityService.UseDesktopWinUi;',
    'UploadButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;',
    'RefreshButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;',
    'Loaded += FileLibraryPage_Loaded;',
    'Unloaded += FileLibraryPage_Unloaded;',
    'FileLibraryRoot.Children.Remove(Mdl2FileCommands);',
    'main.SetMobilePageCommands(Mdl2FileCommands)',
    'owner?.ClearMobilePageCommands(Mdl2FileCommands)',
    '_mobileCommandsOwner?.TryNavigateMobilePageBack(Mdl2FileCommands)',
    'Mdl2ControlStyles.TryApplyReveal(button, "ButtonRevealStyle")'
)) {
    if (-not $source.Contains($contract)) { throw "Missing desktop/mobile MDL2 command placement contract: $contract" }
}
foreach ($contract in @('return new FontIcon', 'FileIconHelper.GetIconGlyph(fileName)', 'FontFamily = new FontFamily("Segoe MDL2 Assets")')) {
    if (-not $source.Contains($contract)) { throw "File rows must use Windows system file-type glyphs: $contract" }
}
if ($project.SelectNodes('//m:Content[contains(@Include,"File icon")]', $ns).Count -ne 0) { throw 'Unverified legacy file-icon PNG artwork must not be packaged' }
[xml]$chatView = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$chatNs = [Xml.XmlNamespaceManager]::new($chatView.NameTable)
$chatNs.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$previewIcon = $chatView.SelectSingleNode('//*[@x:Name="AttachmentFileIconImage"]', $chatNs)
if ($previewIcon.LocalName -ne 'FontIcon' -or $previewIcon.GetAttribute('FontFamily') -ne 'Segoe MDL2 Assets' -or
    $previewIcon.GetAttribute('Width') -ne '44' -or $previewIcon.GetAttribute('Height') -ne '44') {
    throw 'The compact attachment file icon must use the system font and preserve its 44px bounds'
}
if (-not $source.Contains('Flyout = CreateFileMenu(file)') -or -not $source.Contains('CreateFileMenu(file).ShowAt(row, e.GetPosition(row))')) { throw 'File rows must map the more button and row right-tap to the same menu' }
$main = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/MainPage.xaml.cs') -Raw -Encoding UTF8
foreach ($contract in @('"open_clicked"', '"navigation_completed"', 'ShowContentNavigationFailure(e.SourcePageType, e.Exception)', 'if (!ContentFrame.Navigate(typeof(FileLibraryPage)))', 'new InvalidOperationException("file_navigation_rejected")')) {
    if (-not $main.Contains($contract)) { throw "Missing navigation diagnostic/feedback: $contract" }
}
if ($MetadataPath) {
    $metadata = Get-Content -LiteralPath $MetadataPath -Raw
    if (-not $metadata.Contains('typeof(global::CX_RAI.Views.FileLibraryPage)') -or -not $metadata.Contains('new global::CX_RAI.Views.FileLibraryPage()')) {
        throw 'Built XAML metadata lacks the FileLibraryPage type or activator'
    }
    'PASS: built XAML metadata registers FileLibraryPage and its activator'
}
'PASS: compiled native file page, desktop search-row/mobile shared top-bar commands without a bottom row, navigation feedback and private diagnostic contracts; native pixels require device acceptance'

$navigationSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsPageNavigation.cs'))
$behaviorStart = $navigationSource.IndexOf('    public sealed class SettingsBackHeader : DependencyObject')
if ($behaviorStart -lt 0) { throw 'Missing production settings back-header behavior' }
$open = $navigationSource.IndexOf('{', $behaviorStart)
$end = $open + 1
$depth = 1
while ($depth -gt 0 -and $end -lt $navigationSource.Length) {
    if ($navigationSource[$end] -eq '{') { $depth++ }
    if ($navigationSource[$end] -eq '}') { $depth-- }
    $end++
}
if ($depth -ne 0) { throw 'Production settings back-header extraction failed' }
$behavior = $navigationSource.Substring($behaviorStart, $end - $behaviorStart)
$work = Join-Path $env:TEMP ('cxrai-settings-back-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$behaviorPath = Join-Path $work 'SettingsBackHeader.cs'
[IO.File]::WriteAllText($behaviorPath, "using Windows.UI.Xaml; using CX_RAI.Services; namespace CX_RAI.Views {`n$behavior`n}", [Text.UTF8Encoding]::new($false))
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$iconProbePath = Join-Path $work 'FileTypeGlyphs.cs'
$iconProbeExe = Join-Path $work 'FileTypeGlyphs.exe'
[IO.File]::WriteAllText($iconProbePath, @'
using System;
using CX_RAI.Helpers;
class FileTypeGlyphs {
    static int checks;
    static void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    static void Group(string glyph, params string[] extensions) {
        foreach (string extension in extensions) {
            Check(FileIconHelper.GetIconGlyph("report" + extension) == glyph, "Wrong file-type glyph: " + extension);
            Check(FileIconHelper.GetIconGlyph("REPORT" + extension.ToUpperInvariant()) == glyph, "File-type mapping must ignore extension case: " + extension);
        }
    }
    static int Main() { try {
        Group("\uE8A5", ".docx", ".doc", ".dotx", ".dot", ".odt", ".pdf", ".md", ".markdown", ".rtf", ".txt", ".log", ".ini", ".conf", ".yaml", ".yml", ".json", ".xml", ".html", ".htm");
        Group("\uE8A9", ".xls", ".xlsx", ".xlsm", ".xltx", ".xlt", ".ods", ".csv", ".tsv");
        Group("\uE786", ".ppt", ".pptx", ".potx", ".pot", ".odp");
        Group("\uE8B9", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tiff", ".tif", ".heic", ".heif");
        Group("\uE8D6", ".mp3", ".wav", ".m4a", ".ogg", ".flac", ".aac", ".wma", ".mid", ".midi", ".opus");
        Group("\uE714", ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".m4v", ".ts", ".mpg", ".mpeg", ".3gp", ".wmv", ".wm", ".asf");
        Group("\uE7B8", ".rar", ".zip", ".7z", ".tar", ".gz", ".bz2", ".xz");
        Group("\uE71D", ".exe", ".msi", ".bat", ".cmd", ".com", ".appx", ".appxbundle", ".msix", ".msixbundle");
        Group("\uE7C3", ".unknown", ".ttf", ".otf", ".woff", ".woff2", ".eot", ".fon");
        foreach (string value in new[] { null, "", " ", "README" }) Check(FileIconHelper.GetIconGlyph(value) == "\uE7C3", "Unnamed/untyped file must retain a generic system Page icon");
        foreach (string extension in new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tiff", ".tif", ".heic", ".heif" }) {
            Check(FileIconHelper.IsImageFileName("photo" + extension), "Image preview detection lost: " + extension);
            Check(FileIconHelper.IsImageFileName("PHOTO" + extension.ToUpperInvariant()), "Uppercase image preview detection lost: " + extension);
        }
        foreach (string value in new[] { null, "", "README", "note.pdf", "song.mp3", "photo.png.exe", "book.csv" }) Check(!FileIconHelper.IsImageFileName(value), "Non-image files must not enter image decoding");
        Console.WriteLine("PASS: " + checks + " production file-type/system-MDL2 glyph and image-preview mapping assertions"); return 0;
    } catch (Exception error) { Console.Error.WriteLine(error); return 1; } }
}
'@, [Text.UTF8Encoding]::new($false))
& $compiler /nologo /target:exe /langversion:7.3 "/out:$iconProbeExe" (Join-Path $root 'CX RAI/Helpers/FileIconHelper.cs') $iconProbePath
if ($LASTEXITCODE -ne 0) { throw 'Production file-type glyph mapping compilation failed' }
& $iconProbeExe
if ($LASTEXITCODE -ne 0) { throw 'Production file-type glyph mapping assertions failed' }
$exe = Join-Path $work 'SettingsBackHeader.exe'
& $compiler /nologo /target:exe /langversion:7.3 "/out:$exe" $behaviorPath (Join-Path $root 'CX RAI/Services/DeviceCompatibilityService.cs') (Join-Path $PSScriptRoot 'SettingsBackHeaderHarness.cs')
if ($LASTEXITCODE -ne 0) { throw 'Production settings back-header harness compilation failed' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Production settings back-header/device-policy assertions failed' }

$commandMethods = @(foreach ($methodName in @('FileLibraryPage_Loaded','FileLibraryPage_Unloaded','AttachMobilePageCommands','DetachMobilePageCommands','Mdl2FileBackButton_Click')) {
    $match = [regex]::Match($source, '(?m)^        private void ' + $methodName + '\(')
    if (-not $match.Success) { throw "Missing production file command method: $methodName" }
    $methodOpen = $source.IndexOf('{', $match.Index); $methodEnd = $methodOpen + 1; $methodDepth = 1
    while ($methodDepth -gt 0 -and $methodEnd -lt $source.Length) {
        if ($source[$methodEnd] -eq '{') { $methodDepth++ }
        if ($source[$methodEnd] -eq '}') { $methodDepth-- }
        $methodEnd++
    }
    if ($methodDepth -ne 0) { throw "Unbalanced file command method: $methodName" }
    $source.Substring($match.Index, $methodEnd - $match.Index)
})
$commandTemplate = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'FileLibraryMobileCommandsHarness.cs'))
$commandPath = Join-Path $work 'FileLibraryMobileCommands.cs'
$commandExe = Join-Path $work 'FileLibraryMobileCommands.exe'
[IO.File]::WriteAllText($commandPath, $commandTemplate.Replace('/*PRODUCTION_MOBILE_COMMAND_METHODS*/', ($commandMethods -join "`n")), [Text.UTF8Encoding]::new($false))
& $compiler /nologo /target:exe /langversion:7.3 "/out:$commandExe" $commandPath
if ($LASTEXITCODE -ne 0) { throw 'Production file command lifecycle compilation failed' }
& $commandExe
if ($LASTEXITCODE -ne 0) { throw 'Production file command lifecycle assertions failed' }

$settingsPages = @(Get-ChildItem -LiteralPath (Join-Path $root 'CX RAI/Views') -Filter 'Settings*.xaml' -File | Where-Object { [IO.File]::ReadAllText($_.FullName).Contains('Style="{StaticResource SettingsBackButtonStyle}"') })
if ($settingsPages.Count -ne 12) { throw 'All twelve settings subpages must retain a mobile back route' }
foreach ($settingsPage in $settingsPages) {
    [xml]$settingsView = [IO.File]::ReadAllText($settingsPage.FullName)
    $settingsNs = [Xml.XmlNamespaceManager]::new($settingsView.NameTable)
    $settingsNs.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
    $back = $settingsView.SelectSingleNode('//*[local-name()="Button" and @Click="BackButton_Click"]')
    $header = $back.ParentNode
    if ($header.GetAttribute('SettingsBackHeader.IsMobileOnly', 'using:CX_RAI.Views') -ne 'True' -or $header.GetAttribute('Grid.Row') -ne '0') {
        throw "Mobile-only placement must collapse the whole back row: $($settingsPage.Name)"
    }
    $headerRow = $header.ParentNode.SelectSingleNode('./*[local-name()="Grid.RowDefinitions"]/*[local-name()="RowDefinition"][1]')
    $content = $header.ParentNode.SelectSingleNode('./*[local-name()="ScrollViewer" and @*[name()="Grid.Row"]="1"]')
    if ($headerRow.GetAttribute('Height') -ne 'Auto' -or $headerRow.HasAttribute('MinHeight') -or $null -eq $content) {
        throw "Collapsed desktop back headers must leave no fixed-height row: $($settingsPage.Name)"
    }
    $codeBehind = [IO.File]::ReadAllText($settingsPage.FullName + '.cs')
    if ($codeBehind -notmatch 'if\s*\(Frame\.CanGoBack\)\s*Frame\.GoBack\(\)') { throw "Mobile page back path was removed: $($settingsPage.Name)" }
    if ($settingsPage.Name -eq 'SettingsPersonalizationPage.xaml') { continue }
    $title = $settingsView.SelectSingleNode('//*[local-name()="TextBlock" and (@Style="{StaticResource RaiPageTitleStyle}" or @x:Name="SkillPageTitle")]', $settingsNs)
    if ($null -eq $title -or $title.GetAttribute('TextWrapping') -ne 'Wrap' -or $title.HasAttribute('Height') -or $title.HasAttribute('MaxHeight') -or $title.HasAttribute('Width')) {
        throw "Settings titles must wrap without fixed bounds on narrow desktop/WP: $($settingsPage.Name)"
    }
    if ($settingsPage.Name -eq 'SettingsSkillPage.xaml' -and ($title.ParentNode.LocalName -ne 'Grid' -or $title.GetAttribute('Grid.Column') -ne '1')) {
        throw 'The skill title must receive a finite star-column width rather than horizontal StackPanel measurement'
    }
}
[xml]$settingsHome = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsPage.xaml'))
$homeHeader = $settingsHome.SelectSingleNode('//*[local-name()="StackPanel" and @Tag="PageHeaderSurface"]')
$homeChildren = @($homeHeader.ChildNodes | Where-Object NodeType -eq 'Element')
if ($homeChildren.Count -ne 2 -or $homeChildren[0].LocalName -ne 'TextBlock' -or $homeChildren[1].LocalName -ne 'AutoSuggestBox') {
    throw 'Settings home search must follow its title directly, without the old subtitle or a spacer'
}
if ($homeChildren[0].GetAttribute('TextWrapping') -ne 'Wrap' -or $homeChildren[0].GetAttribute('Margin') -ne '0,0,0,12') { throw 'Settings home title/search spacing must remain compact and allow wrapping' }
'PASS: twelve mobile back handlers and Auto rows; eleven owned subpage titles wrap, skill title has finite width, settings search directly follows its title.'
'LIMIT: exact production placement/device code with XAML layout contracts; native pixel rendering and installed system-back interaction remain device checks.'
