param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$sidebar = $xaml.SelectSingleNode('//*[@x:Name="SidebarPanel"]', $ns)
$backdrop = $xaml.SelectSingleNode('//*[@x:Name="SidebarOverlayBackdrop"]', $ns)
if ($null -eq $backdrop -or $backdrop.ParentNode -ne $sidebar) { throw 'Floating sidebar needs a local underlay' }
$visuals = @($sidebar.ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and -not $_.LocalName.Contains('.') })
if ($visuals[0] -ne $backdrop) { throw 'Underlay must paint behind all sidebar controls' }
if ($backdrop.GetAttribute('Grid.RowSpan') -ne '5' -or $backdrop.IsHitTestVisible -ne 'False') { throw 'Underlay must cover all rows without intercepting input' }
if ($backdrop.Background -ne '{ThemeResource ApplicationPageBackgroundThemeBrush}' -or $backdrop.Tag -ne 'SidebarOverlaySurface') { throw 'Underlay must have a dedicated material role, not a material-cleared header role' }
if ($backdrop.SelectSingleNode('*[local-name()="Border"]').Tag -ne 'SidebarOverlayImageSurface') { throw 'Custom image needs its own brightness base above chat pixels' }
$material = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs'))
foreach ($contract in @('overlay.Tag as string == "SidebarOverlaySurface"', 'ApplySidebarOverlayBackground(overlay)', 'BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface)')) {
    if (!$material.Contains($contract)) { throw "Floating material integration missing: $contract" }
}
$show = [regex]::Match($source, 'private void ShowSidebar\(\)[\s\S]*?private void HideSidebar\(').Value
if ($show.Contains('Windows11VisualStyleService.RefreshElement(SidebarPanel)')) { throw 'Opening the sidebar must not traverse every session visual' }
$prepareIndex = $show.IndexOf('PrepareSidebarSurface();')
if ($prepareIndex -lt 0 -or $prepareIndex -gt $show.IndexOf('storyboard.Begin()')) { throw 'Bounded material preparation must occur before the overlay animation starts' }
$background = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs'))
foreach ($contract in @('GetOpaqueSurfaceBrush(surface)', 'GetOpaqueSurfaceBrush(element)', 'GetOpaqueSurfaceBrush(header)', 'ThemeCompatibilityService.GetElementTheme(surface)', 'ThemeCompatibilityService.GetElementTheme(element)')) {
    if (!$background.Contains($contract)) { throw "Old-system theme surface integration missing: $contract" }
}

function Method([string]$name, [string]$next) {
    $start = $source.IndexOf('        private void ' + $name + '(')
    $end = $source.IndexOf('        ' + $next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Production sidebar method moved: $name" }
    $source.Substring($start, $end - $start)
}
$layout = Method 'UpdateSidebarLayout' 'private void StopSidebarAnimation('
$stop = Method 'StopSidebarAnimation' 'protected override void OnNavigatedFrom('
$driver = @"
using System;
enum Visibility { Visible, Collapsed }
class GridLength { public double Value; public GridLength(double value){Value=value;} }
class Element { public double Width,Opacity,TranslateX; public Visibility Visibility; }
class Column { public GridLength Width=new GridLength(0); }
class Storyboard { public int Stops; public void Stop(){Stops++;} }
static class UiStyleService { public static bool IsMdl2; }
class Probe {
 const double SidebarWidth=300;
 public double _activeSidebarWidth;
 public bool _isSidebarPinned,_isSidebarOpen,_isAnimating;
 public bool UsesCompactSidebar;
 public Storyboard _activeSidebarStoryboard;
 public Element SidebarPanel=new Element(),SidebarOverlay=new Element(),SidebarOverlayBackdrop=new Element(),SidebarTransform=new Element();
 public Column SidebarColumn=new Column();
 public double Mdl2Width;
 private void UpdateMdl2SidebarLayout(double width){Mdl2Width=width;}
 $layout
 $stop
 public void Size(double width){UpdateSidebarLayout(width);}
}
class Program {
 static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static int Main(){try{
  var classic=new Probe();UiStyleService.IsMdl2=true;classic.Size(900);
  Check(classic.Mdl2Width==900&&classic.SidebarPanel.Width==0,"MDL2 routes to native SplitView layout without running the current shell");
  UiStyleService.IsMdl2=false;
  var compact=new Probe();compact.UsesCompactSidebar=true;compact.Size(900);
  Check(compact.Mdl2Width==900&&compact.SidebarPanel.Width==0,"Desktop current appearance must route to the native compact SplitView");
  var page=new Probe();page.Size(1400);
  Check(page._isSidebarPinned&&page.SidebarOverlayBackdrop.Visibility==Visibility.Collapsed,"wide sidebar preserves shared material");
  var animation=new Storyboard();page._activeSidebarStoryboard=animation;page._isAnimating=true;page.Size(600);
  Check(!page._isSidebarPinned&&!page._isSidebarOpen&&page.SidebarPanel.Visibility==Visibility.Collapsed,"wide-to-narrow auto collapse");
  Check(page.SidebarOverlayBackdrop.Visibility==Visibility.Visible,"narrow sidebar underlay is ready before reopening");
  Check(animation.Stops==1&&!page._isAnimating&&page.SidebarColumn.Width.Value==0,"auto collapse releases holding animation");
  page._isSidebarOpen=true;page.SidebarPanel.Visibility=Visibility.Visible;page.Size(580);
  Check(page._isSidebarOpen&&page.SidebarOverlayBackdrop.Visibility==Visibility.Visible,"open narrow sidebar stays opaque on resize");
  page.Size(1400);Check(page._isSidebarPinned&&page.SidebarOverlayBackdrop.Visibility==Visibility.Collapsed,"returning to pinned sidebar restores material");
  for(int i=0;i<1000;i++){page.Size(600);Check(page.SidebarOverlayBackdrop.Visibility==Visibility.Visible,"repeated collapse underlay");page.Size(1400);Check(page.SidebarOverlayBackdrop.Visibility==Visibility.Collapsed,"repeated pin material");}
  page.Size(200);Check(page._activeSidebarWidth>=200-24,"small width retains usable sidebar");
  Console.WriteLine("PASS: "+checks+" production sidebar layout assertions; XAML underlay order/theme/input contracts (not native pixel acceptance)");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-sidebar-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name, [string]$body, [bool]$expected) {
    $path = Join-Path $work ($name + '.cs'); $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($path, $body, [Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe "/out:$exe" $path
    if ($LASTEXITCODE) { throw "Sidebar extraction compile failed: $name" }
    try { $ErrorActionPreference='Continue'; $output=& $exe 2>&1; $code=$LASTEXITCODE } finally { $ErrorActionPreference='Stop' }
    if (($code -eq 0) -ne $expected) { throw "Sidebar case failed: $name $output" }
    if ($expected) { $output } else { "PASS: caught sidebar mutation $name" }
}
Execute 'production' $driver $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('always-transparent', 'shouldPinSidebar ? Visibility.Collapsed : Visibility.Visible', 'Visibility.Collapsed'),
        @('pinned-opaque', 'shouldPinSidebar ? Visibility.Collapsed : Visibility.Visible', 'Visibility.Visible'),
        @('no-animation-stop', 'try { storyboard.Stop(); }', 'try { }'),
        @('missing-desktop-compact-route', 'UiStyleService.IsMdl2 || UsesCompactSidebar', 'UiStyleService.IsMdl2')
    )) {
        $changed = $driver.Replace($mutation[1], $mutation[2])
        if ($changed -ceq $driver) { throw 'Sidebar mutation anchor missing' }
        Execute $mutation[0] $changed $false
    }
}
