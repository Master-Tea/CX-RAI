param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$menus = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
function Method([string]$source, [string]$name) {
    $match = [regex]::Match($source, '(?m)^        private [^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    if (!$match.Success) { throw "Missing production method: $name" }
    $masked = [regex]::Replace($source, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''', [Text.RegularExpressions.MatchEvaluator]{param($m) ' ' * $m.Length})
    $open = $masked.IndexOf('{', $match.Index); $depth = 1; $end = $open + 1
    $arrow = $masked.IndexOf('=>', $match.Index)
    if ($arrow -ge 0 -and $arrow -lt $open) { return $source.Substring($match.Index, $masked.IndexOf(';', $arrow) - $match.Index + 1) }
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }; if ($masked[$end] -eq '}') { $depth-- }; $end++
    }
    if ($depth) { throw "Unbalanced production method: $name" }
    $source.Substring($match.Index, $end - $match.Index)
}
if ($menus.Contains('_composerApprovalAction') -or $menus.Contains('"command_approval"')) { throw 'Approval must have no independent composer button' }
$methods = @('ConfigureComposerMenus','ConfigureSkillChatActions','UpdateSkillChatActions','CreateComposerAction','ConfigureComposerMenuHover','StopComposerMenuHover','ToggleAgentMode','OpenComposerAttachMenu','CommandApprovalLabel','OpenCommandApprovalMenu') | ForEach-Object { Method $menus $_ }
$picker = Method $page 'CreateDesktopSkillMenu'
if (!$picker.Contains('_desktopSkillPanel.Children.Add(_skillChatActions);') -or !(Method $page 'ShowSkillSuggestions').Contains('UpdateSkillChatActions(fromMenu);')) { throw 'Moved conversation actions must be wired to the explicit skill picker.' }
$methods += Method $page 'CloseAttachMenu'
$methods += Method $page 'CommandApprovalMode_Click'
$driver = @'
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace Windows.Devices.Input {enum PointerDeviceType{Mouse,Touch,Pen}}
namespace Windows.ApplicationModel {class Package {public static Package Current=new Package();public Package Id=>this;public string FamilyName=>"qa";}}
namespace Windows.System {
 class LauncherOptions {public string TargetApplicationPackageFamilyName;}
 static class Launcher {public static Uri Last; public static Task<bool> LaunchUriAsync(Uri uri,LauncherOptions options){Last=uri;return Task.FromResult(options.TargetApplicationPackageFamilyName=="qa");}}
}
enum Visibility {Visible,Collapsed}
class TextBox {public int SelectionLength;}
class Pointer {public Windows.Devices.Input.PointerDeviceType PointerDeviceType;}
class PointerArgs:EventArgs {public Pointer Pointer=new Pointer();}
class RoutedEventArgs:EventArgs {}
class Button {
 public object Tag;public string Name,Text;public bool IsEnabled=true,Selected;
 public Visibility Visibility;
 public event EventHandler<RoutedEventArgs> Click;public event EventHandler<PointerArgs> PointerEntered,PointerExited;
 public void Invoke(){if(IsEnabled)Click?.Invoke(this,new RoutedEventArgs());}
 public void Enter(Windows.Devices.Input.PointerDeviceType kind){PointerEntered?.Invoke(this,new PointerArgs{Pointer=new Pointer{PointerDeviceType=kind}});}
 public void Exit(){PointerExited?.Invoke(this,new PointerArgs());}
 public object Flyout;
}
class Border {public double Width;}
class StackPanel {public List<Button> Children=new List<Button>();public Visibility Visibility;}
enum FlyoutPlacementMode {TopEdgeAlignedLeft,Top,Right}
class Flyout {
 public bool IsOpen;public object Anchor;public int Shows;public event EventHandler<object> Opened,Closed;
 public void ShowAt(object anchor){Anchor=anchor;Shows++;IsOpen=true;Opened?.Invoke(this,null);}
 public void Hide(){if(!IsOpen)return;IsOpen=false;Closed?.Invoke(this,null);}
}
class MenuFlyout:Flyout {public FlyoutPlacementMode Placement;public List<object> Items=new List<object>();}
class MenuFlyoutItem:Button {}
class MenuFlyoutSeparator {}
class DispatcherTimer {public static List<DispatcherTimer> All=new List<DispatcherTimer>();public TimeSpan Interval;public bool Running;public event EventHandler<object> Tick;public DispatcherTimer(){All.Add(this);}public void Start(){Running=true;}public void Stop(){Running=false;}public void Fire(){if(Running)Tick?.Invoke(this,null);}}
class ToggleSwitch {public bool IsOn;}
static class CommandBridgeService {public static bool IsSupported=true;}
static class LocalComputerService {public static bool IsSupported=true;}
static class ServerConfig {public static string Mode="auto";public static string GetCommandApprovalMode(){return Mode;}public static void SetCommandApprovalMode(string mode){Mode=mode;}}
static class UiText {public static string T(string s){return s;}public static string Get(string s,string e,string t){return s;}}
static class ApiInformation {public static bool IsEnumNamedValuePresent(string t,string s){return true;}}
static class UserActivityUi {public static void TrackMenu(object m,object p){}}
static class Windows11VisualStyleService {public static void StyleMenuFlyout(object m){}}
class Probe {
 Flyout _composerAttachFlyout,AttachFlyout=new Flyout();MenuFlyout _composerModelFlyout,_composerApprovalFlyout;
 Border _composerAttachSurface;Button _desktopSkillBackButton,_composerAgentAction,_composerOverviewAction,_editSelectionAction;DispatcherTimer _composerMenuHoverTimer;Action _composerHoverAction;bool _composerApprovalMenuOpen;
 public TextBox InputTextBox=new TextBox();public int Edits,WebChatFlows;void EditComposerSelection(){Edits++;}void OpenWebChatFlow(){WebChatFlows++;}
 public bool CanUseChatFlow;bool _chatFlowEnabled;
 public int ChatFlowToggles;
 void ToggleChatFlow(){ChatFlowToggles++;_chatFlowEnabled=!_chatFlowEnabled;}
 Button AttachButton=new Button();Border AttachMenuAnchor=new Border{Width=260};ToggleSwitch LocalComputerToggleSwitch=new ToggleSwitch();
 public bool _isNavigatedAway,_isSending,_isStreaming,_workingDirectoryEnabled;public int Toggles,Hints,Syncs,Skills,Models;public StackPanel Actions;
 HashSet<string> _alwaysAllowedTools=new HashSet<string>{"run_command","sandbox_exec","read_file"};
 void AttachMenuItem_Click(object s,object e){}void SkillsMenuItem_Click(object s,object e){Skills++;}void OpenComposerModelMenu(){Models++;}void AttachFlyout_Opened(object s,object e){}
 void LegacyMenuButton_Click(object s,RoutedEventArgs e){}void CloseSkillSuggestions(){SkillMenuOpen=false;}
 Button CreateDesktopMenuButton(string id,string text,string glyph,bool check){return new Button{Name=id,Text=text};}
 Flyout CreateComposerFlyout(StackPanel rows,out Border surface){Actions=rows;surface=new Border();return new Flyout();}
 void SetDesktopMenuSelected(Button b,bool selected){b.Selected=selected;}
 void SetLocalComputerToggle(bool enabled){LocalComputerToggleSwitch.IsOn=enabled;}
 Task HandleLocalComputerToggleAsync(){Toggles++;return Task.CompletedTask;}
 void SynchronizeAttachMenuState(){Syncs++;}void ShowModeSwitchHint(string s){Hints++;}
 __METHODS__
 public StackPanel _skillChatActions=new StackPanel(); public bool SkillMenuOpen;
 public void ShowSkillMenu(bool explicitMenu=true){SkillMenuOpen=explicitMenu;UpdateSkillChatActions(explicitMenu);}
 public Probe(){ConfigureSkillChatActions();ConfigureComposerMenus();OpenComposerAttachMenu();}
 public Button Agent=>_composerAgentAction;public MenuFlyout Menu=>_composerApprovalFlyout;public DispatcherTimer Timer=>_composerMenuHoverTimer;public Flyout Parent=>_composerAttachFlyout;
 public bool Pending=>_composerHoverAction!=null;
 public void Open(){OpenComposerAttachMenu();}
 public void Close(){CloseAttachMenu();}public bool HasRememberedCommands=>_alwaysAllowedTools.Contains("run_command")||_alwaysAllowedTools.Contains("sandbox_exec");
}
class Program {
 static int checks;static void Check(bool b,string s){checks++;if(!b)throw new Exception(s);}
 static void Main(){try{
  foreach(bool active in new[]{false,true})foreach(string selected in new[]{"manual","auto","full"}){
   ServerConfig.Mode=selected;var p=new Probe{_workingDirectoryEnabled=active};p.Agent.Invoke();
   Check(p.Actions.Children.Count==6&&p.Actions.Children.Count(b=>b.Name=="agent_mode")==1,"Incorrect composer actions or duplicate approval action");
   Check(p.Toggles==0&&p.Parent.IsOpen&&ReferenceEquals(p.Menu.Anchor,p.Agent)&&p.Menu.Placement==FlyoutPlacementMode.Right,"Opening options toggled Agent, closed its parent, or lost its anchor");
   var choices=p.Menu.Items.OfType<MenuFlyoutItem>().ToArray();Check(choices.Length==4&&choices[0].Text.EndsWith("\u2713")==active,"Agent switch/check missing from options");
   Check(choices.Count(c=>c.Tag!=null&&c.Text.EndsWith("\u2713"))==1&&choices.Single(c=>c.Tag as string==selected).Text.EndsWith("\u2713"),"Selected approval mode lost its check");
   int shows=p.Menu.Shows;p.Agent.Invoke();Check(p.Menu.Shows==shows,"Repeated input reopened an already open menu");
   choices[0].Invoke();Check(p.Toggles==1&&!p.Parent.IsOpen&&!p.Menu.IsOpen,"Agent switch no longer follows the original toggle/close path");
  }
  var hover=new Probe();hover.Agent.Enter(Windows.Devices.Input.PointerDeviceType.Touch);Check(!hover.Timer.Running&&hover.Menu==null,"Touch hover unexpectedly opens approval");
  hover.Agent.Enter(Windows.Devices.Input.PointerDeviceType.Pen);Check(!hover.Timer.Running,"Pen hover unexpectedly opens approval");
  hover.Agent.Enter(Windows.Devices.Input.PointerDeviceType.Mouse);Check(hover.Timer.Running&&hover.Timer.Interval==TimeSpan.FromMilliseconds(300)&&hover.Menu==null,"Mouse hover has no deliberate open delay");
  hover.Agent.Exit();hover.Timer.Fire();Check(hover.Menu==null,"Leaving Agent before the delay still opens approval");
  hover.Agent.Enter(Windows.Devices.Input.PointerDeviceType.Mouse);hover.Timer.Fire();Check(hover.Menu.IsOpen&&!hover.Timer.Running,"Mouse hover did not open options");
  hover.Agent.Exit();Check(hover.Menu.IsOpen,"Moving into the child menu immediately closed it");hover.Menu.Hide();hover.Agent.Invoke();Check(hover.Menu.IsOpen,"Click/keyboard activation failed after dismissal");
  var cancelled=new Probe();cancelled.Agent.Enter(Windows.Devices.Input.PointerDeviceType.Mouse);cancelled.Close();cancelled.Timer.Fire();Check(cancelled.Menu==null&&!cancelled.Timer.Running,"Closing the composer left a delayed orphan menu");
  foreach(bool sending in new[]{false,true})foreach(bool streaming in new[]{false,true})foreach(bool supported in new[]{false,true}){
   LocalComputerService.IsSupported=supported;var p=new Probe{_isSending=sending,_isStreaming=streaming};p.Agent.Invoke();var choices=p.Menu.Items.OfType<MenuFlyoutItem>().ToArray();
   Check(p.Agent.IsEnabled&&choices[0].IsEnabled==(supported&&!sending&&!streaming),"Busy/unsupported Agent lost its original safety gate or hid approval settings");
   foreach(string mode in new[]{"manual","auto","full"}){choices.Single(c=>c.Tag as string==mode).Invoke();Check(ServerConfig.Mode==mode&&!p.HasRememberedCommands,"Approval option bypassed its existing settings/reset callback");}
  }
  foreach(string id in new[]{"agent_mode","skills","models"}){
   int timers=DispatcherTimer.All.Count;var p=new Probe();var button=p.Actions.Children.Single(b=>b.Name==id);Check(DispatcherTimer.All.Count==timers+1,"Composer submenu hover allocated more than one timer");
   button.Enter(Windows.Devices.Input.PointerDeviceType.Touch);Check(!p.Timer.Running&&!p.Pending,"Touch automatically opened a composer submenu");button.Enter(Windows.Devices.Input.PointerDeviceType.Mouse);button.Exit();p.Timer.Fire();Check(p.Menu==null&&p.Skills==0&&p.Models==0&&!p.Pending,"Quick pointer pass opened a composer submenu");
   button.Enter(Windows.Devices.Input.PointerDeviceType.Mouse);p.Timer.Fire();Check(!p.Pending&&!p.Timer.Running&&(id=="agent_mode"?p.Menu.IsOpen:id=="skills"?p.Skills==1:p.Models==1),"Shared hover did not invoke the correct existing submenu entry point");
   var click=new Probe();click.Actions.Children.Single(b=>b.Name==id).Invoke();Check(id=="agent_mode"?click.Menu.IsOpen:id=="skills"?click.Skills==1:click.Models==1,"Submenu click/Enter entry stopped working");
   var leaving=new Probe();leaving.Actions.Children.Single(b=>b.Name==id).Enter(Windows.Devices.Input.PointerDeviceType.Mouse);leaving._isNavigatedAway=true;leaving.Timer.Fire();Check(leaving.Menu==null&&leaving.Skills==0&&leaving.Models==0&&!leaving.Pending,"Navigation left pending submenu work");
  }
  LocalComputerService.IsSupported=true;CommandBridgeService.IsSupported=false;var mobile=new Probe();mobile.Agent.Invoke();Check(mobile.Toggles==1&&mobile.Menu==null,"Unsupported command platforms lost the direct Agent toggle");
  var flow=new Probe();var tools=flow._skillChatActions;var flowItem=tools.Children.Single(b=>b.Name=="conversation_overview");
  Check(tools.Children.Count==3&&!flow.Actions.Children.Any(b=>tools.Children.Any(tool=>tool.Name==b.Name)),"Moved actions must be unique to Skills");
  flow.ShowSkillMenu(false);Check(tools.Visibility==Visibility.Collapsed,"Typed mentions must not show menu-only tools");flow.ShowSkillMenu();
  var edit=flow.Actions.Children.Single(b=>b.Name=="edit_selection");Check(edit.Visibility==Visibility.Collapsed,"Empty selection must hide editing");
  flow.InputTextBox.SelectionLength=3;flow.Open();Check(edit.Visibility==Visibility.Visible,"Selected text must enable the local editor");edit.Invoke();Check(flow.Edits==1,"Selection edit must invoke the editor");
  tools.Children.Single(b=>b.Name=="quick_ask").Invoke();Check(Windows.System.Launcher.Last.Host=="quick-ask"&&!flow.SkillMenuOpen,"Quick ask activation or dismissal missing");
  flow.ShowSkillMenu();tools.Children.Single(b=>b.Name=="chat_flow").Invoke();Check(flow.WebChatFlows==1&&!flow.SkillMenuOpen,"Web ChatFlow routing or dismissal missing");
  Check(!flowItem.IsEnabled&&!flowItem.Selected,"An empty chat must not open ChatFlow");
  flow.CanUseChatFlow=true;flow.ShowSkillMenu();flowItem.Invoke();flow.ShowSkillMenu();
  Check(flow.ChatFlowToggles==1&&flowItem.Selected,"ChatFlow menu click must toggle and reflect its current mode");
  flowItem.Invoke();
  Check(flow.ChatFlowToggles==2&&!flow.SkillMenuOpen,"ChatFlow must close the menu and return to the vertical conversation");
  Console.WriteLine("PASS: "+checks+" production Agent options input, lifecycle, selection and existing approval callback assertions (platform stubs; nested native Flyout acceptance is separate)");
 }catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}}
}
'@
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$work = Join-Path $env:TEMP ('cxrai-agent-menu-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$source = Join-Path $work 'Probe.cs'; $exe = Join-Path $work 'Probe.exe'
[IO.File]::WriteAllText($source, $driver.Replace('__METHODS__', ($methods -join "`n")), [Text.UTF8Encoding]::new($false))
& (Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe') /nologo /nowarn:0649,0169 /target:exe "/out:$exe" $source
if ($LASTEXITCODE) { throw 'Production Agent menu extraction failed to compile' }
& $exe
if ($LASTEXITCODE) { throw 'Production Agent menu regression failed' }
