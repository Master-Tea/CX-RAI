$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$auth = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AuthService.cs')
$apiPath = Join-Path $root 'CX RAI/Services/ApiRequestHelper.cs'
$chat = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatService.cs')
$app = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/App.xaml.cs')
foreach ($contract in @('UseCookies = false, AllowAutoRedirect = false', 'TryRefreshAuthenticationWithDiagnosticAsync()', 'X-RAI-QR-Session', 'return (false, statusCode == 401,', 'await _refreshLock.WaitAsync()')) {
    if (-not $auth.Contains($contract)) { throw "Missing mobile session contract: $contract" }
}
if (-not $chat.Contains('if (refresh.CredentialInvalid) HandleUnauthorized();') -or
    -not $app.Contains('(ServerConfig.UsesMobilePersistentAuthentication() && ServerConfig.HasSavedCredentials())')) {
    throw 'Mobile transient refresh errors and cold starts must retain saved session context'
}
$start = $auth.IndexOf('private static string GetMobileQrRefreshScope(')
$end = $auth.IndexOf('private static bool IsAccessTokenExpiringSoon(', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Mobile cookie helpers missing' }
$helpers = $auth.Substring($start, $end - $start).Replace('private static', 'public static')
$driver = @'
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public static class CookiePolicy {
'@ + $helpers + @'
}
namespace CX_RAI.Models { public static class ServerConfig { public static int AuthGeneration => 0; public static string GetCacheScope(){return "fixture-account";} public static string GetServerUrl() { return "https://unit.invalid"; } } }
namespace CX_RAI.Services {
 public sealed class AutoLoginResult { public bool Success; public bool CredentialInvalid; }
 public sealed class AuthService {
  public static readonly AuthService Instance = new AuthService();
  public AutoLoginResult Next = new AutoLoginResult(); public int Calls;
  public Task<AutoLoginResult> TryRefreshAuthenticationWithDiagnosticAsync() { Calls++; return Task.FromResult(Next); }
 }
 public sealed class DiagnosticTrace {
  public string OperationId,ClientRequestId,Method,Endpoint,RequestedModel,ActivityAccountScope,SessionId; public Newtonsoft.Json.Linq.JObject ActivityContext;
  public long? Attempt,HeaderMs,HttpStatus;
  public static DiagnosticTrace FromResponse(HttpResponseMessage r,string op) { return new DiagnosticTrace { OperationId=op }; }
 }
 public static class UserActivityLog { public static readonly AsyncLocal<DiagnosticTrace> CurrentTrace=new AsyncLocal<DiagnosticTrace>(); public static void ConfigureRequest(HttpRequestMessage request,string session,Newtonsoft.Json.Linq.JObject context){} }
 public static class DiagnosticPolicy {
  public static string Id(string s){return s;} public static string Label(string s){return s;}
  public static string Endpoint(Uri u,string s){return "test";} public static bool IsServerApi(Uri u,string s){return false;}
 }
 public static class DiagnosticLog { public static void Write(string a,string b,int c=0,int d=0,long e=0,DiagnosticTrace trace=null){} }
 public static class DeveloperRequestDiagnostics { internal static void RecordFailure(DiagnosticTrace trace,bool cancelled=false){} }
}
public sealed class TestHandler : HttpMessageHandler {
 public int Calls; public bool AlwaysUnauthorized;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken c) {
  Calls++; return Task.FromResult(new HttpResponseMessage(Calls==1 || AlwaysUnauthorized ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
 }
}
public static class MobileSessionRegression {
 static void Assert(bool b,string m) { if(!b)throw new Exception(m); }
 public static void Main() { Run().GetAwaiter().GetResult(); }
 static async Task Run() {
  string sid=new string('A',32);
  Assert(CookiePolicy.GetMobileQrRefreshScope("rai_qr_refresh_"+sid+"=opaque-test")==sid,"QR scope lost on cold start");
  Assert(CookiePolicy.GetMobileQrRefreshScope("__Host-rai_refresh=opaque-test")==null,"Ordinary session must not get QR selector");
  Assert(CookiePolicy.GetMobileQrRefreshScope("rai_qr_refresh_bad=opaque-test")==null,"Malformed scope accepted");
  Assert(CookiePolicy.GetMobileQrRefreshScope("rai_qr_refresh_"+sid+"=one; rai_qr_refresh_"+new string('B',32)+"=two")=="invalid","Ambiguous scope guessed");
  bool received;
  using(var r=new HttpResponseMessage(HttpStatusCode.OK)) {
   r.Headers.TryAddWithoutValidation("Set-Cookie","__Host-rai_refresh=rotated; Path=/; Secure; HttpOnly");
   Assert(CookiePolicy.MergeMobileRefreshSession("__Host-rai_refresh=old",r,out received)=="__Host-rai_refresh=rotated" && received,"Rotated cookie lost");
  }
  using(var r=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) {
   Assert(CookiePolicy.MergeMobileRefreshSession("__Host-rai_refresh=keep",r,out received)=="__Host-rai_refresh=keep" && !received,"Transient response removed persisted cookie");
  }
  await Case(false,false,false,1,0); // outage: no logout, no failed-token retry
  await Case(false,true,false,1,1);  // authoritative refresh rejection
  await Case(true,false,false,2,0);  // successful refresh retries once
  await Case(true,false,true,2,1);   // fresh token rejected: logout exactly once
  Console.WriteLine("PASS: production mobile cookie scope/rotation and API refresh distinguish transient failure, revocation, retry and fresh-token rejection");
 }
 static async Task Case(bool success,bool invalid,bool repeat,int calls,int callbacks) {
  var auth=CX_RAI.Services.AuthService.Instance; auth.Next=new CX_RAI.Services.AutoLoginResult { Success=success,CredentialInvalid=invalid };auth.Calls=0;
  var handler=new TestHandler { AlwaysUnauthorized=repeat };int logout=0;
  using(var client=new HttpClient(handler)) using(var response=await CX_RAI.Services.ApiRequestHelper.SendWithAuthRetryAsync(client,()=>new HttpRequestMessage(HttpMethod.Get,"https://unit.invalid/api/test"),HttpCompletionOption.ResponseContentRead,CancellationToken.None,()=>logout++)) {
   Assert(handler.Calls==calls && logout==callbacks && auth.Calls==1,"Incorrect retry/logout classification");
  }
 }
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-mobile-session-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$source = Join-Path $work 'MobileSessionRegression.cs'
$exe = Join-Path $work 'MobileSessionRegression.exe'
[IO.File]::WriteAllText($source,$driver,[Text.UTF8Encoding]::new($false))
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
& $csc /nologo /target:exe /r:System.Net.Http.dll "/r:$json" "/out:$exe" $source $apiPath
if ($LASTEXITCODE -ne 0) { throw 'Mobile session regression compile failed' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Mobile session runtime regression failed' }
