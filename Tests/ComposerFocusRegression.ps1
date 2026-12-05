param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$appearance = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.Appearance.cs'))
function Method([string]$first, [string]$next) {
    $start = $source.IndexOf('        private ' + $first)
    $end = $source.IndexOf('        private ' + $next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Method moved: $first" }
    $source.Substring($start, $end - $start)
}
$show = Method 'void ShowSkillSuggestions(' 'void PositionSkillSuggestions('
$close = Method 'void CloseSkillSuggestions(' 'void SkillSuggestions_KeyDown('
$closed = [regex]::Match($source, '_skillSuggestionFlyout.Closed \+= \(sender, args\) =>\s*\{([\s\S]*?)\r?\n            \};').Groups[1].Value
if (!$closed -or !$source.Contains('ShowSkillSuggestions(fromMenu);')) { throw 'Shared picker ownership wiring missing' }
if ($show.Contains('.Focus(')) { throw 'Showing suggestions must not force focus or change the caret' }
$frameStart = $appearance.IndexOf('        private void UpdateSkillSuggestionFrame(')
$frameEnd = $appearance.IndexOf('        private Control FindSkillSuggestionPresenter(', $frameStart + 1)
if ($frameStart -lt 0 -or $frameEnd -le $frameStart) { throw 'Skill surface ownership method moved' }
$frame = $appearance.Substring($frameStart, $frameEnd - $frameStart)
$opened = Method 'void AttachFlyout_Opened(' 'static Control FindFlyoutPresenter('
if ($opened.Contains('SkillSuggestionSurface.Background =')) { throw 'Flyout Opened must not repaint the inner skill surface over its native presenter' }
$driver = @"
using System;
using System.Collections.Generic;
enum Visibility { Collapsed, Visible }
enum HorizontalAlignment { Left, Stretch }
enum VerticalAlignment { Bottom, Stretch }
struct Thickness { public double Left,Top,Right,Bottom; public Thickness(double v):this(v,v,v,v){} public Thickness(double l,double t,double r,double b){Left=l;Top=t;Right=r;Bottom=b;} }
struct CornerRadius {public double Value;public CornerRadius(double value){Value=value;}}
namespace Windows.UI {static class Colors {public static readonly object Transparent=new object();}}
class SolidColorBrush {public object Color;public SolidColorBrush(object color){Color=color;}}
class Element { public Visibility Visibility; public Thickness Margin,Padding,BorderThickness; public CornerRadius CornerRadius;public object Background,BorderBrush,Tag; public HorizontalAlignment HorizontalAlignment; public VerticalAlignment VerticalAlignment; }
static class UiStyleService {public static bool IsMdl2;}
class MaterialBrush {public string Kind;public object Theme;}
static class MaterialEffectService {public static string Kind;public static bool ShouldOverrideNativeSurface;public static MaterialBrush MenuBrush;public static object CreateMenuBrush(object theme){return MenuBrush=new MaterialBrush{Kind=Kind,Theme=theme};}}
static class ThemeCompatibilityService {public static object Theme;public static object GetElementTheme(object element){return Theme;}}
static class Mdl2ThemeResources {public static Element Apply(Element element,string property,string resource){return element;}}
class Grid { public List<Element> Children=new List<Element>(); }
class Flyout {
 public object Content; public int Opens,Hides; public bool IsOpen; public Action Closed; readonly Queue<Action> pending=new Queue<Action>();
 public void ShowAt(Element anchor){Opens++;IsOpen=true;}
 public void Hide(){Hides++;if(IsOpen){IsOpen=false;pending.Enqueue(()=>Closed());}}
 public void Flush(){while(pending.Count>0)pending.Dequeue()();}
}
class Probe {
 bool _skillSuggestionUsesFlyout=true,_skillSuggestionOpen,_skillSuggestionsFromMenu,_skillMentionSelectionCommitted;
 int _skillSuggestionVersion,_skillMentionStart;
 public readonly Element _desktopSkillBackButton=new Element();
 public readonly Element _skillPickerOptions=new Element();public bool CanChooseComposerSkills=true;public void UpdateSkillChatActions(bool menu){}
 public readonly Grid ChatLayoutRoot=new Grid(); public readonly Element SkillSuggestionSurface=new Element(),AttachMenuAnchor=new Element(); public readonly Flyout _skillSuggestionFlyout=new Flyout();
 public Probe(){_skillSuggestionFlyout.Content=SkillSuggestionSurface;_skillSuggestionFlyout.Closed=()=>{$closed};}
 static CornerRadius MessageCorner(double current){return new CornerRadius(UiStyleService.IsMdl2?0:current);}
 $frame
 $show
 $close
 public void Show(bool menu){_skillSuggestionsFromMenu=menu;ShowSkillSuggestions(menu);}
 public void Close(){CloseSkillSuggestions();}
 public bool Open=>_skillSuggestionOpen;
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Inline(Probe p){Check(p.Open&&p.SkillSuggestionSurface.Visibility==Visibility.Visible,"Inline suggestions are visible");Check(p.ChatLayoutRoot.Children.Contains(p.SkillSuggestionSurface)&&p._skillSuggestionFlyout.Content==null,"Typed suggestions belong to the page, not the focus-taking flyout");Check(p.SkillSuggestionSurface.VerticalAlignment==VerticalAlignment.Bottom&&p.SkillSuggestionSurface.Margin.Bottom==6,"Typed suggestions stay above the composer");Check(p._desktopSkillBackButton.Visibility==Visibility.Collapsed,"Typed mentions must not gain a back button");Check(ReferenceEquals(p.SkillSuggestionSurface.Background,MaterialEffectService.MenuBrush)&&p.SkillSuggestionSurface.Padding.Left==4,"Inline suggestions own exactly their own surface");Check(MaterialEffectService.MenuBrush.Kind==MaterialEffectService.Kind&&ReferenceEquals(MaterialEffectService.MenuBrush.Theme,ThemeCompatibilityService.Theme),"Inline suggestions use the selected material with the minimum-version theme resolver");}
 static void NativeSurface(Probe p){var brush=p.SkillSuggestionSurface.Background as SolidColorBrush;Check(brush!=null&&ReferenceEquals(brush.Color,Windows.UI.Colors.Transparent)&&p.SkillSuggestionSurface.Padding.Left==0&&p.SkillSuggestionSurface.BorderThickness.Left==0&&p.SkillSuggestionSurface.CornerRadius.Value==0,"The native skill presenter owns the only popup surface in both appearances");}
 static int Main(){try{
 foreach(bool mdl2 in new[]{false,true})foreach(string material in new[]{"default","acrylic","mica","native","gaussian","off","acrylic-parameters","preview"})foreach(string theme in new[]{"light","dark"}){UiStyleService.IsMdl2=mdl2;MaterialEffectService.Kind=material;MaterialEffectService.ShouldOverrideNativeSurface=!mdl2||material!="default";ThemeCompatibilityService.Theme=new object();
 var p=new Probe();p.Show(false);Inline(p);Check(p._skillSuggestionFlyout.Opens==0,"Typing @ must never invoke Flyout.ShowAt");
 p.Show(false);Inline(p);Check(p.ChatLayoutRoot.Children.Count==1,"Filtering must not duplicate or reparent the surface");
 p.Close();Check(!p.Open&&p.SkillSuggestionSurface.Visibility==Visibility.Collapsed,"Escape/dismiss hides inline suggestions");
 p.Show(true);Check(p._skillSuggestionFlyout.Opens==1&&p._skillSuggestionFlyout.Content==p.SkillSuggestionSurface&&!p.ChatLayoutRoot.Children.Contains(p.SkillSuggestionSurface),"Explicit + menu retains the native flyout");NativeSurface(p);
 Check(p._desktopSkillBackButton.Visibility==Visibility.Visible,"Explicit skill menu needs its top back row");
 p.Show(false);Inline(p);p._skillSuggestionFlyout.Flush();Inline(p);Check(p._skillSuggestionFlyout.Opens==1,"A late flyout Closed event must not steal or dismiss the typed picker");
 p.Close();p.Show(true);Check(p._skillSuggestionFlyout.Opens==2,"Explicit menu can reopen after typed picker");NativeSurface(p);p.Close();p._skillSuggestionFlyout.Flush();Check(!p.Open&&p.SkillSuggestionSurface.Visibility==Visibility.Collapsed,"Native picker closes normally");
 p.Show(false);Inline(p);Check(p._skillSuggestionFlyout.Opens==2,"Typing after menu dismissal still keeps editor ownership");
 }
 Console.WriteLine("PASS: "+checks+" exact production picker ownership/single-surface/close assertions across Current/MDL2, light/dark and all explicit materials; keyboard focus pixels and IME require user acceptance");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-focus-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name, [string]$text, [bool]$expected) {
    $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
    [IO.File]::WriteAllText($path,$text,[Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe "/out:$exe" $path
    if ($LASTEXITCODE) { throw "Focus harness compilation failed: $name" }
    try { $ErrorActionPreference='Continue';$output=& $exe 2>&1;$code=$LASTEXITCODE } finally { $ErrorActionPreference='Stop' }
    if (($code -eq 0) -ne $expected) { throw "Focus case failed: $name $output" }
    if ($expected) { $output } else { "PASS: caught focus mutation $name" }
}
Execute 'production' $driver $true
if ($VerifyMutations) {
    foreach ($m in @(
        @('typed-flyout','if (fromMenu) _skillSuggestionFlyout.ShowAt(AttachMenuAnchor);','_skillSuggestionFlyout.ShowAt(AttachMenuAnchor);'),
        @('stale-close','if (!_skillSuggestionUsesFlyout) return;',''),
        @('inline-not-dismissed','else SkillSuggestionSurface.Visibility = Visibility.Collapsed;',''),
        @('popup-inner-double-material','SkillSuggestionSurface.Background = inFlyout','SkillSuggestionSurface.Background = inFlyout && !(UiStyleService.IsMdl2 && MaterialEffectService.ShouldOverrideNativeSurface)'),
        @('inline-ignores-material',': MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(this))',': new SolidColorBrush(Windows.UI.Colors.Transparent)'),
        @('inline-bypasses-legacy-theme','MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(this))','MaterialEffectService.CreateMenuBrush(null)')
    )) {
        $changed=$driver.Replace($m[1],$m[2]);if($changed -ceq $driver){throw "Mutation anchor missing: $($m[0])"}
        Execute $m[0] $changed $false
    }
}
