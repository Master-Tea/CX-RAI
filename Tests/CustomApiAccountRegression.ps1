$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$auth = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AuthService.cs'))
$start = $auth.IndexOf('        public async Task RequireCustomApiAccountAsync(')
$end = $auth.IndexOf('        public async Task<AutoLoginResult> VerifyTokenWithDiagnosticAsync()', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Custom API login gate missing' }
$method = $auth.Substring($start, $end - $start)
$source = @'
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
namespace CustomApiAccountTest {
public static class ServerConfig {
 public static string Token, Scope="account-a";
 public static bool IsLoggedIn(){return !string.IsNullOrEmpty(Token);}
 public static string GetToken(){return Token;}
 public static string GetCacheScope(){return Scope;}
 public static string GetServerUrl(){return "https://rai.example.invalid";}
 public static void ClearAccessToken(){Token=null;}
}
public static class UiText { public static string T(string s){return s;} }
public static class ClientIdentity { public static void AddHeaders(HttpRequestMessage r){} }
public static class ApiRequestHelper {
 public static Task<HttpResponseMessage> SendWithAuthRetryAsync(HttpClient c, Func<HttpRequestMessage> f, HttpCompletionOption o, CancellationToken t, Action a){return c.SendAsync(f(),o,t);}
}
public class Gate {
 private readonly HttpClient _httpClient;
 public Gate(HttpClient client){_httpClient=client;}
__METHOD__
}
public sealed class Handler : HttpMessageHandler {
 public HttpStatusCode Status=HttpStatusCode.OK;
 public bool ChangeScope; public int Calls;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken t){
  Calls++; if(r.RequestUri.AbsolutePath!="/api/auth/verify" || r.Headers.Authorization.ToString()!="Bearer fixture") throw new Exception("Wrong login verification request");
  if(ChangeScope)ServerConfig.Scope="account-b";
  return Task.FromResult(new HttpResponseMessage(Status));
 }
}
public static class Probe {
 static async Task Reject(Gate g){try{await g.RequireCustomApiAccountAsync(CancellationToken.None);}catch(InvalidOperationException){return;}throw new Exception("Unverified account accepted");}
 public static async Task Run(){
  var h=new Handler();var g=new Gate(new HttpClient(h));
  await Reject(g);if(h.Calls!=0)throw new Exception("Anonymous verification was sent");
  ServerConfig.Token="fixture";await g.RequireCustomApiAccountAsync(CancellationToken.None);
  h.Status=HttpStatusCode.Unauthorized;await Reject(g);
  h.Status=HttpStatusCode.ServiceUnavailable;await Reject(g);if(ServerConfig.Token!="fixture")throw new Exception("Transient failure removed login");
  h.Status=HttpStatusCode.OK;h.ChangeScope=true;await Reject(g);
 }
}
}
'@
$source = $source.Replace('__METHOD__', $method)
$dir = Join-Path $env:TEMP ('cxrai-custom-auth-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$file = Join-Path $dir 'Probe.cs'; [IO.File]::WriteAllText($file,$source,[Text.Encoding]::UTF8)
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'; $dll=Join-Path $dir 'Probe.dll'
& $csc /nologo /target:library "/out:$dll" /reference:System.Net.Http.dll $file
if ($LASTEXITCODE -ne 0) { throw 'Custom account gate did not compile' }
Add-Type -Path $dll
[CustomApiAccountTest.Probe]::Run().GetAwaiter().GetResult()
$engine=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$compression=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ContextCompressionService.cs'))
if ($engine.IndexOf('RequireCustomApiAccountAsync') -gt $engine.IndexOf('new HttpRequestMessage(HttpMethod.Post, apiUrl)') -or !$compression.Contains('RequireCustomApiAccountAsync')) { throw 'Custom network caller bypasses login gate' }
$menus=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
if (!$menus.Contains('CreateComposerAction("agent_mode"') -or $menus.Contains('"coding_commands"')) { throw 'Composer must retain Agent mode and leave coding commands in skills' }
'PASS: production login gate blocks anonymous/revoked/unavailable/changed accounts; request and summary callers plus active native Agent menu are wired'
