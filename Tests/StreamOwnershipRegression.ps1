param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$ownership = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.StreamOwnership.cs'))
$decision = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.DecisionWorkspace.cs'))
function Method([string]$source, [string]$name) {
    $masked = [regex]::Replace($source, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''', [Text.RegularExpressions.MatchEvaluator]{param($m) ' ' * $m.Length})
    $match = [regex]::Match($masked, '(?m)^\s*(?:private|protected|public) [^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    if (!$match.Success) { throw "Missing production method: $name" }
    $open = $masked.IndexOf('{', $match.Index); $depth = 1; $end = $open + 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        if ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($depth) { throw "Unbalanced production method: $name" }
    $source.Substring($match.Index, $end - $match.Index)
}
function Require([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
$save = Method $chat 'SaveCurrentMessagesAsync'
$persist = Method $chat 'PersistBackgroundReplyAsync'
$metadata = Method $decision 'ApplyDecisionTurnMetadata'
$composerSend = Method $chat 'SendMessage'
Require ($composerSend.Contains('await SendQuickAskAsync(null);')) 'The composer must use the owned send path without an external draft.'
$send = Method $chat 'SendQuickAskAsync'
$start = Method $chat 'StartMessageStreamAsync'
$leave = Method $chat 'OnNavigatedFrom'
$complete = Method $chat 'ChatService_OnStreamCompleted'
$correction = Method $chat 'SubmitStreamingCorrectionAsync'
$correctionRoute = 'if (_isStreaming) { if (draft == null) await SubmitStreamingCorrectionAsync(); return; }'
Require ($send.Contains($correctionRoute)) 'An active stream correction must return without starting a new owned turn.'
Require ($correction.IndexOf('IsOwnedChatScopeCurrent()') -ge 0 -and $correction.IndexOf('IsOwnedChatScopeCurrent()') -lt $correction.IndexOf('await ')) 'A correction must validate its existing owner before submitting.'
$newSend = $send.Replace($correctionRoute, '')
Require ($newSend.IndexOf('BeginOwnedChatTurn();') -ge 0 -and $newSend.IndexOf('BeginOwnedChatTurn();') -lt $newSend.IndexOf('await ')) 'Sending must acquire ownership before the first awaited upload or create.'
Require ($start.IndexOf('if (!IsOwnedChatScopeCurrent()) return;') -lt $start.IndexOf('BeginOwnedChatTurn();')) 'Starting a prepared send must reject a changed origin before reacquiring ownership.'
Require (!$leave.Contains('CancelStream(')) 'Navigation must not cancel a background reply.'
Require ($leave.Contains('if (_isStreaming && _activeStreamId != Guid.Empty)')) 'Active owner must keep its stream event subscriptions.'
Require ($complete.Contains('PersistBackgroundReplyAsync(aiContent, aiReasoning)') -and $complete.Contains('IsOwnedChatScopeCurrent()')) 'Completion must persist only its originating account/session.'
Require ($send.Contains('_renderedSessionId = _sessionId;')) 'Real newly created sessions must update the rendered conversation key.'
Require (!$send.Contains('if (_isNavigatedAway) return;' + "`r`n" + '                if (_pendingAttachment')) 'Prepared sending must survive navigation.'
foreach ($name in @('ChatService_OnEventReceived','ChatService_OnClientArtifactCreated','ChatService_OnToolHistoryMessage','ChatService_OnSettingChanged','ChatService_OnToolAsk','ChatService_OnError')) {
    Require ((Method $chat $name).Contains('IsOwnedChatScopeCurrent()')) "$name must reject old account stream work."
}
$driver = @'
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Views;
using Windows.UI.Xaml.Navigation;
namespace Windows.UI.Xaml.Navigation {
 public enum NavigationCacheMode {Disabled,Enabled}
 public class NavigatingCancelEventArgs {}
}
namespace CX_RAI.Models {
 public static class ServerConfig {
  public static string Scope="server|alice";public static bool SaveLocal=true;
  public static string GetCacheScope(){return Scope;}
  public static bool GetCustomApiLocalChatSavingEnabled(){return SaveLocal;}
 }
}
namespace CX_RAI.Views {
 public class ChatMessage {
  public string Id,Role,Content,ReasoningContent,ClientMessageId,CreatedAt,Model,ReasoningProfile;
  public bool IsInterrupted;public bool? ThinkingMode,EnableSearch;public object ProcessTrace;
  public ChatMessage Copy(){return (ChatMessage)MemberwiseClone();}
 }
 public class Window {public static Window Current=new Window();public object Content;}
 public class Frame {public object Content;}
 public class MainPage {public Task RefreshCustomLocalSessionsAsync(){return Task.CompletedTask;}}
 public class ChatService {
  public static ChatService Instance=new ChatService();
  public readonly Dictionary<string,List<ChatMessage>> Saved=new Dictionary<string,List<ChatMessage>>();
  public int Writes;
  public int CloudWrites;
  public Task SyncCustomApiMessagesAsync(string id,string model,List<ChatMessage> messages){CloudWrites++;return Task.CompletedTask;}
  public Task SaveSessionMessagesToCacheAsync(string id,List<ChatMessage> messages){Writes++;Saved[id]=messages.Select(x=>x.Copy()).ToList();return Task.CompletedTask;}
 }
 public class CustomLocalChatService {
  public static CustomLocalChatService Instance=new CustomLocalChatService();public int Writes;public string LastSession;
  public Task SaveMessagesAsync(string id,List<ChatMessage> messages){Writes++;LastSession=id;return Task.CompletedTask;}
 }
 public class Page {public NavigationCacheMode NavigationCacheMode=NavigationCacheMode.Enabled;protected virtual void OnNavigatingFrom(NavigatingCancelEventArgs e){}}
 public sealed partial class ChatPage:Page {
  bool _isSending,_isStreaming,_isNavigatedAway,_isCustomLocalChat,_isTemporaryChat;Guid _activeStreamId;
  string _selectedModel="custom:fixture";ChatMessage _customStreamDraft;
  string _newAssistantMessageId="server-reply",_decisionTurnModel="fixture-model",_decisionTurnProfile="high";
  bool _decisionTurnThinking=true,_decisionTurnSearch=true;
  bool IsCustomApiConversation(){return _isCustomLocalChat;}
  string _sessionId;readonly List<ChatMessage> _messages=new List<ChatMessage>();
  public bool Mobile=true;
  public void Open(string id){_sessionId=id;_isNavigatedAway=false;_streamOriginScope=null;_messages.Clear();_messages.Add(new ChatMessage{Role="user",Content=id+" prompt"});}
  public void Begin(){_isSending=true;BeginOwnedChatTurn();}
  public void BeginAgain(){BeginOwnedChatTurn();}
  public void Stream(){_isSending=false;_isStreaming=true;_activeStreamId=Guid.NewGuid();}
  public void Leave(){OnNavigatingFrom(new NavigatingCancelEventArgs());_isNavigatedAway=true;}
  public void Finish(){_isSending=false;_isStreaming=false;_activeStreamId=Guid.Empty;RestoreStableChatPageCache();}
  public string Id {get{return _sessionId;}}public bool Current {get{return IsOwnedChatScopeCurrent();}}
  public int Messages {get{return _messages.Count;}}
  public Task Save(){return SaveCurrentMessagesAsync();}
  public Task Reply(string content){return PersistBackgroundReplyAsync(content,"thought");}
  public void Local(){_isCustomLocalChat=true;}
  object CaptureToolActivities(){return null;}void TrimMessagesForMobile(){}
__SAVE__
__PERSIST__
__METADATA__
 }
}
class FrameCache {
 public ChatPage Current,Cached;
 public ChatPage Navigate(string id){if(Current!=null){Current.Leave();Cached=Current.NavigationCacheMode==NavigationCacheMode.Enabled?Current:null;}Current=Cached??new ChatPage();Current.Open(id);return Current;}
 public void Settings(){if(Current!=null){Current.Leave();Cached=Current.NavigationCacheMode==NavigationCacheMode.Enabled?Current:null;Current=null;}}
}
class Program {
 static int count;static void Check(bool ok,string label){count++;if(!ok)throw new Exception(label);}
 static async Task Cases(){
  ServerConfig.Scope="server|alice";var frame=new FrameCache();var a=frame.Navigate("A");a.Begin();a.Stream();
  Check(a.NavigationCacheMode==NavigationCacheMode.Disabled,"In-flight page remained type-cacheable");
  var b=frame.Navigate("B");Check(!ReferenceEquals(a,b)&&a.Id=="A"&&b.Id=="B","A owner reused for B");
  var fresh=frame.Navigate(null);Check(!ReferenceEquals(a,fresh)&&a.Id=="A","A owner reused for new conversation");
  var returned=frame.Navigate("A");Check(!ReferenceEquals(a,returned)&&a.Id=="A","Return reused active owner");
  await a.Reply("A answer");Check(ChatService.Instance.Saved["A"].Last().Content=="A answer","Hidden completion lost A answer");
  var savedReply=ChatService.Instance.Saved["A"].Last();
  Check(savedReply.Id=="server-reply"&&savedReply.Model=="fixture-model"&&savedReply.ReasoningProfile=="high"&&
   savedReply.ThinkingMode==true&&savedReply.EnableSearch==true&&!string.IsNullOrEmpty(savedReply.CreatedAt),
   "Hidden completion lost the assistant ID or turn metadata");
  Check(!ChatService.Instance.Saved.ContainsKey("B")&&returned.Messages==1,"Hidden answer mutated visible B/new/A");
  a.Finish();Check(a.NavigationCacheMode==NavigationCacheMode.Disabled,"Hidden completion re-enabled type cache");
  returned.Begin();returned.Stream();await returned.Reply("A visible answer");returned.Finish();
  Check(returned.NavigationCacheMode==NavigationCacheMode.Enabled,"Visible stable completion not cacheable");
  Check(ReferenceEquals(returned,frame.Navigate("B")),"Stable pages no longer reused");
  var preparing=frame.Current;preparing.Begin();frame.Settings();var settingsBack=frame.Navigate("B");
  Check(!ReferenceEquals(preparing,settingsBack)&&preparing.Id=="B","Settings navigation reused pre-stream owner");
  preparing.Stream();await preparing.Reply("prepared background answer");preparing.Finish();
  Check(ChatService.Instance.Saved["B"].Last().Content=="prepared background answer","Pre-stream send lost background reply");
  Check(preparing.NavigationCacheMode==NavigationCacheMode.Disabled,"Hidden prepared completion cacheable");
  var scoped=new ChatPage();scoped.Open("alice-session");scoped.Begin();ServerConfig.Scope="server|bob";scoped.BeginAgain();
  Check(!scoped.Current,"Duplicate BeginOwnedChatTurn changed origin account");
  int writes=ChatService.Instance.Writes;await scoped.Save();await scoped.Reply("wrong-account");scoped.Finish();
  Check(ChatService.Instance.Writes==writes&&!ChatService.Instance.Saved.ContainsKey("alice-session"),"Old cloud owner saved in new account");
  Check(scoped.NavigationCacheMode==NavigationCacheMode.Disabled,"Account-changed owner enabled cache");
  ServerConfig.Scope="server|alice";var local=new ChatPage();local.Open("local-alice");local.Local();local.Begin();ServerConfig.Scope="server|bob";
  int localWrites=CustomLocalChatService.Instance.Writes;await local.Save();await local.Reply("wrong-local");
  Check(CustomLocalChatService.Instance.Writes==localWrites,"Old custom-local owner saved after account switch");
  Check(ChatService.Instance.CloudWrites==0,"Account-changed custom owner synchronized into a different account");
  ServerConfig.Scope="server|alice";var mobile=new ChatPage();mobile.Open("phone");mobile.Begin();await mobile.Save();mobile.Stream();mobile.Leave();await mobile.Reply("WP reply");
  Check(ChatService.Instance.Saved["phone"].Count==2&&ChatService.Instance.Saved["phone"].Last().Content=="WP reply","Ordinary WP conversation bypassed bounded local cache");
  var stable=new ChatPage();stable.Open("stable");stable.Begin();stable.Finish();ServerConfig.Scope="server|bob";stable.Begin();
  Check(stable.Current,"Finished visible turn retained obsolete origin scope");
  ServerConfig.Scope="other-server|bob";Check(!stable.Current,"Server switch accepted old owner");
  Console.WriteLine("PASS: "+count+" exact ownership/persistence assertions; Frame type-cache A/B/new/A, pre-stream settings navigation, hidden completion, WP local saves, account/server isolation");
 }
 static int Main(){try{Cases().GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
'@
$driver = $driver.Replace('__SAVE__',$save).Replace('__PERSIST__',$persist).Replace('__METADATA__',$metadata)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-stream-owner-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$harness = Join-Path $work 'Harness.cs'
[IO.File]::WriteAllText($harness,$driver,[Text.UTF8Encoding]::new($false))
$exe = Join-Path $work 'Harness.exe'
& $csc /nologo /warn:0 /target:exe "/out:$exe" $harness (Join-Path $root 'CX RAI/Views/ChatPage.StreamOwnership.cs')
if ($LASTEXITCODE -ne 0) { throw 'Exact ownership/persistence production harness failed compilation' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Stream ownership runtime regression failed' }
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('type-cache-reuse',$ownership.Replace('NavigationCacheMode = NavigationCacheMode.Disabled;','NavigationCacheMode = NavigationCacheMode.Enabled;')),
        @('account-retarget',$ownership.Replace('if (_streamOriginScope == null)','if (true)'))
    )) {
        $path = Join-Path $work ($mutation[0]+'.cs'); $mutantExe = Join-Path $work ($mutation[0]+'.exe')
        [IO.File]::WriteAllText($path,$mutation[1],[Text.UTF8Encoding]::new($false))
        & $csc /nologo /warn:0 /target:exe "/out:$mutantExe" $harness $path
        if ($LASTEXITCODE -ne 0) { throw "Mutation did not compile: $($mutation[0])" }
        $psi = [Diagnostics.ProcessStartInfo]::new($mutantExe)
        $psi.UseShellExecute=$false; $psi.CreateNoWindow=$true; $psi.RedirectStandardError=$true; $psi.RedirectStandardOutput=$true
        $proc=[Diagnostics.Process]::Start($psi)
        if (!$proc.WaitForExit(10000)) { $proc.Kill(); throw "Mutation hung: $($mutation[0])" }
        [IO.File]::WriteAllText((Join-Path $work ($mutation[0]+'.log')),($proc.StandardOutput.ReadToEnd()+$proc.StandardError.ReadToEnd()))
        if ($proc.ExitCode -eq 0) { throw "Mutation escaped runtime assertions: $($mutation[0])" }
        $proc.Dispose()
        Write-Output "PASS negative control: $($mutation[0]) rejected by runtime assertions"
    }
}
Write-Output "Evidence: $work"
Write-Output 'LIMIT: exact production ownership/persistence with deterministic Frame simulation; native cached navigation, settings GoBack and WP performance still require installed-device acceptance.'
