param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio installation not found' }
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
if (!(Test-Path -LiteralPath $json)) { throw 'Restore Newtonsoft.Json 13.0.3 first' }
$work = Join-Path $env:TEMP ('cxrai-session-cache-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$driver = @'
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using CX_RAI.Models;
using Newtonsoft.Json;
public static class SessionCacheRegression
{
    static int assertions, cases;
    static string root;
    static readonly string key = SessionSnapshotCache.GetScopeKey("https://server.example|account-a@example.test");
    static void Assert(bool value, string message) { Interlocked.Increment(ref assertions); if (!value) throw new Exception(message); }
    static string Dir(string name) { return Path.Combine(root, name); }
    static SessionSnapshotCache Cache(string directory) { return new SessionSnapshotCache(directory, (source, target) => File.Replace(source, target, null)); }
    static string Metadata(int count)
    {
        var sessions = new List<SessionInfo>();
        for (int i = 0; i < count; i++) sessions.Add(new SessionInfo {
            Id = "session-" + i, Title = new string('\u4f1a', 90) + i, Model = "example/model", SessionKind = "chat",
            CreatedAt = "2026-10-12T10:00:00Z", UpdatedAt = "2026-10-12T11:00:00Z", LastMessage = new string('\u8bdd', 150),
            IsPinned = i % 3 == 0, LocalComputerUsedFlag = i % 2, WorkingDirectory = "C:/example/" + i
        });
        return JsonConvert.SerializeObject(sessions);
    }
    static string Load(SessionSnapshotCache cache, string scope)
    {
        string json; Assert(cache.TryLoad(scope, out json), "Snapshot missing"); return json;
    }
    static void Flush(SessionSnapshotCache cache) { Assert(cache.WaitForIdle(10000), "Cache not durably idle (retry exhaustion or timeout)"); }
    static string Bind(SessionSnapshotCache cache, string scope) { string token = cache.CaptureGenerationAsync(scope).GetAwaiter().GetResult(); if (token == null) token = cache.CaptureGeneration(scope); Assert(token != null, "Epoch initialization failed"); return token; }
    static void Seed(SessionSnapshotCache cache, string json) { string token = Bind(cache, key); Assert(cache.Save(key, json, token), "Seed rejected"); Flush(cache); }
    static void Run(string name, Action test) { test(); cases++; Console.WriteLine("PASS: " + name); }
    static Process Child(params string[] args)
    {
        var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName) {
            Arguments = string.Join(" ", args.Select(value => "\"" + value + "\"")), UseShellExecute = false, CreateNoWindow = true
        };
        return Process.Start(start);
    }
    static void Join(Process child)
    {
        using (child) { if (!child.WaitForExit(12000)) { child.Kill(); throw new Exception("Child cache process timed out"); } Assert(child.ExitCode == 0, "Child cache process failed"); }
    }
    static void Cold(string directory, string expected)
    {
        string fixture = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(fixture, expected);
        Join(Child("--cold", directory, key, fixture));
    }
    static void Missing(string directory) { Join(Child("--missing", directory, key)); }
    static void WaitFile(string path)
    {
        var timeout = Stopwatch.StartNew();
        while (!File.Exists(path)) { if (timeout.ElapsedMilliseconds > 10000) throw new Exception("File signal timeout"); Thread.Sleep(5); }
    }
    sealed class NonPumpingView : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object value) { throw new Exception("Cache captured the UI synchronization context"); }
    }
    static void LargeRoundtrip()
    {
        string dir = Dir("roundtrip"); var cache = Cache(dir); Bind(cache, key);
        foreach (int count in new[] { 20, 1000 })
        {
            string json = Metadata(count);
            Assert(Encoding.UTF8.GetByteCount(json) > 8192, "Fixture must exceed settings limit");
            Assert(cache.Save(key, json), "Large save rejected");
            Assert(Load(cache, key) == json, "Immediate memory mismatch"); Flush(cache); Cold(dir, json);
            var rows = JsonConvert.DeserializeObject<List<SessionInfo>>(Load(Cache(dir), key));
            Assert(rows.Count == count && rows[count - 1].WorkingDirectory == "C:/example/" + (count - 1), "Metadata truncated");
            Console.WriteLine("METRIC: sessions=" + count + " bytes=" + Encoding.UTF8.GetByteCount(json));
        }
        string known = Load(cache, key);
        Assert(!cache.Save(key, new string('x', SessionSnapshotCache.MaxPayloadBytes + 1)), "Oversized JSON accepted");
        Assert(!cache.Save(key, new string('\u4f1a', SessionSnapshotCache.MaxPayloadBytes / 2)), "UTF8 byte bound ignored"); Cold(dir, known);
        string other = SessionSnapshotCache.GetScopeKey("https://server.example|account-b@example.test"), unused;
        Assert(!Cache(dir).TryLoad(other, out unused), "Account isolation failed");
        Assert(other != SessionSnapshotCache.GetScopeKey("https://other.example|account-b@example.test"), "Server isolation failed");
        Assert(SessionSnapshotCache.GetScopeKey("Aa") != SessionSnapshotCache.GetScopeKey("BB"), "Hash collision fixture failed");
        Bind(cache, other); Assert(cache.Save(other, "[]"), "Other account save failed"); Flush(cache); Cold(dir, known);
        Assert(Directory.GetFiles(dir).All(path => !Path.GetFileName(path).Contains("account")), "Filename leaks account identity");
    }
    static void EmptyRetry()
    {
        string dir = Dir("empty-retry"); int attempts = 0; var failed = new ManualResetEventSlim();
        var cache = new SessionSnapshotCache(dir, (source, target) => {
            if (target.EndsWith(".snapshot")) Interlocked.Increment(ref attempts);
            try { File.Replace(source, target, null); } catch { failed.Set(); throw; }
        });
        Seed(cache, "[99]");
        using (var locked = new FileStream(Path.Combine(dir, key + ".snapshot"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert(cache.Save(key, "[]"), "Authoritative empty rejected");
            Assert(failed.Wait(3000), "Real replacement lock did not fail");
            Assert(Load(cache, key) == "[]", "Failed write discarded latest memory");
        }
        Flush(cache); Assert(attempts >= 2 && attempts <= SessionSnapshotCache.MaxWriteAttempts, "No bounded retry after lock recovery"); Cold(dir, "[]");
    }
    static void RetryExhaustion()
    {
        string dir = Dir("exhaustion"); int attempts = 0;
        var cache = new SessionSnapshotCache(dir, (source, target) => { Interlocked.Increment(ref attempts); File.Replace(source, target, null); });
        Seed(cache, "[99]");
        using (var locked = new FileStream(Path.Combine(dir, key + ".snapshot"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert(cache.Save(key, "[]"), "Empty admission failed");
            Assert(!cache.WaitForIdle(5000), "Exhausted writes reported durable success");
            Assert(attempts == SessionSnapshotCache.MaxWriteAttempts, "Retry burst is unbounded or prematurely dropped");
            Assert(!string.IsNullOrEmpty(cache.LastPersistenceFailure), "Background failure status lost in Release");
            int ended = attempts; Thread.Sleep(250); Assert(attempts == ended, "Exhausted worker kept spinning");
            Cold(dir, "[99]");
        }
        Assert(!cache.WaitForIdle(100), "Uncommitted snapshot lost its dirty state");
        Assert(cache.Save(key, "[]"), "Explicit same-snapshot retry rejected"); Flush(cache); Cold(dir, "[]");
        Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "Failed replacement leaked temp");
    }
    static void LatestAcrossInstances()
    {
        string dir = Dir("latest"); var entered = new ManualResetEventSlim(); var release = new TaskCompletionSource<bool>(); bool block = false;
        var first = new SessionSnapshotCache(dir, async (source, target) => {
            if (block && target.EndsWith(".snapshot")) { entered.Set(); await release.Task.ConfigureAwait(false); }
            File.Replace(source, target, null);
        });
        Seed(first, "[0]"); block = true; Assert(first.Save(key, "[1]"), "Old writer rejected"); Assert(entered.Wait(3000), "Old writer did not enter");
        var second = Cache(dir);
        for (int i = 2; i <= 100; i++) Assert(second.Save(key, "[" + i + "]"), "Same-scope coalescing rejected");
        release.SetResult(true); Flush(second); Cold(dir, "[100]");
    }
    static void ClearDelayedWriter()
    {
        string dir = Dir("clear-delayed"); var entered = new ManualResetEventSlim(); var release = new TaskCompletionSource<bool>(); bool block = false;
        var first = new SessionSnapshotCache(dir, async (source, target) => {
            if (block && target.EndsWith(".snapshot")) { entered.Set(); await release.Task.ConfigureAwait(false); }
            File.Replace(source, target, null);
        });
        Seed(first, "[0]"); var second = Cache(dir); Assert(Load(second, key) == "[0]", "Reader warmup failed");
        string oldGeneration = first.CaptureGeneration(key); block = true;
        Assert(first.Save(key, "[1]", oldGeneration), "Delayed save rejected"); Assert(entered.Wait(3000), "Delayed commit not entered");
        var watch = Stopwatch.StartNew(); Assert(second.Clear(key), "Clear admission rejected"); watch.Stop();
        Assert(watch.ElapsedMilliseconds < 150, "Clear waited for delayed disk writer");
        string unused; Assert(!first.TryLoad(key, out unused) && !second.TryLoad(key, out unused) && !Cache(dir).TryLoad(key, out unused), "Clear failed immediate cross-instance revocation");
        Assert(!second.Save(key, "[stale]", oldGeneration), "Serialization captured before Clear revived scope");
        Assert(second.Save(key, "[]"), "New-generation empty rejected");
        release.SetResult(true); Flush(second); Cold(dir, "[]");
        Assert(second.Clear(key), "Final clear rejected"); Flush(second); Missing(dir);
        Console.WriteLine("METRIC: Clear admission while commit blocked=" + watch.ElapsedMilliseconds + "ms");
    }
    static void CrossProcessClear()
    {
        string dir = Dir("cross-process"); var cache = Cache(dir); Seed(cache, "[0]");
        string entered = Path.Combine(root, "late-entered"), release = Path.Combine(root, "late-release");
        using (var child = Child("--late-writer", dir, key, entered, release))
        {
            WaitFile(entered);
            Assert(cache.Clear(key), "Cross-process clear rejected"); Flush(cache);
            Assert(cache.Save(key, "[3]"), "Post-clear save rejected");
            Thread.Sleep(150); File.WriteAllText(release, "release");
            Assert(child.WaitForExit(10000) && child.ExitCode == 0, "Late child writer failed");
            Flush(cache); Cold(dir, "[3]");
        }
    }
    static void NoUiIo()
    {
        string dir = Dir("ui"); int caller = Thread.CurrentThread.ManagedThreadId, calls = 0, uiCalls = 0;
        var entered = new ManualResetEventSlim(); var release = new TaskCompletionSource<bool>(); bool block = false;
        var cache = new SessionSnapshotCache(dir, async (source, target) => {
            if (Thread.CurrentThread.ManagedThreadId == caller || SynchronizationContext.Current != null) Interlocked.Increment(ref uiCalls);
            Interlocked.Increment(ref calls);
            if (block) { entered.Set(); await release.Task.ConfigureAwait(false); }
            File.Replace(source, target, null);
        });
        // Existing disk paths force the production replacement adapter on the first Save.
        // Check dispatch before WaitForIdle, so an inline worker cannot hide behind its task bookkeeping failure.
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, key + ".epoch"), Guid.NewGuid().ToString("N"), Encoding.ASCII);
        File.WriteAllText(Path.Combine(dir, key + ".snapshot"), "replace this fixture");
        string fixtureJson;
        Assert(!cache.TryLoad(key, out fixtureJson), "Invalid disk fixture was admitted"); // Bind its epoch without starting a worker.
        Assert(cache.CaptureGeneration(key) != null, "Existing disk epoch was not bound");
        SynchronizationContext.SetSynchronizationContext(new NonPumpingView());
        try
        {
            Assert(cache.Save(key, "[0]"), "UI seed rejected");
            Assert(SpinWait.SpinUntil(() => Volatile.Read(ref calls) > 0, 3000), "UI replacement probe not reached");
            Assert(Volatile.Read(ref uiCalls) == 0, "Replacement ran on UI/captured UI context");
            Flush(cache); var reader = Cache(dir); Assert(Load(reader, key) == "[0]", "UI reader warmup failed");
            // Both Save's generation capture and Clear used to wait for this file lock.
            using (var catalog = new FileStream(Path.Combine(dir, "catalog.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var watch = Stopwatch.StartNew(); string generation = cache.CaptureGeneration(key);
                Assert(cache.Save(key, "[1]", generation), "UI save rejected"); Assert(cache.Clear(key), "UI clear rejected"); watch.Stop();
                Assert(watch.ElapsedMilliseconds < 150, "Save/Clear blocked on filesystem lock");
                string unused; Assert(!reader.TryLoad(key, out unused), "UI clear did not immediately revoke reader");
                Console.WriteLine("METRIC: Capture+Save+Clear with catalog locked=" + watch.ElapsedMilliseconds + "ms");
            }
            Flush(cache); block = true; Assert(cache.Clear(key), "Slow replacement clear rejected"); Assert(entered.Wait(3000), "Slow epoch adapter not reached");
            var watch2 = Stopwatch.StartNew(); Assert(cache.Clear(key), "Repeated clear rejected"); watch2.Stop();
            Assert(watch2.ElapsedMilliseconds < 150, "Clear waited for WinRT-style async replacement");
            release.SetResult(true); Flush(cache); Missing(dir); Assert(calls >= 2, "Epoch adapter not exercised");
            Assert(uiCalls == 0, "Replacement ran on UI/captured UI context");
        }
        finally { SynchronizationContext.SetSynchronizationContext(null); release.TrySetResult(true); }
    }
    static void FailedClear()
    {
        string dir = Dir("failed-clear"); var cache = Cache(dir); Seed(cache, "[0]"); var other = Cache(dir); Assert(Load(other, key) == "[0]", "Clear reader warmup failed");
        using (var locked = new FileStream(Path.Combine(dir, key + ".epoch"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert(cache.Clear(key), "Clear not admitted"); Assert(!cache.WaitForIdle(5000), "Failed clear reported durable success");
            string unused; Assert(!other.TryLoad(key, out unused) && !Cache(dir).TryLoad(key, out unused), "Failed Clear did not fail closed across instances");
        }
        Assert(cache.Clear(key), "Clear retry rejected"); Flush(cache); Missing(dir);
    }
    static void CorruptionAndTemp()
    {
        string dir = Dir("corrupt"); var cache = Cache(dir); Seed(cache, Metadata(20));
        string snapshot = Path.Combine(dir, key + ".snapshot"); byte[] bytes = File.ReadAllBytes(snapshot);
        bytes[bytes.Length - 5] ^= 1; File.WriteAllBytes(snapshot, bytes); Missing(dir); // Verify persisted corruption in a fresh process, outside the valid shared memory cache.
        using (var file = new FileStream(snapshot, FileMode.Create, FileAccess.Write)) file.SetLength(SessionSnapshotCache.MaxPayloadBytes + 300L);
        Missing(dir);
        File.WriteAllText(Path.Combine(dir, key + ".snapshot.tmp"), "interrupted process"); Seed(cache, "[]"); Cold(dir, "[]");
    }
    static void Bounds()
    {
        string dir = Dir("capacity"); var cache = Cache(dir);
        for (int i = 0; i < SessionSnapshotCache.MaxScopes; i++) { string scope = SessionSnapshotCache.GetScopeKey("scope-" + i); Bind(cache, scope); Assert(cache.Save(scope, "[]"), "Allowed scope rejected"); Flush(cache); }
        Assert(!cache.Save(SessionSnapshotCache.GetScopeKey("overflow"), "[]"), "Unbounded scope growth");
        Assert(Directory.GetFiles(dir, "*.epoch").Length == SessionSnapshotCache.MaxScopes, "Disk scope limit mismatch");
        dir = Dir("queue"); var entered = new ManualResetEventSlim(); var release = new TaskCompletionSource<bool>(); bool block = false;
        var queue = new SessionSnapshotCache(dir, async (source, target) => {
            if (block && target.EndsWith(".snapshot")) { entered.Set(); await release.Task.ConfigureAwait(false); } File.Replace(source, target, null);
        });
        Seed(queue, "[]");
        for (int i = 0; i < SessionSnapshotCache.MaxPendingScopes - 1; i++) Bind(queue, SessionSnapshotCache.GetScopeKey("queued-" + i));
        Bind(queue, SessionSnapshotCache.GetScopeKey("overflow"));
        block = true; Assert(queue.Save(key, "[1]"), "Running save rejected"); Assert(entered.Wait(3000), "Queue writer not blocked");
        for (int i = 0; i < SessionSnapshotCache.MaxPendingScopes - 1; i++) Assert(queue.Save(SessionSnapshotCache.GetScopeKey("queued-" + i), "[]"), "Queue capacity rejected permitted scope");
        Assert(!queue.Save(SessionSnapshotCache.GetScopeKey("overflow"), "[]"), "Pending bound excludes in-flight work");
        string replace = SessionSnapshotCache.GetScopeKey("queued-0"), canceled = SessionSnapshotCache.GetScopeKey("queued-1");
        Assert(queue.Save(replace, "[2]"), "Bounded queue did not coalesce"); Assert(queue.Clear(canceled), "Clear could not cancel full queue");
        release.SetResult(true); Flush(queue); Assert(Load(Cache(dir), replace) == "[2]", "Coalesced work lost"); string unused; Assert(!Cache(dir).TryLoad(canceled, out unused), "Canceled queue revived");
        string unavailable = Path.Combine(root, "not-a-directory"); File.WriteAllText(unavailable, "occupied"); var broken = Cache(unavailable);
        Assert(broken.CaptureGenerationAsync(key).GetAwaiter().GetResult() == null, "Unavailable storage issued an unbound token");
        Assert(!broken.Save(key, "[]"), "Unbound storage admitted a snapshot"); Assert(!string.IsNullOrEmpty(broken.LastPersistenceFailure), "Initialization failure not reported");
    }
    static void LiveReaderLatest()
    {
        string dir = Dir("live-reader"); var writer = Cache(dir); Seed(writer, "[0]"); var reader = Cache(dir);
        Assert(Load(reader, key) == "[0]", "Reader warmup failed");
        Assert(writer.Save(key, "[1]"), "Latest save rejected");
        Assert(Load(reader, key) == "[1]", "Live reader missed pending latest snapshot");
        Flush(writer); Assert(Load(reader, key) == "[1]", "Live reader retained superseded snapshot"); Cold(dir, "[1]");
    }
    static void LoadedEpochRevocation()
    {
        string dir = Dir("loaded-epoch"); var cache = Cache(dir); Seed(cache, "[0]"); string old = cache.CaptureGeneration(key);
        Join(Child("--clear-save", dir, key, "[3]"));
        Assert(Load(cache, key) == "[3]", "Loaded cache did not observe the new process epoch");
        Assert(!cache.Save(key, "[1]", old), "Loaded new epoch rebound a pre-Clear token"); Cold(dir, "[3]");
        Assert(cache.Save(key, "[4]"), "Fresh capture after observed Clear rejected"); Flush(cache); Cold(dir, "[4]");
        old = cache.CaptureGeneration(key); Join(Child("--clear-save", dir, key, "[5]"));
        Assert(cache.Save(key, "[2]", old), "Memory-only admission unexpectedly touched the other process epoch");
        Flush(cache); Cold(dir, "[5]"); // Worker must revoke even without a TryLoad between Clear and Save.
        string fresh = Bind(cache, key); Assert(cache.Save(key, "[6]", fresh), "Fresh asynchronous recapture rejected"); Flush(cache); Cold(dir, "[6]");
        old = cache.CaptureGeneration(key); Join(Child("--clear-only", dir, key));
        string absent; Assert(!cache.TryLoad(key, out absent), "Foreign Clear left an old snapshot readable");
        Assert(!cache.Save(key, "[stale]", old), "Reader revocation did not reject the old token");
        Join(Child("--save", dir, key, "[7]"));
        string recoveredJson; Assert(cache.TryLoad(key, out recoveredJson) && recoveredJson == "[7]", "Revoked reader did not recover after a later valid foreign snapshot"); Cold(dir, "[7]");
    }
    static void UnboundEpochRevocation()
    {
        string dir = Dir("unbound-epoch"); Join(Child("--seed", dir, key, "[0]")); var cache = Cache(dir);
        var watch = Stopwatch.StartNew(); string old = cache.CaptureGeneration(key); watch.Stop();
        Assert(old == null && watch.ElapsedMilliseconds < 150, "Unbound synchronous capture did IO or issued a token");
        Join(Child("--clear-save", dir, key, "[3]"));
        Assert(!cache.Save(key, "[1]", old), "Unbound pre-Clear capture adopted the new process epoch"); Cold(dir, "[3]");
        string fresh = Bind(cache, key); Assert(cache.Save(key, "[4]", fresh), "Initialized capture rejected"); Flush(cache); Cold(dir, "[4]");
    }
    static void AsyncCaptureBoundsAndOrder()
    {
        string dir = Dir("capture-bounds"); Directory.CreateDirectory(dir); var cache = Cache(dir);
        var captures = new List<Task<string>>();
        SynchronizationContext.SetSynchronizationContext(new NonPumpingView());
        try
        {
            using (var locked = new FileStream(Path.Combine(dir, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < SessionSnapshotCache.MaxPendingScopes; i++) captures.Add(cache.CaptureGenerationAsync(SessionSnapshotCache.GetScopeKey("capture-" + i)));
                Task<string> superseded = captures[0];
                captures[0] = cache.CaptureGenerationAsync(SessionSnapshotCache.GetScopeKey("capture-0"));
                Task<string> denied = cache.CaptureGenerationAsync(SessionSnapshotCache.GetScopeKey("capture-overflow")); watch.Stop();
                Assert(superseded.Wait(3000) && superseded.Result == null, "Same-scope capture retained a superseded waiter");
                Assert(watch.ElapsedMilliseconds < 150, "Asynchronous capture waited for the catalog on the UI thread");
                Assert(denied.IsCompleted && denied.Result == null, "Unbounded initialization queue");
                Assert(captures.All(task => !task.IsCompleted), "Locked storage completed an unbound capture");
            }
            Task.WaitAll(captures.ToArray()); Assert(captures.All(task => task.Result != null), "Capture recovery lost a token or captured UI context"); Flush(cache);
        }
        finally { SynchronizationContext.SetSynchronizationContext(null); }
        dir = Dir("capture-order"); cache = Cache(dir);
        Task<string> older = cache.CaptureGenerationAsync(key), newer = cache.CaptureGenerationAsync(key);
        Task.WaitAll(older, newer);
        Assert(cache.Save(key, "[2]", newer.Result), "Newer asynchronous capture rejected");
        Assert(older.Result == null || !cache.Save(key, "[1]", older.Result), "Late first capture overwrote a newer admitted snapshot");
        Flush(cache); Cold(dir, "[2]");
        Assert(cache.Clear(key), "Capture cancellation Clear rejected"); Flush(cache);
        string current = Bind(cache, key); Assert(cache.Save(key, "[]", current), "Post-Clear capture rejected"); Flush(cache);
        dir = Dir("capture-canceled"); Directory.CreateDirectory(dir); cache = Cache(dir);
        Task<string> canceled;
        using (var locked = new FileStream(Path.Combine(dir, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            canceled = cache.CaptureGenerationAsync(key);
            Assert(cache.Clear(key), "Clear could not cancel queued initialization");
            Assert(canceled.Wait(3000) && canceled.Result == null, "Pre-Clear asynchronous capture obtained the new generation");
        }
        Flush(cache); Missing(dir);
        dir = Dir("capture-exhausted"); Directory.CreateDirectory(dir); cache = Cache(dir);
        using (var locked = new FileStream(Path.Combine(dir, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Task<string> failed = cache.CaptureGenerationAsync(key);
            Assert(failed.Wait(5000) && failed.Result == null, "Exhausted initialization did not fail closed");
            Assert(cache.LastPersistenceFailure.Contains("attempt 4/4"), "Initialization exceeded or skipped its finite retry burst");
        }
        string recovered = Bind(cache, key); Assert(cache.Save(key, "[]", recovered), "Explicit initialization retry failed"); Flush(cache); Cold(dir, "[]");
    }
    sealed class PumpingView : SynchronizationContext
    {
        readonly ConcurrentQueue<Action> callbacks = new ConcurrentQueue<Action>();
        internal int Posts;
        public override void Post(SendOrPostCallback callback, object value) { Interlocked.Increment(ref Posts); callbacks.Enqueue(() => callback(value)); }
        internal void Pump() { Action callback; while (callbacks.TryDequeue(out callback)) callback(); }
    }
    static void AsyncProductionAdapter()
    {
        string dir = Dir("adapter"); Directory.CreateDirectory(dir); var cache = Cache(dir); var adapter = new CacheAdapterProbe(cache, key);
        var view = new PumpingView(); SynchronizationContext.SetSynchronizationContext(view);
        try
        {
            using (var locked = new FileStream(Path.Combine(dir, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var watch = Stopwatch.StartNew();
                adapter.SaveSessionsToCache(new List<SessionInfo> { new SessionInfo { Id = "older" } });
                adapter.SaveSessionsToCache(new List<SessionInfo> { new SessionInfo { Id = "latest" }, new SessionInfo { Id = "temporary", SessionKind = "temporary_saved" } });
                watch.Stop(); Assert(watch.ElapsedMilliseconds < 150, "Production adapter waited for first epoch binding on UI");
            }
            var timeout = Stopwatch.StartNew(); string json = null;
            while (true)
            {
                view.Pump();
                if (cache.TryLoad(key, out json) && JsonConvert.DeserializeObject<List<SessionInfo>>(json).Any(row => row.Id == "latest")) break;
                if (timeout.ElapsedMilliseconds > 5000) throw new Exception("Production adapter did not persist its latest capture");
                Thread.Sleep(5);
            }
            Assert(SpinWait.SpinUntil(() => Volatile.Read(ref view.Posts) >= 2, 3000), "Adapter did not await captures on caller context");
            view.Pump(); Flush(cache);
            var rows = JsonConvert.DeserializeObject<List<SessionInfo>>(Load(cache, key));
            Assert(rows.Count == 1 && rows[0].Id == "latest", "Adapter saved an older capture or temporary session"); Cold(dir, Load(cache, key));
        }
        finally { SynchronizationContext.SetSynchronizationContext(null); }
    }
    static void QueuedUnboundForeignClear()
    {
        string dir = Dir("queued-unbound-clear"); var entered = new ManualResetEventSlim(); var release = new TaskCompletionSource<bool>(); bool block = false;
        var cache = new SessionSnapshotCache(dir, async (source, target) => {
            if (block && target.EndsWith(".snapshot")) { entered.Set(); await release.Task.ConfigureAwait(false); }
            File.Replace(source, target, null);
        });
        Seed(cache, "[]"); Join(Child("--seed", dir, key, "[0]"));
        string foreign = SessionSnapshotCache.GetScopeKey("foreign-unbound");
        Join(Child("--save-scope", dir, foreign, "[0]"));
        block = true; Assert(cache.Save(key, "[worker-blocked]"), "Blocking worker save rejected"); Assert(entered.Wait(3000), "Worker did not block");
        Task<string> staleCapture = cache.CaptureGenerationAsync(foreign);
        var adapter = new CacheAdapterProbe(cache, foreign);
        Task adapterSave = adapter.SaveTracked(new List<SessionInfo> { new SessionInfo { Id = "stale-before-clear" } });
        Join(Child("--clear-save", dir, foreign, "[3]"));
        release.SetResult(true);
        Assert(staleCapture.Wait(5000) && staleCapture.Result == null, "Queued unbound capture adopted a foreign post-Clear epoch");
        Assert(adapterSave.Wait(5000), "Queued production adapter did not finish");
        Flush(cache);
        Assert(LoadScope(cache, foreign) == "[3]", "Queued unbound adapter replayed pre-Clear data");
        Join(Child("--cold", dir, foreign, WriteExpected("[3]")));
        string fresh = cache.CaptureGeneration(foreign); Assert(fresh != null, "Foreign epoch initialization did not permit a subsequent fresh capture");
        Assert(cache.Save(foreign, "[4]", fresh), "Fresh capture after initialization rejected"); Flush(cache);
        Join(Child("--cold", dir, foreign, WriteExpected("[4]")));
    }
    static string LoadScope(SessionSnapshotCache cache, string scope) { string json; Assert(cache.TryLoad(scope, out json), "Scoped snapshot missing"); return json; }
    static string WriteExpected(string expected)
    {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"); File.WriteAllText(path, expected); return path;
    }
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args[0] == "--cold") { Assert(Load(Cache(args[1]), args[2]) == File.ReadAllText(args[3]), "Fresh process cold mismatch"); return 0; }
            if (args[0] == "--missing") { string unused; Assert(!Cache(args[1]).TryLoad(args[2], out unused), "Fresh process revived cleared snapshot"); return 0; }
            if (args[0] == "--seed") { Seed(Cache(args[1]), args[3]); return 0; }
            if (args[0] == "--clear-only") { var c = Cache(args[1]); Assert(c.Clear(args[2]), "Child Clear rejected"); Flush(c); return 0; }
            if (args[0] == "--save") { Seed(Cache(args[1]), args[3]); return 0; }
            if (args[0] == "--save-scope") { var c = Cache(args[1]); string token = Bind(c, args[2]); Assert(c.Save(args[2], args[3], token), "Child scope save rejected"); Flush(c); return 0; }
            if (args[0] == "--clear-save") { var c = Cache(args[1]); Assert(c.Clear(args[2]), "Child Clear rejected"); Flush(c); Assert(c.Save(args[2], args[3]), "Child post-Clear save rejected"); Flush(c); return 0; }
            if (args[0] == "--late-writer")
            {
                var late = new SessionSnapshotCache(args[1], async (source, target) => {
                    if (target.EndsWith(".snapshot")) { File.WriteAllText(args[3], "entered"); var deadline = Stopwatch.StartNew(); while (!File.Exists(args[4])) { if (deadline.ElapsedMilliseconds > 10000) throw new Exception("Late writer release timeout"); await Task.Delay(5).ConfigureAwait(false); } }
                    File.Replace(source, target, null);
                });
                Assert(Load(late, args[2]) == "[0]", "Late writer fixture mismatch"); Assert(late.Save(args[2], "[1]"), "Late writer admission failed"); Flush(late); return 0;
            }
            root = args[0];
            Run("STA Save/Clear never wait for catalog lock or async replacement", NoUiIo);
            Run("20/1000 metadata, real cold-process roundtrip, bounds and scope isolation", LargeRoundtrip);
            Run("real locked-file empty write retries and persists after lock recovery", EmptyRetry);
            Run("finite retries retain dirty state and explicit retry commits empty", RetryExhaustion);
            Run("latest of 100 same-scope updates wins across instances", LatestAcrossInstances);
            Run("immediate cross-instance Clear, delayed writer and stale serializer fence", ClearDelayedWriter);
            Run("separate-process late writer cannot revive a persisted Clear/new snapshot", CrossProcessClear);
            Run("exhausted Clear fails closed across instances and can retry", FailedClear);
            Run("corrupt/oversized snapshots rejected, interrupted temp recovered", CorruptionAndTemp);
            Run("bounded scope/pending work, cancellation and unavailable storage status", Bounds);
            Run("live reader observes another instance's pending and durable latest values", LiveReaderLatest);
            Run("loaded foreign epoch revokes tokens before and without a refresh", LoadedEpochRevocation);
            Run("unbound pre-Clear capture never adopts a newer persistent epoch", UnboundEpochRevocation);
            Run("bounded async epoch initialization has no UI wait and preserves capture order", AsyncCaptureBoundsAndOrder);
            Run("exact production ChatService adapter awaits binding and preserves latest non-temporary data", AsyncProductionAdapter);
            Run("queued unbound capture and exact adapter cannot replay data across foreign Clear", QueuedUnboundForeignClear);
            Console.WriteLine("RESULT: " + cases + " cases; " + assertions + " assertions; real filesystem and dedicated cold/late-writer processes; native WinRT adapter not exercised");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
'@
$chat = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Services/ChatService.cs') -Raw -Encoding UTF8
$adapterStart = $chat.IndexOf('        public void SaveSessionsToCache(List<SessionInfo> sessions)')
$adapterEnd = $chat.IndexOf('        public List<SessionInfo> LoadSessionsFromCache()', $adapterStart)
if ($adapterStart -lt 0 -or $adapterEnd -le $adapterStart) { throw 'Production cache adapter extraction failed' }
$adapterMethods = $chat.Substring($adapterStart, $adapterEnd - $adapterStart)
$driver += @"
public sealed class CacheAdapterProbe
{
    private readonly Lazy<SessionSnapshotCache> SessionsSnapshotCache;
    private readonly string scope;
    public CacheAdapterProbe(SessionSnapshotCache cache, string scope) { this.scope = scope; SessionsSnapshotCache = new Lazy<SessionSnapshotCache>(() => cache); }
    private string GetSessionsCacheKey() { return scope; }
    public Task SaveTracked(List<SessionInfo> sessions) { var cache = SessionsSnapshotCache.Value; return SaveSessionsSnapshotAsync(cache, scope, sessions, cache.CaptureGenerationAsync(scope)); }
$adapterMethods
}
"@
$codeFile = Join-Path $work 'SessionCacheRegression.cs'
$exe = Join-Path $work 'SessionCacheRegression.exe'
[IO.File]::WriteAllText($codeFile, $driver, [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
& $csc /nologo /target:exe /platform:x64 "/out:$exe" "/reference:$json" (Join-Path $root 'CX RAI/Services/SessionSnapshotCache.cs') (Join-Path $root 'CX RAI/Models/SessionInfo.cs') $codeFile
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile production session cache' }
& $exe $work
if ($LASTEXITCODE -ne 0) { throw "Production session cache runtime regression failed; fixtures preserved: $work" }
Write-Output "Runtime fixtures preserved in temporary directory: $work"

if ($VerifyMutations) {
    $cachePath = Join-Path $root 'CX RAI/Services/SessionSnapshotCache.cs'
    $production = [IO.File]::ReadAllText($cachePath)
    $mutations = @(
        @('no-write-retry', 'MaxWriteAttempts = 4', 'MaxWriteAttempts = 1', 'Cache not durably idle'),
        @('no-shared-revocation', 'state = existing;', 'state = new DirectoryState();', 'Clear failed immediate cross-instance revocation|UI clear did not immediately revoke reader'),
        @('inline-io-worker', 'state.Worker = Task.Run((Func<Task>)DrainAsync);', 'state.Worker = DrainAsync();', 'Replacement ran on UI/captured UI context'),
        @('no-foreign-initialization-fence', 'initialized.Created ? initialized.Epoch : null', 'initialized.Epoch', 'Queued unbound capture adopted|Queued unbound adapter replayed'),
        @('no-revoked-reader-recovery', 'if (scope == null || scope.ClearPending) return false;', 'if (scope == null || scope.Revoked || scope.ClearPending) return false;', 'Revoked reader did not recover')
    )
    foreach ($mutation in $mutations) {
        if (!$production.Contains($mutation[1])) { throw "Mutation anchor missing: $($mutation[0])" }
        $mutant = Join-Path $work ($mutation[0] + '.cs')
        $mutantExe = Join-Path $work ($mutation[0] + '.exe')
        $mutantRoot = Join-Path $work ($mutation[0] + '-fixtures')
        [void][IO.Directory]::CreateDirectory($mutantRoot)
        [IO.File]::WriteAllText($mutant, $production.Replace($mutation[1], $mutation[2]), [Text.UTF8Encoding]::new($false))
        & $csc /nologo /target:exe /platform:x64 "/out:$mutantExe" "/reference:$json" $mutant (Join-Path $root 'CX RAI/Models/SessionInfo.cs') $codeFile
        if ($LASTEXITCODE -ne 0) { throw "Negative control did not compile: $($mutation[0])" }
        $start = [Diagnostics.ProcessStartInfo]::new($mutantExe)
        $start.Arguments = '"' + $mutantRoot + '"'
        $start.UseShellExecute = $false; $start.CreateNoWindow = $true
        $start.RedirectStandardError = $true; $start.RedirectStandardOutput = $true
        $process = [Diagnostics.Process]::Start($start)
        if (!$process.WaitForExit(30000)) { $process.Kill(); throw "Negative control timed out: $($mutation[0])" }
        $failure = $process.StandardError.ReadToEnd()
        if ($process.ExitCode -eq 0 -or $failure -notmatch $mutation[3]) { throw "Negative control missed intended assertion: $($mutation[0]) $failure" }
        $process.Dispose()
        Write-Output "PASS negative control: $($mutation[0]) rejected by intended runtime assertion"
    }
    if ([IO.File]::ReadAllText($cachePath) -cne $production) { throw 'Cache source changed during sensitivity run' }
}
