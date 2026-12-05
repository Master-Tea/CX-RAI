$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$production = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.CustomSync.cs'))
$driver = @'
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace CX_RAI.Models {
public static class ServerConfig {
 public static string Scope="owner-a"; public static bool LoggedIn=true;
 public static string GetCacheScope()=>Scope; public static bool IsLoggedIn()=>LoggedIn;
 public static string GetServerUrl()=>"https://rai.invalid";
}
}
namespace CX_RAI.Services {
public class ChatMessage {
 public string ClientMessageId,SyncHash,Role,Content,ReasoningContent,RequestContext,ToolCallId,Model;
 public bool IsInterrupted,IsContextSummary; public JToken ProcessTrace; public JArray ToolCalls;
}
public static class UiText { public static string T(string text)=>text; }
public static class ApiRequestHelper {
 public static Task<HttpResponseMessage> SendWithAuthRetryAsync(HttpClient c,Func<HttpRequestMessage> f,HttpCompletionOption o,CancellationToken t,Action a)=>c.SendAsync(f(),o,t);
}
public partial class ChatService {
 readonly HttpClient _httpClient; public ChatService(HttpClient client){_httpClient=client;}
 HttpRequestMessage CreateRequest(HttpMethod method,string url)=>new HttpRequestMessage(method,url);
 void HandleUnauthorized(){}
}
class Handler:HttpMessageHandler {
 public int Calls;public bool Reject,SwitchAccount; public string LastBody;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
  Calls++;LastBody=await request.Content.ReadAsStringAsync();
  if(request.Method!=HttpMethod.Put||request.RequestUri.AbsolutePath!="/api/sessions/session_fixture/client-messages")throw new Exception("wrong cloud route");
  if(LastBody.Contains("ApiKey")||LastBody.Contains("ApiUrl"))throw new Exception("provider configuration sent to server");
  if(Reject)return new HttpResponseMessage(HttpStatusCode.Conflict);
  var saved=new JArray();foreach(JObject row in (JArray)JObject.Parse(LastBody)["messages"])
   saved.Add(new JObject{["client_message_id"]=row["client_message_id"],["sync_hash"]="hash-"+row["client_message_id"]});
  if(SwitchAccount)CX_RAI.Models.ServerConfig.Scope="owner-b";
  return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new JObject{["success"]=true,["messages"]=saved}.ToString())};
 }
}
class Program {
 static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
 static void Main(){Run().GetAwaiter().GetResult();}
 static async Task Run(){
  var handler=new Handler();var service=new ChatService(new HttpClient(handler));
  var messages=new List<ChatMessage>{new ChatMessage{Role="user",Content="question"},new ChatMessage{Role="assistant",Content="partial",ReasoningContent="thinking",IsInterrupted=true,ProcessTrace=new JObject{["activities"]=new JArray()}}};
  await service.SyncCustomApiMessagesAsync("session_fixture","custom:test",messages);
  Check(messages.TrueForAll(m=>!string.IsNullOrEmpty(m.ClientMessageId)&&m.SyncHash.StartsWith("hash-")),"message IDs/hashes not retained");
  var id=messages[1].ClientMessageId;messages[1].Content="completed";messages[1].IsInterrupted=false;
  await service.SyncCustomApiMessagesAsync("session_fixture","custom:test",messages);
  Check(messages[1].ClientMessageId==id&&handler.LastBody.Contains("completed")&&handler.LastBody.Contains("thinking"),"completion lost stable ID or reasoning");
  handler.Reject=true;try{await service.SyncCustomApiMessagesAsync("session_fixture","custom:test",messages);throw new Exception("sync conflict ignored");}catch(InvalidOperationException){}
  handler.Reject=false;handler.SwitchAccount=true;
  try{await service.SyncCustomApiMessagesAsync("session_fixture","custom:test",messages);throw new Exception("account switch ignored");}catch(OperationCanceledException){}
  int before=handler.Calls;CX_RAI.Models.ServerConfig.LoggedIn=false;
  try{await service.SyncCustomApiMessagesAsync("session_fixture","custom:test",messages);throw new Exception("anonymous sync allowed");}catch(OperationCanceledException){}
  Check(handler.Calls==before,"anonymous request sent");
  Console.WriteLine("PASS: actual native sync sends transcript/trace/reasoning without provider settings, retains stable IDs, reports conflicts and fences account changes");
 }
}
}
'@
$work = Join-Path $env:TEMP ('cxrai-custom-sync-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$source = Join-Path $work 'Probe.cs'
[IO.File]::WriteAllText($source, $driver, [Text.UTF8Encoding]::new($false))
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$exe = Join-Path $work 'Probe.exe'
& $csc /nologo /target:exe /r:System.Net.Http.dll "/r:$json" "/out:$exe" $source (Join-Path $root 'CX RAI/Services/ChatService.CustomSync.cs')
if ($LASTEXITCODE) { throw 'Native transcript sync harness did not compile' }
& $exe
if ($LASTEXITCODE) { throw 'Native transcript sync regression failed' }
