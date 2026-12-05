param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$mainPath = Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'
$chatPath = Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'
$main = [IO.File]::ReadAllText($mainPath)
$chat = [IO.File]::ReadAllText($chatPath)
$groups = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ToolActivities.cs'))
$ownership = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.StreamOwnership.cs'))
# Mask comments/strings without changing positions: braces in either are not C# blocks.
function Mask([string]$s) {
    [regex]::Replace($s, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''', [System.Text.RegularExpressions.MatchEvaluator]{param($m) ' ' * $m.Length})
}
function Method([string]$s, [string]$name) {
    $masked = Mask $s
    $match = [regex]::Match($masked, '(?m)^\s*(?:private|protected|public) [^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    if (!$match.Success) { throw "Missing production method: $name" }
    $open = $masked.IndexOf('{', $match.Index)
    $depth = 1; $end = $open + 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        if ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($depth) { throw "Unbalanced production method: $name" }
    $s.Substring($match.Index, $end - $match.Index)
}
function Field([string]$s, [string]$name) {
    $m = [regex]::Match($s, '(?m)^\s*private[^\r\n;]*\b' + $name + '\s*=[^;]+;')
    if (!$m.Success) { throw "Missing production field: $name" }
    $m.Value
}
function Require([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
$completion = Method $chat 'ChatService_OnStreamCompleted'
$begin = $completion.IndexOf('                RenderStreamContent();')
$end = $completion.IndexOf('                ResearchProgressRecord researchRecord;', $begin)
Require ($begin -ge 0 -and $end -gt $begin) 'Completion reveal/flush block moved: update extractor, do not silently substitute a model.'
$completionBlock = $completion.Substring($begin, $end - $begin)
Require ($completion.Contains('aiContent = ChatPresentationPolicy.VisibleContent(_currentAiContent.ToString());') -and $completion.Contains('Content = aiContent') -and $completion.Contains('AddRenderedAiMessageToUI(assistantMessage)')) 'Final reply must filter protocol metadata from the complete raw buffer, not transient rich-tree text.'
foreach ($name in @('StartThinkingAnimation','ClearStreamState','ChatService_OnStreamCompleted')) {
    $body = Method $chat $name
    foreach ($reset in @('_richStreamRenderDirty = false;', '_lastRichStreamRenderTimestamp = 0;', '_streamTextReveal.Reset();', '_isStreamRenderPending = false;')) {
        Require ($body.Contains($reset)) "$name is missing $reset"
    }
}
$errorHandler = Method $chat 'ChatService_OnError'
Require ($errorHandler.Contains('ChatService_OnStreamCompleted(streamId, false);') -and !$errorHandler.Contains('_currentAiContent.Clear();')) 'Errors must preserve the raw buffer and delegate cleanup to the shared completion path.'
Require ([regex]::IsMatch($chat, '(?s)_activeStreamId = turnDiagnostics.OperationId;.{0,700}_richStreamRenderDirty = false;.{0,300}_isStreamRenderPending = false;')) 'New stream identity must reset throttle and scheduling state.'
Require ($completion.Contains('_richStreamRenderDirty = false;') -and $completion.Contains('_lastRichStreamRenderTimestamp = 0;')) 'Completion/cancellation cleanup missing throttle reset.'
$timer = Method $main 'RefreshTimer_Tick'
Require ($timer.Contains('RefreshSessionsFromServer(automatic: true)') -and $timer.Contains('_isAutomaticRefreshPending') -and $timer.Contains('finally')) 'Timer must use automatic nonqueuing path and release its pending guard.'
# Execute exact reset blocks as well as checking their containing lifecycle methods.
$newTurn = Method $chat 'StartMessageStreamAsync'
$newTurnBlock = [regex]::Match($newTurn, '(?s)lock \(_streamContentLock\)\s*\{\s*_activeStreamId = turnDiagnostics.OperationId;.*?\}').Value
Require ($newTurnBlock.Length -gt 0) 'New-turn atomic reset block moved.'
$clear = Method $chat 'ClearStreamState'
$clearBlock = [regex]::Match($clear, '(?s)_lastRenderedContentLength = 0;.*?_isStreamRenderPending = false;').Value
Require ($clearBlock.Length -gt 0) 'Clear-stream reset block moved.'
$mainMethods = @('TryBeginAutomaticFolderRefresh','RefreshSessionsFromServer','GetSidebarScrollViewer','RefreshSessionList') | ForEach-Object { Method $main $_ }
$chatMethods = @('ChatPage_SizeChanged','ScheduleStreamRender','TryBeginRichStreamRender','RenderStreamContent','HasPendingStreamReveal','AppendStreamAnswerContent','CreateReasoningSection') | ForEach-Object { Method $chat $_ }
$chatMethods += @('FlushStreamProgress','AppendToolReport','AppendToolRow','BeginFinalAnswer','SavedFinalAnswerOffset') | ForEach-Object { Method $groups $_ }
$driver = @"
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Services;
class SessionInfo { public string Id, SessionKind, Title; public bool IsPinned; }
class ChatService {
 public static ChatService Instance = new ChatService(); public const string ImportedOfficialSessionKind="imported";
 public List<SessionInfo> Response=new List<SessionInfo>(); public int Calls; public bool FailNetwork; public TaskCompletionSource<List<SessionInfo>> Gate;
 public Task<List<SessionInfo>> GetSessionsAsync() { Calls++; if(FailNetwork) return Task.FromException<List<SessionInfo>>(new Exception("network")); return Gate == null ? Task.FromResult(Response) : Gate.Task; }
 public void SaveSessionsToCache(List<SessionInfo> x) {}
}
class TestItems:List<object> {public Action BeforeClear; public new void Clear(){if(BeforeClear!=null)BeforeClear();base.Clear();}}
class DependencyObject { public DependencyObject Parent; }
static class VisualTreeHelper { public static DependencyObject GetParent(DependencyObject element){return element.Parent;} }
class ScrollViewer : DependencyObject {
 public double VerticalOffset, ScrollableHeight=500;
 public int Layouts, ViewChanges;
 public bool DisableAnimation;
 public void UpdateLayout(){Layouts++;}
 public void ChangeView(double? x,double? y,float? zoom,bool disableAnimation){if(y.HasValue)VerticalOffset=y.Value;ViewChanges++;DisableAnimation=disableAnimation;}
}
class Box { public string Text="", Glyph=""; public object Content, SelectedItem; public Visibility Visibility; public TestItems Items=new TestItems(); public DependencyObject ItemsPanelRoot; }
enum Visibility {Visible,Collapsed}
static class CustomLocalChatService {public static bool IsLocalSession(SessionInfo s){return false;}}
static class DiagnosticLog {public static void Write(string a,string b,int c,int d){}}
static class UiStyleService {public static bool IsMdl2 {get{return false;}}}
class MainProbe {
 readonly SemaphoreSlim _sessionRefreshLock = new SemaphoreSlim(1,1);
 long _lastAutomaticFolderRefreshTimestamp;
 bool _isNavigatedAway, _hasLoadedSessions, _isRefreshingSessionList; string _activeSessionId="";
 bool _arePinnedSessionsExpanded=true, _areUncategorizedSessionsExpanded=true, _animatePinnedSectionExpansion, _animateUncategorizedSectionExpansion;
 $(Field $main '_sessionListNeedsRefresh')
 Box SessionListView=new Box(), CustomLocalSessionListView=new Box(), PinnedSessionListView=new Box(), PinnedSectionHeader=new Box(), PinnedSessionCountText=new Box(), PinnedSectionChevron=new Box(), UncategorizedSectionHeaderButton=new Box(), UncategorizedSessionCountText=new Box(), UncategorizedSectionChevron=new Box();
 Box Mdl2SessionList=new Box();
 public readonly ScrollViewer SidebarScrollViewer=new ScrollViewer();
 class FolderState {public int PopulationVersion;}
 Dictionary<object,FolderState> _folderVisuals=new Dictionary<object,FolderState>();
 StackPanel FolderListPanel=new StackPanel(), SidebarPanel=new StackPanel();
 public MainProbe(){SessionListView.Items.BeforeClear=()=>{Renders++;if(FailRenders>0){FailRenders--;throw new Exception("XAML unavailable");}SidebarScrollViewer.VerticalOffset=0;};PinnedSessionListView.Items.BeforeClear=()=>{if(FailPinnedRenders>0){FailPinnedRenders--;throw new Exception("pinned template unavailable");}};}
 List<SessionInfo> _sessions = new List<SessionInfo>(); Box SearchBox=new Box(), ContentFrame=new Box();
 public int Folders, Renders, SuccessfulPaints, FailRenders, FailPinnedRenders; public bool FailFolders, FailTextSize;
 $(Field $main 'AutomaticFolderRefreshInterval')
 $($mainMethods -join "`n")
 bool HasSessionMetadataChanged(SessionInfo a,SessionInfo b) {return false;}
 bool SessionListsEqual(List<SessionInfo> a,List<SessionInfo> b) {return a.Select(x=>x.Id).SequenceEqual(b.Select(x=>x.Id));}
 bool SessionMetadataListsEqual(List<SessionInfo> a,List<SessionInfo> b) {return true;}
 void ShowLoading(bool b) {}
 void RefreshFolderList(string filter){} bool IsSessionInAnyFolder(string id){return false;}
 object CreateSessionListItem(SessionInfo s, object owner=null){return s;} void AnimateTopLevelSectionExpansion(Box b){}
 void ClearSidebarIndexesForOwner(object owner){}
 void AddDatedSessionItems(Box b,List<SessionInfo> s){foreach(var item in s)b.Items.Add(item);}
 void RefreshCustomLocalSessionList(string filter){} double GetSidebarMenuFontScale(){return 1;}
 void RefreshMdl2Sidebar(string filter){throw new Exception("MDL2 is covered by Mdl2NavigationRegression, not the current-shell responsiveness fixture");}
 void ApplySidebarTextSizes(StackPanel p,double size){if(FailTextSize)throw new Exception("theme unavailable");SuccessfulPaints++;}
 public void Repaint(){RefreshSessionList();} public void RepaintPartial(){RefreshSessionList("",false);} public int PinnedCount {get{return PinnedSessionListView.Items.Count;}} public bool IsPainting {get{return _isRefreshingSessionList;}} public bool NeedsPaint {get{return _sessionListNeedsRefresh;}}
 Task RefreshCustomLocalSessionsAsync() {return Task.CompletedTask;}
 Task RefreshFoldersFromServerAsync(bool preserveScrollPosition = false) { Folders++; LastFolderRefreshPreservedScroll=preserveScrollPosition; if(FailFolders) throw new Exception("test"); return Task.CompletedTask; }
 public bool LastFolderRefreshPreservedScroll {get;private set;}
 public bool Admit(bool changed,long t) {return TryBeginAutomaticFolderRefresh(changed,t);}
 public Task Refresh(bool automatic=false) {return RefreshSessionsFromServer(automatic);}
 public void Away() {_isNavigatedAway=true;} public void Back(){_isNavigatedAway=false;}
 public void SeedCache() {_hasLoadedSessions=true; _sessionListNeedsRefresh=false; _sessions.Add(new SessionInfo{Id="cached"});}
 public int SessionCount {get{return _sessions.Count;}}
 public bool HasLoadedSessions {get{return _hasLoadedSessions;}}
 public long Interval {get{return (long)(System.Diagnostics.Stopwatch.Frequency*AutomaticFolderRefreshInterval.TotalSeconds);}}
}
class ChatPage {public void RefreshCurrentConversation() {}}
enum CoreDispatcherPriority {Low,Normal}
class SizeChangedEventArgs:EventArgs {}
class Pump:SynchronizationContext {
 public readonly Queue<Action> Queue=new Queue<Action>(); public CoreDispatcherPriority Last; public int Operations; public override void OperationStarted(){Interlocked.Increment(ref Operations);} public override void OperationCompleted(){Interlocked.Decrement(ref Operations);}
 public override void Post(SendOrPostCallback d,object s) {lock(Queue) Queue.Enqueue(()=>d(s));}
 public bool Reject; public Task RunAsync(CoreDispatcherPriority priority,Action a) {Last=priority;if(Reject)return Task.FromException(new Exception("dispatcher rejected"));var done=new TaskCompletionSource<bool>();lock(Queue) Queue.Enqueue(()=>{try{a();done.SetResult(true);}catch(Exception e){done.SetException(e);}});return done.Task;}
 public int Count {get {lock(Queue)return Queue.Count;}}
 public void One() {Action a=null;lock(Queue){if(Queue.Count>0)a=Queue.Dequeue();} if(a!=null)a();}
 public void Until(Func<bool> done) {var w=System.Diagnostics.Stopwatch.StartNew();while(!done()){if(w.ElapsedMilliseconds>3000)throw new Exception("dispatcher timeout");One();Thread.Sleep(1);}}
}
class Element {public object Margin,Parent;}
class FrameworkElement:Element {public Visibility Visibility=Visibility.Visible;public object VerticalAlignment,HorizontalAlignment;public double Height,Opacity,MaxWidth;}
class Elements:List<Element> {readonly object parent;public Elements(object p){parent=p;}public new void Add(Element e){e.Parent=parent;base.Add(e);}public new void Insert(int i,Element e){e.Parent=parent;base.Insert(i,e);}}
class Panel:FrameworkElement {public Elements Children;public Panel(){Children=new Elements(this);}}
class StackPanel:Panel {public object Orientation;}
class Border:Element {public Element Child;}
class TextBlock:FrameworkElement {public string Text;public object TextWrapping,Foreground;public double FontSize;}
class FontIcon:FrameworkElement {public string Glyph;public double FontSize;}
class Button:FrameworkElement {public object Content,Padding,Background,BorderThickness;public event EventHandler Click;public void Press(){Click?.Invoke(this,EventArgs.Empty);}}
class SolidColorBrush {public SolidColorBrush(object c){}}
static class Mdl2ThemeResources {public static T Apply<T>(T element,params string[] names){return element;}}
static class Orientation {public static object Horizontal=new object();}
static class HorizontalAlignment {public static object Left=new object();}
static class VerticalAlignment {public static object Center=new object();}
class Thickness {public Thickness(int x){}public Thickness(int a,int b,int c,int d){}}
static class TextWrapping {public static object Wrap=new object();}
static class Colors {public static object White=new object(),Gray=new object(),Transparent=new object();}
static class UiText {public static string T(string s){return s;}}
class CoreWindow {public bool Visible=true;}
class Window {public static Window Current=new Window();public CoreWindow CoreWindow=new CoreWindow();}
class ReplyNotificationService {public static void NotifyUnviewedReply(string s){}}
class SelectionProbe {public void RetainSelection(object element){}}
static class ServerConfig {public static string Scope="fixture|account";public static string GetCacheScope(){return Scope;}}
class ChatMessage {public string Role,Content,ReasoningContent; public bool IsInterrupted; public List<ChatAttachment> Attachments;}
class ChatAttachment {public string Type;}
class ChatTurnDiagnostics {public Guid OperationId=Guid.NewGuid();public int ContentVisible,ReasoningVisible;public void Visible(bool r){if(r)ReasoningVisible++;else ContentVisible++;}}
class ChatProbe {
 readonly AttachmentReplyPolicy _attachmentReplyPolicy=new AttachmentReplyPolicy();
 readonly ToolActivityState _toolActivities=new ToolActivityState();
 int _streamExecutionStart;bool _streamFinalStarted;
 class ToolActivityGroup:StackPanel {public StackPanel Rows=new StackPanel();public bool Expanded;public List<string> Labels=new List<string>();}
 ToolActivityGroup _streamToolGroup;
 readonly StackPanel _streamActivityPanel=new StackPanel();
 readonly Dictionary<string,Tuple<TextBlock,TextBlock>> _streamToolRows=new Dictionary<string,Tuple<TextBlock,TextBlock>>();
 readonly HashSet<string> _expandedStreamToolGroups=new HashSet<string>();
 ToolActivityGroup CreateToolActivityGroup(StackPanel parent,string id,HashSet<string> expanded){var group=new ToolActivityGroup{Expanded=expanded.Contains(id)};parent.Children.Add(group);return group;}
 Element CreateToolActivityCard(out Tuple<TextBlock,TextBlock> row){row=Tuple.Create(new TextBlock(),new TextBlock());return new Element();}
 void UpdateToolActivityGroupTitle(ToolActivityGroup group){}
 public IEnumerable<string> Timeline {get{return _streamActivityPanel.Children.Select(item=>item is ToolActivityGroup group ? (group.Expanded?"open:":"closed:")+group.Rows.Children.Count : ((TextBlock)item).Text);}}
 public bool FinalStarted {get{return _streamFinalStarted;}}
 public void ExpandProcess(){_streamToolGroup.Expanded=true;}
 public static string SavedAnswer(string content,JToken trace){return content.Substring(SavedFinalAnswerOffset(content,trace));}
 public void RecordTool(string id){var activity=_toolActivities.Record("read_file",id,"running","reading",null,null,ChatPresentationPolicy.VisibleContent(_currentAiContent.ToString()).Length);if(!_streamToolRows.ContainsKey(activity.Id)){FlushStreamProgress(activity.ContentOffset);_streamToolRows.Add(activity.Id,AppendToolRow(_streamActivityPanel,ref _streamToolGroup,activity,_expandedStreamToolGroups));}_attachmentReplyPolicy.ObserveTool();}
 public void CompleteToolRounds(int count){for(int i=0;i<count;i++)_toolActivities.MarkCompletedToolRound(_currentAiContent.Length);}
 FrameworkElement RenderAiMessageContent(string text,bool custom){return new TextBlock{Text=text};}
 readonly List<ChatMessage> _messages=new List<ChatMessage>();
 string _streamOriginScope;
 $(Method $ownership 'IsOwnedChatScopeCurrent')
 public Pump Dispatcher=new Pump(); public bool _isNavigatedAway, _isStreaming=true, _isStreamRenderPending;
 public Guid _activeStreamId=Guid.NewGuid(); readonly object _streamContentLock=new object();
 Guid _finalizingStreamId; string _streamError;
 ChatMessage _customStreamDraft;bool _isTemporaryChat;string _sessionId;
 Task _customDraftSync=Task.CompletedTask;DateTime _customDraftSyncedAt;
 Task SyncCustomStreamDraftAsync(){return Task.CompletedTask;}
 public int ErrorCompletions; public Guid ErrorStream; public bool ErrorCompleted;
 public string LastError {get{return _streamError;}}
 $errorHandler
 void ChatService_OnStreamCompleted(Guid streamId,bool completed){ErrorCompletions++;ErrorStream=streamId;ErrorCompleted=completed;}
 public void Error(Guid id,string error){ChatService_OnError(id,error);}
 bool _previewLayoutPending,_streamAnswerReplaced; public bool _richStreamRenderDirty; long _lastRichStreamRenderTimestamp;
 ChatTurnDiagnostics _activeTurnDiagnostics=new ChatTurnDiagnostics();
 int _lastRenderedContentLength; readonly StreamTextReveal _streamTextReveal=new StreamTextReveal();
 readonly StringBuilder _currentAiContent=new StringBuilder(),_currentAiReasoning=new StringBuilder();
 StackPanel _currentAiContainer; Element _currentStreamContent; TextBlock _currentReasoningTextBlock;Button _currentReasoningToggle;FontIcon _currentReasoningArrow;
 object _thinkingRing=new object(); TextBlock _thinkingStatusText=new TextBlock(); double ChatFontSize=14;
 public int Layout,Models,DecisionLayouts,RichBuilds; public string Visible=""; public bool Custom=true;
 public SelectionProbe ConversationSelection=new SelectionProbe();
 void EnableStreamSelection(Element content,string text){}
 // Presentation animation lifecycle is executed separately by ToolActivityRegression.
 void CompleteActivityEntrance(object element){}
 $(Field $chat 'RichStreamRenderMinIntervalMs')
 $($chatMethods -join "`n")
 public long Interval {get{return System.Diagnostics.Stopwatch.Frequency*RichStreamRenderMinIntervalMs/1000;}}
 public bool Admit(long t){return TryBeginRichStreamRender(t);} public void BeginTurn(){var turnDiagnostics=new ChatTurnDiagnostics();$newTurnBlock} public void ClearRender(){$clearBlock}
 public void Size(){ChatPage_SizeChanged(null,null);} void UpdateModelSelectorPresentation(){Models++;} void UpdatePreviewLayout(){Layout++;}
 void LayoutDecisionWorkspace(){DecisionLayouts++;}
 public void Schedule(){ScheduleStreamRender();}
 public void Set(string s){_currentAiContent.Clear();_currentAiContent.Append(s);}
 public void Images(bool value){_attachmentReplyPolicy.Reset(value);} public void Receive(string s){AppendStreamAnswerContent(s);} public void Tool(){_attachmentReplyPolicy.ObserveTool();}
 public void Reason(string s){_currentAiReasoning.Append(s);} public bool ReasonExpanded {get{return _currentReasoningTextBlock?.Visibility==Visibility.Visible;}} public void ToggleReason(){_currentReasoningToggle.Press();}
 public int VisibleEvents {get{return _activeTurnDiagnostics.ContentVisible+_activeTurnDiagnostics.ReasoningVisible;}}
 public bool Render(bool force=false){return RenderStreamContent(force);}
 public bool Pending(){return HasPendingStreamReveal();}
 public string Raw {get{return _currentAiContent.ToString();}}
 public ChatProbe(){_currentAiContainer=new StackPanel();_currentAiContainer.Children.Add(new Border{Child=new StackPanel()});}
 bool IsCustomApiConversation(){return Custom;}
 Element RenderAiMessageContent(string s,bool a,bool b,bool isStreaming=false){if(!isStreaming)throw new Exception("live rendering must pass streaming parse mode");RichBuilds++;Visible=s;return new Element();}
 string NormalizeAiOrdinalEmojis(string s,bool b){return s;}
 object GetThemeBrush(string s,object c){return c;} void RestoreMdl2Command(Button button){}
 void ScrollToBottom(){}
 public async Task CompleteReveal(Guid streamId,bool completed) {
 $completionBlock
 }
}
class Program {
 static int count;
 static void Check(bool b,string s){if(!b)throw new Exception(s); count++;}
 static async Task Limit(Task t){if(await Task.WhenAny(t,Task.Delay(3000))!=t)throw new Exception("async timeout");await t;}
 static async Task MainCases(){
  var p=new MainProbe();long t=1234567,i=p.Interval;
  Check(p.Admit(false,t),"folder first");Check(!p.Admit(false,t+i-1),"folder before boundary");Check(p.Admit(false,t+i),"folder exact boundary");
  Check(p.Admit(true,t+i+1),"changed sessions bypass");Check(!p.Admit(false,t+i+2),"changed timestamp reset");
  var c=new ChatProbe();i=c.Interval;Check(c.Admit(t),"rich first");Check(!c.Admit(t+i-1),"rich before boundary");Check(c.Admit(t+i),"rich exact boundary");
  var svc=ChatService.Instance=new ChatService();p=new MainProbe();svc.Gate=new TaskCompletionSource<List<SessionInfo>>();
  Task first=p.Refresh();Check(!first.IsCompleted&&svc.Calls==1,"refresh must return without blocking network");
  Task manual=p.Refresh();Check(!manual.IsCompleted,"manual refresh must await held lock");
  for(int n=0;n<1000;n++){Task skip=p.Refresh(true);Check(skip.IsCompleted,"automatic waiter must not queue");await skip;}
  Check(svc.Calls==1,"busy ticks issued requests");svc.Gate.SetResult(new List<SessionInfo>());await Limit(Task.WhenAll(first,manual));
  Check(svc.Calls==2&&p.Folders==2,"manual refresh starved or folder refresh skipped");
  p.FailFolders=true;await Limit(p.Refresh());p.FailFolders=false;await Limit(p.Refresh());Check(svc.Calls==4,"exception leaked semaphore");
  svc.FailNetwork=true;await Limit(p.Refresh());svc.FailNetwork=false;await Limit(p.Refresh());Check(svc.Calls==6,"network failure leaked semaphore");p.Away();await p.Refresh();Check(svc.Calls==6,"navigated-away refresh issued request");
  svc=ChatService.Instance=new ChatService();p=new MainProbe();p.SeedCache();svc.Gate=new TaskCompletionSource<List<SessionInfo>>();
  Task startup=p.Refresh();Task timer=p.Refresh(automatic:true);Check(timer.IsCompleted&&svc.Calls==1,"first-load automatic tick preempted startup refresh");svc.Gate.SetResult(null);await Limit(startup);
  Check(p.SessionCount==1&&p.HasLoadedSessions,"failed first response wiped cached sessions");
  svc.Gate=null;await Limit(p.Refresh(automatic:true));Check(svc.Calls>=2&&p.SessionCount==0&&p.Renders==1,"authoritative empty response did not refresh cached list"); svc=ChatService.Instance=new ChatService();p=new MainProbe();await Limit(p.Refresh());Check(p.Renders==1&&p.HasLoadedSessions,"first empty successful response skipped initial sidebar render"); await Limit(p.Refresh(true));Check(p.Renders==1,"unchanged automatic response rebuilt the sidebar");
  svc=ChatService.Instance=new ChatService();p=new MainProbe();await p.Refresh(true);await p.Refresh(true);Check(p.Folders==1,"unchanged automatic folders not throttled");await p.Refresh();Check(p.Folders==2,"explicit refresh throttled");
  svc=ChatService.Instance=new ChatService();p=new MainProbe();p.SeedCache();
  var viewport=p.SidebarScrollViewer;viewport.VerticalOffset=173;
  svc.Response.Add(new SessionInfo{Id="new"});
  await Limit(p.Refresh(automatic:true));
  Check(p.Renders==1&&viewport.VerticalOffset==173&&viewport.Layouts==1&&viewport.ViewChanges==1&&viewport.DisableAnimation,
      "Automatic sidebar repaint must restore the captured Y without animation after layout");
  Check(p.LastFolderRefreshPreservedScroll,"Automatic refresh did not ask the folder repaint to preserve scroll");
  svc.Response=new List<SessionInfo>{new SessionInfo{Id="newer"}};
  await Limit(p.Refresh());
  Check(p.Renders==2&&viewport.VerticalOffset==0&&viewport.ViewChanges==1&&!p.LastFolderRefreshPreservedScroll,
      "Explicit refresh must retain its ordinary repaint behavior");
  svc=ChatService.Instance=new ChatService();p=new MainProbe();p.FailRenders=1;await Limit(p.Refresh());
  Check(p.Renders==1&&p.SuccessfulPaints==0&&p.NeedsPaint,"failed first paint was marked complete");
  svc.FailNetwork=true;await Limit(p.Refresh(true));Check(p.Renders==2&&p.SuccessfulPaints==1&&!p.NeedsPaint,"pending paint required a successful network response to recover");
  svc.FailNetwork=false;await Limit(p.Refresh(true));Check(p.Renders==2,"identical response repainted recovered sidebar");
  p.FailTextSize=true;p.Repaint();Check(p.NeedsPaint,"partial text-size failure lost the pending paint");
  int paints=p.Renders;p.Away();await Limit(p.Refresh(true));Check(p.Renders==paints,"paint retry touched navigated-away view");
  p.Back();p.FailTextSize=false;svc.FailNetwork=true;await Limit(p.Refresh(true));Check(p.Renders==paints+1&&!p.NeedsPaint,"returning to view did not recover pending paint offline");
  svc=ChatService.Instance=new ChatService();svc.Response.Add(new SessionInfo{Id="pin",Title="Pinned",IsPinned=true});p=new MainProbe();p.FailPinnedRenders=1;await Limit(p.Refresh());
  Check(p.NeedsPaint&&p.PinnedCount==0&&!p.IsPainting,"pinned failure did not preserve pending state or release paint guard");
  p.RepaintPartial();Check(!p.NeedsPaint&&p.PinnedCount==1&&!p.IsPainting,"partial folder refresh discarded unfinished pinned paint");
  paints=p.Renders;await Limit(p.Refresh(true));Check(p.Renders==paints&&p.PinnedCount==1,"identical response failed after pinned recovery");
  Console.WriteLine("PASS: exact production session refresh and sidebar renderer; scroll restoration, transient XAML/theme/pinned failure recovery, offline retry, navigation, 1000 busy ticks and fairness");
 }
 static void ChatCases(){
  var c=new ChatProbe();SynchronizationContext.SetSynchronizationContext(c.Dispatcher);
  for(int n=0;n<1000;n++)c.Size();Check(c.Dispatcher.Count==1&&c.Layout==0,"SizeChanged burst not coalesced");Check(c.Dispatcher.Last==CoreDispatcherPriority.Low,"layout priority");c.Dispatcher.One();Check(c.Layout==1&&c.Models==1,"layout trailing pass");
  Check(c.DecisionLayouts==1000,"The right pane must use the latest viewport dimensions while sizing");
  c.Size();c._isNavigatedAway=true;c.Dispatcher.One();Check(c.Layout==1,"away layout executed");c._isNavigatedAway=false;c.Size();c.Dispatcher.One();Check(c.Layout==2,"layout guard stuck after navigation");c.Dispatcher.Reject=true;c.Size();c.Schedule();Check(!c._isStreamRenderPending,"rejected dispatch left stream guard stuck");c.Dispatcher.Reject=false;c.Size();c.Dispatcher.One();Check(c.Layout==3,"rejected dispatch left layout guard stuck");
  c=new ChatProbe();SynchronizationContext.SetSynchronizationContext(c.Dispatcher);c.Set("ab");c.Render();c.Admit(System.Diagnostics.Stopwatch.GetTimestamp()+System.Diagnostics.Stopwatch.Frequency);c.Render();
  Check(c._richStreamRenderDirty&&!c.Pending()&&c.Visible=="a","failed to construct dirty-only tail");
  Task completion=c.CompleteReveal(c._activeStreamId,true);c.Dispatcher.Until(()=>completion.IsCompleted);completion.GetAwaiter().GetResult();
  Check(c.Visible=="ab"&&!c._richStreamRenderDirty,"completion lost dirty-only rich tail");Check(c.Raw=="ab","final raw body changed");
  c.Set("abc");c.Render();Task cancel=c.CompleteReveal(c._activeStreamId,false);c.Dispatcher.Until(()=>cancel.IsCompleted);cancel.GetAwaiter().GetResult();Check(!c._richStreamRenderDirty,"cancellation left rich dirty");
  c=new ChatProbe();SynchronizationContext.SetSynchronizationContext(c.Dispatcher);c.Set("ab");c.Render();c.Render();c.Schedule();c.Dispatcher.Until(()=>!c._isStreamRenderPending);Check(c.Visible=="ab"&&!c._richStreamRenderDirty,"scheduler failed dirty trailing flush");
  c=new ChatProbe();SynchronizationContext.SetSynchronizationContext(c.Dispatcher);c.Set(new string('x',100));c.Schedule();c.Dispatcher.One();int oldBuilds=c.RichBuilds;
  c.BeginTurn();Check(!c._richStreamRenderDirty&&!c._isStreamRenderPending,"production new-turn reset failed");c._isStreamRenderPending=true;
  c.Dispatcher.Until(()=>c.Dispatcher.Operations==0);Check(c._isStreamRenderPending&&c.RichBuilds==oldBuilds,"suspended old renderer touched new-turn guard/content");
  c=new ChatProbe();SynchronizationContext.SetSynchronizationContext(c.Dispatcher);c.Set("abc");Guid old=c._activeStreamId;Task oldCompletion=c.CompleteReveal(old,true);c._activeStreamId=Guid.NewGuid();c.Dispatcher.Until(()=>oldCompletion.IsCompleted);oldCompletion.GetAwaiter().GetResult();Check(c.Visible!="abc","old completion rendered new turn");
  c._richStreamRenderDirty=true;c._isStreamRenderPending=true;c.Admit(System.Diagnostics.Stopwatch.GetTimestamp()+System.Diagnostics.Stopwatch.Frequency);c.ClearRender();Check(!c._richStreamRenderDirty&&!c._isStreamRenderPending&&c.Admit(1),"production clear/cancel throttle reset failed");SynchronizationContext.SetSynchronizationContext(null);
  foreach(bool custom in new[]{false,true}) {
   c=new ChatProbe{Custom=custom};c.Set("# Heading\n| A | B |\n|---|---|\n| x | y |\n$$x^2$$");
   c.Render();Check(c.RichBuilds==1,"both official and custom streams must start with rich Markdown");
   while(c.Pending())c.Render(true);if(c._richStreamRenderDirty)c.Render(true);
   Check(c.Visible==c.Raw&&c.RichBuilds>1,"live Markdown, table and formula deltas must render before stream completion");
  }
  c=new ChatProbe();c.Images(true);c.Reason("reason");c.Receive("AAAA");c.Render();Check(c.Visible=="A"&&c.Pending(),"Image question held its first answer until stream completion");while(c.Pending())c.Render(true);
  c.Tool();c.Receive("");Check(c.Raw=="AAAA"&&c.Visible=="AAAA","Pending/cancelled image tool discarded its visible partial answer");
  c.CompleteReveal(c._activeStreamId,false).GetAwaiter().GetResult();Check(c.Raw=="AAAA"&&c.Visible=="AAAA","Image tool cancellation discarded the received partial answer");
  c.Receive("BBBB");c.Render(true);while(c.Pending())c.Render(true);Check(c.Raw=="BBBB"&&c.Visible=="BBBB","Same-length tool answer did not replace provisional image text");
  c.Tool();c.Tool();c.Receive("Final ");c.Receive("answer");while(c.Pending())c.Render(true);c.Render(true);Check(c.Visible=="Final answer"&&c.Raw=="Final answer","Multiple image tool events duplicated/dropped final answer");
  c=new ChatProbe();c.Images(false);c.Receive("A");c.Tool();c.Receive("B");c.Render();while(c.Pending())c.Render(true);Check(c.Visible=="AB","Ordinary text tool continuation was replaced");
  c=new ChatProbe();c.Reason("initial thought");c.Render();Check(c.ReasonExpanded,"Live reasoning was hidden by default");c.ToggleReason();c.Reason(" more");c.Render();Check(!c.ReasonExpanded,"A reasoning delta overrode the user's collapse");c.ToggleReason();Check(c.ReasonExpanded,"Reasoning could not be expanded again");
  c=new ChatProbe();c._isNavigatedAway=true;c.Receive("background");c.Reason("hidden");c.Render();Check(c.VisibleEvents==0,"Hidden page logged a first visible UI event");
  c=new ChatProbe();c.Receive("First report\n");c.Render(true);c.RecordTool("one");
  c.RecordTool("two");Check(c.Timeline.SequenceEqual(new[]{"First report\n","closed:2"}),"Consecutive tools did not start as a single collapsed group");
  c.ExpandProcess();c.Receive(" \n");c.RecordTool("three");c.RecordTool("three");
  c.Receive("Second report\n");c.Render(true);c.RecordTool("four");
  var timeline=new[]{"First report\n","open:3","Second report\n","closed:1"};
  Check(c.Timeline.SequenceEqual(timeline),"Whitespace, a repeated status or a new report changed the wrong group");
  c.CompleteToolRounds(9);
  c.Receive("[RAI_FI");c.Render(true);Check(!c.FinalStarted,"Partial final marker started a final answer");
  c.Receive("NAL]");c.Render(true);Check(!c.FinalStarted,"Empty marker started a final answer");
  c.Receive("\n ");c.Render(true);Check(!c.FinalStarted,"Whitespace started a final answer");
  c.Receive("总");c.Render(true);Check(c.FinalStarted&&c.Visible.Trim()=="总"&&c.Timeline.SequenceEqual(timeline),"First final character changed disclosure or was not immediately visible");
  c.ExpandProcess();c.Receive("结与交付");c.Render(true);while(c.Pending())c.Render(true);c.Render(true);
  Check(c.Timeline.SequenceEqual(new[]{"First report\n","open:3","Second report\n","open:1"})&&c.Visible.Trim()=="总结与交付","Later chunks overrode manual expansion or duplicated reports");
  c=new ChatProbe();c.Images(true);c.Receive("Image report");c.RecordTool("image");c.CompleteToolRounds(9);c.Receive("[RAI_FINAL]Done");while(c.Pending())c.Render(true);c.Render(true);
  Check(c.Raw=="Image report[RAI_FINAL]Done"&&c.Visible=="Done","Image continuation discarded recorded progress or shifted final offsets");
  const string saved="Report\nDone";
  Check(ChatProbe.SavedAnswer(saved,JObject.Parse("{\"finalAnswerOffset\":7,\"tools\":[{\"tool\":\"read_file\",\"content_offset\":3}]}"))=="Done","Saved final boundary leaked execution reports into the body");
  Check(ChatProbe.SavedAnswer(saved,JObject.Parse("{\"finalAnswerOffset\":999999999999999999999,\"tools\":[{\"tool\":\"read_file\",\"content_offset\":7}]}"))=="Done","Overflowing final offset broke historical tool fallback");
  Check(ChatProbe.SavedAnswer(saved,new JValue("{"))==saved&&ChatProbe.SavedAnswer(saved,null)==saved,"Malformed or old trace erased readable history");
  Console.WriteLine("PASS: production progress flush/final transition: event order, fragmented marker, empty marker, whitespace, first final character, manual expansion and recorded image progress");
  Console.WriteLine("PASS: image first chunk before done, tool-only cancellation preservation, equal-length replacement, live reasoning expansion and explicit collapse retention");
  Console.WriteLine("PASS: exact SizeChanged/scheduler/render/completion-reveal block; dirty-only completion, cancellation, trailing flush, suspended old-turn fences");
 }
 static int Main(){try{MainCases().GetAwaiter().GetResult();ChatCases();
  var error=new ChatProbe();error.Set("received partial answer");error.Error(error._activeStreamId,"fixture interruption");
  Check(error.Raw=="received partial answer"&&error.LastError=="fixture interruption","Error discarded received content or error metadata");
  Check(error.ErrorCompletions==1&&error.ErrorStream==error._activeStreamId&&!error.ErrorCompleted,"Error failed to delegate interrupted finalization");
  error.Error(Guid.NewGuid(),"late error");Check(error.ErrorCompletions==1,"Foreign stream finalized current turn");
  error._isStreaming=false;error.Error(error._activeStreamId,"late error");Check(error.ErrorCompletions==1,"Completed turn accepted a late error");
  Console.WriteLine("PASS: "+count+" runtime assertions (dependency doubles, not native UWP timing)");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-ui-responsiveness-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$source = Join-Path $work 'Harness.cs'; $exe = Join-Path $work 'Harness.exe'
[IO.File]::WriteAllText($source,$driver,[Text.UTF8Encoding]::new($false))
Write-Output "Harness evidence: $work"
foreach ($p in @($mainPath,$chatPath)) { Write-Output ("SHA256 {0} {1}" -f (Get-FileHash $p -Algorithm SHA256).Hash,$p) }
& $csc /nologo /target:exe "/out:$exe" "/r:$json" $source (Join-Path $root 'CX RAI/Services/ToolActivityState.cs') (Join-Path $root 'CX RAI/Services/StreamTextReveal.cs') (Join-Path $root 'CX RAI/Services/AttachmentReplyPolicy.cs') (Join-Path $root 'CX RAI/Services/ChatPresentationPolicy.cs')
if ($LASTEXITCODE -ne 0) { throw 'Production extraction harness compile failed' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Production extraction runtime regression failed' }
Require ([IO.File]::ReadAllText($mainPath) -ceq $main) 'MainPage changed during test: rerun against final source.'
Require ([IO.File]::ReadAllText($chatPath) -ceq $chat) 'ChatPage changed during test: rerun against final source.'
Write-Output 'PASS: source lifecycle contracts. Completion raw-body contract is structural; UI dependencies are doubles. No installed app accessed.'
Write-Output ([regex]::Match($main,'_refreshTimer.Interval\s*=\s*TimeSpan.FromSeconds\(\d+\)').Value)
Write-Output (Field $main 'AutomaticFolderRefreshInterval').Trim()
if ($VerifyMutations) {
    # Negative controls touch only generated harnesses, never production files.
    $mutants = @(
        @('drop-sidebar-offline-retry', '(?s)// Retry an unfinished paint.*?if \(_sessionListNeedsRefresh && _hasLoadedSessions\)\s*RefreshSessionList\(SearchBox\?\.Text, preserveScrollPosition: automatic\);', ''),
        @('drop-sidebar-scroll-restore', 'scrollViewer\.ChangeView\(null, Math\.Min\(scrollOffset, scrollViewer\.ScrollableHeight\), null, true\);', ''),
        @('drop-sidebar-full-recovery', 'refreshPinned = refreshPinned \|\| _sessionListNeedsRefresh;', ''),
        @('drop-sidebar-dirty-fence', '(?m)^            _sessionListNeedsRefresh = true;', ''),
        @('drop-completion-flush', '(?s)if \(_richStreamRenderDirty\)\s*RenderStreamContent\(forceRichRender: true\);', ''),
        @('queue-automatic-waiters', 'if \(!await _sessionRefreshLock.WaitAsync\(0\)\)\s*return;', 'await _sessionRefreshLock.WaitAsync();'),
        @('drop-layout-coalescing', 'if \(_previewLayoutPending\)\s*return;', ''),
        @('drop-old-turn-finally-fence', 'if \(streamId == _activeStreamId\)', 'if (true)'),
        @('drop-error-finalization', 'ChatService_OnStreamCompleted\(streamId, false\);', ''),
        @('hide-image-stream', 'content = _currentAiContent.ToString\(\);', 'content = _attachmentReplyPolicy.HasImages ? string.Empty : _currentAiContent.ToString();'),
        @('hide-live-reasoning', 'Visibility = streaming \? Visibility.Visible : Visibility.Collapsed', 'Visibility = Visibility.Collapsed'),
        @('drop-image-replacement-reset', 'if \(_streamAnswerReplaced\)', 'if (false)'),
        @('start-final-on-whitespace', 'string.IsNullOrWhiteSpace\(receivedContent.Substring\(offset\)\)', 'false'),
        @('split-consecutive-tools', 'if \(AppendToolReport\(_streamActivityPanel, report\)\)', 'AppendToolReport(_streamActivityPanel, report);'),
        @('override-manual-expansion', '(?m)^(\s*)UpdateToolActivityGroupTitle\(group\);', '$1group.Expanded = false; UpdateToolActivityGroupTitle(group);')
    )
    foreach ($mutation in $mutants) {
        $changed = [regex]::Replace($driver,$mutation[1],$mutation[2])
        Require ($changed -cne $driver) "Mutation did not match: $($mutation[0])"
        $mutantSource = Join-Path $work ($mutation[0] + '.cs')
        $mutantExe = Join-Path $work ($mutation[0] + '.exe')
        [IO.File]::WriteAllText($mutantSource,$changed,[Text.UTF8Encoding]::new($false))
        & $csc /nologo /target:exe "/out:$mutantExe" "/r:$json" $mutantSource (Join-Path $root 'CX RAI/Services/ToolActivityState.cs') (Join-Path $root 'CX RAI/Services/StreamTextReveal.cs') (Join-Path $root 'CX RAI/Services/AttachmentReplyPolicy.cs') (Join-Path $root 'CX RAI/Services/ChatPresentationPolicy.cs')
        if ($LASTEXITCODE -ne 0) { throw "Mutation failed to compile, not a valid negative control: $($mutation[0])" }
        $psi = [Diagnostics.ProcessStartInfo]::new($mutantExe)
        $psi.UseShellExecute=$false; $psi.CreateNoWindow=$true
        $psi.RedirectStandardOutput=$true; $psi.RedirectStandardError=$true
        $proc = [Diagnostics.Process]::Start($psi)
        if (!$proc.WaitForExit(10000)) { $proc.Kill(); throw "Mutation hung: $($mutation[0])" }
        $output = $proc.StandardOutput.ReadToEnd() + $proc.StandardError.ReadToEnd()
        [IO.File]::WriteAllText((Join-Path $work ($mutation[0]+'.log')),$output)
        Require ($proc.ExitCode -ne 0) "Mutation escaped assertions: $($mutation[0])"
        Write-Output "PASS negative control: $($mutation[0]) rejected by runtime assertions"
        $proc.Dispose()
    }
}
