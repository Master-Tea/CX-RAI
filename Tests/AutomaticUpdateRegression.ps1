param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/UpdateCheckService.cs'))
function Method([string]$name) {
    $match = [regex]::Match($source, '(?m)^        (?:public|private|internal) (?:static )?(?:async )?[^\r\n]+\b' + [regex]::Escape($name) + '\(')
    if (!$match.Success) { throw "Production method moved: $name" }
    $start = $match.Index
    $next = [regex]::Match($source.Substring($start + $match.Length), '(?m)^        (?:public|private|internal) (?:static )?(?:async )?[^\r\n]+\(')
    if (!$next.Success) { throw "Cannot bound production method: $name" }
    $source.Substring($start, $match.Length + $next.Index)
}
$check = Method 'CheckLatestAsync'
$download = Method 'DownloadLatestAsync'
$mirrors = Method 'DownloadBundleFromMirrorsAsync'
$canTry = Method 'CanTryAnotherAsset'
$token = Method 'ExtractOneDriveToken'
$drive = Method 'ExtractOneDriveDriveUrl'
$driver = @"
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CXUpdate;
using Newtonsoft.Json;
class StorageFolder {public string Name;}
enum UpdateSource { GitHub,OneDrive,Automatic,Server }
enum UpdateServiceErrorKind {Network,Download,Http,Timeout}
class UpdateServiceException:Exception {public UpdateServiceErrorKind Kind;public UpdateServiceException(UpdateServiceErrorKind kind,string message,Exception error=null):base(message,error){Kind=kind;}}
class UpdateDownloadResult {public UpdateSource Source;public bool CachedBundle;public Version Version;}
class UpdateCheckResult {public UpdateSource Source;public Version LatestVersion;public object LatestPackage,LatestRelease;public IReadOnlyList<UpdateCheckResult> AvailableSources;}
class Probe {
 private static readonly SemaphoreSlim Transfer = new SemaphoreSlim(1,1);
 public static Version _manualVersion; public static UpdateDownloadResult _backgroundBundle;
 public Dictionary<UpdateSource,UpdateCheckResult> Sources=new Dictionary<UpdateSource,UpdateCheckResult>();
 public bool FailServerDownload,FailGitHubDownload,FailOneDriveDownload;public int DownloadCalls;
 public List<UpdateSource> DownloadOrder=new List<UpdateSource>();
 Task<UpdateCheckResult> CheckSourceAsync(UpdateSource s,CancellationToken ct){ct.ThrowIfCancellationRequested();UpdateCheckResult r;Sources.TryGetValue(s,out r);return Task.FromResult(r);}
 Task<UpdateDownloadResult> DownloadUpdateAsync(object r,IProgress<double> p,CancellationToken ct,StorageFolder f){DownloadCalls++;var source=(UpdateSource)r;DownloadOrder.Add(source);if(source==UpdateSource.Server&&FailServerDownload||source==UpdateSource.GitHub&&FailGitHubDownload)throw new Exception("unavailable");return Task.FromResult(new UpdateDownloadResult{Source=source});}
 Task<UpdateDownloadResult> DownloadOneDriveUpdateAsync(object r,IProgress<double> p,CancellationToken ct,StorageFolder f){DownloadCalls++;var source=(UpdateSource)r;DownloadOrder.Add(source);if(FailOneDriveDownload)throw new Exception("unavailable");return Task.FromResult(new UpdateDownloadResult{Source=source});}
 $check
 $download
 $mirrors
 $canTry
 $token
 $drive
 public static string Token(string text){return ExtractOneDriveToken(text);}
 public static string Drive(string text){return ExtractOneDriveDriveUrl(text);}
}
class Program {
 static int assertions;
 static void Check(bool value,string message){assertions++;if(!value)throw new Exception(message);}
 static UpdateCheckResult R(UpdateSource source,string version){return new UpdateCheckResult{Source=source,LatestVersion=UpdatePolicy.ParseVersion(version),LatestPackage=source,LatestRelease=source};}
 static int Main(){try{Run().GetAwaiter().GetResult();return 0;}catch(Exception error){Console.Error.WriteLine(error.Message);return 1;}}
 static async Task Run(){
  Check(UpdatePolicy.ParseVersion("v1.8.9")==new Version(1,8,9,0),"Three-part normalization failed");
  Check(UpdatePolicy.ParseVersion("invalid")==null,"Invalid version accepted");
  var p=new Probe();p.Sources[UpdateSource.GitHub]=R(UpdateSource.GitHub,"1.8.9");p.Sources[UpdateSource.OneDrive]=R(UpdateSource.OneDrive,"1.8.22");
  var latest=await p.CheckLatestAsync();Check(latest.Source==UpdateSource.OneDrive&&latest.LatestVersion==new Version(1,8,22,0),"Must compare numeric versions across both sources");
  Check(latest.AvailableSources.Count==1,"Older source must not become a download fallback");
  Probe._manualVersion=latest.LatestVersion;try{await p.DownloadLatestAsync(latest,new StorageFolder{Name="AutomaticUpdates"});throw new Exception("A second transfer started while the manual update owns this version");}catch(OperationCanceledException){Check(p.DownloadCalls==0,"Manual foreground did not suppress the matching background transfer");}Probe._manualVersion=null;
  p.Sources[UpdateSource.GitHub]=R(UpdateSource.GitHub,"1.8.22");latest=await p.CheckLatestAsync();Check(latest.AvailableSources.Count==2,"Equal latest versions must retain both mirrors");
  p.FailGitHubDownload=true;var file=await p.DownloadLatestAsync(latest);Check(file.Source==UpdateSource.OneDrive&&p.DownloadCalls==2,"Equal-version mirror fallback failed");
  p.FailGitHubDownload=false;p.FailServerDownload=true;p.DownloadCalls=0;p.DownloadOrder.Clear();p.Sources[UpdateSource.Server]=R(UpdateSource.Server,"1.8.22");latest=await p.CheckLatestAsync();
  Check(latest.AvailableSources.Count==3&&latest.AvailableSources[0].Source==UpdateSource.Server,"The server must be the preferred equal-version source");
  file=await p.DownloadLatestAsync(latest);Check(file.Source==UpdateSource.GitHub&&p.DownloadOrder.SequenceEqual(new[]{UpdateSource.Server,UpdateSource.GitHub}),"Server failure must fall back to the equal-version GitHub package");
  p.Sources.Remove(UpdateSource.Server);
  p.Sources.Remove(UpdateSource.OneDrive);latest=await p.CheckLatestAsync();Check(latest.Source==UpdateSource.GitHub,"One unavailable source hid a healthy release");
  p.Sources.Clear();try{await p.CheckLatestAsync();throw new Exception("All-source failure treated as current");}catch(UpdateServiceException){assertions++;}
  var cancel=new CancellationTokenSource();cancel.Cancel();try{await p.CheckLatestAsync(cancel.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){assertions++;}
  string html="{\".driveAccessToken\" : \"access_token=read-only\\u003d\\u0026\",\".driveUrl\": \"https:\\/\\/example.com\\/drive\"}";
  Check(Probe.Token(html)=="read-only=&"&&Probe.Drive(html)=="https://example.com/drive","OneDrive JSON-escaped listing context was not decoded");
  for(int n=0;n<32;n++){
   bool enabled=(n&1)!=0,ready=(n&2)!=0,busy=(n&4)!=0,other=(n&8)!=0,remote=(n&16)!=0;
   Check(UpdatePolicy.CanApply(enabled,ready,busy,other,remote)==(enabled&&ready&&!busy&&!other&&!remote),"Busy/disabled/other-window update guard failed");
  }
  Console.WriteLine("PASS: "+assertions+" production update policy/source/fallback/cancellation assertions; no installed app modified");
 }
}
"@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
if (!(Test-Path -LiteralPath $json)) { throw 'Restore production Newtonsoft.Json before update regressions' }
$work = Join-Path $env:TEMP ('cxrai-update-regression-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination $work
$policy = [IO.File]::ReadAllText((Join-Path $root 'Shared/UpdatePolicy.cs'))
function Run-Case([string]$name,[string]$text,[bool]$expected) {
    $file=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
    [IO.File]::WriteAllText($file,$text,[Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe /langversion:7.3 /r:System.Runtime.Serialization.dll "/r:$json" "/out:$exe" (Join-Path $root 'Shared/UpdatePolicy.cs') (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') $file
    if ($LASTEXITCODE) { throw "Update harness failed to compile: $name" }
    $stdout=Join-Path $work ($name+'.out');$stderr=Join-Path $work ($name+'.err')
    $start=New-Object Diagnostics.ProcessStartInfo
    $start.FileName=$exe;$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.WindowStyle='Hidden'
    $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    $process=[Diagnostics.Process]::Start($start)
    $out=$process.StandardOutput.ReadToEndAsync();$err=$process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(30000)) { $process.Kill();throw 'Update harness timed out' };$process.WaitForExit()
    [IO.File]::WriteAllText($stdout,$out.Result);[IO.File]::WriteAllText($stderr,$err.Result)
    if (($process.ExitCode -eq 0) -ne $expected) { throw "Unexpected result: $name $(Get-Content -LiteralPath $stderr -Raw)" }
    if($expected){Get-Content -LiteralPath $stdout}else{"PASS: caught update mutation $name"}
}
Run-Case 'production' $driver $true
if($VerifyMutations){
    Run-Case 'old-mirror-fallback' ($driver.Replace('item.LatestVersion == latest.LatestVersion','true')) $false
    Run-Case 'missing-one-source' ($driver.Replace('CheckSourceAsync(UpdateSource.OneDrive, cancellationToken)','Task.FromResult<UpdateCheckResult>(null)')) $false
}
if(!$policy.Contains('https://rai.rick.sarl/updates/cx-rai/') -or !$source.Contains('UpdatePolicy.ServerRoot + "latest.json"') -or !$source.Contains('CheckServerForUpdatesAsync')){throw 'Missing RAI server update source'}
$auto=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AutomaticUpdateService.cs'))
$agent=[IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/AutomaticUpdateAgent.cs'))
$verify=[IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/UpdatePackageVerifier.cs'))
$config=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Models/ServerConfig.cs'))
foreach($contract in @('App.IsClosedToTray','ChatWindowService.HasOpenWindows','ChatService.Instance.HasActiveStreams()','_checking?.Cancel()','verified.DeleteAsync()','TaskCompletionSource<bool>','ReadyPlanId != planId','_applyGate.Release()')){if(!$auto.Contains($contract)){throw "Missing update lifecycle: $contract"}}
foreach($contract in @('DeploymentOptions.None','PackageProcessesRunning','IsStillArmed','PackageFamilyName','verified.json','Installed directory changed')){if(!$agent.Contains($contract)){throw "Missing runner gate: $contract"}}
if($agent.Contains('ForceApplicationShutdown') -or $agent.Contains('Process.Kill(')){throw 'Update runner must not force-stop user processes'}
foreach($contract in @('Get-AuthenticodeSignature','SignerThumbprint','Update hash mismatch','Update identity, publisher or version mismatch')){if(!$verify.Contains($contract)){throw "Missing package verification: $contract"}}
if (!(Method 'DownloadFileAsync').Contains('downloadedBytes + read > UpdatePolicy.MaxPackageBytes') -or
    !(Method 'DownloadUpdateAsync').Contains('DownloadFileAsync(') -or !(Method 'DownloadOneDriveUpdateAsync').Contains('DownloadFileAsync(')) { throw 'Every streaming download must use the capped copy' }
if (!$agent.Contains('CommandEngine.ReadJsonField(lease, "updatePlan") == plan.Id')) { throw 'Runner consent must bind to the currently ready plan' }
if(!$config.Contains('(ApplicationData.Current.LocalSettings.Values["RAI_AutomaticUpdatesEnabled"] as bool?) ?? true')){throw 'Automatic updates must default on without resetting explicit false'}
$helper=[IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/Program.cs'))
$dispatch=$helper.IndexOf('return AutomaticUpdateAgent.Apply(commandArgs[2]);')
if($dispatch -lt 0 -or $dispatch -gt $helper.IndexOf('Application.EnableVisualStyles();') -or
    $dispatch -gt $helper.IndexOf('StartTrayIcon();')){throw 'The updater must return before initializing WinForms or the resident tray'}
if(!$agent.Contains('CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden')){throw 'The automatic update runner must start without a window'}
'PASS: package identity/signature/hash, no-force deployment, opt-out cancellation and close-not-minimize integration'
'PASS: update runner dispatch precedes WinForms and tray initialization; runner launch remains hidden'
