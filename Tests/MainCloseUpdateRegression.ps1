param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/App.xaml.cs'))
$start = $source.IndexOf('        private async void MainView_CloseRequested(')
$end = $source.IndexOf('        private async Task ExitDesktopApplicationAsync()', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Production close handler moved' }
$method = $source.Substring($start, $end - $start)
$driver = @'
using System;
using System.Threading;
using System.Threading.Tasks;
class Deferral { public bool CompleteCalled; public void Complete(){CompleteCalled=true;} }
class SystemNavigationCloseRequestedPreviewEventArgs { public bool Handled,Deferred; public Deferral Deferral=new Deferral(); public Deferral GetDeferral(){Deferred=true;return Deferral;} public bool NativeCanComplete {get{return !Deferred||Deferral.CompleteCalled;}} }
static class ServerConfig { public static bool Resident=true; public static bool GetKeepRunningAfterMainWindowClose(){return Resident;} }
static class KeepAliveService { public static bool Allowed=true; public static TaskCompletionSource<bool> Pending; public static Task<bool> EnsureActiveAsync(){return Pending==null?Task.FromResult(Allowed):Pending.Task;} }
interface ICoreWindowHandle { IntPtr WindowHandle { get; } }
class CoreWindow : ICoreWindowHandle { public IntPtr WindowHandle { get{return new IntPtr(123);} } }
class Window { public static Window Current=new Window(); public CoreWindow CoreWindow=new CoreWindow(); }
static class DiagnosticLog { public static int UpdateFailures,WorkerFailures; public static void Write(string area,string action,int a,int b){if(area=="update")UpdateFailures++;if(action=="resident-worker-unavailable")WorkerFailures++;} }
static class UiText { public static string T(string s){return s;} }
class ContentDialog { public string Title,Content,CloseButtonText; public Task ShowAsync(){return Task.CompletedTask;} }
namespace Windows.UI.ViewManagement {
 class ApplicationView {
  public static bool Allowed=true; public static int Consolidations; public static TaskCompletionSource<bool> Pending;
  public static ApplicationView GetForCurrentView(){return new ApplicationView();}
  public Task<bool> TryConsolidateAsync(){Consolidations++;return Pending==null?Task.FromResult(Allowed):Pending.Task;}
 }
}
class WorkerResult {public bool Success;}
class CommandBridgeService {
 public static bool WorkerAllowed=true,WorkerThrows; public static TaskCompletionSource<WorkerResult> PendingWorker;
 public Task<WorkerResult> PrepareResidentWorkerAsync(){if(WorkerThrows)throw new Exception("Worker handshake failed");return PendingWorker==null?Task.FromResult(new WorkerResult{Success=WorkerAllowed}):PendingWorker.Task;}
 public static CommandBridgeService Instance=new CommandBridgeService(); public static bool Resident,FailHide; public static int RestoreCount; public static TaskCompletionSource<bool> PendingHide,PendingStartup;
 public static Task SetAppResidentAsync(bool value,long handle=0){if(value&&FailHide)throw new Exception("hide failed");Resident=value;if(!value)RestoreCount++;return value&&PendingHide!=null?PendingHide.Task:Task.CompletedTask;}
 public Task EnsureBridgeStartedAsync(CancellationToken token){return PendingStartup==null?Task.CompletedTask:PendingStartup.Task;}
}
class AutomaticUpdateService {
 public static AutomaticUpdateService Instance=new AutomaticUpdateService(); public static bool Fail,Ready,ObservedCompleted; public static TaskCompletionSource<bool> Pending; public static SystemNavigationCloseRequestedPreviewEventArgs CloseArgs;
 public Task<bool> TryApplyOnCloseAsync(){ObservedCompleted=CloseArgs.NativeCanComplete;if(Fail)throw new Exception("update timeout");return Pending==null?Task.FromResult(Ready):Pending.Task;}
}
class Probe {
 bool _handlingMainClose,_mainViewResident; public static bool IsClosedToTray,IsWindowVisible=true; public int Exits;
 Task ExitDesktopApplicationAsync(){Exits++;return Task.CompletedTask;}
 __METHOD__
 static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static SystemNavigationCloseRequestedPreviewEventArgs Reset(){ServerConfig.Resident=true;Windows.UI.ViewManagement.ApplicationView.Allowed=true;Windows.UI.ViewManagement.ApplicationView.Pending=null;Windows.UI.ViewManagement.ApplicationView.Consolidations=0;CommandBridgeService.WorkerAllowed=true;CommandBridgeService.WorkerThrows=false;DiagnosticLog.WorkerFailures=0;CommandBridgeService.PendingWorker=null;KeepAliveService.Allowed=true;KeepAliveService.Pending=null;CommandBridgeService.Resident=false;CommandBridgeService.FailHide=false;CommandBridgeService.RestoreCount=0;CommandBridgeService.PendingHide=null;CommandBridgeService.PendingStartup=null;AutomaticUpdateService.Fail=false;AutomaticUpdateService.Ready=false;AutomaticUpdateService.Pending=null;AutomaticUpdateService.ObservedCompleted=false;IsClosedToTray=false;IsWindowVisible=true;var e=new SystemNavigationCloseRequestedPreviewEventArgs();AutomaticUpdateService.CloseArgs=e;return e;}
 static int Main(){try{
  foreach(string stage in new[]{"publish","helper","native"}){
   var pending= new TaskCompletionSource<bool>();var pendingArgs=Reset();var pendingProbe=new Probe();
   if(stage=="native")Windows.UI.ViewManagement.ApplicationView.Pending=pending;
   else if(stage=="publish")CommandBridgeService.PendingHide=pending;
   else CommandBridgeService.PendingStartup=pending;
   pendingProbe.MainView_CloseRequested(null,pendingArgs);
   Check(pendingArgs.Handled&&pendingArgs.NativeCanComplete,"A pending "+stage+" must not leave Windows waiting on the title-bar X");
   var duplicate=new SystemNavigationCloseRequestedPreviewEventArgs();pendingProbe.MainView_CloseRequested(null,duplicate);
   Check(duplicate.Handled&&duplicate.NativeCanComplete,"Duplicate X must be cancelled synchronously while "+stage+" is pending");
   pending.SetResult(true);
   Check(pendingProbe._mainViewResident&&IsClosedToTray&&!IsWindowVisible&&CommandBridgeService.Resident,"Finishing "+stage+" must still retain the resident backend");
  }
  var e=Reset();var p=new Probe();p.MainView_CloseRequested(null,e);
  Check(e.Handled&&e.NativeCanComplete,"Native close must always be cancelled synchronously");
  Check(AutomaticUpdateService.ObservedCompleted&&Windows.UI.ViewManagement.ApplicationView.Consolidations==1,"Update negotiation must begin after native consolidation");
  Check(p._mainViewResident&&IsClosedToTray&&!IsWindowVisible&&CommandBridgeService.Resident&&p.Exits==0,"No-update close retains backend and Helper");
  e=Reset();p=new Probe();AutomaticUpdateService.Fail=true;p.MainView_CloseRequested(null,e);
  Check(p._mainViewResident&&IsClosedToTray&&!IsWindowVisible&&CommandBridgeService.Resident,"Update errors must not reopen an accepted native close");
  Check(CommandBridgeService.RestoreCount==0,"Update failure cannot re-register the hidden main window");
  e=Reset();p=new Probe();AutomaticUpdateService.Pending=new TaskCompletionSource<bool>();p.MainView_CloseRequested(null,e);
  Check(e.NativeCanComplete&&!p._handlingMainClose,"A stalled updater must not hold a native close deferral");
  AutomaticUpdateService.Pending.SetResult(false);
  Check(IsClosedToTray&&p.Exits==0,"Deferred/no-ready update keeps resident services alive");
  e=Reset();p=new Probe();ServerConfig.Resident=false;AutomaticUpdateService.Fail=true;p.MainView_CloseRequested(null,e);
  Check(p.Exits==1&&e.NativeCanComplete,"Full-exit preference still exits when optional update fails");
  e=Reset();p=new Probe();ServerConfig.Resident=false;AutomaticUpdateService.Pending=new TaskCompletionSource<bool>();p.MainView_CloseRequested(null,e);IsClosedToTray=false;AutomaticUpdateService.Pending.SetResult(false);
  Check(p.Exits==0,"A new reopen wins over a late no-update completion");
  e=Reset();p=new Probe();CommandBridgeService.FailHide=true;p.MainView_CloseRequested(null,e);
  Check(!IsClosedToTray&&IsWindowVisible&&e.NativeCanComplete,"A real native-hide failure preserves the usable main window");
  e=Reset();p=new Probe();CommandBridgeService.WorkerAllowed=false;p.MainView_CloseRequested(null,e);
  Check(IsClosedToTray&&!IsWindowVisible&&Windows.UI.ViewManagement.ApplicationView.Consolidations==1&&p.Exits==0&&DiagnosticLog.WorkerFailures==1,"Independent Helper must allow native close when the optional UWP worker is denied");
  e=Reset();p=new Probe();CommandBridgeService.WorkerThrows=true;p.MainView_CloseRequested(null,e);
  Check(IsClosedToTray&&!IsWindowVisible&&Windows.UI.ViewManagement.ApplicationView.Consolidations==1&&DiagnosticLog.WorkerFailures==1,"Worker exceptions must be diagnosed without blocking native close");
  e=Reset();p=new Probe();ServerConfig.Resident=false;CommandBridgeService.WorkerThrows=true;p.MainView_CloseRequested(null,e);
  Check(p.Exits==1&&e.NativeCanComplete,"Full-exit preference must still exit independently of worker availability");
  e=Reset();p=new Probe();Windows.UI.ViewManagement.ApplicationView.Allowed=false;p.MainView_CloseRequested(null,e);
  Check(!IsClosedToTray&&IsWindowVisible,"Rejected native consolidation must restore the usable main view");
  e=Reset();p=new Probe();CommandBridgeService.PendingWorker=new TaskCompletionSource<WorkerResult>();p.MainView_CloseRequested(null,e);
  Check(e.NativeCanComplete&&Windows.UI.ViewManagement.ApplicationView.Consolidations==0,"Worker readiness must not block the native X or prematurely consolidate");
  CommandBridgeService.PendingWorker.SetResult(new WorkerResult{Success=false});
  Check(IsClosedToTray&&Windows.UI.ViewManagement.ApplicationView.Consolidations==1,"A completed worker timeout must still allow native consolidation");
  Console.WriteLine("PASS: "+checks+" compiled production close/update failure, pending-handshake and reopen assertions");return 0;
 }catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
'@
$driver = $driver.Replace('__METHOD__', $method)
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-close-update-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-Case([string]$name, [string]$text, [bool]$expected) {
    $path=Join-Path $work ($name+'.cs'); $exe=Join-Path $work ($name+'.exe')
    [IO.File]::WriteAllText($path,$text)
    & $csc /nologo /target:exe /r:System.dll /r:System.Core.dll "/out:$exe" $path
    if($LASTEXITCODE){throw 'Production close/update extraction did not compile'}
    $start=[Diagnostics.ProcessStartInfo]::new($exe);$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.WindowStyle='Hidden';$start.RedirectStandardOutput=$start.RedirectStandardError=$true
    $process=[Diagnostics.Process]::Start($start);$stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
    if(!$process.WaitForExit(5000)){$process.Kill();throw 'Close/update harness timed out'};$process.WaitForExit()
    if(($process.ExitCode -eq 0) -ne $expected){throw "Unexpected close/update result: $name $($stderr.Result)"}
    if($expected){$stdout.Result.Trim()}else{"PASS: caught close/update mutation $name"}
    $process.Dispose()
}
Run-Case 'production' $driver $true
if($VerifyMutations){
    Run-Case 'defer-until-helper-ready' ($driver.Replace('args.Handled = true;', 'args.Handled = true; args.GetDeferral();')) $false
    Run-Case 'update-reopens-window' ($driver.Replace('catch (Exception ex) { DiagnosticLog.Write("update", "close-apply-failed", 0, ex.HResult); }','catch (Exception ex) { IsClosedToTray=false; IsWindowVisible=true; }')) $false
}
