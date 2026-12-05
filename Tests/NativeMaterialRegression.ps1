$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs')
$start = $service.IndexOf('private static void ObservePage(')
$end = $service.IndexOf('private static void Page_Loaded(', $start)
$observe = $service.Substring($start, $end - $start)
if ($observe.IndexOf('ApplyWindows11Background(page)') -gt $observe.IndexOf('if (!shouldSubscribe)')) { throw 'Cached pages must be styled before returning to navigation' }
if ($service.Contains('parentVisual.Children.InsertAtTop') -or $service.Contains('CreateSpriteVisual()')) { throw 'Do not draw a fake backdrop over the XAML root' }
if (-not $service.Contains('window.Activated -= Window_Activated')) { throw 'Window teardown must detach its activation listener' }
$material = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/MaterialEffectService.cs')
if (-not $material.Contains('tint + ":" + defaultOpacity')) { throw 'Semantic header colors need distinct cached brushes' }
$main = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.xaml.cs')
if ($main.Contains('TopBar.Background = ResolveTopBarBrush')) { throw 'Session/title changes must not replace native material with solid color' }
if (-not $main.Contains('SetPageHeaderBackground(TopBar')) { throw 'Missing native header integration' }
[xml]$xaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.xaml')
$ns = New-Object System.Xml.XmlNamespaceManager($xaml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
if ($xaml.SelectSingleNode('//*[@x:Name="TopBar"]', $ns).Tag -ne 'PageHeaderSurface') { throw 'Topbar must participate in theme/material refresh' }
[xml]$chatXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml')
$overlay = $chatXaml.SelectSingleNode('//*[@x:Name="InitialSessionLoadingOverlay"]', $ns)
if ($null -eq $overlay -or $overlay.Tag -ne 'PageHeaderSurface') { throw 'Chat loading cover must retain native material' }
$chatSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
$showStart = $chatSource.IndexOf('private void ShowInitialSessionLoading(')
$showEnd = $chatSource.IndexOf('private void HideInitialSessionLoading(', $showStart)
$show = $chatSource.Substring($showStart, $showEnd - $showStart)
if ($show.IndexOf('Windows11VisualStyleService.RefreshElement(InitialSessionLoadingOverlay)') -lt 0 -or
    $show.IndexOf('Windows11VisualStyleService.RefreshElement(InitialSessionLoadingOverlay)') -gt $show.IndexOf('InitialSessionLoadingOverlay.Visibility = Visibility.Visible')) {
    throw 'Loading cover must refresh material before becoming visible'
}
'PASS: material prepaint, cached pages, native loading cover, semantic header cache and OS fallback contracts (visual stress test remains required)'
