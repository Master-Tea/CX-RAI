using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CXRemote;

internal static class CxRemoteHelperHarness
{
    private static int assertions;
    private static void Check(bool ok, string label)
    { if (!ok) throw new Exception(label); assertions++; }
    private static RemoteDeviceSnapshot Sample()
    {
        return new RemoteDeviceSnapshot { Generation = new string('a',32), InstallationId = new string('b',64),
            Origin = "https://example.invalid", Account = "test@example.invalid", Token = "TEST_BEARER_NOT_REAL",
            DeviceId = "cx_test", DeviceKey = "TEST_DEVICE_NOT_REAL", DeviceName = "Regression PC", ClientKey = "TEST_CLIENT_NOT_REAL", UserAgent = "CX-RAI/Regression", FolderToken = "TEST_FOLDER" };
    }
    private sealed class FakeTransport : HttpMessageHandler
    {
        public int Requests;
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Requests++; return Handler(request); }
    }
    private static HttpResponseMessage Reply(string json, HttpStatusCode code = HttpStatusCode.OK)
    { return new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") }; }
    private static async Task ThrowsAsync<T>(Func<Task> action, string label) where T : Exception
    { try { await action(); } catch (T) { assertions++; return; } throw new Exception(label); }
    private static async Task BehaviorsAsync()
    {
        var s = Sample();
        Check(s.IsValid(), "valid protected snapshot");
        Check(s.Matches(s.Origin,s.Account,s.Token), "same account/origin/token");
        Check(!s.Matches("https://other.invalid",s.Account,s.Token), "origin isolation");
        Check(!s.Matches(s.Origin,"other@example.invalid",s.Token), "account isolation");
        Check(!s.Matches(s.Origin,s.Account,"other"), "login-session isolation");
        foreach (string origin in new[] { "http://example.invalid", "https://user@example.invalid", "https://example.invalid/route", "https://example.invalid?token=x", "https://example.invalid/#x" })
        { var bad = Sample(); bad.Origin = origin; Check(!bad.IsValid(), "unsafe origin rejected"); }
        var invalid = Sample(); invalid.InstallationId = "hardware-serial"; Check(!invalid.IsValid(), "installation ID minimum entropy format");
        invalid = Sample(); invalid.Token += "\r\nX-Evil:1"; Check(!invalid.IsValid(), "header injection rejected");

        Check(RemoteTaskPolicy.IsSupported("read_file"),"supported remote file tool");
        Check(!RemoteTaskPolicy.IsSupported("cxrai_setting"),"remote cannot call arbitrary native tool");
        Check(!RemoteTaskPolicy.IsSupported(null),"missing tool rejected");
        var roots = new RemoteSessionBindings<string>();
        roots.Approve("cxs_one", "conversation-one", @"C:\Approved");
        Check(roots.Resolve("cxs_one","conversation-one") == @"C:\Approved", "approved fixed root");
        Check(roots.Resolve("cxs_one","conversation-two") == null, "task cannot switch conversation");
        Check(roots.Resolve("cxs_other","conversation-one") == null, "unapproved session cannot execute");
        Check(new RemoteSessionBindings<string>().Resolve("cxs_one","conversation-one") == null, "restart cannot restore execution grants");
        roots.Clear(); Check(roots.Resolve("cxs_one","conversation-one") == null,"revocation clears root grants");
        Check(!RemoteJson.Encode(s).Contains("Approved"), "no session grants in device snapshot");

        string url = "cxrai://open-conversation?conversationId=cloud-one&origin=" + Uri.EscapeDataString(s.Origin);
        Check(NativeConversationLink.Parse(new Uri(url),s.Origin) == "cloud-one", "native opens original cloud id");
        Check(NativeConversationLink.Parse(new Uri(url),"https://other.invalid") == null, "native origin cannot switch");
        Check(NativeConversationLink.Parse(new Uri(url+"&root=C%3A%5C"),s.Origin) == null,"Web cannot set native root");
        Check(NativeConversationLink.Parse(new Uri(url+"&conversationId=other"),s.Origin) == null,"duplicate query rejected");
        Check(NativeConversationLink.Parse(new Uri("cxrai://conversation?key=read-only&origin="+Uri.EscapeDataString(s.Origin)),s.Origin) == null,"shared snapshot is not native account conversation");

        Check(NativeConversationLink.NextOffset(0,100,true)==100,"native ownership search advances past first page");
        Check(NativeConversationLink.NextOffset(100,23,false)==-1,"native ownership search ends only when server has no more pages");
        foreach(var page in new[]{new[]{0,0},new[]{100000,1},new[]{-1,20},new[]{0,101}})
        {
            try { NativeConversationLink.NextOffset(page[0],page[1],true); throw new Exception("invalid page accepted"); }
            catch(InvalidOperationException) { assertions++; }
        }
        var pollNow=DateTimeOffset.UtcNow;long pollEpoch=pollNow.ToUnixTimeSeconds();
        Check(!RemoteCredentialPolicy.CanPoll(Jwt(pollEpoch-901),pollNow),"sleep-expired token never starts UWP poll");
        Check(!RemoteCredentialPolicy.CanPoll(Jwt(pollEpoch-900),DateTimeOffset.FromUnixTimeSeconds(pollEpoch)),"token expiry boundary pauses poll");
        Check(RemoteCredentialPolicy.CanPoll(Jwt(pollEpoch-870),pollNow),"still-valid near-expiry token may poll during bounded background renewal");
        Check(RemoteCredentialPolicy.CanPoll("opaque-test-token",pollNow),"missing expiry remains subject to server authentication");
        int wake = 0; RemoteDeviceSnapshot current = s;
        var transport = new FakeTransport { Handler = async request => {
            Check(request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/heartbeat"),"helper only heartbeat; never register or poll");
            Check(request.RequestUri.GetLeftPart(UriPartial.Authority) == s.Origin,"pinned origin");
            Check(request.Headers.Authorization.Parameter == s.Token,"actual bearer handed off");
            Check(string.Join("",request.Headers.GetValues("X-CX-Device-Key")) == s.DeviceKey,"actual device key handed off");
            Check(string.Join("",request.Headers.GetValues("X-RAI-Client-Key")) == s.ClientKey,"native software client auth handed off");
            Check(await request.Content.ReadAsStringAsync() == "{\"runtime\":\"helper\"}","no task claim in heartbeat body");
            return Reply("{\"success\":true,\"requiresAttention\":true,\"pendingApprovals\":1,\"pendingTasks\":0,\"tasks\":[{\"tool\":\"sandbox_exec\"}]}");
        }};
        using (var http = new HttpClient(transport))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>wake++);
            await agent.TickAsync(s,CancellationToken.None);
            await agent.TickAsync(s,CancellationToken.None);
            Check(wake == 1,"attention wakes UWP and throttles duplicates, never executes injected tasks");
            current = null;
            await ThrowsAsync<OperationCanceledException>(()=>agent.TickAsync(s,CancellationToken.None),"revoked identity must not send");
            Check(transport.Requests == 2,"revocation checked before network");
        }
        foreach (HttpStatusCode code in new[] { HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.Gone })
        {
            current = s;
            var rejected = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",code)) };
            using(var http = new HttpClient(rejected))
            {
                var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>wake++);
                await ThrowsAsync<InvalidOperationException>(()=>agent.TickAsync(s,CancellationToken.None),"explicit revoke stops");
                Check(rejected.Requests == 1,"HTTP failure must not register/retry");
            }
        }
        current = s;
        var raced = new FakeTransport { Handler = request => { current = null; return Task.FromResult(Reply("{\"success\":true,\"requiresAttention\":true}")); } };
        using(var http = new HttpClient(raced))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>wake++);
            await ThrowsAsync<OperationCanceledException>(()=>agent.TickAsync(s,CancellationToken.None),"logout during response");
            Check(wake == 1,"response after logout must not wake");
        }
        current = s;
        var oversized = new FakeTransport { Handler = request => Task.FromResult(Reply(new string('x',65537))) };
        using(var http = new HttpClient(oversized))
            await ThrowsAsync<InvalidOperationException>(()=>new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>wake++).TickAsync(s,CancellationToken.None),"bounded heartbeat reply");
        Check(RemoteFailurePolicy.RetrySameIdentity(new HttpRequestException(),false),"network-only retry");
        Check(RemoteFailurePolicy.RetrySameIdentity(new TaskCanceledException(),false),"timeout-only retry");
        Check(!RemoteFailurePolicy.RetrySameIdentity(new TaskCanceledException(),true),"shutdown does not retry");
        Check(!RemoteFailurePolicy.RetrySameIdentity(new InvalidOperationException("403"),false),"HTTP rejection never auto registers");
        await RefreshBehaviorsAsync();
        await SleepAndLateRejectionAsync();
        Console.WriteLine("PASS: " + assertions + " executable heartbeat/auth/revocation/root-binding/native-link/refresh assertions");
    }
    private static void Lifetime(string helper, string directory)
    {
        Directory.CreateDirectory(directory);
        var assembly = Assembly.LoadFrom(helper);
        var type = assembly.GetType("CXRAIHelper.AppLifetimeMonitor",true);
        var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var start = type.GetMethod("Start",flags,null,new[] {typeof(string),typeof(Action),typeof(Action<bool,long,int>),typeof(Func<bool>)},null);
        var stop = type.GetMethod("Stop",flags);
        File.WriteAllText(Path.Combine(directory,"app-lifetime.json"),"{\"pid\":2147483000,\"time\":\""+DateTime.UtcNow.ToString("o")+"\",\"closed\":false,\"resident\":false}");
        int exits=0; bool optIn=true;
        try
        {
            start.Invoke(null,new object[] {directory,(Action)(()=>Interlocked.Increment(ref exits)),null,(Func<bool>)(()=>Volatile.Read(ref optIn))});
            Thread.Sleep(2200); Check(exits==0,"valid remote opt-in survives absent UWP owner");
            Volatile.Write(ref optIn,false); Thread.Sleep(2200); Check(exits==1,"revocation still fires one-shot exit after retained helper");
            Thread.Sleep(1200); Check(exits==1,"exit is one-shot");
        }
        finally { stop.Invoke(null,null); }
        // A synthetic owner copied under the expected process name; it exits itself, never the installed app.
        string ownerPath = Path.Combine(directory,"CX RAI.exe");
        File.Copy(Assembly.GetExecutingAssembly().Location,ownerPath,true);
        using (var owner = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ownerPath,"owner") { UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden }))
        {
            Thread.Sleep(200);
            string json="{\"pid\":"+owner.Id+",\"time\":\""+DateTime.UtcNow.ToString("o")+"\",\"closed\":false,\"resident\":true,\"remoteAttention\":true}";
            File.WriteAllText(Path.Combine(directory,"app-lifetime.json"),json);
            var wakeStart = type.GetMethod("Start",flags,null,new[] {typeof(string),typeof(Action),typeof(Action<bool,long,int>),typeof(Func<bool>),typeof(Action)},null);
            int wakes=0, transition=0; optIn=true;
            try
            {
                wakeStart.Invoke(null,new object[] {directory,(Action)(()=>{}),(Action<bool,long,int>)((r,w,p)=>{Interlocked.Exchange(ref transition,1);}), (Func<bool>)(()=>optIn),(Action)(()=>{Check(transition==1,"restore occurs after resident transition");Interlocked.Increment(ref wakes);})});
                Thread.Sleep(2400); Check(wakes==1,"claimed task in hidden UWP still wakes from fresh local attention");
                Thread.Sleep(1200); Check(wakes==1,"local attention wake throttled");
            }
            finally { stop.Invoke(null,null); owner.WaitForExit(); }
        }
        LifecycleRequestOwnership(assembly, Path.Combine(directory,"request-ownership"));
        BridgeBoundaries(assembly, Path.Combine(directory,"bridge-boundaries"));
        Console.WriteLine("PASS: actual helper AppLifetimeMonitor retains helper-only opt-in and exits on revoke; no user process touched");
    }
    private static void LifecycleRequestOwnership(Assembly assembly, string scratch)
    {
        Directory.CreateDirectory(scratch);
        var program = assembly.GetType("CXRAIHelper.Program", true);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var bridge = program.GetField("_bridgeDirectory", flags);
        var handler = program.GetMethod("OnRequestFileCreated", flags);
        object previous = bridge.GetValue(null);
        bridge.SetValue(null, scratch);
        try
        {
            foreach (string name in new[] { "shutdown.req.json", "SHUTDOWN.req.json", "legacy-retire-fixture.req.json" })
            {
                string path = Path.Combine(scratch, name);
                string body = "{\"pid\":2147483000,\"time\":\"" + DateTime.UtcNow.ToString("o") + "\"}";
                File.WriteAllText(path, body);
                for (int i = 0; i < 100; i++)
                {
                    handler.Invoke(null, new object[] { null, new FileSystemEventArgs(WatcherChangeTypes.Changed, scratch, name) });
                    Check(File.Exists(path) && File.ReadAllText(path) == body, "command watcher preserves lifecycle request for its actual owner");
                }
                File.Delete(path);
            }
            string malformed = Path.Combine(scratch, "malformed-fixture.req.json");
            File.WriteAllText(malformed, "{}");
            handler.Invoke(null, new object[] { null, new FileSystemEventArgs(WatcherChangeTypes.Created, scratch, Path.GetFileName(malformed)) });
            Check(!File.Exists(malformed), "ordinary malformed command cleanup still runs");
        }
        finally { bridge.SetValue(null, previous); }
        Console.WriteLine("PASS: 301 actual helper request ownership assertions; no installed application state touched");
    }
    private static void BridgeBoundaries(Assembly assembly, string scratch)
    {
        Directory.CreateDirectory(scratch);
        var engine=assembly.GetType("CXRAIHelper.CommandEngine",true);
        var requestType=assembly.GetType("CXRAIHelper.CommandRequest",true);
        var flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        var resolve=engine.GetMethod("ResolveBridgeDirectory",flags);
        string packages=Path.Combine(scratch,"Packages"),family="CX-Work-CX-RAI-RICK_aaaaaaaaaaaaa",other="CX-Work-CX-RAI-RICK_bbbbbbbbbbbbb";
        Directory.CreateDirectory(Path.Combine(packages,family));
        Check((string)resolve.Invoke(null,new object[]{packages,null})==Path.Combine(packages,family,"LocalCache","CommandBridge"),"standalone helper discovers the single valid package root");
        Directory.CreateDirectory(Path.Combine(packages,other));
        Check(resolve.Invoke(null,new object[]{packages,null})==null,"multiple package roots never select an arbitrary remote identity");
        Check((string)resolve.Invoke(null,new object[]{packages,family})==Path.Combine(packages,family,"LocalCache","CommandBridge"),"pinned package bypasses ambiguous discovery safely");
        foreach(string invalid in new[]{"..",@"..\escape",@"C:\outside","unrelated_aaaaaaaaaaaaa","CX-Work-CX-RAI-RICK_test","CX-Work-CX-RAI-RICK_aaaaaaaaaaaaa/../other"})
            Check(resolve.Invoke(null,new object[]{packages,invalid})==null,"invalid/foreign family cannot escape bridge root");
        var execute=engine.GetMethod("Execute",flags);
        var cancel=engine.GetMethod("TryCancelRunning",flags);
        Func<string,string,string,string> run=(id,cwd,file)=>{
            var request=Activator.CreateInstance(requestType,true);
            requestType.GetField("Id").SetValue(request,id);
            requestType.GetField("Cwd").SetValue(request,cwd);
            requestType.GetField("Command").SetValue(request,"echo REMOTE_FIXTURE>\""+file+"\"");
            requestType.GetField("TimeoutMs").SetValue(request,3000);
            return (string)execute.Invoke(null,new[]{request});
        };
        string missing=Path.Combine(scratch,"missing-effect.txt"), cancelled=Path.Combine(scratch,"cancelled-effect.txt");
        string badRoot=run("missing_root",Path.Combine(scratch,"absent"),missing);
        cancel.Invoke(null,new object[]{"cancel_before_delivery"});
        string cancelledReply=run("cancel_before_delivery",scratch,cancelled);
        Console.WriteLine("BRIDGE missingRootEffect="+File.Exists(missing)+" cancelledBeforeDeliveryEffect="+File.Exists(cancelled));
        Check(!File.Exists(missing) && badRoot.Contains("cx_remote_working_directory_unavailable"),"missing explicit cwd must not fall back to temp and execute");
        Check(!File.Exists(cancelled) && cancelledReply.Contains("cx_remote_command_cancelled"),"cancel before command delivery must prevent side effects");
        string valid=Path.Combine(scratch,"valid-effect.txt");
        Check(!run("valid_root",scratch,valid).Contains("\"error\":\"cx_remote_") && File.ReadAllText(valid).Trim()=="REMOTE_FIXTURE","actual helper writes only under valid synthetic root");
        string relative=Path.Combine(scratch,"relative-effect.txt");
        Check(run("relative_root",".",relative).Contains("cx_remote_working_directory_unavailable") && !File.Exists(relative),"relative explicit cwd rejected");
        var bridge=engine.GetProperty("BridgeDirectory",flags);
        object oldBridge=bridge.GetValue(null,null);
        bridge.SetValue(null,scratch,null);
        try
        {
            string queued=Path.Combine(scratch,"queued-effect.txt");
            File.WriteAllText(Path.Combine(scratch,"queued_cancel.cancel.json"),"{\"id\":\"queued_cancel\"}");
            Check(run("queued_cancel",scratch,queued).Contains("cx_remote_command_cancelled") && !File.Exists(queued),"on-disk cancel blocks startup before watcher observes it");
            var program=assembly.GetType("CXRAIHelper.Program",true);
            var bridgeField=program.GetField("_bridgeDirectory",flags);
            if(bridgeField!=null)
            {
                object oldDirectory=bridgeField.GetValue(null);bridgeField.SetValue(null,scratch);
                try
                {
                    string watcherId="watcher_cancel",cancelPath=Path.Combine(scratch,watcherId+".cancel.json");
                    File.WriteAllText(cancelPath,"{\"id\":\""+watcherId+"\"}");
                    program.GetMethod("OnCancelFileCreated",flags).Invoke(null,new object[]{null,new FileSystemEventArgs(WatcherChangeTypes.Created,scratch,Path.GetFileName(cancelPath))});
                    string effect=Path.Combine(scratch,"watcher-effect.txt");
                    Check(run(watcherId,scratch,effect).Contains("cx_remote_command_cancelled") && !File.Exists(effect),"actual helper cancel watcher remembers not-yet-running local command");
                    if(program.GetMethod("ForwardToAdmin",flags)!=null)
                        Check(File.Exists(Path.Combine(scratch,"admin",watcherId+".cancel.json")),"not-yet-running cancellation also reaches synthetic admin queue");
                }
                finally { bridgeField.SetValue(null,oldDirectory); }
            }
            var request=Activator.CreateInstance(requestType,true);
            string delayed=Path.Combine(scratch,"running-effect.txt"),runningId="cancel_running";
            requestType.GetField("Id").SetValue(request,runningId);
            requestType.GetField("Cwd").SetValue(request,scratch);
            requestType.GetField("Command").SetValue(request,"powershell.exe -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 3; [IO.File]::WriteAllText('"+delayed+"','LATE')\"");
            requestType.GetField("TimeoutMs").SetValue(request,5000);
            var pending=Task.Run(()=>execute.Invoke(null,new[]{request}));
            var isRunning=engine.GetMethod("IsRunning",flags);
            for(int i=0;i<40 && !(bool)isRunning.Invoke(null,new object[]{runningId}) && !pending.IsCompleted;i++) Thread.Sleep(50);
            Check((bool)isRunning.Invoke(null,new object[]{runningId}),"synthetic delayed command actually starts");
            Check((bool)cancel.Invoke(null,new object[]{runningId}),"running cancellation finds registered process tree");
            Check(pending.Wait(8000) && !File.Exists(delayed),"running command cancelled before delayed file side effect");
        }
        finally { bridge.SetValue(null,oldBridge,null); }
        Console.WriteLine("PASS: actual helper bridge discovery, cwd and queued/running cancellation assertions");
    }
    private static async Task SafeState(string directory)
    {
        var store=new RemoteSnapshotStore(directory);
        Console.WriteLine("snapshotExists="+store.Exists+" globalBlocked="+store.IsBlocked(""));
        RemoteDeviceSnapshot snapshot=null;
        try { snapshot=await store.ReadAsync(true); }
        catch { Console.WriteLine("snapshotReadable=False locallyUsable=False serverLive=Unverified");return; }
        if(snapshot==null) { Console.WriteLine("snapshotReadable=False locallyUsable=False serverLive=Unverified");return; }
        Console.WriteLine("snapshotReadable=True valid="+snapshot.IsValid()+" protocol="+snapshot.EffectiveAuthorizationProtocol+
            " revision="+snapshot.CredentialRevision+" generationBlocked="+store.IsBlocked(snapshot.Generation)+
            " locallyUsable="+!store.IsBlocked(snapshot.Generation)+
            " expired="+!RemoteCredentialPolicy.CanPoll(snapshot.Token,DateTimeOffset.UtcNow)+
            " needsRenewal="+RemoteCredentialPolicy.NeedsRefresh(snapshot.Token,DateTimeOffset.UtcNow)+
            " folderTokenPresent="+!string.IsNullOrWhiteSpace(snapshot.FolderToken)+
            " defaultFolderToken="+(snapshot.FolderToken=="CXRAI_Remote_Default")+
            " matchesNativeConfig=Unverified rootIdentity=Unverified serverLive=Unverified");
        // No account, token, key, root, folder token or generation value is ever printed.
    }
    private static async Task ProtectedWrite(string directory)
    {
        var store=new RemoteSnapshotStore(directory); store.Block(); await store.SaveAsync(Sample());
        Check(await store.ReadAsync()==null,"write alone must not bypass opt-in marker");
        store.AllowAfterConsent(); Check((await store.ReadAsync()).DeviceKey==Sample().DeviceKey,"same-user decrypt roundtrip");
        var previousOut=Console.Out;var safeOutput=new StringWriter();
        try { Console.SetOut(safeOutput);await SafeState(directory); }
        finally { Console.SetOut(previousOut); }
        string safe=safeOutput.ToString();var fabricated=Sample();
        Check(safe.Contains("locallyUsable=True") && safe.Contains("valid=True"),"safe production-store inspection reports validity without secrets");
        foreach(string secret in new[]{fabricated.Token,fabricated.DeviceKey,fabricated.ClientKey,fabricated.Account,fabricated.FolderToken,fabricated.Generation})
            Check(!safe.Contains(secret),"safe-state inspection never exposes credential/account/root-token/generation fields");
        Console.WriteLine("PASS: Windows LOCAL=user protected write; no plaintext credential file");
    }
    private static async Task ProtectedRead(string directory)
    {
        var store=new RemoteSnapshotStore(directory); var s=await store.ReadAsync();
        Check(s!=null && s.Matches(Sample().Origin,Sample().Account,Sample().Token),"independent process can recover protected identity");
        byte[] bytes=File.ReadAllBytes(Path.Combine(directory,RemoteSnapshotStore.FileName));
        Check(!Encoding.UTF8.GetString(bytes).Contains(Sample().Token),"bearer not plaintext");
        Check(!Encoding.UTF8.GetString(bytes).Contains(Sample().DeviceKey),"device key not plaintext");
        store.Block(s.Generation); Check(await store.ReadAsync()==null,"generation revoke stops reads");
        s.Generation=new string('c',32); await store.SaveAsync(s);
        Check(await store.ReadAsync()!=null,"old-generation failure cannot revoke newly consented identity");
        store.Block(); Check(await store.ReadAsync()==null,"global disable overrides any generation");
        store.AllowAfterConsent(); bytes[bytes.Length/2]^=0x40;
        File.WriteAllBytes(Path.Combine(directory,RemoteSnapshotStore.FileName),bytes);
        await ThrowsAsync<Exception>(async()=>{await store.ReadAsync();},"tampered ciphertext must fail closed");
        Console.WriteLine("PASS: independent-process decryption, ciphertext secrecy/tamper rejection, disable and generation isolation");
        int before = assertions;
        var rotating = new RemoteSnapshotStore(Path.Combine(directory,"rotation"));
        var old = Sample(); old.Token = Jwt(1800000000);
        await rotating.SaveAsync(old);
        var next = RemoteCredentialPolicy.Rotate(old, Jwt(1800000780));
        Task<bool> rejection;
        using (await rotating.LockCredentialsAsync())
        {
            rejection = rotating.BlockRejectedIdentityAsync(old);
            await Task.Delay(100);
            Check(!rejection.IsCompleted,"rejection must wait for cross-process credential commit gate");
            await rotating.SaveAsync(next);
        }
        Check(!await rejection,"old-token rejection cannot block completed controlled refresh");
        Check((await rotating.ReadAsync()).CredentialRevision == 1,"new encrypted credential revision survives stale rejection");
        Check(await rotating.BlockRejectedIdentityAsync(next),"real current-revision auth/device rejection blocks identity");
        Check(await rotating.ReadAsync() == null,"blocked current credentials stop helper discovery");
        int writes = 0;
        var result = await RemoteCredentialHandoff.CommitAsync(next, Jwt(1800000900), () => true,
            generation => rotating.IsBlocked(generation), value => { writes++; return Task.CompletedTask; },
            generation => rotating.Block(generation), () => true);
        Check(!result.Succeeded && writes == 0,"explicit rejection cannot be silently restored by next refresh");
        old.Generation=new string('e',32); next=RemoteCredentialPolicy.Rotate(old,Jwt(1800000780));
        await rotating.SaveAsync(next);
        Check(await rotating.BlockRejectedIdentityAsync(old,false),"device 403/410 remains terminal even across controlled token rotation");
        Check(await rotating.ReadAsync()==null,"token refresh cannot bypass Web device revoke");
        Console.WriteLine("PASS: " + (assertions-before) + " protected credential-rotation/rejection-lock behavior assertions");
    }
    // Fabricated unsigned tokens exercise scheduling/continuity, NOT JWT authorization.
    private static string Jwt(long issued, string subject = "user:42", string sid = "same_session_1234567890", long version = 1, long auth = 1700000000, string issuer = "rai", string audience = "rai-user-api")
    {
        string json = "{\"type\":\"user_session\",\"iss\":\""+issuer+"\",\"aud\":\""+audience+"\",\"sub\":\""+subject+"\",\"sid\":\""+sid+"\",\"sv\":"+version+",\"auth_time\":"+auth+",\"iat\":"+issued+",\"exp\":"+(issued+900)+"}";
        return "TEST."+Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+','-').Replace('/','_')+".TEST_NOT_SIGNED";
    }
    private static async Task RefreshBehaviorsAsync()
    {
        long epoch = 1800000000;
        var old = Sample(); old.Token = Jwt(epoch);
        string rotatedToken = Jwt(epoch + 780);
        var next = RemoteCredentialPolicy.Rotate(old, rotatedToken);
        Check(next.Generation == old.Generation && next.DeviceId == old.DeviceId && next.DeviceKey == old.DeviceKey, "same login refresh preserves device generation/id/key");
        Check(next.CredentialRevision == old.CredentialRevision + 1 && old.Token != next.Token, "immutable versioned token rotation");
        Check(RemoteCredentialPolicy.IsControlledRotation(old, next), "controlled refresh recognized");
        Check(!RemoteCredentialPolicy.IsControlledRotation(next, old), "credential rollback rejected");
        foreach (string changed in new[] { Jwt(epoch+780,"user:99"), Jwt(epoch+780,sid:"other_session_1234567890"), Jwt(epoch+780,version:2), Jwt(epoch+780,auth:1700000100), Jwt(epoch+780,issuer:"other"), Jwt(epoch+780,audience:"other"), "bad.jwt", Jwt(epoch-60) })
            Check(!RemoteCredentialPolicy.SameSession(old.Token, changed), "changed/missing/older session claims cannot preserve identity");
        Check(RemoteCredentialPolicy.ContextMatches(old.Origin,old.Account,old.Token,old.Origin,old.Account,old.Token), "pinned context matches");
        Check(!RemoteCredentialPolicy.ContextMatches(old.Origin,old.Account,old.Token,"https://other.invalid",old.Account,old.Token), "refresh origin race rejected");
        Check(!RemoteCredentialPolicy.ContextMatches(old.Origin,old.Account,old.Token,old.Origin,"other",old.Token), "refresh account race rejected");
        Check(!RemoteCredentialPolicy.ContextMatches(old.Origin,old.Account,old.Token,old.Origin,old.Account,next.Token), "refresh token race rejected");
        Check(!RemoteCredentialPolicy.NeedsRefresh("not-a-jwt",DateTimeOffset.UtcNow), "malformed expiry grants nothing and triggers no wake");

        RemoteDeviceSnapshot persisted = old; bool blocked = false, context = true; int commits = 0;
        var handoff = await RemoteCredentialHandoff.CommitAsync(old, rotatedToken, () => context, g => blocked,
            value => { persisted = value; return Task.CompletedTask; }, g => blocked = true,
            () => { Check(persisted.Token == rotatedToken, "encrypted snapshot precedes native token commit"); commits++; return true; });
        Check(handoff.Succeeded && commits == 1 && !blocked && persisted.DeviceId == old.DeviceId, "successful handoff never registers or revokes");
        foreach (bool stopRace in new[] { true, false })
        {
            blocked = false; context = true; commits = 0;
            handoff = await RemoteCredentialHandoff.CommitAsync(old, rotatedToken, () => context, g => blocked,
                value => { if(stopRace) blocked = true; else context = false; return Task.CompletedTask; }, g => blocked = true,
                () => { commits++; return true; });
            Check(!handoff.Succeeded && blocked && commits == 0, stopRace ? "explicit Stop wins protected-write race" : "logout/origin change wins protected-write race");
        }
        blocked = true; context = true; int writes = 0;
        handoff = await RemoteCredentialHandoff.CommitAsync(old, rotatedToken, () => context, g => blocked,
            value => { writes++; return Task.CompletedTask; }, g => blocked = true, () => true);
        Check(!handoff.Succeeded && writes == 0, "already disabled opt-in cannot be restored by refresh");

        Check(RemoteRefreshRequestPolicy.Allows("own.package", "own.package", "refresh", 1), "same-package background refresh request allowed");
        Check(!RemoteRefreshRequestPolicy.Allows("other.package", "own.package", "refresh", 1), "other package cannot activate credential service");
        Check(!RemoteRefreshRequestPolicy.Allows("own.package", "own.package", "execute", 1), "background endpoint cannot execute tools");
        Check(!RemoteRefreshRequestPolicy.Allows("own.package", "own.package", "refresh", 2), "background endpoint rejects additional account/path/token parameters");

        var now = DateTimeOffset.FromUnixTimeSeconds(epoch);
        int foreground = 0, background = 0; RemoteDeviceSnapshot current = old;
        var transport = new FakeTransport { Handler = request => Task.FromResult(Reply("{\"success\":true}")) };
        using(var http = new HttpClient(transport))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>foreground++,()=>{ background++; return Task.CompletedTask; },()=>now);
            var reply = await agent.TickAsync(old,CancellationToken.None);
            Check(background == 0 && !reply.RefreshPending,"no early credential wake");
            now = now.AddSeconds(780);
            reply = await agent.TickAsync(old,CancellationToken.None);
            Check(background == 1 && foreground == 0 && reply.RefreshPending,"near-expiry uses background only and stays yellow");
            now = now.AddSeconds(30); await agent.TickAsync(old,CancellationToken.None);
            Check(background == 1,"background activation rate limited");
            now = now.AddSeconds(30); await agent.TickAsync(old,CancellationToken.None);
            Check(background == 2 && foreground == 0,"failed background wake retries without stealing focus");
            current = next; reply = await agent.TickAsync(next,CancellationToken.None);
            Check(!reply.RefreshPending && background == 2,"new credential clears pending refresh without device registration");
        }
        foreach(HttpStatusCode status in new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized })
        {
            current = old;
            var race = new FakeTransport { Handler = request => { current = next; return Task.FromResult(Reply("{\"success\":true,\"requiresAttention\":true}",status)); } };
            using(var http = new HttpClient(race))
                await ThrowsAsync<RemoteCredentialsChangedException>(()=>new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>foreground++,()=>{ background++; return Task.CompletedTask; },()=>now).TickAsync(old,CancellationToken.None),"obsolete response discarded after controlled refresh");
            Check(foreground == 0,"stale response never wakes approvals");
        }
        current = old;
        var wakeFailure = new FakeTransport { Handler = request => Task.FromResult(Reply("{\"success\":true}")) };
        using(var http = new HttpClient(wakeFailure))
        {
            now = DateTimeOffset.FromUnixTimeSeconds(epoch+880);
            var reply = await new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>foreground++,()=>{throw new InvalidOperationException("OS activation unavailable");},()=>now).TickAsync(old,CancellationToken.None);
            Check(reply.RefreshPending,"background activation failure cannot claim green");
        }
        foreach(int status in new[] {429,500,502,503,504})
        {
            current = old; int n = 0;
            var retry = new FakeTransport { Handler = request => { Check(request.RequestUri.AbsolutePath.EndsWith("/"+old.DeviceId+"/heartbeat") && request.Headers.Authorization.Parameter == old.Token,"retry retains same device and bearer"); return Task.FromResult(Reply("{\"success\":true}",++n == 1 ? (HttpStatusCode)status : HttpStatusCode.OK)); } };
            using(var http = new HttpClient(retry))
            {
                var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>foreground++);
                try { await agent.TickAsync(old,CancellationToken.None); throw new Exception("Expected HTTP failure"); }
                catch(RemoteHttpException ex) { Check(ex.StatusCode == status && RemoteFailurePolicy.RetrySameIdentity(ex,false),"transient status preserves identity for bounded retry"); }
                Check((await agent.TickAsync(old,CancellationToken.None)).Success && retry.Requests == 2,"transient HTTP then 200 recovers without register");
            }
        }
        foreach(int status in new[] {401,403,410})
        {
            current = old;
            var terminal = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",(HttpStatusCode)status)) };
            using(var http = new HttpClient(terminal))
            {
                try { await new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>foreground++).TickAsync(old,CancellationToken.None); throw new Exception("Expected terminal status"); }
                catch(RemoteHttpException ex) { Check(!RemoteFailurePolicy.RetrySameIdentity(ex,false),"real terminal auth/device rejection must stop"); }
                Check(terminal.Requests == 1,"terminal rejection never registers");
            }
        }
    }

    private static async Task SleepAndLateRejectionAsync()
    {
        const long epoch = 1800000000;
        var old = Sample(); old.Token = Jwt(epoch);
        var next = RemoteCredentialPolicy.Rotate(old, Jwt(epoch+1000));
        var now = DateTimeOffset.FromUnixTimeSeconds(epoch+1000); // already past old exp
        RemoteDeviceSnapshot current = old;
        var refresh = new TaskCompletionSource<bool>();
        var wait = new TaskCompletionSource<bool>();
        int requested = 0;
        var transport = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",HttpStatusCode.Unauthorized)) };
        using(var http = new HttpClient(transport))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>{requested++;return refresh.Task;},()=>now,(span,ct)=>wait.Task);
            var tick = agent.TickAsync(old,CancellationToken.None);
            Check(requested==1 && !tick.IsCompleted && transport.Requests==0,"sleep past exp waits for UWP before sending expired heartbeat");
            current=next; refresh.SetResult(true);
            await ThrowsAsync<RemoteCredentialsChangedException>(()=>tick,"successful delayed renewal discards expired attempt");
            Check(transport.Requests==0 && current.Generation==old.Generation && current.DeviceId==old.DeviceId && current.DeviceKey==old.DeviceKey,"sleep renewal preserves device without old 401/block/register");
        }
        // An early 401 racing a near-expiry in-flight refresh must use the same production gate.
        current=old; now=DateTimeOffset.FromUnixTimeSeconds(epoch+850); refresh=new TaskCompletionSource<bool>(); wait=new TaskCompletionSource<bool>();
        using(var http = new HttpClient(transport))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>refresh.Task,()=>now,(span,ct)=>wait.Task);
            var tick = agent.TickAsync(old,CancellationToken.None);
            Check(!tick.IsCompleted,"401 waits while same-credential refresh is outstanding");
            current=next; refresh.SetResult(true);
            await ThrowsAsync<RemoteCredentialsChangedException>(()=>tick,"401 before snapshot commit does not revoke successful renewal");
        }
        // Bounded wait timeouts are transient, not terminal rejection. Eventually a real 401 stops.
        current=old; now=DateTimeOffset.FromUnixTimeSeconds(epoch+1000); refresh=new TaskCompletionSource<bool>();
        var bounded = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",HttpStatusCode.Unauthorized)) };
        using(var http = new HttpClient(bounded))
        {
            var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>refresh.Task,()=>now,(span,ct)=>{now=now.Add(span);return Task.CompletedTask;});
            await ThrowsAsync<RemoteRefreshPendingException>(()=>agent.TickAsync(old,CancellationToken.None),"refresh wait timeout remains pending, not revoke");
            Check(bounded.Requests==0,"no expired request during bounded grace");
            now=now.AddSeconds(11);
            await ThrowsAsync<RemoteHttpException>(()=>agent.TickAsync(old,CancellationToken.None),"real 401 after bounded grace stops");
            Check(bounded.Requests==1,"grace is bounded and does not suppress server auth forever");
        }
        foreach(int code in new[] {429,503})
        {
            current=old; now=DateTimeOffset.FromUnixTimeSeconds(epoch+1000);
            var retry = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",(HttpStatusCode)code)) };
            using(var http = new HttpClient(retry))
            {
                var agent = new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>Task.CompletedTask,()=>now);
                await ThrowsAsync<RemoteRefreshPendingException>(()=>agent.TickAsync(old,CancellationToken.None),"unavailable wake remains pending");
                now=now.AddSeconds(31);
                try {await agent.TickAsync(old,CancellationToken.None);throw new Exception("Expected status");}
                catch(RemoteHttpException ex){Check(RemoteFailurePolicy.RetrySameIdentity(ex,false),"429/503 after refresh grace preserves identity");}
            }
        }
        current=old; now=DateTimeOffset.FromUnixTimeSeconds(epoch+850); refresh=new TaskCompletionSource<bool>();
        var revoked = new FakeTransport { Handler = request => Task.FromResult(Reply("{}",HttpStatusCode.Forbidden)) };
        using(var http = new HttpClient(revoked))
            await ThrowsAsync<RemoteHttpException>(()=>new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>refresh.Task,()=>now).TickAsync(old,CancellationToken.None),"device 403 is not postponed by credential refresh");
        current=old; now=DateTimeOffset.FromUnixTimeSeconds(epoch+1000); refresh=new TaskCompletionSource<bool>();wait=new TaskCompletionSource<bool>();
        using(var http = new HttpClient(new FakeTransport { Handler = request => Task.FromResult(Reply("{}")) }))
        {
            var tick=new RemoteHeartbeatAgent(http,()=>Task.FromResult(current),()=>{},()=>refresh.Task,()=>now,(span,ct)=>wait.Task).TickAsync(old,CancellationToken.None);
            current=null; refresh.SetResult(true);
            await ThrowsAsync<OperationCanceledException>(()=>tick,"explicit Stop/refresh rejection during wait prevents heartbeat");
        }

        // Exercise the production lifecycle rejection guard, not a reimplementation of its predicate.
        foreach(string change in new[] {"account", "new-sid", "revision", "origin"})
        foreach(int status in new[] {401,403})
        {
            current=old; var gate=new SemaphoreSlim(1,1); await gate.WaitAsync();
            int stopped=0; bool marker=false; string binding="B-root"; bool running=true;
            var rejection=RemoteRefreshFailureGuard.StopIfCurrentAsync(old,gate,()=>Task.FromResult(current),()=>true,
                ()=>{stopped++;marker=true;binding=null;running=false;return Task.CompletedTask;});
            Check(!rejection.IsCompleted,"late refresh failure waits inside lifecycle boundary");
            current=change=="revision" ? next : Sample();
            if(change!="revision") {current.Generation=new string('d',32);current.Token=Jwt(epoch+1000,sid:"new_login_session_123456");}
            if(change=="account") current.Account="B@example.invalid";
            if(change=="origin") current.Origin="https://other.invalid";
            var b=current;gate.Release();
            Check(!await rejection && current==b && stopped==0 && !marker && binding=="B-root" && running,"late "+status+" cannot change newer "+change+" state");
        }
        current=old;
        int stops=0; var currentGate=new SemaphoreSlim(1,1);
        Check(await RemoteRefreshFailureGuard.StopIfCurrentAsync(old,currentGate,()=>Task.FromResult(current),()=>true,()=>{stops++;current=null;return Task.CompletedTask;}),"current-context refresh rejection stops");
        Check(stops==1 && current==null,"matched terminal refresh rejection stops exactly once");
        current=old;
        Check(!await RemoteRefreshFailureGuard.StopIfCurrentAsync(old,currentGate,()=>Task.FromResult(current),()=>false,()=>{stops++;return Task.CompletedTask;}),"native account context rechecked under lifecycle");
    }

    private static int Main(string[] args)
    {
        try
        {
            if(args.Length==0) { BehaviorsAsync().GetAwaiter().GetResult(); CxRemoteWebConsentHarness.RunAsync().GetAwaiter().GetResult(); }
            else if(args[0]=="state") SafeState(args[1]).GetAwaiter().GetResult();
            else if(args[0]=="write") ProtectedWrite(args[1]).GetAwaiter().GetResult();
            else if(args[0]=="read") ProtectedRead(args[1]).GetAwaiter().GetResult();
            else if(args[0]=="lifetime") Lifetime(args[1],args[2]);
            else if(args[0]=="bridge") BridgeBoundaries(Assembly.LoadFrom(args[1]),args[2]);
            else if(args[0]=="owner") Thread.Sleep(7500);
            else throw new Exception("Unknown test mode");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
