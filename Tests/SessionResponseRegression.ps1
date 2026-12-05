$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourcePath = Join-Path $root 'CX RAI/Services/ChatService.cs'
$production = [IO.File]::ReadAllText($sourcePath)
$begin = $production.IndexOf('        public async Task<List<SessionInfo>> GetSessionsAsync()')
$end = $production.IndexOf('        private static readonly Lazy<SessionSnapshotCache> SessionsSnapshotCache', $begin)
if ($begin -lt 0 -or $end -le $begin) { throw 'Production session method extraction failed' }
$method = $production.Substring($begin, $end - $begin)
$driver = @"
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
class SessionInfo { public string Id; public bool IsPinned; }
class SessionListResponse {
 [JsonProperty("sessions")] public List<SessionInfo> Sessions;
 [JsonProperty("pinned")] public List<SessionInfo> Pinned;
}
static class ServerConfig { public static string GetServerUrl() { return "https://fixture.invalid"; } }
class ChatService {
 readonly HttpClient _httpClient;
 public bool Recover; public int RecoveryCalls;
 public ChatService(HttpMessageHandler handler) { _httpClient = new HttpClient(handler); }
 HttpRequestMessage CreateRequest(HttpMethod method, string url) { return new HttpRequestMessage(method, url); }
 Task<bool> TryRecoverUnauthorizedAsync(int attempt) { RecoveryCalls++; return Task.FromResult(Recover && attempt == 0); }
$method
}
class Handler : HttpMessageHandler {
 public string Body; public HttpStatusCode Status = HttpStatusCode.OK; public bool Throw, FirstUnauthorized; public int Calls;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation) {
  Calls++; if (Throw) throw new HttpRequestException("fixture offline");
  return Task.FromResult(new HttpResponseMessage(FirstUnauthorized && Calls == 1 ? HttpStatusCode.Unauthorized : Status) { Content = new StringContent(Body ?? "") });
 }
}
class Program {
 static int count;
 static void Check(bool value, string name) { if (!value) throw new Exception(name); count++; }
 static async Task Cases() {
  foreach (string body in new [] { "null", "{}", "{\"error\":\"upstream\"}", "{\"sessions\":null}", "{\"sessions\":[null]}", "{\"sessions\":[{\"id\":\" \"}]}", "{\"sessions\":[],\"pinned\":[null]}", "not-json", "{\"sessions\":{}}" }) {
   Check(await new ChatService(new Handler{Body=body}).GetSessionsAsync() == null,"Invalid payload erased session cache: " + body);
  }
  var empty=await new ChatService(new Handler{Body="{\"sessions\":[],\"pinned\":[]}"}).GetSessionsAsync();
  Check(empty != null && empty.Count == 0,"Authoritative empty response must support deletions");
  var legacy=await new ChatService(new Handler{Body="{\"sessions\":[{\"id\":\"regular\"}]}"}).GetSessionsAsync();
  Check(legacy.Count == 1 && !legacy[0].IsPinned,"Optional pinned array compatibility");
  var rows=await new ChatService(new Handler{Body="{\"sessions\":[{\"id\":\"pin\"},{\"id\":\"regular\"}],\"pinned\":[{\"id\":\"pin\"}]}"}).GetSessionsAsync();
  Check(rows.Count == 2 && rows[0].Id == "pin" && rows[0].IsPinned && rows[1].Id == "regular","Pinned ordering and duplicate suppression");
  foreach (var status in new [] {HttpStatusCode.Unauthorized,HttpStatusCode.InternalServerError}) {
   Check(await new ChatService(new Handler{Status=status,Body="{\"sessions\":[]}"}).GetSessionsAsync() == null,"HTTP failure erased cache");
  }
  Check(await new ChatService(new Handler{Throw=true}).GetSessionsAsync() == null,"Transport failure erased cache");
  var handler=new Handler{FirstUnauthorized=true,Body="{\"sessions\":[]}"}; var service=new ChatService(handler){Recover=true};
  Check((await service.GetSessionsAsync()).Count==0 && handler.Calls==2 && service.RecoveryCalls==1,"Authentication recovery did not retry once");
  Console.WriteLine("PASS: " + count + " exact-production session response assertions; malformed/failed requests preserve cache, legitimate empty clears, pinned order and auth retry");
 }
 static int Main(){ try {Cases().GetAwaiter().GetResult();return 0;} catch(Exception ex){Console.Error.WriteLine(ex);return 1;} }
}
"@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
if (!(Test-Path -LiteralPath $json)) { throw 'Actual Newtonsoft.Json dependency missing; do not substitute a parser' }
$work = Join-Path $env:TEMP ('cxrai-session-response-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$harness = Join-Path $work 'Harness.cs'; $exe = Join-Path $work 'Harness.exe'
[IO.File]::WriteAllText($harness,$driver,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
& $csc /nologo /target:exe "/out:$exe" /r:System.Net.Http.dll "/r:$json" $harness
if ($LASTEXITCODE -ne 0) { throw 'Session production method harness did not compile' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Session response runtime regression failed' }
if ([IO.File]::ReadAllText($sourcePath) -cne $production) { throw 'Production source changed during test' }
Write-Output "Evidence: $work"
Write-Output 'LIMIT: transport dependency double; actual production parser and method, native installed acceptance still required.'