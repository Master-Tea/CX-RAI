param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/Program.cs'))
function Method([string]$name) {
    $start=$source.IndexOf('        private static '+$name)
    if ($start -lt 0) { throw "Resident method moved: $name" }
    $open=$source.IndexOf('{',$start);$depth=1;$end=$open+1
    while ($depth -gt 0 -and $end -lt $source.Length) {
        if ($source[$end] -eq '{') {$depth++} elseif ($source[$end] -eq '}') {$depth--};$end++
    }
    $source.Substring($start,$end-$start)
}
$hostMethod=Method 'IntPtr ResidentTopWindow('
$hideMethod=Method 'void SetMainWindowResident('
$restoreMethod=Method 'void RestoreResidentWindow('
$selectMethod=Method 'void SelectResidentHost('
$styleMethod=(Method 'void SetResidentShellStyle(').Replace('SetWindowPos(window,', 'if(window==_residentCoreWindow && window!=_residentWindow) CoreStyles.Add(window + ":" + resident); else Styles.Add(window + ":" + resident); SetWindowPos(window,')
$trackedMethod=Method 'bool IsTrackedResidentWindow('
$cachedHostMethod=Method 'IntPtr ResidentHostWindow('
$hidePairMethod=Method 'void HideResidentWindowPair('
$eventMethod=(Method 'void ScheduleResidentWindowEvent(').Replace('ThreadPool.QueueUserWorkItem(', 'QueueWorker(')
if($source.IndexOf('StartResidentWindowEvents();') -lt $source.IndexOf('_ = _trayMessageWindow.Handle;') -or
   !$source.Contains('SetWinEventHook(0x8002, 0x8018, IntPtr.Zero, ResidentEventCallback, 0, 0, 2)')){throw 'Resident events must use the tray message pump and skip Helper windows'}
$retryMethod=(Method 'void ScheduleResidentShellCleanup(').Replace('new System.Threading.Timer(', 'new FakeTimer(')
$shellMethod=Method 'void SetResidentTaskbarVisible('
foreach ($contract in @('taskbar.HrInit()', 'taskbar.AddTab(window)', 'taskbar.DeleteTab(window)', 'Marshal.FinalReleaseComObject(taskbar)')) {
    if (!$shellMethod.Contains($contract)) { throw "Taskbar shell contract missing: $contract" }
}
$shellProbeMethod=$shellMethod.Replace('(ITaskbarList)new ShellTaskbarList()', 'Taskbar').Replace('Marshal.FinalReleaseComObject(taskbar)', 'Release(taskbar)')
$driver=@"
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
class FakeTimer {
 public static FakeTimer Latest;readonly TimerCallback callback;readonly object state;
 public readonly int DueTime,Period;public int Disposals;
 public FakeTimer(TimerCallback action,object value,int dueTime,int period){callback=action;state=value;DueTime=dueTime;Period=period;Latest=this;}
 public void Dispose(){Disposals++;}
 // A callback already queued by Windows can arrive after Dispose.
 public void Fire(){callback(state);}
}
class Probe {
 static string GetPackageFamilyName(){return "test.package";}
 static class ResidentShellViewController {
  public static IntPtr GetHostWindow(IntPtr core,uint owner,string appId){return IntPtr.Zero;}
 }
 private static readonly object ResidentWindowLock=new object(); private static IntPtr _residentWindow,_residentCoreWindow;private static uint _residentOwnerPid,_residentHostPid;private static int _trayExitRequested;
 private static readonly Dictionary<IntPtr,Tuple<uint,long,IntPtr>> ResidentShellStyles=new Dictionary<IntPtr,Tuple<uint,long,IntPtr>>();
 private static readonly string ResidentStyleMarker="unit.resident";private static int _residentStyleSerial;
 private static int _residentEventQueued;public static readonly List<WaitCallback> EventWorkers=new List<WaitCallback>();
 static bool QueueWorker(WaitCallback callback){EventWorkers.Add(callback);return true;}
 public static void DrainEvents(){var pending=EventWorkers.ToArray();EventWorkers.Clear();foreach(var callback in pending)callback(null);}
 public static void Event(long h,uint type,int obj,int child){ScheduleResidentWindowEvent((IntPtr)h,type,obj,child);}
 private static FakeTimer _residentShellRetry;private static int _residentShellGeneration;
 public static readonly List<string> Styles=new List<string>(),CoreStyles=new List<string>(),CoreCalls=new List<string>();
 public static readonly Dictionary<IntPtr,IntPtr> Markers=new Dictionary<IntPtr,IntPtr>();public static bool FailMarker;
 static bool SetProp(IntPtr h,string name,IntPtr value){if(FailMarker)return false;Markers[h]=value;return true;}
 static IntPtr GetProp(IntPtr h,string name){IntPtr value;return Markers.TryGetValue(h,out value)?value:IntPtr.Zero;}
 static IntPtr RemoveProp(IntPtr h,string name){IntPtr value=GetProp(h,name);Markers.Remove(h);return value;}
 public static readonly Dictionary<IntPtr,bool> Visible=new Dictionary<IntPtr,bool>();
 delegate bool EnumWindowCallback(IntPtr window,IntPtr parameter);
 static bool EnumWindows(EnumWindowCallback callback,IntPtr parameter){foreach(IntPtr window in Classes.Keys)if(!callback(window,parameter))return false;return true;}
 static bool IsChild(IntPtr parent,IntPtr child){IntPtr value;return Parents.TryGetValue(child,out value)&&value==parent;}
 public static readonly Dictionary<IntPtr,long> StyleValues=new Dictionary<IntPtr,long>();
 static long GetStyle(IntPtr window){long value;return StyleValues.TryGetValue(window,out value)?value:0;}
 static IntPtr GetWindowLongPtr64(IntPtr window,int index){return new IntPtr(GetStyle(window));}
 static int GetWindowLong32(IntPtr window,int index){return (int)GetStyle(window);}
 static IntPtr SetWindowLongPtr64(IntPtr window,int index,IntPtr value){StyleValues[window]=value.ToInt64();return IntPtr.Zero;}
 static int SetWindowLong32(IntPtr window,int index,int value){StyleValues[window]=value;return 0;}
 static bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags){return true;}
 public static readonly Dictionary<IntPtr,uint> Pids=new Dictionary<IntPtr,uint>();public static readonly Dictionary<IntPtr,IntPtr> Roots=new Dictionary<IntPtr,IntPtr>(),Owners=new Dictionary<IntPtr,IntPtr>(),Parents=new Dictionary<IntPtr,IntPtr>();public static readonly Dictionary<IntPtr,string> Classes=new Dictionary<IntPtr,string>();public static readonly List<string> Calls=new List<string>();
 static IntPtr GetAncestor(IntPtr h,uint flag){IntPtr v;return (flag==2?Roots:Owners).TryGetValue(h,out v)?v:IntPtr.Zero;}
 static uint GetWindowThreadProcessId(IntPtr h,out uint pid){Pids.TryGetValue(h,out pid);return 1;}
 static bool IsWindow(IntPtr h){return Pids.ContainsKey(h);}
 static int GetClassName(IntPtr h,StringBuilder name,int length){string v;if(Classes.TryGetValue(h,out v))name.Append(v);return name.Length;}
 static bool ShowWindowAsync(IntPtr h,int command){Visible[h]=command!=0;if(h==_residentCoreWindow&&h!=_residentWindow)CoreCalls.Add("show:"+h+":"+command);else Calls.Add("show:"+h+":"+command);return true;}
 static void SetResidentTaskbarVisible(IntPtr h,bool visible){Calls.Add("tab:"+h+":"+visible);}
 $hostMethod
 $hideMethod
 $restoreMethod
 $selectMethod
 $styleMethod
 $trackedMethod
 $cachedHostMethod
 $hidePairMethod
 $eventMethod
 $retryMethod
 public static void Set(bool resident,long handle,int pid){SetMainWindowResident(resident,handle,pid);}
 public static void Reset(){_residentShellRetry?.Dispose();_residentShellGeneration++;ResidentShellStyles.Clear();_residentStyleSerial=0;_residentEventQueued=0;EventWorkers.Clear();Markers.Clear();FailMarker=false;Visible.Clear();CoreCalls.Clear();CoreStyles.Clear();_residentWindow=_residentCoreWindow=IntPtr.Zero;_residentOwnerPid=_residentHostPid=0;_trayExitRequested=0;Calls.Clear();Styles.Clear();StyleValues.Clear();Pids.Clear();Roots.Clear();Owners.Clear();Parents.Clear();Classes.Clear();}
 public static void TrayExit(){_trayExitRequested=1;}
}
class ShellProbe {
 static uint _residentHostPid=200;
 static string GetPackageFamilyName(){return "test.package";}
 static class ResidentShellViewController {
  public static IntPtr GetHostWindow(IntPtr core,uint owner,string appId){return IntPtr.Zero;}
  public static readonly List<string> Calls=new List<string>();
  public static bool SetVisible(IntPtr core,uint owner,IntPtr host,uint hostOwner,string appId,bool visible){Calls.Add(core+":"+host+":"+visible);return true;}
 }
 interface ITaskbarList {void HrInit();void AddTab(IntPtr window);void DeleteTab(IntPtr window);}
 interface ITaskbarList3 {void UnregisterTab(IntPtr window);}
 public class FakeTaskbar:ITaskbarList,ITaskbarList3 {
  public readonly List<string> Calls=new List<string>();public readonly HashSet<IntPtr> FailedDeletes=new HashSet<IntPtr>();
  public readonly List<IntPtr> Unregistered=new List<IntPtr>();public bool FailUnregister;
  public bool FailInit,FailAdd,FailRelease;public int Releases;
  public void HrInit(){Calls.Add("init");if(FailInit)throw new Exception("Explorer unavailable");}
  public void AddTab(IntPtr window){Calls.Add("add:"+window);if(FailAdd)throw new Exception("Explorer unavailable");}
  public void DeleteTab(IntPtr window){Calls.Add("delete:"+window);if(FailedDeletes.Contains(window))throw new Exception("Tab unavailable");}
  public void UnregisterTab(IntPtr window){Unregistered.Add(window);if(FailUnregister)throw new Exception("Thumbnail unavailable");}
 }
 public static FakeTaskbar Taskbar;
 static IntPtr _residentCoreWindow;static uint _residentOwnerPid;
 static uint GetWindowThreadProcessId(IntPtr h,out uint pid){Probe.Pids.TryGetValue(h,out pid);return 1;}
 static bool IsWindow(IntPtr h){return Probe.Pids.ContainsKey(h);}
 static void Release(ITaskbarList value){Taskbar.Releases++;if(Taskbar.FailRelease)throw new Exception("Explorer unavailable");}
 $shellProbeMethod
 public static void Reset(long core,int pid){Taskbar=new FakeTaskbar();_residentCoreWindow=new IntPtr(core);_residentOwnerPid=(uint)pid;ResidentShellViewController.Calls.Clear();}
 public static void Set(long host,bool visible){SetResidentTaskbarVisible(new IntPtr(host),visible);}
 public static int ShellViewCalls {get{return ResidentShellViewController.Calls.Count;}}
}
class Program {
 static int checks;static void Check(bool v,string message){checks++;if(!v)throw new Exception(message);}
 static void Arrange(){Probe.Reset();Probe.Pids[(IntPtr)10]=100;Probe.Pids[(IntPtr)20]=200;Probe.Roots[(IntPtr)10]=(IntPtr)20;}
 static int Main(){try{
 Arrange();Probe.Set(true,10,100);Check(string.Join(",",Probe.Calls)=="show:20:0,tab:20:False","Hide actual UWP frame and remove its taskbar preview");Probe.Set(false,0,100);Check(string.Join(",",Probe.Calls)=="show:20:0,tab:20:False,show:20:9,tab:20:True","Restore exact frame and shell tab together");int count=Probe.Calls.Count;Probe.Set(false,0,100);Check(Probe.Calls.Count==count,"Restore is idempotent");
 Check(string.Join(",",Probe.Styles)=="20:True,20:False","Taskbar-excluding shell style must be restored on reopen");
 Arrange();Probe.Set(true,10,999);Check(Probe.Calls.Count==0,"An untrusted owner PID cannot hide another app");Probe.Set(true,0,100);Check(Probe.Calls.Count==0,"Null window cannot hide anything");
 Arrange();Probe.Set(true,10,100);Probe.Pids[(IntPtr)10]=101;Probe.Set(false,0,100);Check(Probe.Calls.Count==2,"Reused HWND cannot restore another app");
 Arrange();Probe.Set(true,10,100);Probe.Roots[(IntPtr)10]=(IntPtr)30;Probe.Set(false,0,100);Check(Probe.Calls.Count==2,"Reparented core cannot restore an unrelated frame");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Owners[(IntPtr)10]=(IntPtr)20;Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Set(true,10,100);Check(Probe.Calls[0]=="show:20:0","Owned UWP frame takes precedence over invisible CoreWindow");Probe.Set(false,0,100);Check(Probe.Calls[2]=="show:20:9","Owned frame can reopen");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Owners[(IntPtr)10]=(IntPtr)20;Probe.Classes[(IntPtr)20]="OtherApp";Probe.Set(true,10,100);Check(Probe.Calls[0]=="show:10:0","Non-UWP owners are not hidden");
 Arrange();Probe.TrayExit();Probe.Set(true,10,100);Check(Probe.Calls.Count==0,"Explicit tray exit cannot be resurrected");
 Arrange();Probe.Set(true,10,100);FakeTimer retry=FakeTimer.Latest;
 Check(retry.DueTime==120&&retry.Period==180,"Shell cleanup must use bounded deferred retries");
 for(int i=0;i<5;i++)retry.Fire();
 Check(Probe.Calls.Count==12&&retry.Disposals==1,"Five retries must remove a late shell tab and then stop");
 Arrange();Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Set(false,0,100);count=Probe.Calls.Count;retry.Fire();
 Check(Probe.Calls.Count==count,"A queued retry hid the reopened window");
 Probe.Set(true,10,100);FakeTimer newer=FakeTimer.Latest;int disposals=newer.Disposals;count=Probe.Calls.Count;retry.Fire();
 Check(Probe.Calls.Count==count&&newer.Disposals==disposals,"An old generation disposed or acted on the new close request");
 Arrange();Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Pids[(IntPtr)10]=101;count=Probe.Calls.Count;retry.Fire();
 Check(Probe.Calls.Count==count&&retry.Disposals>0,"A retry affected a reused CoreWindow PID");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Set(true,10,100);retry=FakeTimer.Latest;
 Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Parents[(IntPtr)10]=(IntPtr)20;retry.Fire();
 Check(string.Join(",",Probe.Calls)=="show:10:0,tab:10:False,show:20:0,tab:20:False","A late ApplicationFrameWindow retained the transparent shell preview");
 Check(string.Join(",",Probe.Styles)=="10:True,20:True"&&(Probe.StyleValues[(IntPtr)10]&0x80)!=0,"Late hosting must keep the exact CoreWindow excluded until reopen");
 Probe.Set(false,0,100);Check(Probe.Calls[4]=="show:20:9"&&Probe.Styles[2]=="20:False","A late hosted window could not reopen with its original shell style");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Roots[(IntPtr)10]=(IntPtr)20;Probe.Classes[(IntPtr)20]="OtherApp";count=Probe.Calls.Count;retry.Fire();
 Check(Probe.Calls.Count==count&&retry.Disposals>0,"A retry transferred to a non-UWP window");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Roots[(IntPtr)10]=(IntPtr)20;Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";count=Probe.Calls.Count;retry.Fire();
 Check(Probe.Calls.Count==count&&retry.Disposals>0,"A retry trusted a frame without the exact child HWND");
 Arrange();Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.StyleValues[(IntPtr)10]=0x40000;Probe.StyleValues[(IntPtr)20]=0x200;Probe.Set(true,10,100);retry=FakeTimer.Latest;for(int i=0;i<5;i++)retry.Fire();
 Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Parents[(IntPtr)10]=(IntPtr)20;Probe.Set(true,10,100);
 Check(Probe.Calls[Probe.Calls.Count-2]=="show:20:0","Periodic resident reconciliation did not hide a frame created after initial retries");
 Check(Probe.StyleValues[(IntPtr)10]==0x80,"Periodic host transfer exposed the detached core before reopen");
 Probe.Set(false,0,100);Check(Probe.StyleValues[(IntPtr)20]==0x200&&Probe.StyleValues[(IntPtr)10]==0x40000&&Probe.Calls[Probe.Calls.Count-2]=="show:20:9","Reopen after periodic host transfer lost either window's own style");
 Arrange();Probe.StyleValues[(IntPtr)20]=0x40000;Probe.Set(true,10,100);Probe.Pids.Remove((IntPtr)20);Probe.Pids[(IntPtr)30]=300;Probe.Roots[(IntPtr)10]=(IntPtr)30;Probe.Parents[(IntPtr)10]=(IntPtr)30;Probe.Classes[(IntPtr)30]="ApplicationFrameWindow";Probe.StyleValues[(IntPtr)30]=0x200;Probe.Set(true,10,100);Probe.Set(false,0,100);
 Check(Probe.StyleValues[(IntPtr)30]==0x200,"A destroyed old frame leaked its cached shell style into the new frame");
 Arrange();Probe.Set(true,10,100);Probe.Pids[(IntPtr)20]=999;Probe.StyleValues[(IntPtr)20]=0x1234;Probe.Pids[(IntPtr)30]=300;Probe.Roots[(IntPtr)10]=(IntPtr)30;Probe.Parents[(IntPtr)10]=(IntPtr)30;Probe.Classes[(IntPtr)30]="ApplicationFrameWindow";Probe.Set(true,10,100);
 Check(Probe.StyleValues[(IntPtr)20]==0x1234,"Host transfer restored style on a reused HWND owned by another process");
 Arrange();Probe.Set(true,10,100);Probe.Pids[(IntPtr)20]=999;count=Probe.Calls.Count;Probe.Set(false,0,100);Check(Probe.Calls.Count==count,"Reopen restored a frame HWND whose owner PID changed");
 Arrange();Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Pids[(IntPtr)20]=999;count=Probe.Calls.Count;retry.Fire();Check(Probe.Calls.Count==count&&retry.Disposals>0,"A retry hid a frame HWND whose owner PID changed");
 Arrange();Probe.Set(true,10,100);Probe.Roots[(IntPtr)10]=(IntPtr)30;Probe.Pids[(IntPtr)30]=300;Probe.Classes[(IntPtr)30]="OtherApp";count=Probe.Calls.Count;Probe.Set(true,10,100);Check(Probe.Calls.Count==count,"Periodic reconciliation transferred to a non-UWP frame");
 Probe.Classes[(IntPtr)30]="ApplicationFrameWindow";Probe.Set(true,10,100);Check(Probe.Calls.Count==count,"Periodic reconciliation trusted a frame without the exact child HWND");
 // Reproduce the installed failure: the shell first hosts the CoreWindow,
 // then detaches and re-shows it after its ApplicationFrameWindow is hidden.
 Arrange();Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.StyleValues[(IntPtr)10]=0x200000;Probe.StyleValues[(IntPtr)20]=0x40000;Probe.Set(true,10,100);
 Check(!Probe.Visible[(IntPtr)10]&&!Probe.Visible[(IntPtr)20],"Resident close left WS_VISIBLE on the hosted content window");
 Check(Probe.CoreCalls.Contains("show:10:0")&&Probe.StyleValues[(IntPtr)10]==0x200080&&Probe.StyleValues[(IntPtr)20]==0x80,"Core and frame need independent taskbar styles and hide calls");
 retry=FakeTimer.Latest;Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Visible[(IntPtr)10]=true;Probe.StyleValues[(IntPtr)10]=0x240000;retry.Fire();
 Check(!Probe.Visible[(IntPtr)10]&&!Probe.Visible[(IntPtr)20],"Detached content remained a visible top-level taskbar window after a deferred retry");
 Check(Probe.Calls[Probe.Calls.Count-2]=="show:20:0"&&Probe.StyleValues[(IntPtr)10]==0x200080,"A transient detach abandoned the authenticated frame or failed to reapply core exclusion");
 Probe.StyleValues[(IntPtr)10]|=0x10000;Probe.Set(false,0,100);
 Check(Probe.Visible[(IntPtr)10]&&Probe.Visible[(IntPtr)20]&&Probe.StyleValues[(IntPtr)10]==0x210000&&Probe.StyleValues[(IntPtr)20]==0x40000,"Detached reopen must restore both taskbar masks and preserve unrelated shell style changes");
 Check(Probe.Markers.Count==0,"Reopen leaked resident identity properties");
 Arrange();Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Set(true,10,100);retry=FakeTimer.Latest;for(int i=0;i<5;i++)retry.Fire();
 Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Visible[(IntPtr)10]=true;Probe.StyleValues[(IntPtr)10]=0x40000;Probe.Set(true,10,100);
 Check(!Probe.Visible[(IntPtr)10]&&Probe.Calls[Probe.Calls.Count-2]=="show:20:0","A detach after the short retries escaped periodic reconciliation");
 Probe.Set(false,0,100);Check(Probe.Calls[Probe.Calls.Count-2]=="show:20:9"&&Probe.CoreCalls.Contains("show:10:5"),"Tray reopen could not restore a detached resident pair");
 Arrange();Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Pids.Remove((IntPtr)20);Probe.Markers.Remove((IntPtr)20);Probe.Visible[(IntPtr)10]=true;retry.Fire();
 Check(!Probe.Visible[(IntPtr)10]&&Probe.Calls[Probe.Calls.Count-2]=="show:10:0","Destroyed frame prevented hiding the still-owned detached core");
 Probe.Set(false,0,100);Check(Probe.Calls[Probe.Calls.Count-2]=="show:10:9","Core-only fallback could not reopen");
 Arrange();Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Set(true,10,100);retry=FakeTimer.Latest;Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Markers.Remove((IntPtr)20);Probe.StyleValues[(IntPtr)20]=0x1234;Probe.Visible[(IntPtr)20]=true;count=Probe.Calls.Count;retry.Fire();
 Check(Probe.StyleValues[(IntPtr)20]==0x1234&&Probe.Visible[(IntPtr)20]&&!Probe.Calls.GetRange(count,Probe.Calls.Count-count).Exists(x=>x.StartsWith("show:20:")),"Same-PID ApplicationFrameHost HWND reuse affected another app's frame");
 Probe.Set(false,0,100);Check(Probe.StyleValues[(IntPtr)20]==0x1234,"Reopen restored taskbar bits on a recycled frame in the same host process");
 Arrange();Probe.FailMarker=true;Probe.StyleValues[(IntPtr)10]=0x40000;Probe.Set(true,10,100);Check(!Probe.Visible[(IntPtr)10]&&!Probe.Visible[(IntPtr)20]&&Probe.StyleValues[(IntPtr)10]==0x40000,"Marker failure changed unrestorable styles or skipped native hide");
 Probe.Set(false,0,100);Check(Probe.Calls[Probe.Calls.Count-2]=="show:20:9","Marker failure blocked reopening a physically verified frame");
 foreach(uint eventType in new uint[]{0x8002,0x800F,0x8018}){
  Arrange();Probe.Classes[(IntPtr)20]="ApplicationFrameWindow";Probe.Set(true,10,100);Probe.Roots[(IntPtr)10]=(IntPtr)10;Probe.Visible[(IntPtr)10]=true;
  Probe.Event(10,eventType,0,0);Check(Probe.EventWorkers.Count==1,"Shell exposure event did not schedule immediate resident cleanup");Probe.DrainEvents();
  Check(!Probe.Visible[(IntPtr)10]&&!Probe.Visible[(IntPtr)20],"SHOW/PARENTCHANGE/UNCLOAKED left the detached core waiting for the health poll");
 }
 Arrange();Probe.Set(true,10,100);Probe.Event(999,0x8002,0,0);Probe.Event(10,0x8003,0,0);Probe.Event(10,0x8002,-4,0);Probe.Event(10,0x8002,0,1);
 Check(Probe.EventWorkers.Count==0,"Unrelated windows, child controls or own HIDE events entered resident cleanup");
 Probe.Event(10,0x8002,0,0);Probe.Event(20,0x800F,0,0);Check(Probe.EventWorkers.Count==1,"A shell event burst created duplicate cleanup workers");
 Probe.Set(false,0,100);count=Probe.Calls.Count;Probe.DrainEvents();Check(Probe.Calls.Count==count&&Probe.Visible[(IntPtr)10]&&Probe.Visible[(IntPtr)20],"A queued shell event hid the explicitly reopened app");
 Probe.Set(true,10,100);Probe.Event(10,0x8002,0,0);Check(Probe.EventWorkers.Count==1,"Event queue did not recover after a stale generation");Probe.TrayExit();count=Probe.Calls.Count;Probe.DrainEvents();Check(Probe.Calls.Count==count,"Queued shell cleanup ran after an explicit tray exit");
 Arrange();ShellProbe.Reset(10,100);ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20,delete:10"&&ShellProbe.Taskbar.Releases==1,"Both frame and core shell entries must be removed and COM released");
 Check(string.Join(",",ShellProbe.Taskbar.Unregistered)=="20,10","Hidden UWP frame and core thumbnail registrations must both be removed");
 ShellProbe.Reset(10,100);ShellProbe.Taskbar.FailUnregister=true;ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20,delete:10"&&ShellProbe.Taskbar.Releases==1,"A stale registered thumbnail must not prevent removing either taskbar entry");
 ShellProbe.Reset(10,100);ShellProbe.Taskbar.FailedDeletes.Add((IntPtr)20);ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20,delete:10"&&ShellProbe.Taskbar.Releases==1,"A missing frame tab prevented deleting the core tab");
 ShellProbe.Reset(10,999);ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20","Taskbar cleanup touched a core window owned by another process");
 ShellProbe.Reset(20,200);ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20","A single frame/core handle was deleted twice");
 ShellProbe.Reset(99,100);ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,delete:20","Taskbar cleanup attempted a destroyed core handle");
 ShellProbe.Reset(10,100);ShellProbe.Taskbar.FailedDeletes.Add((IntPtr)10);ShellProbe.Set(20,false);Check(ShellProbe.Taskbar.Releases==1,"Core shell deletion failure leaked COM or interrupted native hide");
 ShellProbe.Reset(10,100);ShellProbe.Taskbar.FailInit=true;ShellProbe.Set(20,false);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init"&&ShellProbe.Taskbar.Releases==1,"Explorer restart must preserve COM cleanup without attempting tab operations");
 Check(ShellProbe.ShellViewCalls==1,"A failed ITaskbarList initialization skipped immersive Shell view cleanup");
 ShellProbe.Reset(10,100);ShellProbe.Taskbar.FailAdd=true;ShellProbe.Taskbar.FailRelease=true;ShellProbe.Set(20,true);Check(string.Join(",",ShellProbe.Taskbar.Calls)=="init,add:20"&&ShellProbe.Taskbar.Releases==1,"Explorer errors must not break resident reopen");
 Console.WriteLine("PASS: "+checks+" exact production frame/PID/reopen/shell-routing assertions; real Explorer taskbar acceptance remains manual");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vs=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-resident-shell-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$path=Join-Path $work 'resident.cs';$exe=Join-Path $work 'resident.exe'
[IO.File]::WriteAllText($path,$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $path
if($LASTEXITCODE){throw 'Resident shell harness compilation failed'}
& $exe
if($LASTEXITCODE){throw 'Resident shell harness failed'}
if($VerifyMutations){
 foreach($mutation in @(
  @('detached-core-visible','if (coreWindow != host) ShowWindowAsync(coreWindow, 0);',''),
  @('detached-host-lost','root == coreWindow && coreWindow == _residentCoreWindow','false && root == coreWindow && coreWindow == _residentCoreWindow'),
  @('same-pid-hwnd-reuse','GetProp(window, ResidentStyleMarker) == saved.Item3','true'),
  @('shell-style-clobbered','(style & ~0x40080L) | saved.Item2','saved.Item2'),
  @('reopen-event-race','generation == _residentShellGeneration && core == _residentCoreWindow','true')
 )){
  $changed=$driver.Replace($mutation[1],$mutation[2]);if($changed -ceq $driver){throw "Missing resident mutation anchor: $($mutation[0])"}
  $variantSource=Join-Path $work ($mutation[0]+'.cs');$variantExe=Join-Path $work ($mutation[0]+'.exe')
  [IO.File]::WriteAllText($variantSource,$changed,[Text.UTF8Encoding]::new($false))
  & $csc /nologo /target:exe "/out:$variantExe" $variantSource
  if($LASTEXITCODE){throw "Resident mutation did not compile: $($mutation[0])"}
  $ErrorActionPreference='Continue'
  $variantOutput=& $variantExe 2>&1
  $variantExit=$LASTEXITCODE
  $ErrorActionPreference='Stop'
  if($variantExit -eq 0){throw "Resident mutation escaped: $($mutation[0])"}
  Write-Output "PASS: caught resident mutation $($mutation[0])"
 }
}
