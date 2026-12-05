param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$menus = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$skill = $xaml.SelectSingleNode('//*[@x:Name="SkillSuggestionSurface"]', $ns)
$composer = $xaml.SelectSingleNode('//*[@x:Name="ComposerSurface"]', $ns)
if ($skill.ParentNode -ne $composer.ParentNode -or $skill.GetAttribute('Grid.Row') -ne '0' -or $skill.VerticalAlignment -ne 'Bottom') {
    throw 'Skill menu must use only its own footprint above the composer, not enlarge the entire composer background'
}
$scroll = $xaml.SelectSingleNode('//*[@x:Name="SkillSuggestionScrollViewer"]', $ns)
if ($skill.SelectNodes('*').Count -ne 1 -or $scroll.ParentNode -ne $skill -or $scroll.BorderThickness -ne '0' -or $scroll.Padding -ne '0') {
    throw 'Skill menu must have one surface containing a borderless scroll viewer directly'
}
if ($source.Contains('CreateDesktopMenuSurface(_desktopSkillPanel)')) { throw 'Skill content must not introduce another menu surface' }
$attach = $xaml.SelectSingleNode('//*[@x:Name="AttachFlyout"]', $ns)
$model = $xaml.SelectSingleNode('//*[@x:Name="ModelSelectorFlyout"]', $ns)
if ($attach.LocalName -ne 'MenuFlyout' -or $model.LocalName -ne 'MenuFlyoutSubItem' -or $model.ParentNode -ne $attach) { throw 'The model backing catalog must remain available to existing model and research selection logic' }
foreach ($contract in @('FlyoutPlacementMode.TopEdgeAlignedLeft', '_skillSuggestionFlyout = new Flyout', 'ChatLayoutRoot.Children.Remove(SkillSuggestionSurface)', '_skillSuggestionFlyout.Content = SkillSuggestionSurface', '_skillSuggestionFlyout.ShowAt(AttachMenuAnchor)', 'AttachFlyout.Hide()', 'Windows11VisualStyleService.StyleMenuFlyout(AttachFlyout)')) {
    if (!$source.Contains($contract)) { throw "Missing native menu integration: $contract" }
}
if ($skill.ParentNode.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') -ne 'ChatLayoutRoot') { throw 'The declared skill owner must be the named chat root' }
if ($source.Contains('SkillSuggestionSurface.Parent is Panel')) { throw 'Pre-Loaded Parent can be null while XAML still owns the skill surface' }
if ($source.IndexOf('ChatLayoutRoot.Children.Remove(SkillSuggestionSurface)') -gt $source.IndexOf('_skillSuggestionFlyout.Content = SkillSuggestionSurface')) { throw 'Skill surface must be detached before assignment to the native flyout' }
foreach ($contract in @('AttachButton.Flyout = null;', '_composerAttachFlyout = CreateComposerFlyout', '_composerModelFlyout = new MenuFlyout', '_composerAttachFlyout.ShowAt(AttachMenuAnchor)', '_composerModelFlyout.ShowAt(AttachMenuAnchor)', 'new Flyout', 'CreateDesktopMenuButton(', 'Tag = UiStyleService.IsMdl2 ? "Mdl2ComposerMenuContent" : "CompactMenuSurface"', 'Padding = new Thickness(UiStyleService.IsMdl2 ? 0 : 4)')) {
    if (!$menus.Contains($contract)) { throw "All menus must share the skill surface and explicitly anchored native Flyout host: $contract" }
}
$nativePresenter = $xaml.SelectSingleNode('//*[local-name()="Style" and @*[local-name()="Key"]="Mdl2SkillSuggestionPresenterStyle"]')
if (!$nativePresenter -or $nativePresenter.TargetType -ne 'FlyoutPresenter' -or $nativePresenter.Setter.Property -ne 'Padding' -or $nativePresenter.Setter.Value -ne '{ThemeResource MenuFlyoutPresenterThemePadding}') { throw 'MDL2 menu hosts must retain the native presenter and its native menu padding resource' }
if (($source + $menus).Contains('new Popup')) { throw 'Native animations must not be replaced by custom popups' }
if ($menus -match 'ControlTemplate|Storyboard|DoubleAnimation|AreOpenCloseAnimationsEnabled\s*=\s*false' -or $menus -match 'new Popup') { throw 'Composer menu must keep system Flyout template and open/close motion' }
if (!$source.Contains('_composerAttachFlyout?.Hide();') -or !$source.Contains('_composerModelFlyout?.Hide();')) { throw 'Switching menus and leaving the page must close every native picker' }
if ($menus.Contains('"\u2039  "') -or !$menus.Contains('back.Icon = new SymbolIcon(Symbol.Back);') -or !$source.Contains('_desktopSkillBackButton = CreateComposerBackAction();') -or !$source.Contains('_desktopSkillBackButton.Visibility = fromMenu ? Visibility.Visible : Visibility.Collapsed;')) { throw 'Model and skill menus need one shared back icon; editor mentions must not gain a focus-stealing back row' }

function Method([string]$name, [string]$next) {
    $start = $source.IndexOf('        private ' + $name)
    $end = $source.IndexOf('        private ' + $next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Production menu method moved: $name" }
    $source.Substring($start, $end - $start)
}
$position = Method 'void PositionSkillSuggestions(' 'void CloseSkillSuggestions('
$bounds = Method 'void UpdateDesktopMenuBounds(' 'static TextBlock CreateDesktopMenuHeader('
$opened = Method 'void AttachFlyout_Opened(' 'static Control FindFlyoutPresenter('
$composerBounds = [regex]::Match($menus, '(?s)        private void UpdateComposerMenuBounds\(\).*?(?=        private void OpenComposerAttachMenu\()').Value
if (!$composerBounds) { throw 'Production composer bounds method moved' }
$driver = @"
using System;
using System.Collections.Generic;
enum Visibility { Visible,Collapsed }
static class UiStyleService {public static bool IsMdl2;}
static class Colors {public static readonly object Transparent=new object();}
class SolidColorBrush {public object Color;public SolidColorBrush(object color){Color=color;}}
class Element {public double ActualWidth,ActualHeight,Width,Height=900,MaxHeight;public Visibility Visibility;}
class FrameworkElement:Element {public object Tag;public static readonly object WidthProperty=new object(),MaxHeightProperty=new object();}
class Setter {public object Property,Value;public Setter(object property,object value){Property=property;Value=value;}}
class Style {public List<Setter> Setters=new List<Setter>();public Style(Type target){}public double Read(object property){return (double)Setters.Find(x=>ReferenceEquals(x.Property,property)).Value;}}
class MenuFlyoutPresenter {}
class Flyout {}
class MenuFlyout {}
class ScrollMode {public static object Disabled;}
class ScrollBarVisibility {public static object Disabled,Auto;}
namespace Windows.UI.Xaml.Controls.Primitives {class FlyoutPlacementMode {public static object TopEdgeAlignedLeft,Top;}}
struct CornerRadius {public double Value;public CornerRadius(double value){Value=value;}}
class Control:FrameworkElement {public object Background=new object(),Padding=new object(),BorderThickness=new object(),Template=new object();public CornerRadius CornerRadius;}
class Button:Control {public bool IsEnabled;}
class ContentControl:Control {public object Content;}
class Border:FrameworkElement {public object Child,Background;}
class ScrollViewer:Element {}
class StackPanel {public List<object> Children=new List<object>();}
static class MaterialEffectService {public static bool ShouldOverrideNativeSurface;public static object MenuBrush=new object();public static object CreateMenuBrush(object theme){return theme;}}
static class PointerLightService {public static void InitializePopup(FrameworkElement root){}}
static class ThemeCompatibilityService {public static object GetElementTheme(object owner){return owner;}}
static class DeviceCompatibilityService {public static int WindowsBuildNumber;}
static class ApiInformation {public static bool IsPropertyPresent(string owner,string property){return true;}}
namespace Windows.UI.Xaml.Controls.Primitives {class Popup {public object Child;}}
static class VisualTreeHelper {public static readonly List<Windows.UI.Xaml.Controls.Primitives.Popup> Popups=new List<Windows.UI.Xaml.Controls.Primitives.Popup>();public static IEnumerable<Windows.UI.Xaml.Controls.Primitives.Popup> GetOpenPopups(Window window){return Popups;}}
static class Windows11VisualStyleService {
 public static int Styled;
 public static void StyleFlyoutPresenter(Control presenter){if(presenter==null||UiStyleService.IsMdl2&&!MaterialEffectService.ShouldOverrideNativeSurface)return;Styled++;presenter.Background=MaterialEffectService.MenuBrush;}
 public static void StyleCompactMenuPresenter(Control presenter){Styled++;presenter.Background=new SolidColorBrush(Colors.Transparent);}
}
class Window {public static Window Current=new Window();public Element Bounds=new Element{Width=900};}
static class LocalComputerService {public static bool IsSupported=true;}
class Probe {
 public double ActualWidth;
 public bool IsDesktopDevice=true;public int SkillFrameUpdates;
 public Flyout _skillSuggestionFlyout=new Flyout();public Control SkillPresenter=new ContentControl();
 public Element ComposerInputGrid=new Element(),MessageArea=new Element(),SkillSuggestionSurface=new Element(),SkillSuggestionScrollViewer=new Element(),AttachMenuAnchor=new Element();
 public Border _composerAttachSurface=new Border{Child=new ScrollViewer()};
 public Flyout _composerAttachFlyout=new Flyout();
 public Button _composerAgentAction=new Button();
 public bool _isNavigatedAway;public bool _isSending,_isStreaming,_workingDirectoryEnabled;
 $position
 $bounds
 $composerBounds
 $opened
 static Control FindFlyoutPresenter(object root){return root as Control;}
 Control FindSkillSuggestionPresenter(){return SkillPresenter;}
 void UpdateSkillSuggestionFrame(bool inFlyout){SkillFrameUpdates++;}
 public void OpenMenus(object sender){AttachFlyout_Opened(sender,null);}
 public void UpdateFallback(){PositionSkillSuggestions();}
 public void Layout(double width,double height){ActualWidth=width;Window.Current.Bounds.Width=width;ComposerInputGrid.ActualWidth=Math.Max(0,width-16);MessageArea.ActualHeight=height;SkillSuggestionSurface.Visibility=Visibility.Visible;UpdateDesktopMenuBounds();}
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static bool Transparent(object brush){return brush is SolidColorBrush&&ReferenceEquals(((SolidColorBrush)brush).Color,Colors.Transparent);}
 static void MaterialOwnership(){
  foreach(bool mdl2 in new[]{false,true})foreach(int build in new[]{14393,19045,22631})foreach(string kind in new[]{"default","acrylic","mica","native","gaussian","off","acrylic-parameters","preview"}){
   UiStyleService.IsMdl2=mdl2;DeviceCompatibilityService.WindowsBuildNumber=build;MaterialEffectService.ShouldOverrideNativeSurface=!mdl2||kind!="default";MaterialEffectService.MenuBrush=new object();Windows11VisualStyleService.Styled=0;
   var p=new Probe();p.Layout(360,480);
    p._composerAttachSurface.Tag=mdl2?"Mdl2ComposerMenuContent":"CompactMenuSurface";
    var attach=new ContentControl{Content=p._composerAttachSurface};var model=new Control();var original=attach.Background;var padding=attach.Padding;var border=attach.BorderThickness;var template=attach.Template;
   VisualTreeHelper.Popups.Clear();VisualTreeHelper.Popups.Add(new Windows.UI.Xaml.Controls.Primitives.Popup{Child=attach});VisualTreeHelper.Popups.Add(new Windows.UI.Xaml.Controls.Primitives.Popup{Child=model});
   p.OpenMenus(new Flyout());
   if(mdl2){
     Check(Transparent(p._composerAttachSurface.Background),"MDL2 keeps the custom composer surface transparent");
     Check(kind=="default"?ReferenceEquals(attach.Background,original)&&Windows11VisualStyleService.Styled==0:ReferenceEquals(attach.Background,MaterialEffectService.MenuBrush)&&ReferenceEquals(model.Background,MaterialEffectService.MenuBrush)&&Windows11VisualStyleService.Styled==2,"Default native background stays untouched; explicit material reaches each outer presenter");
    Check(ReferenceEquals(attach.Padding,padding)&&ReferenceEquals(attach.BorderThickness,border)&&ReferenceEquals(attach.Template,template)&&attach.CornerRadius.Value==0&&model.CornerRadius.Value==0,"Material routing never changes MDL2 padding, border, template or Win11 corner shape");
   }else{
     Check(ReferenceEquals(p._composerAttachSurface.Background,p)&&Transparent(attach.Background),"Current compact popup has one inner owner and transparent outer presenter");
    Check(attach.CornerRadius.Value==(build>=22000?8:0),"Current keeps its existing OS-dependent menu corners");
   }
   var skillBackground=p.SkillPresenter.Background;Windows11VisualStyleService.Styled=0;p.OpenMenus(p._skillSuggestionFlyout);
   Check(p.SkillFrameUpdates==1,"Skill popup refreshes its transparent content frame before styling the owning presenter");
   Check(mdl2&&kind=="default"?ReferenceEquals(p.SkillPresenter.Background,skillBackground)&&Windows11VisualStyleService.Styled==0:ReferenceEquals(p.SkillPresenter.Background,MaterialEffectService.MenuBrush)&&Windows11VisualStyleService.Styled==1,"Skill popup routes every explicit material to its single outer presenter");
  }
 }
 static int Main(){try{var p=new Probe();foreach(bool mdl2 in new[]{false,true}){UiStyleService.IsMdl2=mdl2;foreach(double width in new[]{0d,8d,16d,32d,240d,260d,360d,600d,1120d,1900d})foreach(double height in new[]{0d,12d,22d,32d,80d,240d,700d}){
  p.Layout(width,height);
  Check(p.SkillSuggestionSurface.Width==Math.Min(260,Math.Max(0,width-16)),"skill menu spills horizontally or loses useful width");
  Check(p.SkillSuggestionSurface.MaxHeight==Math.Min(520,Math.Max(0,height-12)),"skill menu must be taller but clipped to short viewports");
  Check(p.SkillSuggestionScrollViewer.MaxHeight==Math.Max(0,Math.Min(510,height-22)),"skill list must use its native scroll limit");
  Check(p.AttachMenuAnchor.Width==Math.Max(0,Math.Min(260,width-16)),"native attach anchor must stay inside the chat column");
  Check(p._composerAttachSurface.Width==p.AttachMenuAnchor.Width,"native menu stays within the chat column");
  Check(p._composerAttachSurface.MaxHeight==Math.Max(0,Math.Min(520,height-16)),"native menu scrolls within the conversation height");
  Check(((ScrollViewer)p._composerAttachSurface.Child).MaxHeight==Math.Max(0,p._composerAttachSurface.MaxHeight-8),"native menu content scrolls inside its surface");
 }
 p.Layout(1120,700);Check(p.SkillSuggestionSurface.MaxHeight>300&&p.SkillSuggestionScrollViewer.MaxHeight>300,"new skill menu must expose more functions before scrolling");
 p.ComposerInputGrid.ActualWidth=0;p.ActualWidth=240;p.Layout(240,240);p.ComposerInputGrid.ActualWidth=0;p.UpdateFallback();Check(p.SkillSuggestionSurface.Width==224,"unmeasured composer uses a safe page width fallback");
 }
 MaterialOwnership();
 Console.WriteLine("PASS: "+checks+" exact production native-menu bounds and single-owner routing assertions across Current/MDL2, WP/Win10/Win11 and explicit material kinds (not native pixel acceptance)");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}

}
"@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-menu-placement-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name, [string]$text, [bool]$expected) {
    $path = Join-Path $work ($name + '.cs'); $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe "/out:$exe" $path
    if ($LASTEXITCODE) { throw "Menu extraction compile failed: $name" }
    try { $ErrorActionPreference='Continue'; $output=& $exe 2>&1; $code=$LASTEXITCODE } finally { $ErrorActionPreference='Stop' }
    if (($code -eq 0) -ne $expected) { throw "Menu case failed: $name $output" }
    if ($expected) { $output } else { "PASS: caught menu mutation $name" }
}
Execute 'production' $driver $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('wide-skill-surface','Math.Min(260, availableWidth)','Math.Max(260, availableWidth)'),
        @('unbounded-skill-height','Math.Min(510, availableHeight - 10)','510'),
        @('button-centered-anchor','Math.Max(0, Math.Min(260, available))','40'),
        @('unbounded-menu-width','surface.Width = AttachMenuAnchor.Width;','surface.Width = 900;'),
        @('unbounded-model-height','Math.Min(520, MessageArea.ActualHeight - 16)','520'),
        @('old-short-skill-menu','Math.Min(520, availableHeight)','Math.Min(300, availableHeight)'),
        @('ignore-explicit-mdl2-material','if (UiStyleService.IsMdl2 && !MaterialEffectService.ShouldOverrideNativeSurface) return;','if (UiStyleService.IsMdl2) return;'),
        @('round-mdl2-on-win11','                if (UiStyleService.IsMdl2) return;','')
    )) {
        $changed = $driver.Replace($mutation[1], $mutation[2])
        if ($changed -ceq $driver) { throw 'Menu mutation anchor missing' }
        Execute $mutation[0] $changed $false
    }
}
