$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$engine = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$start = $engine.IndexOf('        public async Task<ConversationResult> RunAsync(')
$end = $engine.IndexOf('        private async Task<string> ExecuteToolAsync(', $start)
$methods = $engine.Substring($start, $end - $start)
$tailStart = $engine.IndexOf('        private sealed class ToolApiException')
$types = $engine.Substring($tailStart, $engine.LastIndexOf("`n    }") - $tailStart)
$chatService = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$eventStart = $chatService.IndexOf('    public class ChatEvent')
$eventEnd = $chatService.IndexOf('    public class RenameSessionResult', $eventStart)
$doneStart = $chatService.IndexOf('if (chatEvent.Type == "done")')
$doneEnd = $chatService.IndexOf('if (chatEvent.Type == "error")', $doneStart)
if ($eventStart -lt 0 -or $eventEnd -lt 0 -or $doneStart -lt 0 -or $doneEnd -lt 0) { throw 'Official completion test anchor moved' }
$eventType = $chatService.Substring($eventStart, $eventEnd - $eventStart)
$doneBranch = $chatService.Substring($doneStart, $doneEnd - $doneStart)
$driver = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
namespace Windows.Storage { public class StorageFolder {} }
namespace CX_RAI.Services {
__EVENT_TYPE__
static class UiText { public static string T(string value)=>value; }
class CompletionProbe {
 public bool Completed; public string Error;
 void NotifyStreamError(Guid streamId,string message){Error=message;}
 public void Run(string data,string streamWarning){
  var chatEvent=JsonConvert.DeserializeObject<ChatEvent>(data);var streamId=Guid.NewGuid();bool sawDone=false;string streamError=null;
  while(true){__DONE_BRANCH__ break;}
  Completed=sawDone&&streamError==null;Error=streamError;
 }
}
class Trace { public string SessionId, Model; }
static class UserActivityLog { public static AsyncLocal<Trace> CurrentTrace=new AsyncLocal<Trace>(); public static void ConfigureRequest(HttpRequestMessage r,string s,JObject j){} }
static class PromptCachePolicy { public static bool IsOfficial(string s)=>false; }
static class ServerConfig { public static bool GetDeveloperRequestUsageEnabled()=>false; }
class AuthService { public static AuthService Instance=new AuthService(); public Task RequireCustomApiAccountAsync(CancellationToken t)=>Task.CompletedTask; }
class SkillReadSession { public SkillReadSession(List<JObject> m,JArray s,JObject a){} }
static class SkillPromptPolicy { public static string CompactResult(string s)=>s; }
static class AgentFileTools { public static JArray Definitions()=>new JArray(); }
static class DiagnosticPolicy { public static bool RetryWithoutTools(bool b,int s,bool u)=>false; }
static class DiagnosticTransport { public static Task<HttpResponseMessage> SendAsync(HttpClient c,HttpRequestMessage r,HttpCompletionOption o,CancellationToken t)=>c.SendAsync(r,o,t); }
static class DiagnosticTrace { public static Trace FromResponse(HttpResponseMessage r)=>new Trace(); }
class Scope:IDisposable { public void Fail(bool b=false){} public void ObserveLine(string s){} public void ObservePayload(string s,bool b){} public void Dispose(){} }
static class DiagnosticLog { public static Scope Stream(Trace t,CancellationToken c)=>new Scope(); }
class Probe {
 const int MaxTurns=9999,MaxRepeatedIdenticalTurns=3; const string UnsupportedMobileStopMarker="unsupported";
 readonly HttpClient _httpClient; readonly bool _officialMode=false; SkillReadSession _skillReads;
 public int Executions; public string CurrentCallId;
 public Probe(HttpClient client){_httpClient=client;}
 static JArray BuildOfficialToolDefinitions()=>new JArray(); static JArray BuildThirdPartyToolDefinitions()=>new JArray();
 static void LogToolEvent(string s,int n=0,int status=0){} static void CompactToolHistory(List<JObject> m){}
 static string CapToolResult(string s)=>s;
 static string BuildToolSignature(List<ToolCallInfo> c)=>string.Join(";",c.Select(x=>x.Name+x.Arguments));
 Task<string> ExecuteToolAsync(string n,string a,Func<Windows.Storage.StorageFolder> f,CancellationToken c)=>throw new Exception("wrong overload");
 Task<string> ExecuteToolAsync(string n,string a,Func<Task<Windows.Storage.StorageFolder>> f,CancellationToken c){Executions++;return Task.FromResult("completed-file-edit");}
__METHODS__
__TYPES__
}
class Handler:HttpMessageHandler {
 public int Calls; public bool Reject,Cancel,PartialText; public CancellationTokenSource Source;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken t) {
  Calls++; var body=JObject.Parse(await r.Content.ReadAsStringAsync());
  if(Reject)return new HttpResponseMessage(HttpStatusCode.Unauthorized){Content=new StringContent("{\"error\":{\"message\":\"denied\"}}")};
  if(Cancel){Source.Cancel();t.ThrowIfCancellationRequested();}
  string data;
  if(Calls==1)data="data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"edit\",\"function\":{\"name\":\"edit_code\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\ndata: [DONE]\n\n";
  else {
   Check((body["messages"] as JArray).Count(m=>(string)m["role"]=="tool"&&(string)m["content"]=="completed-file-edit")==1,"lost or replayed completed tool result");
   if(Calls==2)data="data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"edit_code\",\"arguments\":\"{\\\"partial\\\":\"}}]}}]}\n\n";
   else if(Calls==3)data=PartialText?"data: {\"choices\":[{\"delta\":{\"content\":\"kept \"}}]}\n\n":"data: {\"choices\":[{\"delta\":{}}]}\n\n";
   else if(Calls==4)throw new HttpRequestException("dropped socket");
   else data="data: {\"choices\":[{\"delta\":{\"content\":\"finished\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
  }
  return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(data,Encoding.UTF8,"text/event-stream")};
 }
 public static void Check(bool ok,string s){if(!ok)throw new Exception(s);}
}
class Program {
 static void Main(){Run().GetAwaiter().GetResult();}
 static async Task Run(){
  var degraded=new CompletionProbe();degraded.Run("{\"type\":\"done\",\"degraded\":true}","retry budget exhausted");
  Handler.Check(!degraded.Completed&&degraded.Error=="retry budget exhausted","degraded done incorrectly completed the native reply");
  var complete=new CompletionProbe();complete.Run("{\"type\":\"done\"}",null);
  Handler.Check(complete.Completed&&complete.Error==null,"ordinary done did not complete");
  var handler=new Handler();using(var http=new HttpClient(handler)){
   var probe=new Probe(http);string text="";int retries=0;
   var result=await probe.RunAsync("https://test.invalid/chat","","fixture",new List<JObject>{new JObject{["role"]="user",["content"]="edit and report"}},
    ()=>Task.FromResult<Windows.Storage.StorageFolder>(null),(s,k)=>{if(k=="stream_retry")retries++;else text+=s;},null,null,CancellationToken.None);
   Handler.Check(result.Success&&handler.Calls==5&&probe.Executions==1&&retries==3&&text=="finished","bounded retry/partial tool execution regression");
  }
  var partial=new Handler{PartialText=true};using(var http=new HttpClient(partial)){
   var probe=new Probe(http);string text="";int retries=0;
   var result=await probe.RunAsync("https://test.invalid/chat","","fixture",new List<JObject>{new JObject{["role"]="user",["content"]="edit and report"}},
    ()=>Task.FromResult<Windows.Storage.StorageFolder>(null),(s,k)=>{if(k=="stream_retry")retries++;else text+=s;},null,null,CancellationToken.None);
   Handler.Check(!result.Success&&!string.IsNullOrWhiteSpace(result.Error)&&partial.Calls==3&&probe.Executions==1&&retries==1&&text=="kept ","partial answer must be retained without another model call");
  }
  var rejected=new Handler{Reject=true};using(var http=new HttpClient(rejected)){
   var result=await new Probe(http).RunAsync("https://test.invalid/chat","","fixture",new List<JObject>(),null,null,null,null,CancellationToken.None);
   Handler.Check(!result.Success&&rejected.Calls==1,"authorization failure was retried");
  }
  using(var source=new CancellationTokenSource()){
   var cancelled=new Handler{Cancel=true,Source=source};using(var http=new HttpClient(cancelled)){
    try{await new Probe(http).RunAsync("https://test.invalid/chat","","fixture",new List<JObject>(),null,null,null,null,source.Token);throw new Exception("cancel ignored");}catch(OperationCanceledException){}
    Handler.Check(cancelled.Calls==1,"user cancellation was retried");
   }
  }
  Console.WriteLine("PASS: production model loop retries three interruptions, retains text/results, never executes partial tools or replays completed edits, respects auth failure/cancellation");
 }
}
}
'@
$driver = $driver.Replace('__METHODS__',$methods).Replace('__TYPES__',$types).Replace('__EVENT_TYPE__',$eventType).Replace('__DONE_BRANCH__',$doneBranch)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-stream-retry-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$source = Join-Path $work 'Retry.cs'
$exe = Join-Path $work 'Retry.exe'
[IO.File]::WriteAllText($source,$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe /r:System.Net.Http.dll "/r:$json" "/out:$exe" $source (Join-Path $root 'CX RAI/Services/SseLineReader.cs') (Join-Path $root 'CX RAI/Services/TaskCancellation.cs') (Join-Path $root 'CX RAI/Services/ChatPresentationPolicy.cs')
if ($LASTEXITCODE) { throw 'Retry regression compilation failed' }
& $exe
if ($LASTEXITCODE) { throw 'Retry runtime regression failed' }
