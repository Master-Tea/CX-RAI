using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CXRAIHelper;
class SelectionClipboardHarness {
 static int checks;
 static void Check(bool value,string message){Interlocked.Increment(ref checks);if(!value)throw new Exception(message);}
 static DateTime Now=new DateTime(2026,10,12,1,0,0,DateTimeKind.Utc);
 static IntPtr A=(IntPtr)100,B=(IntPtr)200;
 static void PolicyCases(){
  var p=new SelectionClipboardPolicy();
  Check(p.TryRead(A,7,1,Now)==null,"unarmed clipboard is ignored");
  var t=p.Begin(A,7,10,30,40,Now);
  Check(p.TryRead(A,7,10,Now)==null,"old clipboard is ignored");
  Check(p.TryRead(A,7,0,Now)==null,"unavailable clipboard is ignored");
  Check(p.TryRead(B,7,11,Now)==null,"another foreground cannot supply text");
  Check(p.TryRead(A,8,11,Now)==null,"another clipboard owner cannot supply text");
  Check(p.TryRead(A,0,11,Now)==null,"ownerless clipboard is ignored");
  var read=p.TryRead(A,7,11,Now);
  Check(read!=null&&read.X==30&&read.Y==40,"explicit copy retains selection location");
  Check(p.TryRead(A,7,11,Now)==null,"duplicate copy event is ignored");
  Check(!p.CanPublish(read,A,12,Now),"newer user copy invalidates an older read");
  Check(!p.CanPublish(read,B,11,Now),"focus change invalidates read");
  var newer=p.TryRead(A,7,12,Now);
  Check(newer!=null,"latest copy can be retried");
  Check(p.Complete(newer,A,12,Now),"explicit copy publishes once");
  Check(!p.Complete(newer,A,12,Now),"repeat completion is ignored");
  Check(!p.CanPublish(t,A,12,Now),"UIA result cannot follow copy result");
  t=p.Begin(A,7,20,1,2,Now);
  Check(p.TryRead(A,7,21,Now.AddSeconds(16))==null,"expired selection ignores clipboard");
  Check(!p.IsCurrent(t,A,Now.AddSeconds(16)),"expired UIA result is ignored");
  var read2=p.TryRead(A,7,21,Now.AddSeconds(1));
  p.Cancel();
  Check(!p.CanPublish(read2,A,21,Now.AddSeconds(2)),"cancel invalidates read");
  Check(!p.IsCurrent(t,A,Now),"cancel invalidates UIA result");
  for(int i=0;i<400;i++){
   var old=p.Begin(A,7,(uint)(i+50),1,2,Now);
   var oldCopy=p.TryRead(A,7,(uint)(i+51),Now);
   var current=p.Begin(A,7,(uint)(i+60),3,4,Now);
   Parallel.Invoke(()=>Check(!p.Complete(old,A,100,Now),"late UIA cannot finish newer selection"),
     ()=>Check(!p.Complete(oldCopy,A,(uint)(i+51),Now),"late clipboard cannot finish newer selection"));
   Check(p.IsCurrent(current,A,Now),"new selection survives late callbacks");
   Check(p.Complete(current,A,(uint)(i+61),Now),"new selection remains functional");
  }
  t=p.Begin(A,7,uint.MaxValue,1,1,Now);
  Check(p.TryRead(A,7,1,Now)!=null,"clipboard sequence wrap is handled by identity");
 }
 static void SignalCases(){
  string dir=Path.Combine(Path.GetTempPath(),"cx-selection-ipc-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(dir);
  try{
   using(var signal=new SelectionIpcSignal(dir,"*.json")){
    var sw=Stopwatch.StartNew();
    // Use a longer budget across Windows timer ticks; native UI thresholds are unchanged.
    Check(!signal.Wait(250),"idle watcher does not spin");
    Check(sw.ElapsedMilliseconds>=200,"timeout respects waiting budget");
    for(int i=0;i<20;i++){
     string file=Path.Combine(dir,i+".json");
     File.WriteAllText(file,"ready");
     Check(signal.Wait(2000),"new response wakes watcher without fixed polling sleep");
     Check(File.ReadAllText(file)=="ready","wake corresponds to readable payload");
    }
   }
  }finally{if(!Path.GetFullPath(dir).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))throw new Exception("temp path escaped");Directory.Delete(dir,true);}
 }
 static int Main(){try{PolicyCases();SignalCases();Console.WriteLine("PASS: "+checks+" selection clipboard and IPC assertions");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
