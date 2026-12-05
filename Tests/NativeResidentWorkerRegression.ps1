$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$driver = @'
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace Windows.Foundation.Collections { class ValueSet : Dictionary<string,object> {} }
namespace Windows.ApplicationModel.AppService {
 enum AppServiceConnectionStatus { Success }
 enum AppServiceResponseStatus { Success }
 class Response { public AppServiceResponseStatus Status; public Windows.Foundation.Collections.ValueSet Message; }
 class Operation<T> {
  readonly Task<T> task;
  public Operation(Task<T> task){this.task=task;}
  public async Task<T> AsTask(CancellationToken token){await Task.WhenAny(task,Task.Delay(Timeout.Infinite,token));token.ThrowIfCancellationRequested();return await task;}
 }
 class AppServiceConnection : IDisposable {
  public string AppServiceName,PackageFamilyName;
  public static int Opens,Disposals; public static bool Ready=true;
  public static TaskCompletionSource<AppServiceConnectionStatus> Pending;
  public static AppServiceConnection Latest;
  public event EventHandler<object> ServiceClosed;
  public Operation<AppServiceConnectionStatus> OpenAsync(){Interlocked.Increment(ref Opens);Latest=this;return new Operation<AppServiceConnectionStatus>(Pending==null?Task.FromResult(AppServiceConnectionStatus.Success):Pending.Task);}
  public Operation<Response> SendMessageAsync(Windows.Foundation.Collections.ValueSet message){return new Operation<Response>(Task.FromResult(new Response{Status=AppServiceResponseStatus.Success,Message=new Windows.Foundation.Collections.ValueSet{{"ready",Ready}}}));}
  public void Close(){ServiceClosed?.Invoke(this,null);}
  public void Dispose(){Interlocked.Increment(ref Disposals);}
 }
}
namespace CXRAIHelper {
 static class CommandEngine {public static string ReadFileWithRetry(string p,int n){return "{}";}public static bool ReadJsonBool(string j,string k){return false;}}
 static class SelectionHookService {public static void Log(string message){}}
 class Probe {
  static int checks;
  static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
  static async Task Until(Func<bool> condition){var end=DateTime.UtcNow.AddSeconds(5);while(!condition()){if(DateTime.UtcNow>end)throw new Exception("Worker transition timed out");await Task.Delay(20);}}
  static async Task Run(){
   Check(await ResidentWorkerConnection.PrepareAsync("test.package","."),"Worker must acknowledge readiness");
   int opened=Windows.ApplicationModel.AppService.AppServiceConnection.Opens;
   Windows.ApplicationModel.AppService.AppServiceConnection.Latest.Close();
   await Until(()=>Windows.ApplicationModel.AppService.AppServiceConnection.Opens>opened);
   Check(await ResidentWorkerConnection.PrepareAsync("test.package","."),"Budget expiry must reconnect the background entry");
   ResidentWorkerConnection.Stop();opened=Windows.ApplicationModel.AppService.AppServiceConnection.Opens;
   await Task.Delay(700);Check(Windows.ApplicationModel.AppService.AppServiceConnection.Opens==opened,"Explicit stop must not reconnect");
   var pending=new TaskCompletionSource<Windows.ApplicationModel.AppService.AppServiceConnectionStatus>();
   Windows.ApplicationModel.AppService.AppServiceConnection.Pending=pending;
   var old=ResidentWorkerConnection.PrepareAsync("test.package",".");
   ResidentWorkerConnection.Stop();
   Windows.ApplicationModel.AppService.AppServiceConnection.Pending=null;
   Check(await ResidentWorkerConnection.PrepareAsync("test.package","."),"A fresh lifetime must start after cancellation");
   pending.SetResult(Windows.ApplicationModel.AppService.AppServiceConnectionStatus.Success);
   Check(!await old,"A stopped handshake must not report success");
   Check(await ResidentWorkerConnection.PrepareAsync("test.package","."),"An old handshake must not cancel the new lifetime");
   ResidentWorkerConnection.Stop();
   Windows.ApplicationModel.AppService.AppServiceConnection.Ready=false;
   var denied=ResidentWorkerConnection.PrepareAsync("test.package",".");
   await Task.Delay(100);Check(!denied.IsCompleted,"A negative server acknowledgement must not report worker readiness");
   Windows.ApplicationModel.AppService.AppServiceConnection.Ready=true;
   Check(await denied,"A successful retry within the startup budget must resolve its original readiness waiter");
   ResidentWorkerConnection.Stop();
   Console.WriteLine("PASS: "+checks+" production worker readiness, renewal, denial, stop and stale-handshake assertions");
  }
  static int Main(){try{Run().GetAwaiter().GetResult();return 0;}catch(Exception e){Console.Error.WriteLine(e);ResidentWorkerConnection.Stop();return 1;}}
 }
}
'@
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$work = Join-Path $env:TEMP ('cxrai-native-worker-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
[IO.File]::WriteAllText((Join-Path $work 'Probe.cs'), $driver)
& (Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe') /nologo /target:exe /r:System.dll /r:System.Core.dll "/out:$work/Probe.exe" (Join-Path $work 'Probe.cs') (Join-Path $root 'CXRAIHelper/ResidentWorkerConnection.cs')
if ($LASTEXITCODE) { throw 'Production resident worker regression did not compile' }
& (Join-Path $work 'Probe.exe')
if ($LASTEXITCODE) { throw 'Production resident worker regression failed' }
$app = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/App.xaml.cs'))
$worker = $app.Substring($app.IndexOf('details.Name == "CXRAIResidentWorker"'), $app.IndexOf('details.Name != CXRemote.') - $app.IndexOf('details.Name == "CXRAIResidentWorker"'))
if (!$worker.Contains('details.CallerPackageFamilyName == Package.Current.Id.FamilyName') -or $worker.Contains('Window.Current') -or $worker.Contains('Activate()')) { throw 'Resident background entry must be package-scoped and must not create a UI view' }
if (!$app.Contains('_subscribedMainWindow != Window.Current.CoreWindow')) { throw 'A recreated native view must receive its own close hook' }
$desktop = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Package.appxmanifest'))
$mobile = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Package.Mobile.appxmanifest'))
if (!$desktop.SelectSingleNode('//*[local-name()="AppService" and @Name="CXRAIResidentWorker"]') -or $mobile.SelectSingleNode('//*[local-name()="AppService" and @Name="CXRAIResidentWorker"]')) { throw 'The native resident worker belongs only to the desktop package' }
'PASS: package caller boundary, background-only activation, recreated-view close hook and mobile separation'
