using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CXRemote;
using CXRAIHelper;

internal static class CxRemoteWebConsentHarness
{
    private static int assertions;
    private static void Check(bool value, string label) { if (!value) throw new Exception(label); assertions++; }
    private static void Reject(Action action, string label)
    { try { action(); } catch (InvalidOperationException) { assertions++; return; } throw new Exception(label); }
    private static async Task RejectAsync(Func<Task> action, string label)
    { try { await action(); } catch (InvalidOperationException) { assertions++; return; } throw new Exception(label); }
    private static async Task Cancelled(Func<Task> action, string label)
    { try { await action(); } catch (OperationCanceledException) { assertions++; return; } throw new Exception(label); }
    private static RemoteDeviceSnapshot Snapshot(string protocol = "web-v2")
    {
        return new RemoteDeviceSnapshot { Generation = new string('a',32), InstallationId = new string('b',64), Origin = "https://example.invalid",
            Account = "test@example.invalid", Token = "TEST_NOT_A_CREDENTIAL", DeviceId = "cx_test", DeviceKey = "TEST_DEVICE_KEY",
            DeviceName = "Test PC", ClientKey = "TEST_NATIVE_KEY", FolderToken = "TEST_FOLDER", AuthorizationProtocol = protocol };
    }
    private static RemoteDirectoryIdentity Identity()
    { return new RemoteDirectoryIdentity { FinalPath = "TEST_VOLUME_GUID/Work", DisplayPath = @"C:\Work", VolumeId = new string('1',16), FileId = new string('2',32), Created = new string('3',16) }; }
    private static T Clone<T>(T value) { return RemoteJson.Decode<T>(RemoteJson.Encode(value)); }
    private sealed class Fixture
    {
        public RemoteDeviceSnapshot Consent = Snapshot();
        public RemoteExecutionGate Gate = new RemoteExecutionGate();
        public string Root = RemoteRootPolicy.CreateId(Snapshot(), @"C:\Work", Identity());
        public RemoteTaskAuthorization Proof;
        public CancellationTokenSource Cancel = new CancellationTokenSource();
        public bool Current = true, Allow = true, SameRoot = true;
        public int Confirms, Starts, Effects, RootChecks;
        public Func<RemoteStartReply, Task<RemoteStartReply>> OnStart;
        public Func<Task<bool>> OnConfirm;
        public Func<Task<bool>> OnRoot;
        public RemoteStartRequest Sent;
        public Fixture()
        { Proof = new RemoteTaskAuthorization { Protocol = "web-v2", Source = "web", Mode = "once", RootId = Root, DecisionId = "decision_one" }; }
        public Task<string> Run(string id = "task_one")
        {
            return Gate.RunAsync(Consent,id,Proof,Root,()=>Current,
                async()=>{Confirms++;return OnConfirm == null ? Allow : await OnConfirm();},
                async()=>{RootChecks++;return OnRoot == null ? SameRoot : await OnRoot();},
                async request=>{Starts++;Sent=request;var reply=new RemoteStartReply { Success=true, Authorization=Proof==null?null:Clone(Proof) };
                    return OnStart == null ? reply : await OnStart(reply);},
                ()=>{Cancel.Token.ThrowIfCancellationRequested();Effects++;return Task.FromResult("EXECUTED");},Cancel.Token);
        }
    }
    public static async Task RunAsync()
    {
        var legacy = Snapshot(null);
        string oldJson = RemoteJson.Encode(legacy);
        Check(!oldJson.Contains("AuthorizationProtocol"),"legacy snapshot actually omits protocol field");
        var restored = RemoteJson.Decode<RemoteDeviceSnapshot>(oldJson);
        Check(restored.IsValid() && restored.EffectiveAuthorizationProtocol == "local-v1","old protected snapshot remains legacy");
        Check(RemoteAuthorizationProtocol.Matches(restored,null),"old approval wire omission is legacy");
        Check(!RemoteAuthorizationProtocol.Matches(restored,"web-v2"),"server cannot upgrade legacy consent");
        Check(!RemoteAuthorizationProtocol.Matches(Snapshot(),null),"v2 cannot downgrade via missing approval protocol");
        Check(!RemoteAuthorizationProtocol.Matches(Snapshot(),"local-v1"),"v2 rejects legacy approval");
        Check(RemoteAuthorizationProtocol.Matches(Snapshot(),"web-v2"),"v2 approval accepted under explicit consent");
        Check(!Snapshot("web-v3").IsValid() && !Snapshot("").IsValid(),"unknown protocol fails closed");
        Check(!RemoteCredentialPolicy.SameDevice(legacy,Snapshot()),"credential renewal cannot widen authorization protocol");
        Check(RemoteCredentialPolicy.SameDevice(legacy,Snapshot("local-v1")),"explicit and historical local-v1 equivalent");
        Check(Clone(Snapshot()).AuthorizationProtocol == "web-v2","v2 protocol roundtrips");
        string directory = Path.Combine(Path.GetTempPath(),"CX-WebConsent-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new RemoteSnapshotStore(Path.Combine(directory,"protected"));
        await store.SaveAsync(Snapshot());
        Check((await store.ReadAsync()).AuthorizationProtocol=="web-v2","actual LOCAL=user encryption retains explicit v2 consent");
        store.Block(); Check(await store.ReadAsync()==null,"opt-out blocks protected Web opt-in");

        var s=Snapshot(); var identity=Identity(); string root=RemoteRootPolicy.CreateId(s,@"C:\Work",identity);
        Check(RemoteRootPolicy.ValidId(root),"root ID is strict lowercase SHA256");
        Check(root==RemoteRootPolicy.CreateId(s,@"C:\Work\",identity),"trailing separator stable");
        Check(root==RemoteRootPolicy.CreateId(s,@"C:\Other\..\Work",identity),"dot segments canonicalized");
        Check(root==RemoteRootPolicy.CreateId(s,"C:/Work",identity),"separator canonicalized");
        Check(root!=RemoteRootPolicy.CreateId(s,@"C:\work",identity),"do not merge case-sensitive directory names");
        var other=Clone(s);other.Account="other@example.invalid";Check(root!=RemoteRootPolicy.CreateId(other,@"C:\Work",identity),"account binds root");
        other=Clone(s);other.Origin="https://other.invalid";Check(root!=RemoteRootPolicy.CreateId(other,@"C:\Work",identity),"origin binds root");
        other=Clone(s);other.Account=s.Account.ToUpperInvariant();Check(root==RemoteRootPolicy.CreateId(other,@"C:\Work",identity),"account case normalized");
        foreach(string field in new[]{"target","volume","file","created"})
        {
            var changed=Clone(identity);
            if(field=="target") changed.FinalPath+="-new";
            if(field=="volume") changed.VolumeId=new string('4',16);
            if(field=="file") changed.FileId=new string('5',32);
            if(field=="created") changed.Created=new string('6',16);
            Check(root!=RemoteRootPolicy.CreateId(s,@"C:\Work",changed),"root detects changed "+field+" at same lexical path");
        }
        foreach(var path in new[]{"", "relative", @"C:Work", @"\Work", "/Work", @"\\?\C:\Work", @"\\.\C:\Work"})
            Reject(()=>RemoteRootPolicy.CreateId(s,path,identity),"reject ambiguous root "+path);
        Reject(()=>RemoteRootPolicy.CreateId(s,@"C:\Work",null),"path alone cannot authorize");
        Check(RemoteRootPolicy.SelectLocal(false,(string)null,"DEFAULT")=="DEFAULT","only never-bound conversations use opt-in default");
        Check(RemoteRootPolicy.SelectLocal(true,"BOUND","DEFAULT")=="BOUND","existing conversation root wins");
        Reject(()=>RemoteRootPolicy.SelectLocal(true,(string)null,"DEFAULT"),"unavailable/cross-account old binding never falls back");
        Reject(()=>RemoteRootPolicy.SelectLocal(false,(string)null,null),"missing local root rejects");

        var bindings=new RemoteSessionBindings<string>();
        bindings.Approve("session_one","conversation_one","PINNED",root);
        Reject(()=>bindings.Approve("session_one","conversation_two","OTHER",root),"cannot rebind conversation");
        Reject(()=>bindings.Approve("session_one","conversation_one","OTHER",new string('0',64)),"cannot rebind root ID");
        bindings.Approve("session_one","conversation_one","OTHER",root);
        Check(bindings.Resolve("session_one","conversation_one")=="PINNED","same ID retains original folder object");
        int lookups=0;
        var fixedRoot=await RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",true,root,
            ()=>{lookups++;return Task.FromResult("OTHER");},_=>Task.FromResult(root),()=>true,CancellationToken.None);
        Check(fixedRoot=="PINNED" && lookups==0,"existing binding never uses Web/path replacement");
        await RejectAsync(()=>RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_two",true,root,()=>Task.FromResult("OTHER"),_=>Task.FromResult(root),()=>true,CancellationToken.None),"wrong conversation cannot restore over existing session");
        await RejectAsync(()=>RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",true,root,()=>Task.FromResult("OTHER"),_=>Task.FromResult(new string('0',64)),()=>true,CancellationToken.None),"changed actual identity under existing StorageFolder refused");
        bindings.Clear();
        await RejectAsync(()=>RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",false,null,()=>{lookups++;return Task.FromResult("DEFAULT");},_=>Task.FromResult(root),()=>true,CancellationToken.None),"legacy restart requires PC reapproval");
        Check(lookups==0,"legacy restart did not resolve unattended");
        await RejectAsync(()=>RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",true,root,()=>Task.FromResult("OTHER"),_=>Task.FromResult(new string('0',64)),()=>true,CancellationToken.None),"restart changed root refuses");
        Check(!bindings.Contains("session_one"),"failed restoration leaves no grant");
        string rebuilt=await RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",true,root,()=>{lookups++;return Task.FromResult("BOUND");},_=>Task.FromResult(root),()=>true,CancellationToken.None);
        Check(rebuilt=="BOUND" && lookups==1 && bindings.RootId("session_one","conversation_one")==root,"restart restores only same conversation/root proof");
        bindings.Clear();
        await Cancelled(()=>RemoteRootPolicy.ResolveTaskAsync(bindings,"session_one","conversation_one",true,root,()=>Task.FromResult("BOUND"),_=>Task.FromResult(root),()=>false,CancellationToken.None),"revoke during root lookup stops restore");
        Check(!bindings.Contains("session_one"),"revoked lookup cannot commit binding");

        foreach(var protocol in new[]{(string)null,"local-v1"})
        {
            var f=new Fixture { Consent=Snapshot(protocol), Proof=null };
            Check(await f.Run()=="EXECUTED" && f.Confirms==1 && f.Starts==1 && f.Effects==1 && f.Sent==null,"legacy confirms and sends old empty start request");
            f=new Fixture { Consent=Snapshot(protocol), Proof=null, Allow=false };
            await RejectAsync(()=>f.Run(),"legacy rejection");Check(f.Starts==0 && f.Effects==0,"legacy denied never starts");
            f=new Fixture { Consent=Snapshot(protocol) };
            await RejectAsync(()=>f.Run(),"v2 proof cannot upgrade legacy");Check(f.Confirms==0 && f.Starts==0 && f.Effects==0,"legacy Web-proof rejected, not silent opt-in");
        }
        foreach(var mode in new[]{"once","persistent"})
        {
            var f=new Fixture();f.Proof.Mode=mode;
            Check(await f.Run()=="EXECUTED" && f.Confirms==0 && f.Starts==1 && f.Effects==1 && f.RootChecks==2,"Web "+mode+" executes without PC prompt after two identity checks");
            Check(f.Sent.AuthorizationProtocol=="web-v2" && f.Sent.RootId==f.Root && f.Sent.DecisionId==f.Proof.DecisionId,"exact start proof for "+mode);
            Check(!RemoteJson.Encode(f.Sent).Contains("Token"),"start contains no bearer or grant secret");
            await RejectAsync(()=>f.Run(),"duplicate dispatch refuses replay");Check(f.Starts==1 && f.Effects==1,"result loss cannot re-execute same task");
            await RejectAsync(()=>f.Run("task_two"),"cannot replay decision on another task");Check(f.Starts==1 && f.Effects==1,"decision copied to another task does not execute");
            f.Proof.DecisionId="decision_two";
            Check(await f.Run("task_two")=="EXECUTED" && f.Starts==2 && f.Effects==2,"each task needs its own start decision even under persistent grant");
        }
        foreach(var invalid in new[]{"absent","protocol","source","mode","root","decision","decisionPath"})
        {
            var f=new Fixture();
            switch(invalid) { case "absent":f.Proof=null;break;case "protocol":f.Proof.Protocol="local-v1";break;case "source":f.Proof.Source="pc";break;
                case "mode":f.Proof.Mode="permanent";break;case "root":f.Proof.RootId=new string('0',64);break;case "decision":f.Proof.DecisionId="";break;case "decisionPath":f.Proof.DecisionId="../grant";break; }
            await RejectAsync(()=>f.Run(),"invalid Web proof "+invalid);Check(f.Confirms==0 && f.Starts==0 && f.Effects==0,"invalid "+invalid+" never downgrades or executes");
        }
        foreach(var field in new[]{"success","missing","protocol","source","mode","root","decision"})
        {
            var f=new Fixture();f.OnStart=reply=>{
                switch(field){case "success":reply.Success=false;break;case "missing":reply.Authorization=null;break;case "protocol":reply.Authorization.Protocol="local-v1";break;
                    case "source":reply.Authorization.Source="pc";break;case "mode":reply.Authorization.Mode="persistent";break;case "root":reply.Authorization.RootId=new string('0',64);break;case "decision":reply.Authorization.DecisionId="different_decision";break;}
                return Task.FromResult(reply);};
            await RejectAsync(()=>f.Run(),"start reply mismatch "+field);Check(f.Starts==1 && f.Effects==0,"no effects for mismatched start "+field);
        }
        {
            var f=new Fixture { SameRoot=false };await RejectAsync(()=>f.Run(),"root replaced before start");Check(f.Starts==0 && f.Effects==0,"replaced root never starts");
            f=new Fixture();f.OnStart=reply=>{f.SameRoot=false;return Task.FromResult(reply);};
            await RejectAsync(()=>f.Run(),"root replaced while start pending");Check(f.Starts==1 && f.Effects==0,"post-start actual identity recheck blocks tools");
            f=new Fixture { Current=false };await Cancelled(()=>f.Run(),"local stop before execution");Check(f.Starts==0 && f.Effects==0,"local stop immediate");
            f=new Fixture();var wait=new TaskCompletionSource<RemoteStartReply>();f.OnStart=reply=>wait.Task;
            var pending=f.Run();Check(f.Starts==1 && f.Effects==0,"start in flight no tools");f.Current=false;
            wait.SetResult(new RemoteStartReply { Success=true,Authorization=Clone(f.Proof) });
            await Cancelled(()=>pending,"logout/new-generation during start");Check(f.Effects==0,"late start cannot authorize newer identity");
            f=new Fixture();f.OnStart=reply=>{f.Cancel.Cancel();return Task.FromResult(reply);};
            await Cancelled(()=>f.Run(),"Web/local cancel during start");Check(f.Effects==0,"cancelled start no side effects");
            f=new Fixture();f.OnRoot=()=>{if(f.RootChecks==2) f.Current=false;return Task.FromResult(true);};
            await Cancelled(()=>f.Run(),"revoke during final root verification");Check(f.Effects==0,"last asynchronous boundary rechecks identity");
            f=new Fixture { Consent=Snapshot(null), Proof=null };f.OnConfirm=()=>{f.Current=false;return Task.FromResult(true);};
            await Cancelled(()=>f.Run(),"legacy identity change during prompt");Check(f.Starts==0 && f.Effects==0,"legacy prompt cannot revive revoked identity");
            f=new Fixture();f.OnStart=reply=>{throw new IOException("Lost start response");};
            try { await f.Run(); throw new Exception("expected transport loss"); } catch(IOException) { assertions++; }
            Check(f.Effects==0,"ambiguous start is never executed");
            await RejectAsync(()=>f.Run(),"ambiguous start retry blocked");Check(f.Starts==1,"no retry after lost start response");
            f=new Fixture();f.OnStart=reply=>{f.Proof.DecisionId="mutated";reply.Authorization=Clone(f.Proof);return Task.FromResult(reply);};
            await RejectAsync(()=>f.Run(),"expected proof frozen across await");Check(f.Effects==0,"inflight mutation cannot forge matching decision");
        }

        {
            var lateBindings=new RemoteSessionBindings<string>();bool current=true;
            await Cancelled(()=>RemoteRootPolicy.ResolveTaskAsync(lateBindings,"session_one","conversation_one",true,root,()=>Task.FromResult("BOUND"),
                _=>{current=false;return Task.FromResult(root);},()=>current,CancellationToken.None),"revoke during asynchronous actual-root inspection");
            Check(!lateBindings.Contains("session_one"),"late root inspection cannot install revoked binding");
            var clock=DateTimeOffset.UtcNow;var f=new Fixture { Gate=new RemoteExecutionGate(()=>clock) };
            await f.Run();clock=clock.AddMinutes(11);f.Proof.DecisionId="new_decision";
            Check(await f.Run("new_task")=="EXECUTED","dedupe expires safely without disabling long-lived opt-in");
        }

        // Actual Windows handle identity: same lexical path after move/recreation is a different authorized root.
        string live=Path.Combine(directory,"live"), moved=Path.Combine(directory,"moved");
        Directory.CreateDirectory(live);
        var before=RemoteDirectoryInspector.Read(live);
        string beforeId=RemoteRootPolicy.CreateId(s,live,before);
        Check(before.IsValid() && before.DisplayPath==live,"real NTFS/ReFS target identity and complete root label");
        Check(beforeId==RemoteRootPolicy.CreateId(s,live,RemoteDirectoryInspector.Read(live)),"real repeated identity stable");
        if(!Path.GetFullPath(live).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(moved).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new Exception("Fixture move escaped scratch");
        Directory.Move(live,moved);Directory.CreateDirectory(live);
        var after=RemoteDirectoryInspector.Read(live);
        Check(before.FileId!=after.FileId && beforeId!=RemoteRootPolicy.CreateId(s,live,after),"real move/recreate at same path invalidates old grant");
        var original=RemoteDirectoryInspector.Read(moved);
        Check(original.FileId==before.FileId && original.FinalPath!=before.FinalPath,"actual target path included alongside stable file ID");
        // Use mklink only to CREATE a fixture junction. No shell deletion, no user directories/processes.
        string link=Path.Combine(directory,"junction");
        var info=new System.Diagnostics.ProcessStartInfo("cmd.exe","/d /c mklink /J \""+link+"\" \""+moved+"\"") { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        using(var process=System.Diagnostics.Process.Start(info)) { process.StandardOutput.ReadToEnd();process.StandardError.ReadToEnd();process.WaitForExit();Check(process.ExitCode==0,"fixture junction created"); }
        var target=RemoteDirectoryInspector.Read(link);
        Check(target.FileId==original.FileId && target.FinalPath==original.FinalPath,"directory inspection follows junction to actual target");
        string junctionId=RemoteRootPolicy.CreateId(s,link,target);
        // Replace only the scratch link with a new link using FileSystem junction rename, no recursive removal.
        string oldLink=Path.Combine(directory,"old-junction");
        if(!Path.GetFullPath(link).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || !Path.GetFullPath(oldLink).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new Exception("Fixture link move escaped scratch");
        Directory.Move(link,oldLink);
        info.Arguments="/d /c mklink /J \""+link+"\" \""+live+"\"";
        using(var process=System.Diagnostics.Process.Start(info)) { process.StandardOutput.ReadToEnd();process.StandardError.ReadToEnd();process.WaitForExit();Check(process.ExitCode==0,"fixture replacement junction created"); }
        Check(junctionId!=RemoteRootPolicy.CreateId(s,link,RemoteDirectoryInspector.Read(link)),"actual junction replacement changes root ID at same lexical path");
        Console.WriteLine("PASS: "+assertions+" Web consent, legacy isolation, execution side-effect, restart/revoke and actual directory-identity assertions");
    }
}
