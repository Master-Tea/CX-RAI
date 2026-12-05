param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.Mdl2.cs'))
$mainSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
function Method([string]$name, [string]$text = $source) {
    $match = [regex]::Match($text, '(?m)^        (?:private|public|internal) [^\r\n;=]*\b' + $name + '\s*\(')
    if (!$match.Success) { throw "Missing MDL2 production method: $name" }
    $masked = [regex]::Replace($text, '(?s)//[^\r\n]*|/\*.*?\*/|"(?:\\.|[^"\\])*"', { param($m) ' ' * $m.Length })
    $open = $masked.IndexOf('{', $match.Index)
    $arrow = $masked.IndexOf('=>', $match.Index)
    if ($arrow -ge 0 -and ($open -lt 0 -or $arrow -lt $open)) {
        return $text.Substring($match.Index, $masked.IndexOf(';', $arrow) + 1 - $match.Index)
    }
    $end = $open + 1; $depth = 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        if ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($depth) { throw "Unbalanced MDL2 method: $name" }
    $text.Substring($match.Index, $end - $match.Index)
}
$modelsStart = $source.IndexOf('    public sealed class Mdl2SidebarSession')
$modelsEnd = $source.IndexOf('    public sealed partial class MainPage')
$models = $source.Substring($modelsStart, $modelsEnd - $modelsStart)
$profileConstants = ($source -split '\r?\n' | Where-Object { $_ -match '^        private const (int|double) Mdl2' }) -join "`n"
$methods = @('RefreshMdl2Sidebar','CreateMdl2Group','CreateMdl2SidebarSession','RefreshMdl2UnreadSession','SelectMdl2Session','UpdateMdl2SidebarLayout','SetMdl2PaneOpen','ShowMdl2FolderEditor','SaveMdl2FolderEditorAsync','Mdl2FolderCancel_Click',
    'InitializeMdl2SidebarCommands','UpdateMdl2ProfilePresentation','MeasureMdl2ProfileName','UpdateMdl2ProfileWidth','SidebarFooterShortcutLimit','UpdateMdl2FooterActions','UpdateMobileTopBarLayout','InitializeMobileCommandGeometry','UpdateMobileCommandGeometry','SetMobilePageCommands','ClearMobilePageCommands','TryNavigateMobilePageBack','UpdateMdl2ChatCommands',
    'SynchronizeMdl2PaneState','IsMdl2SearchFocus','ShouldRedirectMdl2SearchFocus','Mdl2SearchBox_PointerPressed','Mdl2SearchBox_GotFocus',
    'ApplyMdl2NavigationButton','Mdl2Group_Click','ApplyMdl2GroupToggle','SetMdl2GroupItemsExpanded','Mdl2ChatCommands_Opening','Mdl2ShortcutCommand_Click') | ForEach-Object { Method $_ }
$chatExport = Method 'GetExportSession' ([IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')))
$shellMethods = @('GetSettingsCache','ShowSettingsPage','HideSettingsFrame','CanNavigateSettingsBack','CanNavigateExplanationBack','TryNavigateSettingsBack','UpdateSettingsBackButton','SettingsFrame_Navigated','SettingsBackButton_Click','MainPage_BackRequested','TryNavigateContentBack',
    'ShowEmptyNewChat','OpenChat','NavigateContentFrame','NewChatButton_Click','ShowWelcomeAfterSessionDeleted','OpenStartupDestinationAsync') | ForEach-Object { Method $_ $mainSource }
$driver = @"
using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Threading.Tasks;
using CX_RAI.Helpers;
public enum Visibility { Visible, Collapsed }
enum HorizontalAlignment { Center, Stretch }
enum VerticalAlignment { Top,Center,Stretch }
enum TextAlignment { Left, Center }
enum TextTrimming { CharacterEllipsis }
enum SplitViewDisplayMode { Inline, Overlay, CompactInline, CompactOverlay }
class GridLength { public static readonly GridLength Auto=new GridLength(double.NaN);public double Value; public GridLength(double value){Value=value;} }
class RowDefinition {public GridLength Height;}
class Thickness { public double Value,Left,Top,Right,Bottom; public Thickness(double value){Value=Left=Top=Right=Bottom=value;} public Thickness(double left,double top,double right,double bottom){Value=Left=left;Top=top;Right=right;Bottom=bottom;} }
class DependencyObject { public DependencyObject Parent;readonly Dictionary<object,Action<DependencyObject,object>> changed=new Dictionary<object,Action<DependencyObject,object>>();public void RegisterPropertyChangedCallback(object property,Action<DependencyObject,object> handler){Action<DependencyObject,object> prior;changed.TryGetValue(property,out prior);changed[property]=prior+handler;}protected void Notify(object property){Action<DependencyObject,object> handler;if(changed.TryGetValue(property,out handler))handler(this,property);} }
class UIElement : DependencyObject { public static readonly object VisibilityProperty=new object();Visibility visibility;public Visibility Visibility{get{return visibility;}set{if(value==visibility)return;visibility=value;Notify(VisibilityProperty);}} }
class FrameworkElement : UIElement { public static readonly object WidthProperty=new object(),HeightProperty=new object(),MinWidthProperty=new object(),MinHeightProperty=new object();public double Width,Height,MinWidth,MinHeight,MaxWidth; public int Row,Column,ColumnSpan; public string Text="";public Thickness Margin; public VerticalAlignment VerticalAlignment; public HorizontalAlignment HorizontalContentAlignment,HorizontalAlignment; }
class Element : FrameworkElement { public TextAlignment TextAlignment;public TextTrimming TextTrimming;public int MaxLines;public double Opacity; }
struct Size { public double Width,Height;public Size(double width,double height){Width=width;Height=height;} }
class TextBlock : Element { public static readonly object TextProperty=new object(),FontSizeProperty=new object();public object FontFamily,FontWeight,FontStyle,FontStretch,Language,FlowDirection;public int CharacterSpacing;public bool IsTextScaleFactorEnabled;public Size DesiredSize;double fontSize=14;public new string Text{get{return base.Text;}set{base.Text=value;Notify(TextProperty);}}public double FontSize{get{return fontSize;}set{fontSize=value;Notify(FontSizeProperty);}}public void Measure(Size available){DesiredSize=new Size(Text.Length*FontSize/2,FontSize);} }
class CompositeTransform {public double TranslateX;}
class Control : Element {
 public static readonly object BackgroundProperty=new object(),BorderBrushProperty=new object(),BorderThicknessProperty=new object();
 public object Background,BorderBrush,Style,Template=new object();public Thickness Padding,BorderThickness=new Thickness(0); public FocusState FocusState;public bool UseSystemFocusVisuals,IsEnabled=true;public int FocusCalls;
 public void ClearValue(object property){if(ReferenceEquals(property,BorderThicknessProperty))BorderThickness=new Thickness(1);else if(ReferenceEquals(property,BorderBrushProperty))BorderBrush=Mdl2ControlStyles.NativeBorder;else if(ReferenceEquals(property,BackgroundProperty))Background=Mdl2ControlStyles.NativeBackground;else if(ReferenceEquals(property,WidthProperty))Width=double.NaN;else if(ReferenceEquals(property,HeightProperty))Height=double.NaN;else if(ReferenceEquals(property,MinWidthProperty))MinWidth=0;else if(ReferenceEquals(property,MinHeightProperty))MinHeight=0;}
 public bool Focus(FocusState state){FocusCalls++;FocusState=state;FocusManager.Focused=this;return true;}
}
class UIChildren : Collection<DependencyObject> {
 readonly Panel owner;public UIChildren(Panel owner){this.owner=owner;}
 protected override void InsertItem(int index,DependencyObject item){if(item.Parent!=null)throw new Exception("Already parented");base.InsertItem(index,item);item.Parent=owner;}
 protected override void RemoveItem(int index){this[index].Parent=null;base.RemoveItem(index);}
 protected override void ClearItems(){foreach(var item in this)item.Parent=null;base.ClearItems();}
}
class Panel : Element {public UIChildren Children;public List<RowDefinition> RowDefinitions=new List<RowDefinition>(),ColumnDefinitions=new List<RowDefinition>();public Panel(){Children=new UIChildren(this);}}
class ContentControl : Control {object content;public object Content{get{return content;}set{if(content is DependencyObject)((DependencyObject)content).Parent=null;if(value is DependencyObject&&((DependencyObject)value).Parent!=null)throw new Exception("Already parented");content=value;if(value is DependencyObject)((DependencyObject)value).Parent=this;}}}
class Button : Control {public object Tag;}
class AppBarButton : Button {public bool IsCompact,IsInOverflow=false;public string Label="Action";}
enum CommandBarDefaultLabelPosition {Bottom,Collapsed}
static class ToolTipService {public static readonly object ToolTipProperty=new object();public static void SetToolTip(Control control,string text){} }
class AutoSuggestBox : Control {}
class AppBar {public static readonly object IsOpenProperty=new object();}
class CommandBar : ContentControl {public List<Element> PrimaryCommands=new List<Element>(),SecondaryCommands=new List<Element>();public CommandBarDefaultLabelPosition DefaultLabelPosition;public bool IsDynamicOverflowEnabled=true;public event Action<object,RoutedEventArgs> Loaded{add{}remove{}}bool open;public bool IsOpen{get{return open;}set{if(open==value)return;open=value;Notify(AppBar.IsOpenProperty);}} }
class SolidColorBrush {public object Color;public SolidColorBrush(object color){Color=color;}}
namespace Windows.UI {static class Colors {public static readonly object Transparent=new object();}}
static class Grid { public static void SetRow(Element element,int row){element.Row=row;} public static void SetColumn(Element element,int column){element.Column=column;} public static void SetColumnSpan(Element element,int span){element.ColumnSpan=span;} }
namespace Windows.UI.Xaml.Automation { static class AutomationProperties { public static void SetName(object element,string name){} } }
namespace Windows.UI.Core {enum CoreDispatcherPriority { Low }}
enum FocusState { Programmatic,Keyboard,Pointer,Unfocused }
class Dispatcher {readonly Queue<Action> queue=new Queue<Action>();public Task RunAsync(Windows.UI.Core.CoreDispatcherPriority priority,Action action){queue.Enqueue(action);return Task.CompletedTask;}public void Drain(){while(queue.Count>0)queue.Dequeue()();}}
static class FocusManager {public static object Focused;public static object GetFocusedElement(){return Focused;}}
static class VisualTreeHelper {public static DependencyObject GetParent(DependencyObject element){return element.Parent;}}
static class UiStyleService {public static bool IsMdl2=true;}
static class Mdl2ControlStyles {public static readonly object RevealStyle=new object(),NativeBorder=new object(),NativeBackground=new object();public static bool TryApplyReveal(Control control,string key){control.Style=RevealStyle;return true;}}
class RoutedEventArgs {}
class PointerRoutedEventArgs {}
class NavigationEventArgs : EventArgs {}
class NavigationFailedEventArgs : EventArgs {}
class BackRequestedEventArgs { public bool Handled; }
class SuppressNavigationTransitionInfo {}
class Page : Control {}
class SettingsPage : Page {}
class SettingsAccountPage : Page {}
class SettingsMemoryPage : Page {}
class SettingsPersonalizationPage : Page {}
class SettingsCachePlaceholderPage : Page {}
class ExplanationPage : Page {}
static class FirstLightGuide { public static bool IsOpen => false; }
class ChatMessage {}
class ChatPage : Page {
 public bool _isNavigatedAway,_isStreaming,_isSending;public string _sessionId,_selectedModel,_sessionKind;public List<ChatMessage> _messages=new List<ChatMessage>();
 $chatExport
 public void ReleaseInactivePresentationCache(){} public Task RestoreSuspensionStateAsync(SuspendedChatState state){return Task.CompletedTask;}
}
class Frame : ContentControl {
 public List<object> BackStack=new List<object>(),ForwardStack=new List<object>(); public int BackCalls,Navigations; public object LastParameter;public Action Leaving;
 public bool CanGoBack { get { return BackStack.Count>0; } }
 public event EventHandler<NavigationEventArgs> Navigated; public event EventHandler<NavigationFailedEventArgs> NavigationFailed;
 public int NavigationSubscribers { get { return Navigated==null?0:Navigated.GetInvocationList().Length; } }
 public int FailureSubscribers { get { return NavigationFailed==null?0:NavigationFailed.GetInvocationList().Length; } }
 public bool Navigate(Type type,object parameter=null,object transition=null){if(Leaving!=null)Leaving();Navigations++;LastParameter=parameter;if(Content is Page)BackStack.Add(Content);Content=Activator.CreateInstance(type,true);if(Navigated!=null)Navigated(this,new NavigationEventArgs());return true;}
 public void GoBack(){if(Leaving!=null)Leaving();BackCalls++;Content=BackStack[BackStack.Count-1];BackStack.RemoveAt(BackStack.Count-1);if(Navigated!=null)Navigated(this,new NavigationEventArgs());}
}
class SettingsFrameCache { public string Scope; public Frame Frame=new Frame(); public bool IsActive; public SettingsFrameCache(string scope){Scope=scope;} public bool Navigate(Type type,object parameter=null){IsActive=true;return Frame.Navigate(type,parameter);} }
static class SettingsPageNavigation { public static bool IsPreloading; public static bool IsSettingsPage(Type type){return type==typeof(SettingsPage)||type==typeof(SettingsAccountPage)||type==typeof(SettingsMemoryPage)||type==typeof(SettingsPersonalizationPage);} }
static class DeviceCompatibilityService { public static bool UseDesktopWinUi=true; }
static class Windows11VisualStyleService { public static void RefreshElement(object element){} }
class Editor { public string Text=""; public bool IsEnabled=true; public void Focus(FocusState state){} public void SelectAll(){} }
class Column { public GridLength Width; }
class SplitView : DependencyObject { public static readonly object OpenPaneLengthProperty=new object();double length=280;public double OpenPaneLength{get{return length;}set{if(value==length)return;length=value;Notify(OpenPaneLengthProperty);}}bool open;public Action StateChanged;public bool IsPaneOpen{get{return open;}set{if(open==value)return;open=value;if(StateChanged!=null)StateChanged();}} public SplitViewDisplayMode DisplayMode; }
class ListView { public object ItemsSource,SelectedItem; }
class CollectionViewSource { public object Source; public object View { get { return Source; } } }
public class SessionInfo { public string Id,Title,Model,UpdatedAt,CreatedAt,SessionKind; public bool IsPinned,LocalComputerUsed; }
public class ChatFolder { public string Id,Name; public bool IsExpanded; public List<SessionInfo> Sessions=new List<SessionInfo>(); }
class Window {public static readonly Window Current=new Window();public Element Bounds=new Element{Width=360};}
class SharedFileChatRequest {public SessionInfo Session;}
class SuspendedChatState {public string SessionId,SessionKind;}
static class SuspendedChatStateService {public static SuspendedChatState State;public static int Clears;public static void Clear(){Clears++;State=null;}public static Task<SuspendedChatState> TakeAsync(){var result=State;State=null;return Task.FromResult(result);}}
static class UiText { public static bool IsEnglish {get{return false;}} public static string T(string text){return text;} }
static class ServerConfig { public static string CacheScope="initial",Startup="new",LastSession,PinnedMode,RegularMode;public static string GetStartupDestination(){return Startup;}public static string GetLastOpenedCloudSessionId(){return LastSession;}public static void ClearLastOpenedCloudSessionId(){LastSession=null;}public static void SetFoldersExpanded(bool value){}public static string GetPinnedConversationHeightPreviousMode(){return "medium";}public static string GetUncategorizedConversationHeightPreviousMode(){return "medium";}public static void SetPinnedConversationHeightMode(string value){PinnedMode=value;}public static void SetUncategorizedConversationHeightMode(string value){RegularMode=value;} public static string GetCacheScope(){return CacheScope;} public static bool GetCustomApiLocalChatSavingEnabled(){return true;} public static bool GetReplyUnreadBadgeEnabled(){return true;} }
class CustomLocalChatService {public const string SessionKind="custom_local";public static readonly CustomLocalChatService Instance=new CustomLocalChatService();public List<SessionInfo> Sessions=new List<SessionInfo>();public Task<List<SessionInfo>> GetSessionsAsync(){return Task.FromResult(Sessions);} public static bool IsLocalSession(SessionInfo session){return session.Id!=null&&session.Id.StartsWith("local:");} }
class ChatService {public const string ImportedOfficialSessionKind="imported_official";public static readonly ChatService Instance=new ChatService();public List<SessionInfo> Sessions=new List<SessionInfo>();public int Saves,ServerWrites;public List<SessionInfo> LoadSessionsFromCache(){return Sessions;}public Task<List<SessionInfo>> GetSessionsAsync(){return Task.FromResult(Sessions);}public void SaveSessionsToCache(List<SessionInfo> sessions){Saves++;}public Task<string> CreateSessionAsync(string title,string model){ServerWrites++;return Task.FromResult("unexpected");}}
static class LocalComputerService { public static bool HasSessionUsedWorkingDirectory(string id){return false;} }
static class ReplyNotificationService { public static bool UnreadEnabled=true; public static bool IsReplyUnread(string id){return UnreadEnabled&&id=="regular-new";} }
static class DiagnosticLog { public static void Write(string area,string name,int count,int code){} }
$models
class Probe {
 const double SidebarWidth=280;
 $profileConstants
 double _mdl2ProfileNameWidth;
 AppBarButton[] _mdl2FooterActions;
 readonly ConditionalWeakTable<CommandBar,object> _mobileGeometryBars=new ConditionalWeakTable<CommandBar,object>();public double ActualWidth;
 public List<SessionInfo> _sessions=new List<SessionInfo>(),_customLocalSessions=new List<SessionInfo>();
 public List<ChatFolder> _folders=new List<ChatFolder>();
 public bool _areFoldersExpanded=true,_arePinnedSessionsExpanded=true,_areUncategorizedSessionsExpanded=true,_areCustomLocalSessionsExpanded=true;
 public string _activeSessionId;
 public double _activeSidebarWidth;
 double _compactSidebarPreferredWidth=SidebarWidth;
 bool DesktopSidebarPreferredOpen=true;
 static double CompactSidebarMaxWidth(double width){return Math.Max(220,Math.Min(480,width*0.35));}
 void SaveDesktopSidebarOpen(bool open){DesktopSidebarPreferredOpen=open;}
 void UpdateCompactSidebarResize(){}
 public bool _isSidebarPinned,_isSidebarOpen;
 public bool UsesCompactSidebar {get{return DeviceCompatibilityService.UseDesktopWinUi;}}
 public bool UsesMdl2SwipePane;public CompositeTransform SidebarTransform=new CompositeTransform();public Element SidebarOverlay=new Element(),SidebarOverlayBackdrop=new Element();
 public bool _mdl2FolderSavePending,_isCreatingFolder; public string _renamingFolderId;
 public Element Mdl2FolderEditor=new Element(); public Editor Mdl2FolderNameBox=new Editor(),Mdl2FolderEditorStatus=new Editor(),Mdl2FolderSaveButton=new Editor();
 public int Creates,Renames; public bool AllowSaves=true;
 public Element SidebarPanel=new Element(); public Column SidebarColumn=new Column(); public SplitView Mdl2NavigationView=new SplitView();
 public CommandBar Mdl2ChatCommands=new CommandBar(); public Panel MainContent=new Panel(),Mdl2SidebarCommandsHost=new Panel(),SidebarFooter=new Panel();public Element BottomSeparator=new Element();
 public Button UserProfileButton=new Button{BorderThickness=new Thickness(1)},NewChatButton=new Button();public Panel UserProfileContent=new Panel();public Control SearchBox=new AutoSuggestBox();public Element UserAvatarBorder=new Element{Width=32};public TextBlock UsernameTextBlock=new TextBlock{Column=1,Text="Rick"};public AppBarButton Mdl2FileLibraryCommand=new AppBarButton(),Mdl2SettingsCommand=new AppBarButton(),Mdl2ScanLoginCommand=new AppBarButton(),Mdl2NewChatCommand=new AppBarButton(),Mdl2TemporaryChatCommand=new AppBarButton(),Mdl2RefreshChatCommand=new AppBarButton();public ContentControl Mdl2CompactProfileHost=new ContentControl(),TopBarMobileCommandsHost=new ContentControl();
 public SettingsFrameCache _settingsCache; public Panel SettingsFrameHost=new Panel{Visibility=Visibility.Collapsed};public Element SettingsBackButton=new Element{Visibility=Visibility.Collapsed},TopBarTitle=new Element();
 public Frame ContentFrame=new Frame(); public bool _isNavigatedAway; public int SidebarHides,Failures,FolderSaves,Transitions,CanceledTransitions; public bool RefreshVisible;public string _activeTopBarSessionKind;
 public AppBarButton Mdl2ExportChatCommand=new AppBarButton{Tag="export"};public int Exports;public SessionInfo ExportedSession;
 public CommandBar _mobilePageCommands;public bool _mdl2ObservedPaneOpen,_mdl2PaneFocusPending,_mdl2SearchFocusRequested;public int _mdl2PaneFocusVersion;public Dispatcher Dispatcher=new Dispatcher();
 public ListView Mdl2SessionList=new ListView();
 public CollectionViewSource _mdl2SidebarSource=new CollectionViewSource(); public ObservableCollection<Mdl2SidebarGroup> _mdl2SidebarGroups=new ObservableCollection<Mdl2SidebarGroup>();public List<Mdl2SidebarGroup> _mdl2FolderGroups=new List<Mdl2SidebarGroup>();
 public Probe(){Mdl2NavigationView.StateChanged=SynchronizeMdl2PaneState;if(UiStyleService.IsMdl2)ContentFrame.Navigated+=(sender,args)=>UpdateMdl2ChatCommands();}
 bool IsSessionInAnyFolder(string id){return _folders.Any(folder=>folder.Sessions.Any(session=>session.Id==id));}
 static double GetSidebarMenuFontScale(){return 1.15;}
 Task CreateFolderAsync(string name){Creates++;if(AllowSaves)_isCreatingFolder=false;return Task.CompletedTask;}
 Task SaveFolderRenameAsync(ChatFolder folder,string name){Renames++;if(AllowSaves){folder.Name=name;_renamingFolderId=null;}return Task.CompletedTask;}
 void HideSidebar(bool immediate){SidebarHides++;_isSidebarOpen=false;}
 void ShowSidebar(bool animate=true){_isSidebarOpen=true;SynchronizeMdl2PaneState();}
 void CancelSidebarSwipe(){}
 void StopSidebarAnimation(){}
 Task ExportCrfSessionAsync(SessionInfo session,Control command){Exports++;ExportedSession=session;return Task.CompletedTask;}
 void UpdateSessionSelectionVisuals(){}
 void SetTopBarTitle(string title,string sessionKind=null){TopBarTitle.Text=title;_activeTopBarSessionKind=sessionKind;}
 void SetCurrentChatRefreshVisible(bool visible){RefreshVisible=visible;}
 void ShowContentNavigationFailure(Type pageType,Exception error){Failures++;}
 void ContentFrame_NavigationFailed(object sender,NavigationFailedEventArgs e){}
 void ScheduleFolderCacheSave(){FolderSaves++;}
 void CompleteMdl2GroupTransition(Mdl2SidebarGroup group){}
 void RunMdl2GroupTransition(Mdl2SidebarGroup group,FrameworkElement header,bool expanding,Action commit){Transitions++;commit();}
 void CancelMdl2GroupTransitions(){CanceledTransitions++;}
 void OpenSession(SessionInfo session,bool keepSidebarOpen){OpenChat(session.Title,session);}
 void RefreshSessionList(string filter){RefreshMdl2Sidebar(filter);}
 $($methods -join "`n")
 $($shellMethods -join "`n")
 public void Refresh(string filter=""){RefreshMdl2Sidebar(filter);}
 public void Unread(string id){RefreshMdl2UnreadSession(id);}
 public void Edit(ChatFolder folder=null){ShowMdl2FolderEditor(folder);}
 public Task Save(){return SaveMdl2FolderEditorAsync();}
 public void Cancel(){Mdl2FolderCancel_Click(null,null);}
 public void Width(double width){UpdateMdl2SidebarLayout(width);}
 public void Open(bool open){SetMdl2PaneOpen(open);}
 void AnimateSidebarFooterProfile(){UpdateMdl2ProfilePresentation();}
 public void InitCommands(){Mdl2ChatCommands.PrimaryCommands.AddRange(new[]{Mdl2FileLibraryCommand,Mdl2SettingsCommand,Mdl2NewChatCommand,Mdl2TemporaryChatCommand,Mdl2RefreshChatCommand});MainContent.Children.Add(Mdl2ChatCommands);SidebarFooter.Children.Add(UserProfileButton);InitializeMdl2SidebarCommands();}
 void SetTitleBackVisible(bool visible){SettingsBackButton.Visibility=visible?Visibility.Visible:Visibility.Collapsed;}
 public void RefreshBack(){UpdateSettingsBackButton();}
 public void ClickBack(){SettingsBackButton_Click(null,null);}
 public bool SystemBack(){var args=new BackRequestedEventArgs();MainPage_BackRequested(null,args);return args.Handled;}
 public void PreviouslyHandledBack(){MainPage_BackRequested(null,new BackRequestedEventArgs{Handled=true});}
 public void HideSettings(){HideSettingsFrame();}
 public SettingsFrameCache Cache(){return GetSettingsCache();}
 public void SettingsNavigated(object frame){SettingsFrame_Navigated(frame,new NavigationEventArgs());}
 public void Commands(){UpdateMdl2ChatCommands();}
 public void Opening(){Mdl2ChatCommands_Opening(null,null);}
 public void Shortcut(string tag){Mdl2ShortcutCommand_Click(tag=="export"?Mdl2ExportChatCommand:new AppBarButton{Tag=tag},null);}
 public void Toggle(Mdl2SidebarGroup group){Mdl2Group_Click(new Button{Tag=group},null);}
 public void NativeButton(Control button){ApplyMdl2NavigationButton(button);}
 public void NativeCreationButton(Control button){ApplyMdl2NavigationButton(button,false);}
 public bool Redirect(FocusState state){return ShouldRedirectMdl2SearchFocus(state);}
 public void SearchPointer(){Mdl2SearchBox_PointerPressed(null,null);}
 public void SearchFocus(Control editor,FocusState state){editor.Parent=SearchBox;editor.Focus(state);Mdl2SearchBox_GotFocus(null,null);}
 public void Empty(){ShowEmptyNewChat();}
 public void New(){NewChatButton_Click(null,null);}
 public Mdl2SidebarGroup Group(string key){return _mdl2SidebarGroups.First(group=>group.Key==key);}
}
class Program {
 static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static SessionInfo Session(string id,string title,string date){return new SessionInfo{Id=id,Title=title,UpdatedAt=date};}
 static int Main(){try{
  var p=new Probe(); var pinned=Session("pinned","Pinned","2026-10-31T12:00:00Z");pinned.IsPinned=true;
  var folderSession=Session("folder-session","Inside folder","2026-10-30T12:00:00Z");
  var old=Session("regular-old","Older","2026-10-25T12:00:00Z");var recent=Session("regular-new","Recent","2026-10-31T14:00:00Z");recent.LocalComputerUsed=true;
  p._sessions.AddRange(new[]{pinned,folderSession,old,recent});
  p._folders.Add(new ChatFolder{Id="projects",Name="Projects",Sessions=new List<SessionInfo>{folderSession}});
  p._customLocalSessions.Add(Session("local:test","Local model","2026-10-31T12:00:00Z"));
  p.Refresh(); Check(p.Group("pinned").Items.Count==1,"Pinned section retains its session");
  Check(p.Group("folder").Count==1&&p.Group("folder").Items.Count==0,"Collapsed folder keeps its header/count without allocating child UI");
  Check(p.Group("regular").Items.Select(item=>item.Session.Id).SequenceEqual(new[]{"regular-new","regular-old"}),"Regular sessions exclude pinned/folder members and remain date ordered");
  Check(p.Group("local").Items.Count==1,"Local model conversations stay reachable");
  var first=p.Group("regular").Items[0];Check(first.Detail.Contains("\u672A\u8BFB\u56DE\u590D")&&first.Detail.Contains("\u6B64\u5BF9\u8BDD\u4F7F\u7528\u8FC7\u672C\u5730\u7535\u8111"),"Unread/local-computer semantics survive native row conversion");
  Check(Math.Abs(first.TitleFontSize-16.1)<0.001,"Sidebar text preference reaches virtualized data rows");
  object sourceIdentity=p._mdl2SidebarSource.Source;int notifications=0;first.PropertyChanged+=(sender,args)=>notifications++;
  ReplyNotificationService.UnreadEnabled=false;p.Unread("regular-new");
  Check(ReferenceEquals(sourceIdentity,p._mdl2SidebarSource.Source)&&ReferenceEquals(first,p.Group("regular").Items[0]),"Marking a reply read updates the data row without replacing the native list source or scroll containers");
  Check(notifications>0&&!first.Detail.Contains("\u672A\u8BFB\u56DE\u590D"),"Read status changes notify the existing native row");
  p._arePinnedSessionsExpanded=false;p.Refresh();Check(p.Group("pinned").Count==1&&p.Group("pinned").Items.Count==0,"Pinned collapse retains its header count");
  p.Refresh("Pinned");Check(p.Group("pinned").Items.Count==1,"Search exposes a matching session inside a collapsed section");
  p._areFoldersExpanded=false;p.Refresh("Projects");Check(p.Group("folder").Items.Count==1,"Folder-name search reveals its contents even when collapsed");
  p.Refresh("Inside");Check(p.Group("folder").Items.Count==1,"Session-name search reveals a matching folder conversation");
  p._areFoldersExpanded=true;p._folders[0].IsExpanded=true;p._activeSessionId="folder-session";p.Refresh();
  Check(((Mdl2SidebarSession)p.Mdl2SessionList.SelectedItem).Session.Id=="folder-session","Native list selection follows the active conversation");
  p.Width(1400);Check(p._isSidebarPinned&&p.Mdl2NavigationView.DisplayMode==SplitViewDisplayMode.CompactInline&&p.Mdl2NavigationView.IsPaneOpen,"Wide desktop uses native compact-inline pane");
  p.Open(false);p.Width(1200);Check(!p.Mdl2NavigationView.IsPaneOpen,"User-closed inline pane stays closed across resize");
  p.Width(900);Check(!p._isSidebarPinned&&p.Mdl2NavigationView.DisplayMode==SplitViewDisplayMode.CompactOverlay&&!p.Mdl2NavigationView.IsPaneOpen,"Narrow desktop switches to native compact-overlay, retaining its closed icon rail");
  p.Open(true);p.Width(850);Check(p.Mdl2NavigationView.IsPaneOpen,"Open narrow pane survives a resize within its mode");
  p.Width(1008);Check(p._isSidebarPinned&&!p.Mdl2NavigationView.IsPaneOpen,"Returning to inline restores the last explicitly chosen inline state, not the temporary overlay");
  Check(p.SidebarColumn.Width.Value==0,"Current shell grid never reserves a second sidebar in MDL2");
  p.Edit();Check(p._isCreatingFolder&&p.Mdl2FolderEditor.Visibility==Visibility.Visible,"Inline create preference has a native editor");
  p.Mdl2FolderNameBox.Text="New folder";p.Save().GetAwaiter().GetResult();Check(p.Creates==1&&p.Mdl2FolderEditor.Visibility==Visibility.Collapsed,"Native inline create reuses the business action and closes after success");
  p.Edit(p._folders[0]);Check(p.Mdl2FolderNameBox.Text=="Projects"&&p._renamingFolderId=="projects","Inline rename starts with the selected folder name");
  p.Mdl2FolderNameBox.Text="Renamed";p.Save().GetAwaiter().GetResult();Check(p.Renames==1&&p._folders[0].Name=="Renamed"&&p.Mdl2FolderEditor.Visibility==Visibility.Collapsed,"Native inline rename preserves the business action");
  p.AllowSaves=false;p.Edit();p.Mdl2FolderNameBox.Text="Pending";p.Save().GetAwaiter().GetResult();Check(p._isCreatingFolder&&p.Mdl2FolderEditor.Visibility==Visibility.Visible&&p.Mdl2FolderEditorStatus.Text.Length>0,"Failed saves keep the name and show feedback");
  int attempts=p.Creates;p._mdl2FolderSavePending=true;p.Save().GetAwaiter().GetResult();Check(p.Creates==attempts,"Inline save guard prevents concurrent duplicate actions");p._mdl2FolderSavePending=false;
  p.Cancel();Check(!p._isCreatingFolder&&p._renamingFolderId==null&&p.Mdl2FolderEditor.Visibility==Visibility.Collapsed,"Inline cancellation resets transient editing state");
  var desktop=new Probe();desktop.InitCommands();
  Check(!desktop.MainContent.Children.Contains(desktop.Mdl2ChatCommands)&&desktop.Mdl2SidebarCommandsHost.Children.Contains(desktop.Mdl2ChatCommands),"Desktop command bar docks once in the sidebar footer");
  Check(ReferenceEquals(desktop.Mdl2CompactProfileHost.Content,desktop.UserProfileButton)&&!desktop.SidebarFooter.Children.Contains(desktop.UserProfileButton),"Desktop reuses one real account button inside CommandBar.Content");
  Check(desktop.Mdl2CompactProfileHost.Width>=40&&desktop.Mdl2CompactProfileHost.Width<100&&double.IsNaN(desktop.UserProfileButton.Width)&&double.IsNaN(desktop.UserProfileButton.Height)&&desktop.UserProfileButton.MinHeight==40&&desktop.UsernameTextBlock.Visibility==Visibility.Visible,"Short names do not reserve a fixed 120-DIP account column");
  var profileButton=desktop.UserProfileButton;
  double circleInset=(profileButton.MinHeight-desktop.UserAvatarBorder.Width)/2;
  Check(circleInset==4&&profileButton.Padding.Left+profileButton.BorderThickness.Left==circleInset&&profileButton.Padding.Right+profileButton.BorderThickness.Right==circleInset&&profileButton.Padding.Top==0&&profileButton.Padding.Bottom==0,"The desktop account matches the horizontal insets to the native top and bottom avatar clearance");
  desktop.Mdl2NavigationView.OpenPaneLength=480;desktop.UsernameTextBlock.Text="";
  Check(desktop.Mdl2CompactProfileHost.Width==40,"An empty account name reserves only the avatar and both insets");
  desktop.UsernameTextBlock.Text="Rick";double shortWidth=desktop.Mdl2CompactProfileHost.Width;
  desktop.UsernameTextBlock.FontSize=20;
  Check(desktop.Mdl2CompactProfileHost.Width>shortWidth,"Changing the live name font remeasures profile content");
  desktop.UsernameTextBlock.FontSize=14;desktop.UsernameTextBlock.Text=new string('W',80);double longWidth=desktop.Mdl2CompactProfileHost.Width;
  desktop.Mdl2NavigationView.OpenPaneLength=240;
  Check(desktop.Mdl2CompactProfileHost.Width>=40&&desktop.Mdl2CompactProfileHost.Width<longWidth,"Narrowing the pane trims a long name before taking more space from commands");
  desktop.UsernameTextBlock.Text="Rick";desktop.Mdl2NavigationView.OpenPaneLength=280;
   var bar=desktop.Mdl2ChatCommands;
  var orderedActions=new[]{desktop.Mdl2FileLibraryCommand,desktop.Mdl2SettingsCommand,desktop.Mdl2NewChatCommand,desktop.Mdl2TemporaryChatCommand,desktop.Mdl2RefreshChatCommand};
   foreach(var layout in new[]{new[]{280,2},new[]{220,1},new[]{240,2},new[]{320,3},new[]{360,4},new[]{400,5},new[]{280,2}}){
    int pane=layout[0], shown=layout[1];desktop.Mdl2NavigationView.OpenPaneLength=pane;
    Check(bar.PrimaryCommands.SequenceEqual(orderedActions.Take(shown))&&bar.PrimaryCommands.All(command=>command.Width==40&&command.Height==40),"The closed footer shows exactly "+shown+" ordered shortcuts at "+pane+" DIP");
    Check(bar.SecondaryCommands.SequenceEqual(orderedActions.Skip(shown))&&bar.SecondaryCommands.All(command=>double.IsNaN(command.Width)&&double.IsNaN(command.Height)),"Overflow owns the remaining actions once, in order, at native menu size");
  }
   desktop.UsernameTextBlock.Text=new string('W',80);
   Check(bar.PrimaryCommands.SequenceEqual(orderedActions.Take(2))&&desktop.Mdl2CompactProfileHost.Width==152,"The default footer reserves the space left by two shortcuts and native More for a long username");
   bar.IsOpen=true;
   Check(bar.PrimaryCommands.SequenceEqual(orderedActions.Take(1))&&desktop.Mdl2CompactProfileHost.Width==152,"Expanded labeled shortcuts yield to the same long-name profile budget");
   bar.IsOpen=false;
   desktop.UsernameTextBlock.Text="Rick";
  Check(desktop.UserProfileContent.RowDefinitions.Count==2&&desktop.UsernameTextBlock.Row==0&&desktop.UsernameTextBlock.Column==1&&desktop.UsernameTextBlock.MaxLines==1&&desktop.UsernameTextBlock.Margin.Left>0&&desktop.UserAvatarBorder.ColumnSpan==1,"The live username shares the compact row beside the avatar");
  double closedProfile=desktop.Mdl2CompactProfileHost.Width;
  desktop.Mdl2ChatCommands.IsOpen=true;
   Check(desktop.Mdl2CompactProfileHost.Width==closedProfile&&bar.PrimaryCommands.SequenceEqual(orderedActions.Take(2))&&bar.PrimaryCommands.OfType<AppBarButton>().All(command=>!command.IsCompact&&command.Width>=68&&double.IsNaN(command.Height)),"Footer expansion preserves the account width and restores native labeled actions");
  Check(ReferenceEquals(desktop.Mdl2CompactProfileHost.Content,desktop.UserProfileButton)&&double.IsNaN(desktop.UserProfileButton.Height)&&desktop.UserProfileButton.MinHeight==56&&desktop.UsernameTextBlock.Visibility==Visibility.Visible&&desktop.UsernameTextBlock.Row==1&&desktop.UsernameTextBlock.ColumnSpan==2&&desktop.UserAvatarBorder.ColumnSpan==2,"Native command expansion moves the existing username beneath the same avatar");
  desktop.Mdl2ChatCommands.IsOpen=false;
  Check(desktop.UserProfileButton.MinHeight==40&&desktop.UsernameTextBlock.Visibility==Visibility.Visible&&desktop.UsernameTextBlock.Row==0&&desktop.UsernameTextBlock.Column==1&&ReferenceEquals(desktop.Mdl2CompactProfileHost.Content,desktop.UserProfileButton),"Closing restores the visible inline username without reparenting the account");
  desktop.ContentFrame.Navigate(typeof(ChatPage));var originalChat=desktop.ContentFrame.Content;
  Check(desktop.ShowSettingsPage(typeof(SettingsPage))&&desktop.SettingsBackButton.Visibility==Visibility.Collapsed,"Desktop settings root has no top-level back button");
  Check(desktop.ContentFrame.Content is SettingsCachePlaceholderPage&&desktop.SettingsFrameHost.Visibility==Visibility.Visible,"Settings use their cached frame while the content frame holds its placeholder");
  Check(desktop.ShowSettingsPage(typeof(SettingsAccountPage))&&desktop.SettingsBackButton.Visibility==Visibility.Visible,"Desktop settings child exposes the title-bar back button");
  desktop.Width(900);Check(desktop.SettingsBackButton.Visibility==Visibility.Visible&&!desktop._isSidebarPinned,"Narrow desktop settings retain title-bar back independent of the overlay pane");
  int contentBack=desktop.ContentFrame.BackCalls;desktop.ClickBack();
  Check(desktop._settingsCache.Frame.Content is SettingsPage&&desktop.SettingsBackButton.Visibility==Visibility.Collapsed&&desktop.ContentFrame.BackCalls==contentBack,"Title-bar back returns through the real settings frame without touching chat history");
  int settingsBack=desktop._settingsCache.Frame.BackCalls;desktop.ClickBack();
  Check(desktop._settingsCache.Frame.BackCalls==settingsBack,"A stale click on the settings root cannot navigate farther back");
  Check(desktop.SystemBack()&&desktop.SettingsFrameHost.Visibility==Visibility.Collapsed&&ReferenceEquals(desktop.ContentFrame.Content,originalChat),"System back from the settings root still restores the previous chat");
  Check(desktop.SettingsBackButton.Visibility==Visibility.Collapsed&&desktop.RefreshVisible,"Leaving settings hides title-bar back and restores chat commands");
  Check(desktop.ShowSettingsPage(typeof(SettingsAccountPage))&&desktop.SettingsBackButton.Visibility==Visibility.Visible,"Direct account entry establishes a settings-root back destination");
  desktop.Open(true);settingsBack=desktop._settingsCache.Frame.BackCalls;
  Check(desktop.SystemBack()&&!desktop._isSidebarOpen&&desktop._settingsCache.Frame.BackCalls==settingsBack,"Narrow desktop system back dismisses the open pane before navigating settings");
  Check(desktop.SystemBack()&&desktop._settingsCache.Frame.Content is SettingsPage&&desktop.SettingsBackButton.Visibility==Visibility.Collapsed,"Desktop system back shares the settings-child route with the title-bar button");
  desktop.HideSettings();desktop.ContentFrame.Content=new Page();desktop.ContentFrame.Visibility=Visibility.Visible;desktop.RefreshBack();
  Check(desktop.SettingsBackButton.Visibility==Visibility.Collapsed,"Non-settings content never displays the settings back button");
  var detail=new Probe();detail.ContentFrame.Visibility=Visibility.Visible;detail.ContentFrame.Navigate(typeof(ChatPage));detail.ContentFrame.Navigate(typeof(ExplanationPage));detail.RefreshBack();
  Check(detail.SettingsBackButton.Visibility==Visibility.Visible,"Explanation details expose title-bar back");detail.ClickBack();detail.RefreshBack();
  Check(detail.ContentFrame.Content is ChatPage&&detail.SettingsBackButton.Visibility==Visibility.Collapsed,"Explanation back returns to chat without retaining a button");
  DeviceCompatibilityService.UseDesktopWinUi=false;var mobile=new Probe();mobile.InitCommands();
  Check(!mobile.MainContent.Children.Contains(mobile.Mdl2ChatCommands)&&ReferenceEquals(mobile.TopBarMobileCommandsHost.Content,mobile.Mdl2ChatCommands)&&mobile.SidebarFooter.Children.Contains(mobile.UserProfileButton)&&mobile.Mdl2CompactProfileHost.Content==null,"WP10 docks its native commands in the shared top bar and keeps the original account footer");
  Check(mobile.Mdl2ChatCommands.SecondaryCommands.Contains(mobile.Mdl2SettingsCommand)&&mobile.Mdl2ChatCommands.SecondaryCommands.Contains(mobile.Mdl2FileLibraryCommand)&&mobile.Mdl2SettingsCommand.Visibility==Visibility.Visible&&mobile.Mdl2FileLibraryCommand.Visibility==Visibility.Visible,"WP overflow contains usable settings and file shortcuts without widening the primary row");
  mobile.Mdl2ChatCommands.IsOpen=true;
  Check(mobile.UserProfileContent.RowDefinitions.Count==0&&mobile.UsernameTextBlock.Visibility==Visibility.Visible&&mobile.UsernameTextBlock.Column==1&&mobile.UserProfileButton.MinHeight==0,"WP10 top-bar expansion cannot rearrange or resize its original horizontal account footer");
  Check(mobile.UserProfileButton.Padding.Left==4&&mobile.UserProfileButton.Padding.Right==4&&mobile.UserProfileButton.Padding.Top==0&&mobile.UserProfileButton.Padding.Bottom==0,"WP10 removes only the vertical padding so a 32px avatar fits beside its username inside the native Reveal border");
  mobile.ContentFrame.Navigate(typeof(ChatPage));var mobileChat=mobile.ContentFrame.Content;
  Check(mobile.ShowSettingsPage(typeof(SettingsAccountPage))&&mobile.SettingsBackButton.Visibility==Visibility.Collapsed,"WP10 never acquires the desktop title-bar back button");
  mobile.PreviouslyHandledBack();Check(mobile._settingsCache.Frame.Content is SettingsAccountPage,"Back already handled by a dialog cannot navigate settings underneath it");
  Check(mobile.SystemBack()&&mobile._settingsCache.Frame.Content is SettingsPage&&mobile.SettingsBackButton.Visibility==Visibility.Collapsed,"WP10 system back still returns from settings child to root");
  Check(mobile.SystemBack()&&mobile.SettingsFrameHost.Visibility==Visibility.Collapsed&&ReferenceEquals(mobile.ContentFrame.Content,mobileChat),"WP10 system back from settings root still restores content");
  mobile.UsesMdl2SwipePane=true;mobile.ShowSettingsPage(typeof(SettingsAccountPage));mobile.Open(true);
  Check(mobile.SystemBack()&&!mobile._isSidebarOpen&&mobile._settingsCache.Frame.Content is SettingsAccountPage,"Phone system back closes its overlay before leaving the settings child");
  Check(mobile.SystemBack()&&mobile._settingsCache.Frame.Content is SettingsPage,"Phone system back then returns to settings root");
  var shortcuts=new Probe();shortcuts.ContentFrame.Navigate(typeof(ChatPage));shortcuts.ContentFrame.Visibility=Visibility.Visible;
  var exportChat=(ChatPage)shortcuts.ContentFrame.Content;
  shortcuts.Opening();Check(!shortcuts.Mdl2ExportChatCommand.IsEnabled,"Unsaved blank conversation cannot be exported");
  exportChat._sessionId="local:current";exportChat._selectedModel="custom:test";exportChat._messages.Add(new ChatMessage());shortcuts.TopBarTitle.Text="Current title";
  foreach(string state in new[]{"sending","streaming","away"}){
   exportChat._isSending=state=="sending";exportChat._isStreaming=state=="streaming";exportChat._isNavigatedAway=state=="away";shortcuts.Opening();
   Check(!shortcuts.Mdl2ExportChatCommand.IsEnabled,"Export must wait for a stable current conversation: "+state);
  }
  exportChat._isNavigatedAway=false;shortcuts.Opening();Check(shortcuts.Mdl2ExportChatCommand.IsEnabled,"A completed current conversation can be exported");
  shortcuts.Shortcut("export");Check(shortcuts.Exports==1&&shortcuts.ExportedSession.Id=="local:current"&&shortcuts.ExportedSession.Model=="custom:test"&&shortcuts.ExportedSession.Title=="Current title","Export uses the live ChatPage identity, including newly created local chats");
  shortcuts.Shortcut("memory");Check(shortcuts._settingsCache.Frame.Content is SettingsMemoryPage,"Memory shortcut opens the real settings category");
  shortcuts.Opening();Check(!shortcuts.Mdl2ExportChatCommand.IsEnabled,"Settings cannot export a hidden previous chat");
  shortcuts.Shortcut("personalization");Check(shortcuts._settingsCache.Frame.Content is SettingsPersonalizationPage,"Appearance shortcut opens the real settings category");
  DeviceCompatibilityService.UseDesktopWinUi=true;var cacheProbe=new Probe();cacheProbe.ShowSettingsPage(typeof(SettingsPage));
  SettingsPageNavigation.IsPreloading=true;cacheProbe._settingsCache.Frame.Navigate(typeof(SettingsAccountPage));
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed,"Hidden-page preload navigation cannot flash title-bar back on the settings root");
  cacheProbe._settingsCache.Frame.GoBack();SettingsPageNavigation.IsPreloading=false;
  cacheProbe._settingsCache.Frame.Navigate(typeof(SettingsAccountPage));
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Visible,"Real cached-frame navigation refreshes title-bar back");
  cacheProbe.SettingsBackButton.Visibility=Visibility.Collapsed;cacheProbe.SettingsNavigated(new Frame());
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed,"A detached frame cannot change the current title-bar navigation state");
  cacheProbe.RefreshBack();var oldCache=cacheProbe._settingsCache;ServerConfig.CacheScope="replacement";var newCache=cacheProbe.Cache();
  Check(!ReferenceEquals(oldCache,newCache)&&oldCache.Frame.NavigationSubscribers==0&&oldCache.Frame.FailureSubscribers==0,"Scope replacement releases both navigation handlers from the old settings frame");
  Check(newCache.Frame.NavigationSubscribers==1&&newCache.Frame.FailureSubscribers==1&&ReferenceEquals(newCache,cacheProbe.Cache()),"The live settings cache receives exactly one subscription per event across repeated access");
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed&&cacheProbe.SettingsFrameHost.Children.Count==1,"Replacing the settings cache hides title-bar back and retains a single cached frame");
  newCache.Frame.Content=new SettingsAccountPage();newCache.Frame.BackStack.Add(new SettingsPage());cacheProbe.SettingsFrameHost.Visibility=Visibility.Visible;newCache.IsActive=false;cacheProbe.RefreshBack();
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed,"An inactive settings cache cannot expose title-bar back");
  newCache.IsActive=true;newCache.Frame.BackStack.Clear();cacheProbe.RefreshBack();
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed,"A child without back history cannot expose an inoperable title-bar button");
  newCache.Frame.Content=new SettingsPage();newCache.Frame.BackStack.Add(new SettingsPage());cacheProbe.RefreshBack();
  Check(cacheProbe.SettingsBackButton.Visibility==Visibility.Collapsed,"Settings root stays without title-bar back even if stale history exists");
  MobileTopBar();MobilePaneFocus();IncrementalGroups();LazyNewConversation();
  Console.WriteLine("PASS: "+checks+" production MDL2 grouping, search, selection, account, cached settings navigation, mobile top bar/focus and lazy new conversation assertions; native rendering remains a device check");return 0;
 }catch(Exception error){Console.Error.WriteLine(error);return 1;}}
 static void MobileTopBar(){
  UiStyleService.IsMdl2=true;DeviceCompatibilityService.UseDesktopWinUi=false;
  foreach(double width in new[]{320d,360d,480d}){
   var p=new Probe();Window.Current.Bounds.Width=width;p.InitCommands();p.Empty();p.Width(width);p.Commands();
   Check(ReferenceEquals(p.TopBarMobileCommandsHost.Content,p.Mdl2ChatCommands)&&p.TopBarMobileCommandsHost.Visibility==Visibility.Visible&&p.Mdl2ChatCommands.Visibility==Visibility.Visible,"Mobile conversation uses the single top-bar command host");
   Check(p.TopBarMobileCommandsHost.Width==88&&width-14-40-p.TopBarMobileCommandsHost.Width>=120,"Mobile compact layout reserves exactly one 40px action plus the native 48px more button");
   Check(p.TopBarTitle.MaxWidth==width-14-40-p.TopBarMobileCommandsHost.Width,"Long mobile titles are bounded before XAML Auto-column measurement");
   Check(!p.Mdl2ChatCommands.IsDynamicOverflowEnabled&&p.Mdl2ChatCommands.PrimaryCommands.Count==1&&ReferenceEquals(p.Mdl2ChatCommands.PrimaryCommands[0],p.Mdl2NewChatCommand)&&p.Mdl2ChatCommands.SecondaryCommands.Contains(p.Mdl2TemporaryChatCommand)&&p.Mdl2ChatCommands.SecondaryCommands.Contains(p.Mdl2RefreshChatCommand),"Mobile keeps its first action and all other commands in the complete native menu");
   foreach(bool expanded in new[]{false,true,false}){
    p.Mdl2ChatCommands.IsOpen=expanded;var command=p.Mdl2NewChatCommand;
    Check(command.IsCompact==!expanded&&command.Width==(expanded?68:40)&&command.MinWidth==command.Width&&(expanded?double.IsNaN(command.Height):command.Height==40),"Closed/open/reclosed geometry belongs to the native button, including its hit and pressed bounds");
    Check(p.TopBarMobileCommandsHost.Width==(expanded?116:88),"Native command host contains no unused half-button slot after state change");
   }
   Check(!p.MainContent.Children.Contains(p.Mdl2ChatCommands)&&p.Mdl2SidebarCommandsHost.Children.Count==0,"Mobile has no duplicate bottom or desktop footer command bar");
   var file=new CommandBar();var back=new AppBarButton();var upload=new AppBarButton();file.PrimaryCommands.Add(back);file.PrimaryCommands.Add(upload);var fileRoot=new Panel();fileRoot.Children.Add(file);p.ContentFrame.Content=new Page();
   Check(p.SetMobilePageCommands(file)&&fileRoot.Children.Count==0&&ReferenceEquals(file.Parent,p.TopBarMobileCommandsHost),"File commands detach from their source panel into the shared top bar");
   Check(p.Mdl2ChatCommands.Visibility==Visibility.Collapsed&&file.Visibility==Visibility.Visible&&ReferenceEquals(p.TopBarMobileCommandsHost.Content,file),"File commands replace chat commands without stacking a second bar");
   Check(file.PrimaryCommands.Count==1&&ReferenceEquals(file.PrimaryCommands[0],back)&&file.SecondaryCommands.Contains(upload)&&p.TopBarMobileCommandsHost.Width==88,"The file page uses the same compact return action and complete native overflow");
   Check(p.SetMobilePageCommands(file)&&ReferenceEquals(p.TopBarMobileCommandsHost.Content,file),"Repeated mobile-page mount is idempotent");
   var replacement=new CommandBar();var oldOwner=new ContentControl{Content=replacement};file.IsOpen=true;
   Check(p.SetMobilePageCommands(replacement)&&oldOwner.Content==null&&!file.IsOpen&&file.Parent==null,"Replacing mobile commands releases the old bar and supports ContentControl sources");
   p.ClearMobilePageCommands(file);Check(ReferenceEquals(p.TopBarMobileCommandsHost.Content,replacement),"Late cleanup from the old page cannot clear the current page's commands");
   Check(!p.TryNavigateMobilePageBack(file),"A detached old command bar cannot navigate the current page");
   p.ContentFrame.Leaving=()=>p.ClearMobilePageCommands(replacement);p.ContentFrame.BackStack.Clear();
   Check(p.TryNavigateMobilePageBack(replacement)&&p.ContentFrame.Content is ChatPage&&p.ContentFrame.LastParameter==null,"File top-bar back enters the real lazy new conversation when no content history remains");
   Check(ReferenceEquals(p.TopBarMobileCommandsHost.Content,p.Mdl2ChatCommands)&&replacement.Parent==null&&p.Mdl2ChatCommands.Visibility==Visibility.Visible,"Page departure restores the default chat bar in the same host");
   p.SettingsFrameHost.Visibility=Visibility.Visible;p.Commands();Check(p.TopBarMobileCommandsHost.Visibility==Visibility.Collapsed,"Settings never display a stale mobile chat or file command bar");
  }
  DeviceCompatibilityService.UseDesktopWinUi=true;var desktop=new Probe();desktop.InitCommands();var bar=new CommandBar();
  Check(!desktop.SetMobilePageCommands(bar)&&bar.Parent==null&&desktop.Mdl2SidebarCommandsHost.Children.Contains(desktop.Mdl2ChatCommands),"Desktop keeps its sidebar command footer and refuses the WP mounting API");
  DeviceCompatibilityService.UseDesktopWinUi=false;UiStyleService.IsMdl2=false;var current=new Probe();Check(!current.SetMobilePageCommands(new CommandBar()),"Current appearance cannot accidentally opt into MDL2's mobile command host");UiStyleService.IsMdl2=true;
 }
 static void MobilePaneFocus(){
  DeviceCompatibilityService.UseDesktopWinUi=false;var p=new Probe();var searchEditor=new Control();
  p.Open(true);Check(ReferenceEquals(FocusManager.Focused,p.NewChatButton)&&p._mdl2PaneFocusPending,"Opening the mobile pane targets a non-editing native navigation button");
  p.SearchFocus(searchEditor,FocusState.Programmatic);Check(ReferenceEquals(FocusManager.Focused,p.NewChatButton),"Automatic first-search focus is redirected only during mobile pane opening");
  p.SearchPointer();p.SearchFocus(searchEditor,FocusState.Programmatic);p.Dispatcher.Drain();Check(ReferenceEquals(FocusManager.Focused,searchEditor),"An explicit tap on search is allowed even during the opening dispatcher turn");
  var draftEditor=new Control();draftEditor.Focus(FocusState.Pointer);p.Open(false);p.Dispatcher.Drain();Check(ReferenceEquals(FocusManager.Focused,draftEditor)&&!p._mdl2PaneFocusPending,"Closing the pane leaves the conversation draft's focus untouched");
  p.Mdl2NavigationView.IsPaneOpen=true;Check(ReferenceEquals(FocusManager.Focused,p.NewChatButton),"System/native swipe opening through IsPaneOpen gets the same non-editing focus policy");
  p.SearchFocus(searchEditor,FocusState.Keyboard);p.Dispatcher.Drain();Check(ReferenceEquals(FocusManager.Focused,searchEditor),"Keyboard navigation into mobile search remains available");
  p.Open(false);p.Open(true);p.Open(false);draftEditor.Focus(FocusState.Pointer);p.Dispatcher.Drain();Check(ReferenceEquals(FocusManager.Focused,draftEditor),"Stale queued opening work cannot steal focus after a close");
  p.Open(true);p.Dispatcher.Drain();p.SearchFocus(searchEditor,FocusState.Programmatic);Check(ReferenceEquals(FocusManager.Focused,searchEditor)&&!p._mdl2PaneFocusPending,"Opening protection expires instead of permanently blocking search focus");
  DeviceCompatibilityService.UseDesktopWinUi=true;var pc=new Probe();draftEditor.Focus(FocusState.Keyboard);pc.Open(true);pc.Dispatcher.Drain();Check(ReferenceEquals(FocusManager.Focused,draftEditor)&&pc.NewChatButton.FocusCalls==0,"Desktop pane opening does not change the editor or PC keyboard focus");
  pc.SearchFocus(searchEditor,FocusState.Keyboard);Check(ReferenceEquals(FocusManager.Focused,searchEditor),"Desktop search keeps its normal keyboard focus route");
 }
 static void IncrementalGroups(){
  DeviceCompatibilityService.UseDesktopWinUi=true;var p=new Probe();var pinned=Session("pinned","Pinned","2026-10-31");pinned.IsPinned=true;var normal=Session("normal","Local computer in title only","2026-10-31");var device=Session("device","Device used","2026-10-31");device.LocalComputerUsed=true;var first=Session("f1","Folder one","2026-10-31");var second=Session("f2","Folder two","2026-10-31");
  p._sessions.AddRange(new[]{pinned,normal,device,first,second});p._customLocalSessions.Add(Session("local:model","Third-party source","2026-10-31"));p._folders.Add(new ChatFolder{Id="a",Name="A",IsExpanded=true,Sessions=new List<SessionInfo>{first}});p._folders.Add(new ChatFolder{Id="b",Name="B",Sessions=new List<SessionInfo>{second}});p._activeSessionId="normal";p.Refresh();
  object source=p._mdl2SidebarSource.Source;var selected=p.Mdl2SessionList.SelectedItem;var regular=p.Group("regular");var row=regular.Items.First(item=>item.Session.Id=="normal");var deviceRow=regular.Items.First(item=>item.Session.Id=="device");var localRow=p.Group("local").Items[0];var pinnedGroup=p.Group("pinned");var pinnedRow=pinnedGroup.Items[0];int notifications=0;var groups=(ObservableCollection<Mdl2SidebarGroup>)source;int resets=0;groups.CollectionChanged+=(sender,args)=>{if(args.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)resets++;};pinnedGroup.PropertyChanged+=(sender,args)=>notifications++;
  Check(row.Glyph==null&&row.GlyphVisibility==Visibility.Collapsed&&!row.IsLocalConversation,"Normal conversation rows have no icon, regardless of title wording");
  Check(deviceRow.Glyph=="\uE968"&&deviceRow.GlyphVisibility==Visibility.Visible&&!deviceRow.IsLocalConversation,"Only the actual local-computer flag supplies the device glyph for official conversations");
  Check(localRow.IsLocalConversation&&localRow.Glyph==null,"Third-party/local-save source semantics remain explicit without implying local-computer use");
  p.Toggle(pinnedGroup);Check(ReferenceEquals(source,p._mdl2SidebarSource.Source)&&ReferenceEquals(selected,p.Mdl2SessionList.SelectedItem)&&ReferenceEquals(row,regular.Items.First(item=>item.Session.Id=="normal")),"Collapsing an unrelated group preserves the source, active selection and unaffected row identity");
  Check(pinnedGroup.Items.Count==0&&!pinnedGroup.IsExpanded&&notifications>0&&ServerConfig.PinnedMode=="collapsed","Pinned collapse updates observable rows and native header state without a list rebuild");
  p.Toggle(pinnedGroup);Check(ReferenceEquals(pinnedRow,pinnedGroup.Items[0])&&pinnedGroup.IsExpanded&&ServerConfig.PinnedMode=="medium","Reopening pinned conversations reuses their original data rows and saved height preference");
  var folderRoot=p.Group("folders");var folderA=p._mdl2FolderGroups[0];var folderB=p._mdl2FolderGroups[1];var folderRow=folderA.Items[0];
  p.Toggle(folderRoot);Check(!groups.Contains(folderA)&&!groups.Contains(folderB)&&ReferenceEquals(source,p._mdl2SidebarSource.Source)&&ReferenceEquals(selected,p.Mdl2SessionList.SelectedItem),"Folder-section collapse removes only its folder groups from the existing source");
  p.Toggle(folderRoot);Check(groups.IndexOf(folderA)==groups.IndexOf(folderRoot)+1&&groups.IndexOf(folderB)==groups.IndexOf(folderA)+1&&ReferenceEquals(folderRow,folderA.Items[0])&&resets==0,"Folder-section reopening restores the same ordered groups and rows without a source Reset");
  p.Toggle(folderB);Check(folderA.Items.Count==0&&folderB.Items.Count==1&&!folderA.Folder.IsExpanded&&folderB.Folder.IsExpanded&&p.FolderSaves==1,"Native folder toggles preserve the existing single-expanded-folder and persistence policy");
  p.Toggle(regular);Check(regular.Items.Count==0&&ServerConfig.RegularMode=="collapsed","Regular conversations collapse through their existing persisted preference");p.Toggle(regular);Check(ReferenceEquals(row,regular.Items.First(item=>item.Session.Id=="normal"))&&ReferenceEquals(selected,p.Mdl2SessionList.SelectedItem),"Regular reopening restores the same selected data row");
  var local=p.Group("local");p.Toggle(local);p.Toggle(local);Check(ReferenceEquals(localRow,local.Items[0])&&p.Transitions==9,"All group actions route through the native animation module while retaining data identity");
  foreach(var button in new[]{new Button(),p.UserProfileButton,new Button()}){var template=button.Template;p.NativeButton(button);Check(button.Background is SolidColorBrush&&ReferenceEquals(((SolidColorBrush)button.Background).Color,Windows.UI.Colors.Transparent)&&button.BorderThickness.Value==1&&ReferenceEquals(button.BorderBrush,Mdl2ControlStyles.NativeBorder)&&ReferenceEquals(button.Template,template)&&button.UseSystemFocusVisuals,"Idle navigation/account/action buttons are transparent while native Reveal border geometry, template and focus remain intact");}
  foreach(var button in new[]{p.NewChatButton,new Button()}){var template=button.Template;button.Background=new SolidColorBrush(Windows.UI.Colors.Transparent);p.NativeCreationButton(button);Check(ReferenceEquals(button.Background,Mdl2ControlStyles.NativeBackground)&&ReferenceEquals(button.Style,Mdl2ControlStyles.RevealStyle)&&ReferenceEquals(button.Template,template)&&button.BorderThickness.Value==1&&button.UseSystemFocusVisuals,"New and temporary creation actions clear the transparent override and retain native theme background, Reveal border, template and focus");}
 }
 static void LazyNewConversation(){
  foreach(bool mdl2 in new[]{false,true})foreach(bool desktop in new[]{false,true}){
   UiStyleService.IsMdl2=mdl2;DeviceCompatibilityService.UseDesktopWinUi=desktop;var p=new Probe();var stored=Session("saved","Keep this conversation","2026-10-31");p._sessions.Add(stored);var savedList=p._sessions;int writes=ChatService.Instance.ServerWrites,saves=ChatService.Instance.Saves;
   p.Empty();Check(p.ContentFrame.Content is ChatPage&&p.ContentFrame.LastParameter==null&&p._activeSessionId==null&&p.ContentFrame.Visibility==Visibility.Visible,"Home opens the real lazy conversation in every appearance/device branch");
   int navigations=p.ContentFrame.Navigations;p.New();Check(p.ContentFrame.Navigations==navigations+1&&p.ContentFrame.LastParameter==null&&p.ContentFrame.BackStack.Count==0,"The restored sidebar new-chat action uses the same lazy root conversation");
   p._activeSessionId="saved";p.ShowWelcomeAfterSessionDeleted("saved");Check(p.ContentFrame.Content is ChatPage&&p.ContentFrame.LastParameter==null&&p._activeSessionId==null&&ReferenceEquals(savedList,p._sessions)&&p._sessions.Contains(stored),"Deleting the active conversation routes to new chat without clearing unrelated cached sessions");
   p.ContentFrame.Content=new Page();p.ContentFrame.BackStack.Clear();Check(p.SystemBack()&&p.ContentFrame.Content is ChatPage&&p.ContentFrame.LastParameter==null,"Content-root back returns to a usable new conversation instead of a separate welcome page");
   navigations=p.ContentFrame.Navigations;Check(!p.SystemBack()&&p.ContentFrame.Navigations==navigations,"Back on an already empty conversation preserves its draft and normal platform exit policy");
   var settings=new Probe();settings.ShowSettingsPage(typeof(SettingsPage));Check(settings.SystemBack()&&settings.ContentFrame.Content is ChatPage&&settings.ContentFrame.LastParameter==null,"Settings-root back with no earlier content enters the lazy conversation");
   foreach(string destination in new[]{"new","home","last"}){ServerConfig.Startup=destination;ServerConfig.LastSession=null;SuspendedChatStateService.State=null;var startup=new Probe();startup.OpenStartupDestinationAsync().GetAwaiter().GetResult();Check(startup.ContentFrame.Content is ChatPage&&startup.ContentFrame.LastParameter==null,"All startup roots, including a missing last session, have the new-conversation UI");}
   Check(ChatService.Instance.ServerWrites==writes&&ChatService.Instance.Saves==saves&&ReferenceEquals(savedList,p._sessions),"Opening new/home/back/delete roots does not create a server session or rewrite conversation caches");
  }
  UiStyleService.IsMdl2=true;DeviceCompatibilityService.UseDesktopWinUi=true;
 }
}
"@
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-mdl2-navigation-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function ExecuteNavigation([string]$name, [string]$body, [bool]$expected) {
    $path = Join-Path $work ($name + '.cs'); $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($path,$body,[Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe /langversion:7.3 "/out:$exe" $path (Join-Path $root 'CX RAI/Helpers/SessionDateHelper.cs')
    if ($LASTEXITCODE) { throw "MDL2 navigation policy compilation failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    if (($code -eq 0) -ne $expected) { throw "MDL2 navigation assertions failed: $name $output" }
    if ($expected) { $output } else { "PASS: caught navigation mutation $name" }
}
ExecuteNavigation 'production' $driver $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('full-hide-desktop-sidebar','? (inline ? SplitViewDisplayMode.CompactInline : SplitViewDisplayMode.CompactOverlay)','? (inline ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay)'),
        @('topbar-empty-slot','TopBarMobileCommandsHost.Width = 48 + visible * buttonWidth;','TopBarMobileCommandsHost.Width = 88 + visible * buttonWidth;'),
        @('expanded-hit-target-while-closed','command.Height = bar.IsOpen ? double.NaN : 40;','command.Height = double.NaN;'),
        @('lose-mobile-command-menu','bar.SecondaryCommands.Insert(overflowIndex++, command);','overflowIndex++;'),
        @('stale-owner-clears-current','if (!ReferenceEquals(_mobilePageCommands, commands) || commands == null) return;','if (commands == null) return;'),
        @('block-explicit-search','!_mdl2SearchFocusRequested && state == FocusState.Programmatic','state == FocusState.Programmatic'),
        @('permanent-search-block','_isSidebarOpen && _mdl2PaneFocusPending &&','_isSidebarOpen &&'),
        @('block-keyboard-search','state == FocusState.Programmatic','(state == FocusState.Programmatic || state == FocusState.Keyboard)'),
        @('idle-grey-navigation','button.Background = new SolidColorBrush(Windows.UI.Colors.Transparent);','button.Background = new SolidColorBrush(new object());'),
        @('transparent-creation-action','button.ClearValue(Control.BackgroundProperty);','button.Background = new SolidColorBrush(Windows.UI.Colors.Transparent);'),
        @('keep-profile-name-below','Grid.SetRow(UsernameTextBlock, expanded ? 1 : 0);','Grid.SetRow(UsernameTextBlock, 1);'),
        @('clip-compact-profile-padding','UserProfileButton.Padding = new Thickness(Mdl2ProfileInset - border.Left, 0, Mdl2ProfileInset - border.Right, 0);','UserProfileButton.Padding = new Thickness(0);'),
        @('crowd-default-footer','Math.Min(fittingCommands, SidebarFooterShortcutLimit(paneWidth))','fittingCommands'),
        @('reserve-long-name-for-every-account','Mdl2CompactProfileHost.Width = Math.Min(avatarSlot + nameSlot, profileBudget);','Mdl2CompactProfileHost.Width = 120;'),
        @('fixed-profile-height','UserProfileButton.Height = double.NaN;','UserProfileButton.Height = 48;'),
        @('clip-mobile-profile-padding','UserProfileButton.Padding = new Thickness(4, 0, 4, 0);','UserProfileButton.Padding = new Thickness(4);'),
        @('erase-native-reveal-border','button.ClearValue(Control.BorderThicknessProperty);','button.BorderThickness = new Thickness(0);'),
        @('restore-normal-chat-icon','Glyph = localComputer ? "\uE968" : null','Glyph = localComputer ? "\uE968" : "\uE8F2"'),
        @('rebuild-source-on-toggle','SetMdl2GroupItemsExpanded(group, expanding);','SetMdl2GroupItemsExpanded(group, expanding); RefreshMdl2Sidebar("");'),
        @('eager-server-empty-chat','OpenChat(UiText.T(','ChatService.Instance.CreateSessionAsync("eager", "auto").GetAwaiter().GetResult(); OpenChat(UiText.T(')
    )) {
        $changed = $driver.Replace($mutation[1],$mutation[2])
        if ($changed -ceq $driver) { throw "Missing navigation mutation anchor: $($mutation[0])" }
        ExecuteNavigation $mutation[0] $changed $false
    }
}

[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable); $ns.AddNamespace('x','http://schemas.microsoft.com/winfx/2006/xaml')
$split = $xaml.SelectSingleNode('//*[@x:Name="Mdl2NavigationView"]',$ns)
$list = $xaml.SelectSingleNode('//*[@x:Name="Mdl2SessionList"]',$ns)
if ($split.LocalName -ne 'SplitView' -or $list.LocalName -ne 'ListView') { throw 'MDL2 shell must use platform SplitView and ListView' }
if ($list.SelectSingleNode('ancestor::*[local-name()="ScrollViewer"]')) { throw 'Native MDL2 navigation cannot be nested in an unbounded ScrollViewer' }
if (!$list.SelectSingleNode('.//*[local-name()="ItemsStackPanel"]')) { throw 'MDL2 navigation must retain the virtualizing platform panel' }
if ($list.SelectSingleNode('.//*[local-name()="ControlTemplate"]')) { throw 'MDL2 navigation cannot replace the platform item state template' }
'PASS: native MDL2 SplitView/ListView/virtualization/template structure contracts'

$commands = $xaml.SelectSingleNode('//*[@x:Name="Mdl2ChatCommands"]',$ns)
$sidebarHost = $xaml.SelectSingleNode('//*[@x:Name="Mdl2SidebarCommandsHost"]',$ns)
if ($commands.LocalName -ne 'CommandBar' -or $commands.GetAttribute('ClosedDisplayMode') -ne 'Compact' -or
    $commands.GetAttribute('DefaultLabelPosition') -ne 'Bottom' -or $commands.GetAttribute('IsDynamicOverflowEnabled') -ne 'True') {
    throw 'MDL2 commands must use native compact/bottom labels and dynamic overflow for the 280px pane'
}
if ($commands.HasAttribute('Grid.Row') -or $commands.ParentNode.GetAttribute('x:Name') -ne 'MainContent' -or
    $commands.ParentNode.SelectNodes('*[local-name()="Grid.RowDefinitions"]/*[local-name()="RowDefinition"]').Count -ne 1) {
    throw 'MDL2 commands must have no persistent bottom content row before the device-specific host takes ownership'
}
if ($sidebarHost.GetAttribute('Grid.Row') -ne '4' -or $sidebarHost.ParentNode.GetAttribute('x:Name') -ne 'SidebarPanel') {
    throw 'Desktop MDL2 command host must dock in the sidebar footer row'
}
if ($xaml.SelectSingleNode('//*[@x:Name="Mdl2ExpandedProfileHost"]',$ns) -or
    $commands.GetAttribute('Opened') -ne 'Mdl2ChatCommands_Opened' -or $commands.HasAttribute('Closed') -or
    (Method 'Mdl2ChatCommands_Opened') -match '\.(Content|Template)\s*=|Children\.(Remove|Add)') {
    throw 'Opening the native command bar must keep its existing account content and native template'
}
if ($commands.GetAttribute('Opening') -ne 'Mdl2ChatCommands_Opening' -or
    !(Method 'Mdl2ChatCommands_Opened').Contains('PointerLightService.InitializePopup')) {
    throw 'Native overflow must refresh export availability and attach the popup edge effect'
}
foreach ($entry in @(@('Mdl2FileLibraryCommand','FileLibraryButton_Click'),@('Mdl2SettingsCommand','SettingsButton_Click'),@('Mdl2ScanLoginCommand','ScanLoginButton_Click'))) {
    $command = $xaml.SelectSingleNode('//*[@x:Name="' + $entry[0] + '"]',$ns)
    if ($command.LocalName -ne 'AppBarButton' -or $command.GetAttribute('Click') -ne $entry[1]) {
        throw "Merged sidebar command must retain its original business handler: $($entry[0])"
    }
}
if ($xaml.SelectNodes('//*[@x:Name="UserProfileButton"]',$ns).Count -ne 1 -or
    !$commands.SelectSingleNode('.//*[@x:Name="Mdl2CompactProfileHost"]',$ns) -or
    $commands.SelectSingleNode('.//*[local-name()="ControlTemplate"]')) {
    throw 'Account presentation must reuse one real profile button and the native CommandBar template'
}
$initializeCommands = Method 'InitializeMdl2SidebarCommands'
foreach ($contract in @('if (!DeviceCompatibilityService.UseDesktopWinUi)',
    'MainContent.Children.Remove(Mdl2ChatCommands);','Grid.SetRow(Mdl2ChatCommands, 0);','Mdl2SidebarCommandsHost.Children.Add(Mdl2ChatCommands);',
    'SidebarFooter.Children.Remove(UserProfileButton);','SidebarFooter.Visibility = Visibility.Collapsed;')) {
    if (!$initializeCommands.Contains($contract)) { throw "Missing desktop-only footer merge contract: $contract" }
}
$profileContent = $xaml.SelectSingleNode('//*[@x:Name="UserProfileContent"]',$ns)
$profilePresentation = Method 'UpdateMdl2ProfilePresentation'
if ($profileContent.ParentNode.GetAttribute('Name','http://schemas.microsoft.com/winfx/2006/xaml') -ne 'UserProfileButton' -or
    !$initializeCommands.Contains('RegisterPropertyChangedCallback(AppBar.IsOpenProperty') -or
    $profilePresentation.Contains('.Content =') -or $profilePresentation.Contains('.Width =') -or
    !$profilePresentation.Contains('if (!UiStyleService.IsMdl2 || !DeviceCompatibilityService.UseDesktopWinUi) return;')) {
    throw 'Desktop MDL2 expansion must arrange the existing username without replacing the content or resizing its host'
}
foreach ($avatarName in @('UserAvatarBorder','UserAvatarImageBorder')) {
    $avatar = $xaml.SelectSingleNode('//*[@x:Name="' + $avatarName + '"]',$ns)
    if ($avatar.GetAttribute('Width') -ne '32' -or $avatar.GetAttribute('Height') -ne '32' -or
        [regex]::IsMatch($source + $mainSource, $avatarName + '\.(?:Width|Height)\s*=')) {
        throw "Account avatar must retain its original 32px size: $avatarName"
    }
}
$commandVisibility = Method 'UpdateMdl2ChatCommands'
if (!$commandVisibility.Contains('if (DeviceCompatibilityService.UseDesktopWinUi)') -or
    !$commandVisibility.Contains('Mdl2ChatCommands.Visibility = Visibility.Visible;') -or
    !$commandVisibility.Contains('Mdl2RefreshChatCommand.Visibility = chatCommandsVisible ? Visibility.Visible : Visibility.Collapsed;')) {
    throw 'Desktop sidebar file/settings/account commands must stay available across content navigation'
}
'PASS: desktop sidebar-only footer merge, stable single 32px profile and mobile shared top-bar command contracts'

$topBar = $xaml.SelectSingleNode('//*[@x:Name="TopBar"]',$ns)
$topNavigation = $xaml.SelectSingleNode('//*[@x:Name="TopBarNavigationControls"]',$ns)
$back = $xaml.SelectSingleNode('//*[@x:Name="SettingsBackButton"]',$ns)
$hamburger = $xaml.SelectSingleNode('//*[@x:Name="HamburgerButton"]',$ns)
$dragRegion = $xaml.SelectSingleNode('//*[@x:Name="TitleBarDragRegion"]',$ns)
if ($topNavigation.ParentNode -ne $topBar -or $back.ParentNode -ne $topNavigation -or
    $hamburger.ParentNode.ParentNode -ne $topNavigation -or
    $hamburger.ParentNode.GetAttribute('Grid.Column') -ne '1' -or $back.GetAttribute('Grid.Column') -ne '0' -or
    $topNavigation.GetAttribute('Grid.Column') -ne '0' -or $dragRegion.GetAttribute('Grid.Column') -ne '1' -or
    $back.SelectSingleNode('ancestor::*[@x:Name="TitleBarDragRegion"]',$ns)) {
    throw 'Desktop settings back and sidebar toggle must share the top window row outside the caption drag region'
}
if ($back.GetAttribute('Click') -ne 'SettingsBackButton_Click' -or $back.GetAttribute('Visibility') -ne 'Collapsed' -or
    $back.GetAttribute('Width') -ne '40' -or $back.GetAttribute('Height') -ne '40' -or
    $back.GetAttribute('FontFamily') -ne 'Segoe MDL2 Assets' -or $back.GetAttribute('Content') -ne [string][char]0xE72B -or
    !$back.GetAttribute('AutomationProperties.Name') -or $back.SelectSingleNode('.//*[local-name()="ControlTemplate"]')) {
    throw 'Title-bar settings back must be a named, initially hidden native MDL2 button with its real handler'
}
'PASS: settings back shares the window top row with the sidebar toggle and stays outside its drag region'

$mobileHost = $xaml.SelectSingleNode('//*[@x:Name="TopBarMobileCommandsHost"]',$ns)
if ($mobileHost.ParentNode -ne $topBar -or $mobileHost.GetAttribute('Grid.Column') -ne '2' -or
    $mobileHost.GetAttribute('HorizontalContentAlignment') -ne 'Stretch' -or $mobileHost.GetAttribute('MinWidth') -ne '0' -or
    $dragRegion.GetAttribute('MinWidth') -ne '0' -or $dragRegion.HasAttribute('Width')) {
    throw 'The WP top-bar host must share the hamburger row and let its title shrink before native overflow'
}
foreach ($eventName in @('PaneOpening','PaneOpened')) {
    if ($split.HasAttribute($eventName) -or $source.Contains('.' + $eventName + ' +=')) {
        throw 'PaneOpening/PaneOpened require the newer 16299 API; mobile focus must use the v1 IsPaneOpen callback'
    }
}
foreach ($contract in @('RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty',
    'NewChatButton.TabIndex = 0;','SearchBox.TabIndex = 1;',
    'SearchBox.AddHandler(UIElement.PointerPressedEvent','SearchBox.GotFocus += Mdl2SearchBox_GotFocus;',
    'SidebarCreationCommands.Visibility = Visibility.Visible;')) {
    if (!$source.Contains($contract)) { throw "Mobile pane focus / restored new-chat commands lack production wiring: $contract" }
}
$groupStyle = $list.SelectSingleNode('.//*[local-name()="GroupStyle"]')
$groupContainer = $groupStyle.SelectSingleNode('*[local-name()="GroupStyle.HeaderContainerStyle"]/*[local-name()="Style"]')
foreach ($property in @('HorizontalAlignment','HorizontalContentAlignment')) {
    if (!$groupContainer.SelectSingleNode('*[local-name()="Setter" and @Property="' + $property + '" and @Value="Stretch"]')) {
        throw "Native group headers must stretch all the way to the trailing actions: $property"
    }
}
$header = $groupStyle.SelectSingleNode('*[local-name()="GroupStyle.HeaderTemplate"]/*[local-name()="DataTemplate"]/*[local-name()="Grid"]')
$headerContent = $header.SelectSingleNode('*[local-name()="Button"]/*[local-name()="Grid"]')
$headerColumns = @($headerContent.SelectNodes('*[local-name()="Grid.ColumnDefinitions"]/*'))
if ($headerColumns.Count -ne 6 -or $headerColumns[1].Width -ne '*' -or
    $headerColumns[2].Width -ne 'Auto' -or $headerColumns[3].Width -ne 'Auto' -or
    $headerColumns[4].Width -ne 'Auto' -or $headerColumns[5].Width -ne '20') {
    throw 'Group titles must retain flexible width with independent add/more actions and count before the trailing arrow'
}
$itemGrid = $list.SelectSingleNode('*[local-name()="ListView.ItemTemplate"]/*[local-name()="DataTemplate"]/*[local-name()="Grid"]')
$itemColumns = @($itemGrid.SelectNodes('*[local-name()="Grid.ColumnDefinitions"]/*'))
$itemGlyph = $itemGrid.SelectSingleNode('*[local-name()="FontIcon"]')
if ($itemColumns[0].Width -ne 'Auto' -or $itemColumns[1].Width -ne '*' -or $itemColumns[2].Width -ne 'Auto' -or
    $itemGlyph.GetAttribute('Visibility') -ne '{Binding GlyphVisibility}') {
    throw 'Normal rows cannot reserve an empty icon column; device glyphs and trailing more actions must remain aligned'
}
$creation = $xaml.SelectSingleNode('//*[@x:Name="SidebarCreationCommands"]',$ns)
$newChat = $xaml.SelectSingleNode('//*[@x:Name="NewChatButton"]',$ns)
$temporaryChat = $xaml.SelectSingleNode('//*[@x:Name="TemporaryChatButton"]',$ns)
if ($creation.ParentNode -ne $newChat.ParentNode.ParentNode -or $newChat.ParentNode -ne $creation -or $temporaryChat.ParentNode -ne $creation -or
    $creation.GetAttribute('Grid.Row') -ne '1' -or $newChat.GetAttribute('Click') -ne 'NewChatButton_Click' -or
    !$temporaryChat.SelectSingleNode('.//*[local-name()="MenuFlyoutItem" and @Click="TemporaryChatMenuItem_Click"]')) {
    throw 'The two native sidebar creation actions must remain directly below search and retain their real business handlers'
}
$initializeNavigation = Method 'InitializeMdl2Navigation'
foreach ($name in @('NewChatButton','TemporaryChatButton')) {
    if (!$initializeNavigation.Contains('ApplyMdl2NavigationButton(' + $name + ', false);')) {
        throw "Creation actions must opt into their native grey theme background: $name"
    }
}
if ($initializeNavigation.Contains('AppBarButtonRevealStyle')) {
    throw 'Explicit AppBarButton base styles prevent the native CommandBar overflow Auto/Stretch container style'
}
foreach ($command in $commands.SelectNodes('.//*[local-name()="AppBarButton"]')) {
    foreach ($property in @('Style','Width','MinWidth','MaxWidth','HorizontalAlignment','Template')) {
        if ($command.HasAttribute($property)) { throw "CommandBar owns native primary/overflow sizing; explicit $property on $($command.GetAttribute('Name','http://schemas.microsoft.com/winfx/2006/xaml'))" }
    }
}
'PASS: native CommandBar context owns primary/overflow styles; creation actions alone restore native grey resting backgrounds'
if ($xaml.SelectSingleNode('//*[@x:Name="WelcomePanel" or @x:Name="WelcomeTitle"]',$ns) -or
    ($mainSource + $source).Contains('WelcomePanel') -or ($mainSource + $source).Contains('WelcomeTitle')) {
    throw 'A separate welcome page must not remain in any shell navigation branch'
}
$groupClick = Method 'Mdl2Group_Click'
if ($groupClick.Contains('RefreshMdl2Sidebar') -or !(Method 'ApplyMdl2GroupToggle').Contains('SetMdl2GroupItemsExpanded') -or
    !$groupClick.Contains('CompleteMdl2GroupTransition(group);') -or !$groupClick.Contains('RunMdl2GroupTransition(') -or
    !(Method 'RefreshMdl2Sidebar').Contains('CancelMdl2GroupTransitions();') -or
    !(Method 'Mdl2SessionList_ContainerContentChanging').Contains('CompleteMdl2GroupTransitionForContainer(args.ItemContainer);') -or
    !$mainSource.Contains('CancelMdl2GroupTransitions();')) {
    throw 'Group actions must update their live collections through cancellable native animation hooks'
}
'PASS: WP14393-compatible pane focus, restored sidebar creation, native full-width/trailing layout, sparse icons and lazy conversation roots'

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'RunMdl2SidebarAnimationHarness.ps1') -VerifyMutations
if ($LASTEXITCODE -ne 0) { throw 'MDL2 group theme animation regression failed' }
"Evidence: $work"
