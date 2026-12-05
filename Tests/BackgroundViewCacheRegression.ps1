param([switch]$VerifyMutation)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$path=Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs'
$source=[IO.File]::ReadAllText($path)
function Method([string]$name) {
 $masked=[regex]::Replace($source,'(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''',[System.Text.RegularExpressions.MatchEvaluator]{param($m) ' '*$m.Length})
 $m=[regex]::Match($masked,'(?m)^\s*private static [^\r\n;=]*\b'+$name+'\s*\(')
 if(!$m.Success){throw "Missing $name"};$i=$masked.IndexOf('{',$m.Index);$d=1;$e=$i+1
 while($d -and $e -lt $masked.Length){if($masked[$e] -eq '{'){$d++};if($masked[$e] -eq '}'){$d--};$e++}
 if($d){throw 'Unbalanced source'};$source.Substring($m.Index,$e-$m.Index)
}
$methods=@('ObserveWindow','PreloadImageSourceAsync','IsCurrentViewImage','RefreshViewBackgroundAsync','DispatchViewBackgroundRefreshAsync','RefreshAllWindows','ScheduleRefresh','DispatchScheduledRefreshAsync','EnsureBlurredImageSourceAsync','BlurImagePixels','DeleteOldImageFilesLaterAsync','DeleteImageFilesAsync')|ForEach-Object{Method $_}
# Count entries without replacing the production blur algorithm or admission logic.
$methods=$methods | ForEach-Object {
 if($_ -match 'private static byte\[\] BlurImagePixels\(') {
  $i=$_.IndexOf('{'); $_.Insert($i+1, ' Interlocked.Increment(ref Blurs); Program.Check(!(SynchronizationContext.Current is View), "blur on UI thread"); ')
 } else { $_ }
}
$fields=@('ViewCacheRefreshRunning','ViewCacheRefreshRequested','CachedBackgroundBrush','CachedBackgroundKey','CachedBlurredImageSource','CachedBlurredImageSourceName','CachedBlurredImageRadius','CachedImageSource','CachedImageSourceName')|ForEach-Object{
 $m=[regex]::Match($source,'(?m)\[ThreadStatic\]\s*private static [^;]+\b'+$_+';');if(!$m.Success){throw "Missing view-local field $_"};$m.Value
}
if($source -notmatch 'await Task.Run\(\(\) => DecodeImagePixelsAsync\(file\)\)'){throw 'Decode must leave UI thread'}
$driver=@'
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
namespace Windows.UI.Xaml.Media { class Brush {} }
namespace Windows.UI.Xaml.Media.Imaging {
 enum DecodePixelType { Logical }
 class BitmapImage {public DecodePixelType DecodePixelType;public int DecodePixelWidth;public BitmapImage(){Program.Check(SynchronizationContext.Current is View&&Thread.CurrentThread.GetApartmentState()==ApartmentState.STA,"preload bitmap created off STA");Interlocked.Increment(ref S.SourceCreated);}public Task SetSourceAsync(Stream stream){return Task.CompletedTask;} }
 class WriteableBitmap {
  public readonly int Owner=Thread.CurrentThread.ManagedThreadId;
  public PixelBuffer PixelBuffer=new PixelBuffer();
  public WriteableBitmap(int w,int h){Program.Check(SynchronizationContext.Current is View,"XAML bitmap created off view thread");Program.Check(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA,"XAML bitmap view is not STA"); Interlocked.Increment(ref S.Created);}
  public void Invalidate(){}
 }
 class PixelBuffer { public Stream AsStream(){return new MemoryStream();} }
}
class CoreWindowEventArgs:EventArgs {}
delegate void WindowClosedEventHandler(object sender,CoreWindowEventArgs args);
class Window {
 [ThreadStatic] public static Window Current; public CoreDispatcher Dispatcher {get{return ((View)SynchronizationContext.Current).Dispatcher;}}
 WindowClosedEventHandler closed;public bool ThrowOnSubscribe;
 public event WindowClosedEventHandler Closed {add{if(ThrowOnSubscribe)throw new Exception("close subscription rejected");closed+=value;}remove{closed-=value;}}
 public int Handlers {get{return closed==null?0:closed.GetInvocationList().Length;}}
 public void Close(){if(closed!=null)closed(this,new CoreWindowEventArgs());}
}
enum CoreDispatcherPriority {Low}
class CoreDispatcher {
 public View View;public bool Reject;public bool RejectWithoutCallback;public bool ThrowOnDispatch;
 public bool HasThreadAccess {get{return SynchronizationContext.Current==View;}}
 public Task RunAsync(CoreDispatcherPriority p,Action a){if(ThrowOnDispatch)throw new Exception("sync dispatcher failure");if(Reject)return Task.FromException(new Exception("closed dispatcher"));if(RejectWithoutCallback)return Task.CompletedTask;return View.Invoke(a);}
 public async Task<bool> TryRunAsync(CoreDispatcherPriority p,Action a){if(ThrowOnDispatch)throw new Exception("sync dispatcher failure");if(Reject)return await Task.FromException<bool>(new Exception("closed dispatcher"));if(RejectWithoutCallback)return false;await View.Invoke(a);return true;}
}
class CoreApplicationView {public CoreDispatcher Dispatcher;}
static class CoreApplication {public static List<CoreApplicationView> Views=new List<CoreApplicationView>();}
class StorageFile {public string Name;public bool Deleted;public Task<MemoryStream> OpenReadAsync(){return S.OpenGate==null?Task.FromResult(new MemoryStream()):S.OpenGate.Task;}public Task DeleteAsync(){Deleted=true;return Task.CompletedTask;}}
class StorageFolder {public List<StorageFile> Files=new List<StorageFile>();public Task<List<StorageFile>> GetFilesAsync(){return Task.FromResult(Files.ToList());}public Task<StorageFile> GetFileAsync(string name){if(S.FailFile)throw new IOException("removed");return Task.FromResult(new StorageFile{Name=name});}}
class ApplicationData {public static ApplicationData Current=new ApplicationData();public StorageFolder LocalFolder=new StorageFolder();}
class View:SynchronizationContext,IDisposable {
 readonly BlockingCollection<Action> queue=new BlockingCollection<Action>();readonly Thread thread;
 public CoreDispatcher Dispatcher;public Task Work=Task.CompletedTask;
 public View(){Dispatcher=new CoreDispatcher{View=this};thread=new Thread(()=>{SynchronizationContext.SetSynchronizationContext(this);Window.Current=new Window();foreach(var a in queue.GetConsumingEnumerable())a();});thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();}
 public override void Post(SendOrPostCallback cb,object s){queue.Add(()=>cb(s));}
 public Task Invoke(Action a){var t=new TaskCompletionSource<bool>();queue.Add(()=>{try{a();t.SetResult(true);}catch(Exception e){t.SetException(e);}});return t.Task;}
 public void Request(){Program.Wait(Invoke(()=>Work=S.Request()));}
 public void Finish(){Program.Wait(Work);}
 public void Dispose(){queue.CompleteAdding();thread.Join(3000);queue.Dispose();}
}
static class S {
 public static volatile string Name="a";public static volatile int Radius=1;public static volatile bool Active=true,FailFile;
 public static int Created,Decodes,Blurs,SourceCreated;
 public static TaskCompletionSource<MemoryStream> OpenGate;
 static readonly ConditionalWeakTable<Window,WindowLifecycleState> WindowLifecycles=new ConditionalWeakTable<Window,WindowLifecycleState>();
 class WindowLifecycleState {public bool Closed;}
 static readonly object StateLock=new object(); static readonly HashSet<CoreDispatcher> ScheduledRefreshes=new HashSet<CoreDispatcher>();
 const string ImageFileStem="rai-custom-background";
 public static readonly SemaphoreSlim ImageUpdateGate=new SemaphoreSlim(1,1);
 public static readonly SemaphoreSlim BlurImageGate=new SemaphoreSlim(1,1);
 static readonly object ImageSourceLock=new object(),BrushCacheLock=new object();
 static byte[] CachedImagePixelData;static string CachedImagePixelDataName;static uint CachedImagePixelWidth,CachedImagePixelHeight;
 public static TaskCompletionSource<bool> DecodeGate;
 public static ManualResetEventSlim DecodeEntered=new ManualResetEventSlim();
 class DecodedImagePixels {public byte[] Pixels;public uint Width,Height;}
 public static string GetImageFileName(){return Name;}public static int GetBackgroundBlurRadius(){return Radius;}public static bool IsCustomActive(){return Active;}
 static async Task<DecodedImagePixels> DecodeImagePixelsAsync(StorageFile f){Interlocked.Increment(ref Decodes);Program.Check(!(SynchronizationContext.Current is View),"decode on UI thread");DecodeEntered.Set();var gate=DecodeGate;if(gate!=null)await gate.Task;return new DecodedImagePixels{Pixels=new byte[]{0,0,0,255,255,255,255,255,0,0,0,255},Width=3,Height=1};}
 [ThreadStatic]public static int Refreshes;
 static void RefreshAll(){Refreshes++;CachedBackgroundBrush=new Brush();CachedBackgroundKey=Name+":"+Radius;}
 public static Task Request(){return RefreshViewBackgroundAsync();}
 public static Task Preload(StorageFile file){return PreloadImageSourceAsync(file);}
 public static Task DefaultBlur(StorageFile file,int radius){return EnsureBlurredImageSourceAsync(file,radius);}
 public static Task Cleanup(StorageFolder folder,string keep){return DeleteOldImageFilesLaterAsync(folder,keep);}
 public static Task Dispatch(CoreDispatcher d){return DispatchViewBackgroundRefreshAsync(d);}
 public static void Broadcast(){RefreshAllWindows();}
 public static void Schedule(){ScheduleRefresh();}
 public static bool Scheduled(CoreDispatcher d){lock(StateLock)return ScheduledRefreshes.Contains(d); }
 public static string Snapshot(){return CachedBlurredImageSourceName+":"+CachedBlurredImageRadius;}
 public static bool OwnsBitmap(){return CachedBlurredImageSource!=null&&CachedBlurredImageSource.Owner==Thread.CurrentThread.ManagedThreadId;}
 public static bool Idle(){return !ViewCacheRefreshRunning&&!ViewCacheRefreshRequested;}
'@ + ($fields -join [Environment]::NewLine) + [Environment]::NewLine + ($methods -join [Environment]::NewLine) + @'
}
static class Program {
 static int checks;
 public static void Check(bool b,string message){Interlocked.Increment(ref checks);if(!b)throw new Exception(message);}
 public static void Wait(Task t){if(!t.Wait(6000))throw new Exception("test timeout");t.GetAwaiter().GetResult();}
 static void Verify(View v,string expected){Wait(v.Invoke(()=>{Check(S.Snapshot()==expected,"wrong cache "+S.Snapshot()+" expected "+expected);Check(S.OwnsBitmap(),"bitmap crossed views");Check(S.Idle(),"pending refresh stuck");Check(Window.Current.Handlers==1,"window close observer duplicated/missing");}));}
 static void Race(View a,View b,string oldName,int oldRadius,string newName,int newRadius){
  S.BlurImageGate.Wait();S.Name=oldName;S.Radius=oldRadius;int before=S.Created,decodes=S.Decodes,blurs=S.Blurs;
  a.Request();b.Request();Task aw=a.Work,bw=b.Work;
  S.Name=newName;S.Radius=newRadius;
  for(int i=0;i<50;i++){a.Request();b.Request();}
  S.BlurImageGate.Release();Wait(Task.WhenAll(aw,bw));
  Verify(a,newName+":"+newRadius);Verify(b,newName+":"+newRadius);
  Check(S.Created-before==2,"stale snapshot created bitmap or burst rebuilt repeatedly");
  Check(S.Decodes-decodes==(oldName==newName?0:1),"stale queued request decoded an obsolete image");Check(S.Blurs-blurs==2,"stale queued request consumed blur work");
 }
 public static int Main(){try{
  using(var a=new View())using(var b=new View()){
   CoreApplication.Views.Add(new CoreApplicationView{Dispatcher=a.Dispatcher});CoreApplication.Views.Add(new CoreApplicationView{Dispatcher=b.Dispatcher});
   a.Request();b.Request();a.Finish();b.Finish();Verify(a,"a:1");Verify(b,"a:1");
   Race(a,b,"a",2,"a",3);Race(a,b,"b",3,"c",4);
   S.Name="decode-old";S.Radius=5;S.DecodeGate=new TaskCompletionSource<bool>();S.DecodeEntered.Reset();int before=S.Created,decodeBefore=S.Decodes,blurBefore=S.Blurs;
   a.Request();Task work=a.Work;Check(S.DecodeEntered.Wait(3000),"decode never entered");
   Wait(a.Invoke(()=>Check(true,"UI heartbeat while decoding")));S.Name="decode-new";S.Radius=6;S.DecodeGate.SetResult(true);Wait(work);S.DecodeGate=null;
   Verify(a,"decode-new:6");Check(S.Created-before==1,"old decode published");Check(S.Decodes-decodeBefore==2,"decode race did not run both image decodes");Check(S.Blurs-blurBefore==1,"obsolete decoded image was blurred");
   // All zero-blur brightness notifications in one UI burst must cause one tree refresh.
   S.Radius=0;int refreshBefore=0;
   Wait(a.Invoke(()=>{refreshBefore=S.Refreshes;for(int n=0;n<100;n++)Check(S.Request().IsCompleted,"zero-blur refresh unexpectedly blocked");Check(S.Refreshes==refreshBefore,"zero-blur changes walked tree inline");}));
   Wait(a.Invoke(()=>Check(S.Refreshes==refreshBefore+1,"zero-blur burst did not coalesce to one tree walk")));
   S.BlurImageGate.Wait();S.Name="zero-old";S.Radius=7;before=S.Created;a.Request();work=a.Work;S.Radius=0;S.BlurImageGate.Release();Wait(work);Check(S.Created==before,"zero-radius change published old blur");
   S.BlurImageGate.Wait();S.Radius=7;a.Request();work=a.Work;S.Active=false;S.BlurImageGate.Release();Wait(work);Check(S.Created==before,"disabled image published old blur");S.Active=true;
   S.Name="broadcast";S.Radius=8;S.Broadcast();Wait(a.Invoke(()=>{}));Wait(b.Invoke(()=>{}));
   var deadline=DateTime.UtcNow.AddSeconds(6);bool done=false;
   while(!done){bool x=false,y=false;Wait(a.Invoke(()=>x=S.Idle()&&S.Snapshot()=="broadcast:8"));Wait(b.Invoke(()=>y=S.Idle()&&S.Snapshot()=="broadcast:8"));done=x&&y;if(DateTime.UtcNow>deadline)throw new Exception("broadcast timeout");Thread.Sleep(1);}
   Verify(a,"broadcast:8");Verify(b,"broadcast:8");
   b.Dispatcher.Reject=true;Wait(S.Dispatch(b.Dispatcher));b.Dispatcher.Reject=false;
   // An earlier delayed cleanup must never delete a later active/staged image.
   var folder=new StorageFolder();var oldFile=new StorageFile{Name="rai-custom-background.old.png"};var newFile=new StorageFile{Name="rai-custom-background.new.png"};var unrelated=new StorageFile{Name="notes.txt"};
   folder.Files.AddRange(new[]{oldFile,newFile,unrelated});S.Name=newFile.Name;
   Wait(S.Cleanup(folder,oldFile.Name));Check(!newFile.Deleted,"old cleanup deleted the current image");
   S.ImageUpdateGate.Wait();Task cleanup=S.Cleanup(folder,newFile.Name);Wait(Task.Delay(500));
   Check(!oldFile.Deleted&&!cleanup.IsCompleted,"cleanup bypassed image-update gate and deleted a staged image");
   S.Name=oldFile.Name;S.ImageUpdateGate.Release();Wait(cleanup);
   Check(!oldFile.Deleted,"cleanup deleted the staged image after publication");
   Wait(S.Cleanup(folder,oldFile.Name));Check(newFile.Deleted&&!oldFile.Deleted&&!unrelated.Deleted,"current cleanup failed its keep-name/stem guard");
   // Setter/preload callers without a request predicate still need the captured Window guard.
   S.BlurImageGate.Wait();before=S.Created;
   Wait(a.Invoke(()=>{work=S.DefaultBlur(new StorageFile{Name="default-old-window"},11);Window.Current=new Window();}));
   S.BlurImageGate.Release();Wait(work);Check(S.Created==before,"default blur published into replacement Window");
   // A startup image open completing after unload must not create a native view resource.
   S.OpenGate=new TaskCompletionSource<MemoryStream>();int sourceBefore=S.SourceCreated;
   Wait(a.Invoke(()=>{work=S.Preload(new StorageFile{Name="late-preload"});Window.Current.Close();}));
   S.OpenGate.SetResult(new MemoryStream());Wait(work);S.OpenGate=null;Check(S.SourceCreated==sourceBefore,"closed preload created bitmap");
   Wait(a.Invoke(()=>{Window.Current=new Window();Window.Current.ThrowOnSubscribe=true;work=S.Request();}));
   Wait(work);Wait(a.Invoke(()=>Check(S.Idle(),"close subscription failure stuck refresh guard")));
   Wait(a.Invoke(()=>{Window.Current.ThrowOnSubscribe=false;Window.Current=new Window();}));
   // Exercise the exact scheduled-paint reservation, including accepted-but-not-run shutdown.
   S.Radius=0;
   Wait(a.Invoke(()=>{a.Dispatcher.RejectWithoutCallback=true;S.Schedule();}));
   Wait(a.Invoke(()=>{Check(!S.Scheduled(a.Dispatcher),"dispatcher rejection retained paint reservation");a.Dispatcher.RejectWithoutCallback=false;refreshBefore=S.Refreshes;S.Schedule();}));
   Wait(a.Invoke(()=>Check(S.Refreshes==refreshBefore+1,"rejected paint could not retry")));
   Wait(a.Invoke(()=>{a.Dispatcher.Reject=true;S.Schedule();}));
   Wait(a.Invoke(()=>{Check(!S.Scheduled(a.Dispatcher),"async dispatch failure retained paint reservation");a.Dispatcher.Reject=false;}));
   Wait(a.Invoke(()=>{a.Dispatcher.ThrowOnDispatch=true;S.Schedule();a.Dispatcher.ThrowOnDispatch=false;Check(!S.Scheduled(a.Dispatcher),"sync dispatch failure retained paint reservation");}));
   Wait(a.Invoke(()=>{refreshBefore=S.Refreshes;S.Schedule();Window.Current.Close();Check(!S.Scheduled(a.Dispatcher),"close retained paint reservation");}));
   Wait(a.Invoke(()=>Check(S.Refreshes==refreshBefore&&Window.Current.Handlers==0,"closed scheduled paint refreshed/leaked handler")));
   Wait(a.Invoke(()=>{before=S.Created;S.Radius=10;S.Name="after-idle-close";Check(S.Request().IsCompleted,"late closed request did work");S.Schedule();Check(!S.Scheduled(a.Dispatcher)&&S.Idle()&&Window.Current.Handlers==0,"late request revived closed view");}));
   Check(S.Created==before,"late closed request created bitmap");
   // The callback must belong to the original Window even if a dispatcher hosts a replacement.
   Wait(a.Invoke(()=>{Window.Current=new Window();refreshBefore=S.Refreshes;S.Schedule();Window.Current=new Window();}));
   Wait(a.Invoke(()=>Check(S.Refreshes==refreshBefore,"scheduled paint crossed window ownership")));
   S.FailFile=true;a.Request();a.Finish();Wait(a.Invoke(()=>Check(S.Idle(),"file failure stuck guard")));S.FailFile=false;
   S.BlurImageGate.Wait();S.Name="closing";S.Radius=9;before=S.Created;b.Request();work=b.Work;Wait(b.Invoke(()=>Window.Current.Close()));S.BlurImageGate.Release();Wait(work);
   Check(S.Created==before,"closed view published bitmap");Wait(b.Invoke(()=>Check(S.Idle()&&Window.Current.Handlers==0,"closed view leaked state")));
  }
  Console.WriteLine("PASS: "+checks+" assertions; exact production view refresh, dispatch, publication guard and blur on two dedicated UI threads; image/radius/decode races, coalescing, zero/off, close/rejection/file error");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
'@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-view-cache-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($work)
$cs=Join-Path $work 'Harness.cs';$exe=Join-Path $work 'Harness.exe'
[IO.File]::WriteAllText($cs,$driver,[Text.UTF8Encoding]::new($false))
Write-Output "Evidence: $work"
& $csc /nologo /target:exe "/out:$exe" $cs
if($LASTEXITCODE -ne 0){throw 'View-cache regression compile failed'}
& $exe
if($LASTEXITCODE -ne 0){throw 'View-cache regression failed'}
if([IO.File]::ReadAllText($path) -cne $source){throw 'Source changed during test; rerun'}
Write-Output ('Production SHA256: '+(Get-FileHash $path -Algorithm SHA256).Hash)

if ($VerifyMutation) {
    # Mutate only generated harnesses. Keep the final publication guard while removing
    # either early guard: these controls must fail work-count assertions, not bitmap state.
    $guards=[regex]::Matches($driver,'if \(canPublish != null && !canPublish\(\)\)\s*return;')
    if($guards.Count -ne 3){throw 'Expected lock/decode/publication guards'}
    $mutations=@(
        @('no-lock-guard',$driver.Remove($guards[0].Index,$guards[0].Length),'stale queued request decoded'),
        @('no-decode-guard',$driver.Remove($guards[1].Index,$guards[1].Length),'obsolete decoded image was blurred'),
        @('no-coalescing',$driver.Replace('                    ScheduleRefresh();','                    RefreshAll();'),'zero-blur changes walked tree inline'),
        @('no-cleanup-name-guard',$driver.Replace('if (!string.Equals(GetImageFileName(), keepName, StringComparison.OrdinalIgnoreCase)) return;',';'),'old cleanup deleted the current image'),
        @('no-cleanup-update-lock',$driver.Replace('                await ImageUpdateGate.WaitAsync();','                await Task.CompletedTask;').Replace('finally { ImageUpdateGate.Release(); }','finally { }'),'cleanup bypassed image-update gate and deleted a staged image'),
        @('no-default-window-guard',$driver.Replace('canPublish = () => !state.Closed && ReferenceEquals(Window.Current, window) &&','canPublish = () =>'),'default blur published into replacement Window'),
        @('no-preload-window-guard',$driver.Replace('Func<bool> isCurrentView = () => !state.Closed && ReferenceEquals(Window.Current, window);','Func<bool> isCurrentView = () => true;'),'closed preload created bitmap')
    )
    foreach($mutation in $mutations) {
        if($mutation[1] -ceq $driver){throw "Mutation did not match: $($mutation[0])"}
        $mutantFile=Join-Path $work ($mutation[0]+'.cs')
        $mutantExe=Join-Path $work ($mutation[0]+'.exe')
        [IO.File]::WriteAllText($mutantFile,$mutation[1],[Text.UTF8Encoding]::new($false))
        & $csc /nologo /target:exe "/out:$mutantExe" $mutantFile
        if($LASTEXITCODE -ne 0){throw 'Negative control did not compile'}
        $start=[Diagnostics.ProcessStartInfo]::new($mutantExe)
        $start.UseShellExecute=$false;$start.CreateNoWindow=$true
        $start.RedirectStandardError=$true;$start.RedirectStandardOutput=$true
        $process=[Diagnostics.Process]::Start($start)
        if(!$process.WaitForExit(15000)){$process.Kill();throw 'Negative control timed out'}
        $failure=$process.StandardError.ReadToEnd()
        if($process.ExitCode -eq 0 -or !$failure.Contains($mutation[2])){throw "Negative control did not fail expected behavioral assertion: $($mutation[0]) $failure"}
        $process.Dispose()
        Write-Output "PASS negative control: $($mutation[0]) rejected by its intended behavioral assertion"
    }
}
