$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$main = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/MainPage.xaml') -Raw -Encoding UTF8
$ns = [System.Xml.XmlNamespaceManager]::new($main.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$button = $main.SelectSingleNode('//*[@x:Name="FileLibraryButton"]', $ns)
if ($null -eq $button) { throw 'Missing file library button' }
if ($main.SelectNodes('//*[@x:Name="FileLibraryButton"]', $ns).Count -ne 1) { throw 'Duplicate file library entry' }
if ($button.SelectSingleNode('ancestor::*[@x:Name="SidebarScrollViewer"]', $ns)) { throw 'File library entry must dock in the user bar, not remain in the sidebar' }
if ($button.SelectSingleNode('.//*[local-name()="TextBlock"]', $ns)) { throw 'File library entry must keep the icon only' }
$settings = $main.SelectSingleNode('//*[@x:Name="SettingsButton"]', $ns)
if ($null -eq $settings -or $button.ParentNode -ne $settings.ParentNode) { throw 'File library entry must share the bottom user bar with settings' }
if ([int]$button.GetAttribute('Grid.Column') -ge [int]$settings.GetAttribute('Grid.Column')) { throw 'File library entry must sit left of settings' }
[xml]$chat = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/ChatPage.xaml') -Raw -Encoding UTF8
$chatNs = [System.Xml.XmlNamespaceManager]::new($chat.NameTable)
$chatNs.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$input = $chat.SelectSingleNode('//*[@x:Name="InputTextBox"]', $chatNs)
if ($input.LocalName -ne 'ChatInputTextBox' -or $input.TextAlignment -ne 'Left') { throw 'Composer must use native placeholder-aligned TextBox' }
$source = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Controls/ChatInputTextBox.cs') -Raw -Encoding UTF8
foreach ($contract in @('DefaultStyleKey = typeof(TextBox)', 'placeholder.VerticalAlignment = VerticalAlignment.Stretch', 'text.TextAlignment = TextAlignment.Left')) {
    if (-not $source.Contains($contract)) { throw "Missing native placeholder contract: $contract" }
}
if ($source.Contains('new Thickness(Padding.Left, 0, Padding.Right, 0)')) { throw 'Placeholder padding must retain its native binding to the editor/caret padding' }
$search = $main.SelectSingleNode('//*[@x:Name="SearchBox"]', $ns)
if ($search.TextBoxStyle -ne '{StaticResource SidebarSearchTextBoxStyle}') { throw 'Sidebar search must style the real native editor, not only the AutoSuggestBox wrapper' }
$searchStyle = $main.SelectSingleNode('//*[@x:Key="SidebarSearchTextBoxStyle"]', $ns)
if ($searchStyle.BasedOn -ne '{StaticResource AutoSuggestBoxTextBoxStyle}') { throw 'Sidebar search must retain the native query-icon/editing template' }
foreach ($pair in @(@('FontSize','13'),@('MinHeight','36'),@('Padding','10,8,10,8'))) {
    if ($searchStyle.SelectSingleNode('*[@Property="' + $pair[0] + '"]').Value -ne $pair[1]) { throw "Sidebar editor metrics missing: $($pair[0])" }
}
$page = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/MainPage.xaml.cs') -Raw -Encoding UTF8
$constructor = [regex]::Match($page, 'public MainPage\(\)[\s\S]*?private bool _initialized').Value
if (-not $constructor.Contains('LoadCachedSessionsImmediately();') -or $constructor.IndexOf('LoadCachedSessionsImmediately();') -gt $constructor.IndexOf('Loaded += MainPage_Loaded;')) { throw 'Cached sessions must render before Loaded/server synchronization' }
$cacheLoad = [regex]::Match($page, 'private void LoadCachedSessionsImmediately\(\)[\s\S]*?private async System.Threading.Tasks.Task RefreshSessionsFromServer').Value
if (-not $cacheLoad.Contains('LoadSessionsFromCache()') -or -not $cacheLoad.Contains('RefreshSessionList();') -or $cacheLoad.Contains('GetSessionsAsync()')) { throw 'Cache-first path must render without a server request' }
$loaded = [regex]::Match($page, 'private void MainPage_Loaded\([^)]*\)[\s\S]*?public async System.Threading.Tasks.Task OpenPendingSharedFileAsync').Value
if (-not $loaded.Contains('RefreshSessionsFromServer()')) { throw 'Loaded must schedule a background session refresh' }
'PASS: XAML structure, icon-only file entry beside settings, native placeholder alignment contracts (static cache-first contract; not a timing/device test)'

$scan = $main.SelectSingleNode('//*[@x:Name="ScanLoginButton"]', $ns)
$icon = $main.SelectSingleNode('//*[@x:Key="SidebarQrScannerIconTemplate"]/*[local-name()="Path"]', $ns)
if (-not $page.Contains('ScanLoginButton.Content = CreateSidebarQrScannerIcon();')) { throw 'Scanner button must create an independent template instance' }
$compact = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/MainPage.CompactSidebar.cs') -Raw -Encoding UTF8
if (-not $compact.Contains('SidebarContentArea.Margin = new Thickness(8, 0, 8, 0);') -or $compact.Contains('Grid.SetColumn(_compactSidebarResize,') -or
    -not $compact.Contains('_compactSidebarResize.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;')) {
    throw 'Desktop sidebar contents must have equal horizontal insets with the resize control overlaid on the open pane'
}
if (-not $compact.Contains('Resources["SidebarQrScannerIconTemplate"]).LoadContent()') -or $compact -match 'Data\s*=\s*(?:path|SidebarQrScannerIcon)\.Data') { throw 'Scanner/animation Geometry cannot have multiple owners' }
if ($null -eq $icon -or -not $icon.GetAttribute('Data').StartsWith('M0 200 L0 0 L200 0 L200 80 L80 80 L80 200 L0 200 Z')) { throw 'Sidebar scanner icon must use the provided Material QR scanner vector' }
if ($icon.Fill -ne '{ThemeResource SystemControlForegroundBaseHighBrush}') { throw 'Scanner icon must follow light/dark theme' }

if ($icon.Stretch -ne 'Uniform' -or $icon.Width -ne '18' -or $icon.Height -ne '18') { throw 'QR vector must be optically balanced in the 18px viewport without shrinking its 40px hit target' }
if ($icon.GetAttribute('Data').Contains('-')) { throw 'QR path cannot have negative coordinates that clip in the native icon template' }
