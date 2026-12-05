$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$production = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$begin = $production.IndexOf('        public async Task<string> CreateSessionAsync(')
$end = $production.IndexOf('        public async Task<List<ChatMessage>> GetSessionMessagesAsync', $begin)
$eventBegin = $production.IndexOf('    public class ChatEvent')
$eventEnd = $production.IndexOf('    public class RenameSessionResult', $eventBegin)
if ($begin -lt 0 -or $end -le $begin -or $eventBegin -lt 0 -or $eventEnd -le $eventBegin) { throw 'Production create method/event extraction failed' }
$method = $production.Substring($begin, $end - $begin)
$events = $production.Substring($eventBegin, $eventEnd - $eventBegin)
$main = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
$importBegin = $main.IndexOf('        private static async Task PersistImportedOfficialMessagesAsync(')
$importEnd = $main.IndexOf('        private async System.Threading.Tasks.Task RestoreImportedWorkingDirectoryAsync(', $importBegin)
if ($importBegin -lt 0 -or $importEnd -le $importBegin) { throw 'Production imported-message persistence gate extraction failed' }
$importMethod = $main.Substring($importBegin, $importEnd - $importBegin)
function Test-OfficialImportOrdering([string]$Source) {
    $start = $Source.IndexOf('                if (!importAsThirdParty)')
    $finish = $Source.IndexOf('                else', $start)
    if ($start -lt 0 -or $finish -le $start) { return $false }
    $block = $Source.Substring($start, $finish - $start)
    $scope = $block.IndexOf('string importScope = ServerConfig.GetCacheScope();')
    $create = $block.IndexOf('await ChatService.Instance.CreateSessionAsync(')
    $persist = $block.IndexOf('await PersistImportedOfficialMessagesAsync(importScope, session.Id, crf.Messages);')
    $insert = $block.IndexOf('_sessions.Insert(0, session);')
    $metadata = $block.IndexOf('ChatService.Instance.SaveSessionsToCache(_sessions);')
    return $scope -ge 0 -and $create -gt $scope -and $persist -gt $create -and $insert -gt $persist -and $metadata -gt $insert
}
if (!(Test-OfficialImportOrdering $main)) { throw 'Official import must capture its scope before creation and await durable messages before advertising metadata/success.' }
$unsafeImport = $main.Replace('await PersistImportedOfficialMessagesAsync(importScope, session.Id, crf.Messages);', 'await ChatService.Instance.SaveSessionMessagesToCacheAsync(session.Id, crf.Messages);')
if (Test-OfficialImportOrdering $unsafeImport) { throw 'Import durability integration negative control failed.' }
$driver = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Services;
namespace CX_RAI.Services {
 public static class RuntimeModelCatalog { public static int Refreshes; public static Task RefreshAsync(){Refreshes++;return Task.CompletedTask;} }
 public class ChatMessage {}
 public static class ServerConfig {
  public static string Scope="fixture|account";
  public static string GetCacheScope(){return Scope;}
  public static string GetServerUrl(){return "https://fixture.invalid/";}
  public static string NormalizeModelId(string model){return model;}
 }
 public static class DiagnosticLog { public static void Write(string category,string action,long status=0){} }
 public static class ApiRequestHelper {
  public static int Calls;
  public static async Task<HttpResponseMessage> SendWithAuthRetryAsync(HttpClient client,Func<HttpRequestMessage> factory,HttpCompletionOption option,CancellationToken cancellation,Action failed){
   Calls++;using(var request=factory())return await client.SendAsync(request,option,cancellation);
  }
 }
 public class ChatService {
  public static ChatService Instance=new ChatService();
  public Task<bool> Result=Task.FromResult(true);
  public int Saves;
  public Task<bool> SaveSessionMessagesToCacheWithResultAsync(string id,List<ChatMessage> messages){Saves++;return Result;}
 }
 public class Service {
  public string LastSessionCreationError{get;set;}
  HttpClient _httpClient;
  public Service(HttpMessageHandler handler){_httpClient=new HttpClient(handler);}
  HttpRequestMessage CreateRequest(HttpMethod method,string url){return new HttpRequestMessage(method,url);}
  void HandleUnauthorized(){}
__METHOD__
 }
__EVENTS__
}
namespace CX_RAI.Views {
 public static class ImportGate {
__IMPORT_METHOD__
  public static Task Save(string scope){return PersistImportedOfficialMessagesAsync(scope,"synthetic-import",new List<ChatMessage>{new ChatMessage()});}
 }
}
class Handler:HttpMessageHandler {
 public string Body="{\"success\":true,\"sessionId\":\"session_test\"}",SentBody,Path;public int Calls;public bool SwitchScope,Throw;
 public HttpStatusCode Status=HttpStatusCode.OK;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation){
  Calls++;Path=request.RequestUri.AbsolutePath;SentBody=await request.Content.ReadAsStringAsync();
  if(Throw)throw new HttpRequestException("fixture offline");if(SwitchScope)ServerConfig.Scope="other|account";
  return new HttpResponseMessage(Status){Content=new StringContent(Body)};
 }
}
class Program {
 static int count;
 static void Check(bool ok,string message){count++;if(!ok)throw new Exception(message);}
 static async Task Cases(){
  foreach(string json in new[]{"{\"success\":true,\"sessionId\":\"session_test\"}","{\"sessionId\":\"session_test\"}","{\"session_id\":\"session_test\"}","{\"session\":{\"id\":\"session_test\"}}","{\"success\":true,\"data\":{\"sessionId\":\"session_test\"}}","{\"success\":true,\"id\":\"session_test\"}"})
   Check(SessionResponsePolicy.GetCreatedSessionId(json)=="session_test","Supported create envelope rejected");
  foreach(string json in new[]{"null","{}","[]","not-json","{\"success\":false,\"sessionId\":\"session_test\"}","{\"error\":\"denied\",\"sessionId\":\"session_test\"}","{\"id\":\"error-id\"}","{\"sessionId\":{\"id\":\"x\"}}","{\"sessionId\":\" \"}","{\"sessionId\":\"../other\"}","{\"sessionId\":\"session_test\"}{}"})
   Check(SessionResponsePolicy.GetCreatedSessionId(json)==null,"Invalid create response became a successful conversation");
  foreach(string prompt in new[]{"hi","hello","\u4f60\u597d","Explain a triangle"}){
   ServerConfig.Scope="fixture|account";var handler=new Handler();var service=new Service(handler);
   int refreshes=RuntimeModelCatalog.Refreshes;
   Check(await service.CreateSessionAsync(prompt,"auto")=="session_test","Preset or ordinary first prompt failed creation");
   Check(RuntimeModelCatalog.Refreshes==refreshes+1,"Session creation must refresh the runtime catalog before submitting its model");
   Check(handler.Calls==1&&handler.Path=="/api/sessions","Create POST was replayed or malformed");
   Check((string)JObject.Parse(handler.SentBody)["title"]==prompt,"Creation altered prompt-derived title");
  }
  foreach(var status in new[]{HttpStatusCode.BadRequest,HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,(HttpStatusCode)429,HttpStatusCode.InternalServerError}){
   ServerConfig.Scope="fixture|account";var handler=new Handler{Status=status};var service=new Service(handler);
   Check(await service.CreateSessionAsync("hi")==null&&!string.IsNullOrEmpty(service.LastSessionCreationError),"HTTP failure lost safe diagnosis");
   Check(handler.Calls==1,"Unknown failed POST was replayed");
  }
  ServerConfig.Scope="fixture|account";var malformed=new Service(new Handler{Body="{}"});Check(await malformed.CreateSessionAsync("hi")==null&&malformed.LastSessionCreationError.Contains("\u7f16\u53f7"),"Malformed response falsely blamed network");
  ServerConfig.Scope="fixture|account";var switched=new Service(new Handler{SwitchScope=true});Check(await switched.CreateSessionAsync("hi")==null,"Old account created a visible session after account switch");
  ServerConfig.Scope="fixture|account";var failed=new Handler{Throw=true};Check(await new Service(failed).CreateSessionAsync("hi")==null&&failed.Calls==1,"Transport failure replayed POST or escaped");
  foreach(string answer in new[]{"Hi there! How can I help you?","\u4f60\u597d\uff01\u5f88\u9ad8\u5174\u89c1\u5230\u4f60 "}){
   string transcript="data: "+new JObject{{"type","content"},{"content",answer}}.ToString(Formatting.None)+"\n\ndata: {\"type\":\"title\",\"title\":\"Greeting\"}\n\ndata: {\"type\":\"done\"}\n\n";
   await Preset(transcript,answer);
  }
  await Preset("data: {\"type\":\"model_info\",\"model\":\"gpt-6.1-sol\"}\n\ndata: {\"type\":\"content\",\"delta\":\"ordinary answer\"}\n\ndata: [DONE]\n\n","ordinary answer");
  await ImportedMessagePersistence();
  Check(ApiRequestHelper.Calls>0,"Create path bypassed shared auth/diagnostic transport");
  Console.WriteLine("PASS: "+count+" exact production creation/preset/import assertions; greeting envelopes, no POST replay, scope isolation, preset SSE, durable import failure and completion ordering");
 }
 static async Task<bool> Imported(string scope){
  try{await CX_RAI.Views.ImportGate.Save(scope);return true;}catch(InvalidOperationException){return false;}
 }
 static async Task ImportedMessagePersistence(){
  const string origin="synthetic-import|account";ServerConfig.Scope=origin;ChatService.Instance=new ChatService();
  var disk=new TaskCompletionSource<bool>();ChatService.Instance.Result=disk.Task;var pending=Imported(origin);
  Check(!pending.IsCompleted&&ChatService.Instance.Saves==1,"Import claimed success before actual disk completion");
  disk.SetResult(true);Check(await pending,"Durable same-scope import was rejected");
  foreach(string failure in new[]{"count-cap","byte-cap","payload-cap","atomic-replace","revoked","superseded"}){
   ChatService.Instance.Result=Task.FromResult(false);Check(!await Imported(origin),"Rejected persistence became import success: "+failure);
  }
  int saves=ChatService.Instance.Saves;ServerConfig.Scope="different|account";
  Check(!await Imported(origin)&&ChatService.Instance.Saves==saves,"Import saved its messages under another account before persistence");
  Check(!await Imported("")&&ChatService.Instance.Saves==saves,"Import accepted an empty origin scope");
  ServerConfig.Scope=origin;disk=new TaskCompletionSource<bool>();ChatService.Instance.Result=disk.Task;pending=Imported(origin);
  ServerConfig.Scope="different|account";disk.SetResult(true);Check(!await pending,"Import advertised old-account metadata after disk completion");
  ServerConfig.Scope=origin;disk=new TaskCompletionSource<bool>();ChatService.Instance.Result=disk.Task;pending=Imported(origin);
  disk.SetException(new IOException("Clearly labeled synthetic storage failure"));bool threw=false;
  try{await pending;}catch(IOException){threw=true;}Check(threw,"Storage exceptions disappeared into apparent successful import");
 }
 static async Task Preset(string transcript,string expected){
  bool done=false;var text=new StringBuilder();using(var reader=new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(transcript)),Encoding.UTF8)){
   while(true){string line=await SseLineReader.ReadAsync(reader,CancellationToken.None);if(line==null)break;if(!line.StartsWith("data:",StringComparison.Ordinal))continue;string data=line.Substring(5).TrimStart();if(data=="[DONE]"){done=true;break;}
    var ev=JsonConvert.DeserializeObject<ChatEvent>(data);if(ev.Type=="content")text.Append(ev.Content??ev.Delta);if(ev.Type=="done"){done=true;break;}
   }
  }Check(done&&text.ToString()==expected,"Preset without model/reasoning/usage was rejected or truncated");
 }
 static int Main(){try{Cases().GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
'@
$driver = $driver.Replace('__METHOD__',$method).Replace('__EVENTS__',$events).Replace('__IMPORT_METHOD__',$importMethod)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-create-preset-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
[IO.File]::WriteAllText((Join-Path $work 'Harness.cs'),$driver,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$exe = Join-Path $work 'Harness.exe'
& $csc /nologo /target:exe "/out:$exe" /r:System.Net.Http.dll "/r:$json" (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') (Join-Path $work 'Harness.cs') (Join-Path $root 'CX RAI/Services/SessionResponsePolicy.cs') (Join-Path $root 'CX RAI/Services/SseLineReader.cs') (Join-Path $root 'CX RAI/Services/TaskCancellation.cs')
if ($LASTEXITCODE -ne 0) { throw 'Session create/preset production harness did not compile' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Session create/preset runtime regression failed' }
Write-Output "Evidence: $work"
Write-Output 'PASS: official import caller ordering and rejected-save negative control.'
Write-Output 'LIMIT: production method/parser/event/reader with synthetic transport responses; live greeting-first account acceptance remains required.'
