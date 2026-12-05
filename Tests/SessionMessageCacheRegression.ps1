$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$begin = $source.IndexOf('    public class ChatAttachment')
$end = $source.IndexOf('    public class UserConfig', $begin)
if ($begin -lt 0 -or $end -le $begin) { throw 'Production message model extraction failed' }
$models = $source.Substring($begin, $end - $begin)
$driver = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;
class Program {
 static int assertions;
 static string root;
 const string Scope="https://rai.example|account@example.invalid";
 static void Check(bool ok,string message){ assertions++; if(!ok)throw new Exception(message); }
 static SessionMessageCache Cache(string name,Func<string,string,Task> replace=null) {
  return new SessionMessageCache(Path.Combine(root,name),replace??((from,to)=>{File.Replace(from,to,null);return Task.CompletedTask;}));
 }
 static List<ChatMessage> Messages(string value){return new List<ChatMessage>{new ChatMessage{Id="u1",Role="user",Content=value},new ChatMessage{Id="a1",Role="assistant",Content="answer"}};}
 static long Field(SessionMessageCache cache,string name){return (long)typeof(SessionMessageCache).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(cache);}
 static async Task Save(SessionMessageCache cache,string scope,string id,string value,bool memory=true) {
  SessionMessageCache.Version accepted;List<ChatMessage> snapshot;
  Check(cache.TryStore(cache.Capture(scope,id),Messages(value),memory,out accepted,out snapshot),"Save rejected");await cache.PersistAsync(accepted,snapshot);Check(cache.LastPersistenceFailure==null,"Persistence failed: "+cache.LastPersistenceFailure);
 }
 static async Task Run(){
  var cache=Cache("bounded");
  for(int i=0;i<55;i++)await Save(cache,Scope,"session-"+i,"body-"+i);
  List<ChatMessage> body;
  Check(!cache.TryGetMemory(Scope,"session-44",out body),"Memory retained more than ten conversations");
  for(int i=45;i<55;i++)Check(cache.TryGetMemory(Scope,"session-"+i,out body)&&body[0].Content=="body-"+i,"Recent memory missing");
  string folder=Path.Combine(root,"bounded",SessionMessageCache.Hash(Scope));
  Check(Directory.GetFiles(folder,"*.json").Length==50,"Disk conversation bound is not fifty");
  var cold=Cache("bounded");body=await cold.LoadAsync(cold.Capture(Scope,"session-54"));
  Check(body!=null&&body[0].Content=="body-54","Cold snapshot did not restore");
  await cache.RetainRecentAsync(Scope,new[]{"session-54","session-53"});
  Check(Directory.GetFiles(folder,"*.json").Length==2,"Recent retention did not remove obsolete snapshots");

  var metadata=Messages("stable");metadata[0].RequestContext="context";metadata[0].ResearchProgress=new ResearchProgressRecord{Summary="summary",Steps=new[]{new ResearchProgressStep{Key="k",Content="draft"}}};
  metadata[1].ReasoningContent="reason";metadata[1].ProcessTrace=JObject.Parse("{\"flowSegments\":[{\"text\":\"step\"}]}");
  metadata[0].IsInterrupted=true;
  metadata[1].Attachments=new List<ChatAttachment>{new ChatAttachment{FileId="id",Size=42,LocalPath="device-only-path",LocalFile=new Windows.Storage.StorageFile()}};
  metadata[1].ToolCalls=new List<ChatToolCall>{new ChatToolCall{Id="call",Name="tool",Arguments="{}"}};
  metadata[1].ClientMessageId="client-stable";metadata[1].SyncHash="cloud-revision";metadata[1].Model="custom:fixture";
  var clone=SessionMessageCache.CloneMessages(metadata);
  Check(SessionMessageCache.AreEquivalent(metadata,clone),"Equivalent detached snapshots changed");
  Check(clone[1].ClientMessageId=="client-stable"&&clone[1].SyncHash=="cloud-revision"&&clone[1].Model=="custom:fixture","Cloud synchronization identity lost during cache clone");
  var syncCache=Cache("custom-sync-metadata");SessionMessageCache.Version syncVersion;List<ChatMessage> syncSnapshot;
  Check(syncCache.TryStore(syncCache.Capture(Scope,"custom"),metadata,true,out syncVersion,out syncSnapshot),"Custom synchronization snapshot rejected");
  await syncCache.PersistAsync(syncVersion,syncSnapshot);
  var syncReader=Cache("custom-sync-metadata");var restoredSync=await syncReader.LoadAsync(syncReader.Capture(Scope,"custom"));
  Check(restoredSync[1].ClientMessageId=="client-stable"&&restoredSync[1].SyncHash=="cloud-revision"&&restoredSync[1].Model=="custom:fixture","Cold restore lost cloud revision or message identity");
  Check(clone[0].IsInterrupted&&clone[1].Attachments[0].LocalPath=="device-only-path","Interruption/local path lost in actual cache clone");
  clone[0].Content="mutated";clone[0].ResearchProgress.Steps[0].Content="mutated";clone[1].ProcessTrace["extra"]=true;clone[1].Attachments[0].Size=99;
  Check(metadata[0].Content=="stable"&&metadata[0].ResearchProgress.Steps[0].Content=="draft"&&metadata[1].ProcessTrace["extra"]==null&&metadata[1].Attachments[0].Size==42,"Snapshot mutation escaped isolation");
  Check(!SessionMessageCache.AreEquivalent(metadata,clone),"Metadata/content difference ignored");
  foreach(var mutate in new Action<List<ChatMessage>>[]{x=>x[0].RequestContext="changed",x=>x[0].IsInterrupted=false,x=>x[1].Attachments[0].LocalPath="changed-path",x=>x[1].ReasoningContent="changed",x=>x[1].ProcessTrace["extra"]=true,x=>x[1].ToolCalls[0].Arguments="[]",x=>x[1].Attachments[0].FileId="changed",x=>x[0].ResearchProgress.Summary="changed",x=>x[1].ClientMessageId="changed",x=>x[1].SyncHash="changed",x=>x[1].Model="custom:changed"}){
   clone=SessionMessageCache.CloneMessages(metadata);mutate(clone);Check(!SessionMessageCache.AreEquivalent(metadata,clone),"Refresh comparison omitted changed metadata");
  }

  var ordered=Cache("ordered");var stale=ordered.Capture(Scope,"same");await Save(ordered,Scope,"same","new");
  SessionMessageCache.Version acceptedVersion;List<ChatMessage> acceptedSnapshot;
  Check(!ordered.TryStore(stale,Messages("old"),true,out acceptedVersion,out acceptedSnapshot),"Late network refresh replaced a local save");
  Check(ordered.TryGetMemory(Scope,"same",out body)&&body[0].Content=="new","Late refresh changed memory");
  var oldScope=ordered.Capture(Scope,"same");string other="https://different.example|account@example.invalid";await Save(ordered,other,"same","other");
  Check(!ordered.TryStore(oldScope,Messages("leak"),true,out acceptedVersion,out acceptedSnapshot),"Account/server switch admitted an old capture");
  Check(!ordered.TryGetMemory(Scope,"same",out body),"Old account memory leaked across activation");
  body=await ordered.LoadAsync(ordered.Capture(Scope,"same"));Check(body[0].Content=="new","Account/server disk isolation failed");
  ordered.RevokeMemory(Scope);Check(!ordered.TryStore(oldScope,Messages("leak"),true,out acceptedVersion,out acceptedSnapshot),"Revocation admitted an old request");

  var entered=new ManualResetEventSlim();var release=new TaskCompletionSource<bool>();bool block=false;
  var delayed=Cache("clear",async(from,to)=>{if(block){entered.Set();await release.Task.ConfigureAwait(false);}File.Replace(from,to,null);});
  await Save(delayed,Scope,"one","initial");block=true;
  Check(delayed.TryStore(delayed.Capture(Scope,"one"),Messages("delayed"),true,out acceptedVersion,out acceptedSnapshot),"Delayed write rejected");
  var writing=delayed.PersistAsync(acceptedVersion,acceptedSnapshot);Check(entered.Wait(3000),"Delayed writer never entered");
  var timer=Stopwatch.StartNew();Check(delayed.TryGetMemory(Scope,"one",out body)&&body[0].Content=="delayed","Warm read waited on persistence");
  Check(timer.ElapsedMilliseconds<150,"Warm conversation read blocks on IO");
  var clearing=delayed.ClearAsync(Scope);Check(!delayed.TryGetMemory(Scope,"one",out body),"Clear did not revoke memory immediately");
  Check(await delayed.LoadAsync(delayed.Capture(Scope,"one"))==null,"Clear reloaded a pre-clear disk snapshot");
  Check(!delayed.TryStore(acceptedVersion,Messages("revive"),true,out acceptedVersion,out acceptedSnapshot),"Clear allowed stale request to revive data");
  release.SetResult(true);await writing;await clearing;block=false;
  var clean=Cache("clear");Check(await clean.LoadAsync(clean.Capture(Scope,"one"))==null,"Late writer revived a cleared snapshot on disk");
  await Save(delayed,Scope,"one","post-clear");Check(delayed.TryGetMemory(Scope,"one",out body)&&body[0].Content=="post-clear","Post-clear save rejected");
  var single=delayed.Capture(Scope,"one");await delayed.ClearAsync(Scope,"one");Check(await delayed.LoadAsync(delayed.Capture(Scope,"one"))==null,"Single conversation clear restored revoked disk data");
  Check(!delayed.TryStore(single,Messages("old"),true,out acceptedVersion,out acceptedSnapshot),"Single clear allowed a delayed refresh");

  var empty=Cache("empty");Check(empty.TryStore(empty.Capture(Scope,"empty"),new List<ChatMessage>(),true,out acceptedVersion,out acceptedSnapshot),"Authoritative empty cache rejected");await empty.PersistAsync(acceptedVersion,acceptedSnapshot);
  Check(empty.TryGetMemory(Scope,"empty",out body)&&body.Count==0,"Empty memory snapshot treated as cache miss");
  var emptyCold=Cache("empty");Check((await emptyCold.LoadAsync(emptyCold.Capture(Scope,"empty"))).Count==0,"Empty cold snapshot lost");
  string badFolder=Path.Combine(root,"invalid",SessionMessageCache.Hash(Scope));Directory.CreateDirectory(badFolder);
  File.WriteAllText(Path.Combine(badFolder,SessionMessageCache.Hash("bad")+".json"),"{\"Schema\":2,\"ScopeKey\":\"other\",\"SessionId\":\"bad\",\"Messages\":[]}");
  var invalid=Cache("invalid");Check(await invalid.LoadAsync(invalid.Capture(Scope,"bad"))==null,"Foreign envelope restored");
  File.WriteAllText(Path.Combine(badFolder,SessionMessageCache.Hash("oversize")+".json"),new string('x',SessionMessageCache.MaximumPayloadBytes+1));
  Check(await invalid.LoadAsync(invalid.Capture(Scope,"oversize"))==null,"Oversized cache parsed");

  // These local synthetic performance fixtures are bounded and never use real conversation data.
  var byteBound=Cache("synthetic-byte-budget");string halfMiB=new string('b',512*1024);
  for(int i=0;i<12;i++){
   await Save(byteBound,Scope,"sized-"+i,halfMiB);
   Check(Field(byteBound,"memoryEstimateBytes")<=SessionMessageCache.MaximumMemoryEstimateBytes,"Hot snapshots exceed total estimated byte budget");
  }
  Check(!byteBound.TryGetMemory(Scope,"sized-0",out body),"Byte-pressure LRU failed");
  var current=byteBound.Capture(Scope,"sized-11");long diskCount=Directory.GetFiles(Path.Combine(root,"synthetic-byte-budget",SessionMessageCache.Hash(Scope)),"*.json").Length;
  byteBound.TrimMemory();Check(Field(byteBound,"memoryEstimateBytes")==0&&!byteBound.TryGetMemory(Scope,"sized-11",out body),"Pressure trim did not release hot snapshots");
  Check(byteBound.IsCurrent(current),"Pressure trim invalidated a conversation revision");
  Check(Directory.GetFiles(Path.Combine(root,"synthetic-byte-budget",SessionMessageCache.Hash(Scope)),"*.json").Length==diskCount,"Pressure trim deleted disk data");
  Check(await byteBound.WarmAsync(current,true)==SessionMessageCache.WarmResult.Skipped,"Oversized disk body was parsed for background warming");
  body=await byteBound.LoadAsync(current);Check(body[0].Content==halfMiB,"Foreground restore lost a larger full-fidelity disk conversation");
  Check(await byteBound.WarmAsync(current,true)==SessionMessageCache.WarmResult.Present,"Known memory hit was not reused");
  Check(await byteBound.WarmAsync(current,true,CancellationToken.None,()=>false)==SessionMessageCache.WarmResult.Skipped,"Closed warm gate ignored");
  var canceled=new CancellationTokenSource();canceled.Cancel();bool observed=false;
  try{await byteBound.WarmAsync(current,true,canceled.Token);}catch(OperationCanceledException){observed=true;}Check(observed,"Warm cache ignored cancellation");canceled.Dispose();

  var pressure=Cache("synthetic-admission-pressure");await Save(pressure,Scope,"one","prior");var pressureVersion=pressure.Capture(Scope,"one");int gateCalls=0;
  Check(!pressure.TryStore(pressureVersion,Messages("must-not-refill"),true,true,out acceptedVersion,out acceptedSnapshot,()=>{if(++gateCalls==2){pressure.TrimMemory();return false;}return true;}),"Background cache missed its locked post-clone admission gate");
  Check(gateCalls==2&&acceptedVersion==null&&acceptedSnapshot==null&&pressure.IsCurrent(pressureVersion)&&Field(pressure,"memoryEstimateBytes")==0,"Pressure admission fence advanced revision or refilled trimmed memory");
  gateCalls=0;
  Check(await pressure.WarmAsync(pressureVersion,true,CancellationToken.None,()=>{if(++gateCalls==4){pressure.TrimMemory();return false;}return true;})==SessionMessageCache.WarmResult.Skipped,"Disk warm missed its final locked admission gate");
  Check(gateCalls==4&&Field(pressure,"memoryEstimateBytes")==0&&pressure.IsCurrent(pressureVersion),"Warm admission refilled memory after pressure or changed a revision");

  var full=Cache("synthetic-large-foreground");string large=new string('f',4*1024*1024+1024);
  await Save(full,Scope,"large",large);Check(!full.TryGetMemory(Scope,"large",out body),"Oversized foreground entry bypassed hot-memory budget");
  var fullReader=Cache("synthetic-large-foreground");body=await fullReader.LoadAsync(fullReader.Capture(Scope,"large"));
  Check(body[0].Content==large,"Foreground persistence/restore truncated a valid larger conversation");
  await Save(full,Scope,"small","previous");var beforeReject=full.Capture(Scope,"small");
  Check(!full.TryStore(beforeReject,Messages(large),true,true,out acceptedVersion,out acceptedSnapshot),"Background cache cloned/admitted oversized input");
  Check(acceptedVersion==null&&acceptedSnapshot==null&&full.IsCurrent(beforeReject),"Skipped background input advanced revisions");
  Check(full.TryGetMemory(Scope,"small",out body)&&body[0].Content=="previous","Skipped background input erased an existing cache");
  Check(!full.TryStore(beforeReject,Messages("gated"),true,true,out acceptedVersion,out acceptedSnapshot,()=>false)&&full.IsCurrent(beforeReject),"Cache cloned/stored after resource gate closed");
  Check(!await full.PersistWithResultAsync(null,Messages("invalid")),"Invalid persistence capture reported durable success");

  var escaped=Cache("synthetic-escaping-limit");await Save(escaped,Scope,"one","durable-before-limit");
  Check(escaped.TryStore(escaped.Capture(Scope,"one"),Messages(new string((char)1,1500000)),true,out acceptedVersion,out acceptedSnapshot),"Synthetic escaping fixture rejected before bounded serializer");
  Check(!await escaped.PersistWithResultAsync(acceptedVersion,acceptedSnapshot),"Oversized UTF8 serialization reported per-call durable success");Check(escaped.LastPersistenceFailure!=null,"Oversized UTF8 serialization did not report best-effort failure");
  var priorDisk=Cache("synthetic-escaping-limit");body=await priorDisk.LoadAsync(priorDisk.Capture(Scope,"one"));Check(body[0].Content=="durable-before-limit","Failed serialization erased prior durable data");
  Check(Directory.GetFiles(Path.Combine(root,"synthetic-escaping-limit",SessionMessageCache.Hash(Scope)),"*.tmp").Length==0,"Bounded serialization leaked temporary files");

  var queueEntered=new ManualResetEventSlim();var queueRelease=new TaskCompletionSource<bool>();bool queueBlock=false;
  var queued=Cache("synthetic-coalesced-writes",async(from,to)=>{if(queueBlock){queueEntered.Set();await queueRelease.Task.ConfigureAwait(false);}File.Replace(from,to,null);});
  await Save(queued,Scope,"same","initial");queueBlock=true;
  Check(queued.TryStore(queued.Capture(Scope,"same"),Messages("active"),true,out acceptedVersion,out acceptedSnapshot),"Active queue fixture rejected");
  var activeVersion=acceptedVersion;var activeSnapshot=acceptedSnapshot;
  var activeWrite=queued.PersistWithResultAsync(activeVersion,activeSnapshot);Check(queueEntered.Wait(3000),"Single writer did not enter controlled persistence gate");
  Task latestWrite=null;var callers=new List<Task>();Task<bool> olderResult=null,latestResult=null;
  for(int i=0;i<80;i++){
   Check(queued.TryStore(queued.Capture(Scope,"same"),Messages("latest-"+i),true,out acceptedVersion,out acceptedSnapshot),"Coalesced revision rejected");
   var pending=queued.PersistAsync(acceptedVersion,acceptedSnapshot);if(latestWrite!=null)Check(object.ReferenceEquals(pending,latestWrite),"Same-session callers retained separate pending snapshots/completions");latestWrite=pending;callers.Add(pending);
   if(i==0)olderResult=queued.PersistWithResultAsync(acceptedVersion,acceptedSnapshot);if(i==79)latestResult=queued.PersistWithResultAsync(acceptedVersion,acceptedSnapshot);
  }
  Check(!latestWrite.IsCompleted&&callers.All(task=>!task.IsCompleted),"Coalesced save reported completion before durability");
  Check(Field(queued,"pendingEstimateBytes")<=4L*SessionMessageCache.MaximumPayloadBytes,"Pending snapshot byte budget exceeded");
  queueRelease.SetResult(true);await activeWrite;await Task.WhenAll(callers);queueBlock=false;
  Check(!await activeWrite&&!await olderResult&&await latestResult,"Shared latest-wins durability certified a superseded revision or rejected the durable latest revision");
  var queuedReader=Cache("synthetic-coalesced-writes");body=await queuedReader.LoadAsync(queuedReader.Capture(Scope,"same"));Check(body[0].Content=="latest-79","Coalesced persistence was not last-wins");
  Check(Field(queued,"pendingEstimateBytes")==0,"Writer retained drained snapshot accounting");

  var countEntered=new ManualResetEventSlim();var countRelease=new TaskCompletionSource<bool>();bool countBlock=false;
  var countQueue=Cache("synthetic-queue-count",async(from,to)=>{if(countBlock){countEntered.Set();await countRelease.Task.ConfigureAwait(false);}File.Replace(from,to,null);});
  await Save(countQueue,Scope,"declined","durable-before-queue");await Save(countQueue,Scope,"active","initial");countBlock=true;
  Check(countQueue.TryStore(countQueue.Capture(Scope,"active"),Messages("active"),true,out acceptedVersion,out acceptedSnapshot),"Count active fixture rejected");
  var countActive=countQueue.PersistAsync(acceptedVersion,acceptedSnapshot);Check(countEntered.Wait(3000),"Count-limited writer did not block");var countPending=new List<Task>();
  for(int i=0;i<10;i++){
   Check(countQueue.TryStore(countQueue.Capture(Scope,"pending-"+i),Messages("synthetic-"+i),true,out acceptedVersion,out acceptedSnapshot),"Count-pending fixture rejected");
   countPending.Add(countQueue.PersistAsync(acceptedVersion,acceptedSnapshot));
  }
  Check(countPending.All(task=>!task.IsCompleted),"Admitted queued snapshot reported premature durability");
  Check(countQueue.TryStore(countQueue.Capture(Scope,"declined"),Messages("best-effort-declined"),true,out acceptedVersion,out acceptedSnapshot),"Foreground count fixture failed admission");
  var declinedResult=countQueue.PersistWithResultAsync(acceptedVersion,acceptedSnapshot);
  Check(declinedResult.IsCompleted&&!await declinedResult&&countQueue.LastPersistenceFailure=="PendingCapacityExceeded","Eleventh pending session did not return per-call persistence failure");
  Check(((System.Collections.IDictionary)typeof(SessionMessageCache).GetField("pendingWrites",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(countQueue)).Count==10,"Pending session count ceiling exceeded");
  countRelease.SetResult(true);await countActive;await Task.WhenAll(countPending);countBlock=false;
  var countReader=Cache("synthetic-queue-count");body=await countReader.LoadAsync(countReader.Capture(Scope,"declined"));Check(body[0].Content=="durable-before-queue","Rejected queue write deleted prior durable data");
  Check(Field(countQueue,"pendingEstimateBytes")==0,"Count-limited queue did not release accounting");
  Check(countQueue.TryStore(countQueue.Capture(Scope,"recovered"),Messages("durable"),true,out acceptedVersion,out acceptedSnapshot),"Recovery fixture rejected");
  Check(await countQueue.PersistWithResultAsync(acceptedVersion,acceptedSnapshot)&&countQueue.LastPersistenceFailure=="PendingCapacityExceeded","Sticky global failure disguised a later successful save result");

  var bytesEntered=new ManualResetEventSlim();var bytesRelease=new TaskCompletionSource<bool>();bool bytesBlock=false;
  var bytesQueue=Cache("synthetic-queue-bytes",async(from,to)=>{if(bytesBlock){bytesEntered.Set();await bytesRelease.Task.ConfigureAwait(false);}File.Replace(from,to,null);});
  await Save(bytesQueue,Scope,"active","initial");bytesBlock=true;
  Check(bytesQueue.TryStore(bytesQueue.Capture(Scope,"active"),Messages("active"),true,out acceptedVersion,out acceptedSnapshot),"Bytes active fixture rejected");
  var bytesActive=bytesQueue.PersistAsync(acceptedVersion,acceptedSnapshot);Check(bytesEntered.Wait(3000),"Byte-limited writer did not block");var bytesPending=new List<Task>();string fiveMiB=new string('q',5*1024*1024);
  for(int i=0;i<3;i++){
   Check(bytesQueue.TryStore(bytesQueue.Capture(Scope,"pending-"+i),Messages(fiveMiB),false,out acceptedVersion,out acceptedSnapshot),"Large foreground pending fixture rejected");
   bytesPending.Add(bytesQueue.PersistAsync(acceptedVersion,acceptedSnapshot));
  }
  Check(bytesQueue.TryStore(bytesQueue.Capture(Scope,"declined"),Messages(fiveMiB),false,out acceptedVersion,out acceptedSnapshot),"Byte-pressure fixture rejected before persistence");
  var byteDeclined=bytesQueue.PersistWithResultAsync(acceptedVersion,acceptedSnapshot);
  Check(byteDeclined.IsCompleted&&!await byteDeclined&&bytesQueue.LastPersistenceFailure=="PendingCapacityExceeded","Estimated pending byte ceiling did not return false below count ceiling");
  Check(Field(bytesQueue,"pendingEstimateBytes")<=4L*SessionMessageCache.MaximumPayloadBytes&&bytesPending.All(task=>!task.IsCompleted),"Pending byte budget exceeded or completed before flush");
  bytesRelease.SetResult(true);await bytesActive;await Task.WhenAll(bytesPending);bytesBlock=false;
  var bytesReader=Cache("synthetic-queue-bytes");body=await bytesReader.LoadAsync(bytesReader.Capture(Scope,"pending-2"));Check(body[0].Content==fiveMiB,"Admitted larger foreground snapshot was truncated by pending byte bounds");
  Check(Field(bytesQueue,"pendingEstimateBytes")==0,"Byte-limited queue did not release accounting");

  var revokeEntered=new ManualResetEventSlim();var revokeRelease=new TaskCompletionSource<bool>();bool revokeBlock=false;
  var revokeQueue=Cache("synthetic-queue-revoke",async(from,to)=>{if(revokeBlock){revokeEntered.Set();await revokeRelease.Task.ConfigureAwait(false);}File.Replace(from,to,null);});
  await Save(revokeQueue,Scope,"active","initial");revokeBlock=true;
  Check(revokeQueue.TryStore(revokeQueue.Capture(Scope,"active"),Messages("active"),true,out acceptedVersion,out acceptedSnapshot),"Revoke active fixture rejected");
  var revokeActive=revokeQueue.PersistAsync(acceptedVersion,acceptedSnapshot);Check(revokeEntered.Wait(3000),"Revocation fixture writer did not block");
  Check(revokeQueue.TryStore(revokeQueue.Capture(Scope,"pending"),Messages("must-not-revive"),true,out acceptedVersion,out acceptedSnapshot),"Revocation pending fixture rejected");
  var revokePending=revokeQueue.PersistWithResultAsync(acceptedVersion,acceptedSnapshot);var pendingCapture=acceptedVersion;revokeQueue.RevokeMemory(Scope);
  Check(!await revokePending&&Field(revokeQueue,"pendingEstimateBytes")==0&&!revokeQueue.IsCurrent(pendingCapture),"Revocation reported durable success or retained pending references/accounting/old revision");
  revokeRelease.SetResult(true);await revokeActive;await revokePending;revokeBlock=false;
  var revokeReader=Cache("synthetic-queue-revoke");Check(await revokeReader.LoadAsync(revokeReader.Capture(Scope,"pending"))==null,"Revoked queued snapshot reached disk");

  var faulted=Cache("synthetic-result-fault",(from,to)=>{throw new IOException("Synthetic atomic replace failure");});await Save(faulted,Scope,"one","prior");
  Check(faulted.TryStore(faulted.Capture(Scope,"one"),Messages("will-fail"),true,out acceptedVersion,out acceptedSnapshot),"Fault result fixture rejected");
  Check(!await faulted.PersistWithResultAsync(acceptedVersion,acceptedSnapshot)&&faulted.LastPersistenceFailure=="IOException","Atomic replace failure reported per-call success");
  Check(faulted.TryStore(faulted.Capture(Scope,"other"),Messages("durable-other-session"),true,out acceptedVersion,out acceptedSnapshot),"Independent success fixture rejected");
  Check(await faulted.PersistWithResultAsync(acceptedVersion,acceptedSnapshot)&&faulted.LastPersistenceFailure=="IOException","Another session's global failure disguised a per-call success");
  var faultReader=Cache("synthetic-result-fault");body=await faultReader.LoadAsync(faultReader.Capture(Scope,"one"));Check(body[0].Content=="prior","Failed atomic replacement erased existing disk data");

  var many=Cache("synthetic-many-messages");var manyBody=Enumerable.Range(0,SessionMessageCache.MaximumWarmMessages+1).Select(i=>new ChatMessage{Role="user",Content="synthetic-"+i}).ToList();
  Check(many.TryStore(many.Capture(Scope,"many"),manyBody,true,out acceptedVersion,out acceptedSnapshot),"Foreground many-message fixture rejected");await many.PersistAsync(acceptedVersion,acceptedSnapshot);
  var manyReader=Cache("synthetic-many-messages");Check(await manyReader.WarmAsync(manyReader.Capture(Scope,"many"),true)!=SessionMessageCache.WarmResult.Present,"Background parser exceeded collection count budget");
  Check((await manyReader.LoadAsync(manyReader.Capture(Scope,"many"))).Count==manyBody.Count,"Background count budget leaked into foreground fidelity");
  Console.WriteLine("PASS: "+assertions+" production snapshot assertions: count/estimated-byte budgets, bounded streaming persistence, coalesced durability, warm gates/cancellation, foreground fidelity, revisions and clear races");
 }
 static int Main(string[] args){root=args[0];try{Run().GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cmc-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($work)
$modelSource = 'using System;using System.Collections.Generic;using System.Linq;using System.IO;using Newtonsoft.Json;using Newtonsoft.Json.Linq;namespace Windows.Storage { public sealed class StorageFile {} } namespace CX_RAI.Services { public static class ResearchOptions { public static string Label(string value){return value;} }' + $models + '}'
[IO.File]::WriteAllText((Join-Path $work 'Models.cs'),$modelSource,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $work 'Harness.cs'),$driver,[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$exe = Join-Path $work 'Harness.exe'
& $csc /nologo /target:exe "/out:$exe" "/r:$json" (Join-Path $work 'Models.cs') (Join-Path $work 'Harness.cs') (Join-Path $root 'CX RAI/Services/SessionMessageCache.cs') (Join-Path $root 'CX RAI/Services/ResearchProgressState.cs')
if ($LASTEXITCODE -ne 0) { throw 'Message snapshot production harness did not compile' }
& $exe $work
if ($LASTEXITCODE -ne 0) { throw 'Message snapshot runtime regression failed' }
$responseBegin = $source.IndexOf('    public class SessionListResponse')
$responseEnd = $source.IndexOf('    public partial class ChatService', $responseBegin)
if ($responseBegin -lt 0 -or $responseEnd -le $responseBegin) { throw 'Production session response extraction failed' }
$preloadModels = 'using System;using System.Collections.Generic;using System.Linq;using System.IO;using Newtonsoft.Json;using Newtonsoft.Json.Linq;using CX_RAI.Models;namespace CX_RAI.Services { public static class ResearchOptions { public static string Label(string value){return value;} }' + $models + $source.Substring($responseBegin, $responseEnd - $responseBegin) + '}'
$preloadHarness = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'SessionPreloadBoundsHarness.cs'))
$normalizeBegin = $source.IndexOf('        private static void NormalizeMessageAttachments(')
$normalizeEnd = $source.IndexOf('        public async Task<(UserConfig', $normalizeBegin)
$hashBegin = $source.IndexOf('        private static string GetCacheScopeHash(')
$hashEnd = $source.IndexOf('        public void SaveSessionsToCache(', $hashBegin)
$durableBegin = $source.IndexOf('        public Task<bool> SaveSessionMessagesToCacheWithResultAsync(')
$durableEnd = $source.IndexOf('        public async Task<int> ClearSessionMessagesCacheAsync(', $durableBegin)
if ($normalizeBegin -lt 0 -or $normalizeEnd -le $normalizeBegin -or $hashBegin -lt 0 -or $hashEnd -le $hashBegin) { throw 'Production preload helper extraction failed' }
$preloadHarness = $preloadHarness.Replace('/*PRODUCTION_ATTACHMENT_NORMALIZATION*/', $source.Substring($normalizeBegin, $normalizeEnd - $normalizeBegin)).Replace('/*PRODUCTION_CACHE_HASH*/', $source.Substring($hashBegin, $hashEnd - $hashBegin))
if ($durableBegin -lt 0 -or $durableEnd -le $durableBegin) { throw 'Production durable save API extraction failed' }
$preloadHarness = $preloadHarness.Replace('/*PRODUCTION_DURABLE_SAVE_API*/', $source.Substring($durableBegin, $durableEnd - $durableBegin))
[IO.File]::WriteAllText((Join-Path $work 'PreloadModels.cs'), $preloadModels, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $work 'PreloadHarness.cs'), $preloadHarness, [Text.UTF8Encoding]::new($false))
$preloadExe = Join-Path $work 'PreloadHarness.exe'
& $csc /nologo /target:exe "/out:$preloadExe" "/r:$json" /r:System.Net.Http.dll (Join-Path $work 'PreloadModels.cs') (Join-Path $work 'PreloadHarness.cs') (Join-Path $root 'CX RAI/Models/SessionInfo.cs') (Join-Path $root 'CX RAI/Services/ChatService.SessionCache.cs') (Join-Path $root 'CX RAI/Services/ApiRequestHelper.cs') (Join-Path $root 'CX RAI/Services/SessionMessageCache.cs') (Join-Path $root 'CX RAI/Services/ResearchProgressState.cs')
if ($LASTEXITCODE -ne 0) { throw 'ChatService preload production harness did not compile' }
& $preloadExe (Join-Path $work 'preload-cache')
if ($LASTEXITCODE -ne 0) { throw 'ChatService preload runtime regression failed' }
Write-Output "Evidence: $work"
Write-Output 'LIMIT: real production cache/model/preload/API-helper code with synthetic local files, HTTP and authentication; WinRT atomic-replace callback and installed-device UX require a native build/session.'
