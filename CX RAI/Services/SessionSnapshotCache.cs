using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    // JSON snapshots with a bounded, coalescing background writer. Save/Clear only
    // change memory; synchronous TryLoad remains available for the first sidebar paint.
    public sealed class SessionSnapshotCache
    {
        public const int MaxPayloadBytes = 4 * 1024 * 1024;
        public const int MaxScopes = 32;
        public const int MaxPendingScopes = 8;
        public const int MaxMemoryScopes = 8;
        public const int MaxWriteAttempts = 4;
        private const int HeaderAllowance = 256;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object RegistryGate = new object();
        private static readonly Dictionary<string, WeakReference<DirectoryState>> Directories =
            new Dictionary<string, WeakReference<DirectoryState>>(StringComparer.OrdinalIgnoreCase);
        private readonly string directory;
        private readonly Func<string, string, Task> atomicReplace;
        private readonly DirectoryState state;

        // Shared by live instances, so Clear revokes their memory before touching disk.
        // No filesystem operation or external callback is performed under Gate.
        private sealed class DirectoryState
        {
            internal readonly object Gate = new object();
            internal readonly Dictionary<string, ScopeState> Scopes = new Dictionary<string, ScopeState>();
            internal readonly Dictionary<string, Snapshot> Pending = new Dictionary<string, Snapshot>();
            internal readonly Dictionary<string, Snapshot> Memory = new Dictionary<string, Snapshot>();
            internal readonly Dictionary<string, Initialization> Initializing = new Dictionary<string, Initialization>();
            internal Task Worker;
            internal string LastFailure;
        }
        private sealed class ScopeState
        {
            internal string Generation = Guid.NewGuid().ToString("N");
            internal string Epoch;
            internal long Revision;
            internal long CaptureSequence;
            internal long AcceptedSequence;
            internal bool Revoked;
            internal bool ClearPending;
            internal int ClearAttempts;
            internal SessionSnapshotCache ClearOwner;
        }
        private sealed class EpochInitialization
        {
            internal string Epoch;
            internal bool Created;
        }
        private sealed class Initialization
        {
            internal string Generation;
            internal int Attempts;
            internal SessionSnapshotCache Owner;
            internal TaskCompletionSource<string> Completion =
                new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private sealed class Snapshot
        {
            internal string Key;
            internal string Generation;
            internal string Epoch;
            internal string Json;
            internal int Attempts;
            internal SessionSnapshotCache Owner;
        }

        public SessionSnapshotCache(string directory, Action<string, string> atomicReplace)
            : this(directory, WrapReplace(atomicReplace)) { }

        private static Func<string, string, Task> WrapReplace(Action<string, string> replace)
        {
            if (replace == null) throw new ArgumentNullException("replace");
            return (source, target) => { replace(source, target); return Task.CompletedTask; };
        }

        public SessionSnapshotCache(string directory, Func<string, string, Task> atomicReplace)
        {
            if (atomicReplace == null) throw new ArgumentNullException("atomicReplace");
            string fullPath = Path.GetFullPath(directory);
            this.directory = fullPath == Path.GetPathRoot(fullPath) ? fullPath :
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            this.atomicReplace = atomicReplace;
            lock (RegistryGate)
            {
                var expired = new List<string>();
                DirectoryState existing;
                foreach (var entry in Directories)
                    if (!entry.Value.TryGetTarget(out existing)) expired.Add(entry.Key);
                foreach (string key in expired) Directories.Remove(key);
                WeakReference<DirectoryState> reference;
                if (!Directories.TryGetValue(this.directory, out reference) || !reference.TryGetTarget(out existing))
                {
                    existing = new DirectoryState();
                    Directories[this.directory] = new WeakReference<DirectoryState>(existing);
                }
                state = existing;
            }
        }

        public static string GetScopeKey(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope)) return string.Empty;
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(Utf8.GetBytes(scope)));
        }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        private static bool ValidKey(string key)
        {
            if (key == null || key.Length != 64) return false;
            foreach (char c in key) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        private ScopeState GetScope(string key)
        {
            ScopeState scope;
            if (!state.Scopes.TryGetValue(key, out scope) && state.Scopes.Count < MaxScopes)
            {
                scope = new ScopeState();
                state.Scopes.Add(key, scope);
            }
            return scope;
        }
        private string FilePath(string key, string suffix) { return Path.Combine(directory, key + suffix); }

        // A synchronous capture is memory-only and fails closed until the epoch is bound.
        // Await CaptureGenerationAsync before serializing a first snapshot for a scope.
        // Discovering an existing epoch primes the scope but returns no token for that
        // old request. Only a later capture may serialize fresh data against that epoch.
        public string CaptureGeneration(string key)
        {
            if (!ValidKey(key)) return null;
            lock (state.Gate)
            {
                ScopeState scope = GetScope(key);
                return scope == null || scope.Epoch == null ? null : CaptureToken(scope, ++scope.CaptureSequence);
            }
        }
        private static string CaptureToken(ScopeState scope, long sequence)
        {
            return scope.Generation + ":" + scope.Epoch + ":" + sequence.ToString(CultureInfo.InvariantCulture);
        }
        public Task<string> CaptureGenerationAsync(string key)
        {
            if (!ValidKey(key)) return Task.FromResult<string>(null);
            lock (state.Gate)
            {
                ScopeState scope = GetScope(key);
                if (scope == null) return Task.FromResult<string>(null);
                long sequence = ++scope.CaptureSequence; // Reserve call order before any asynchronous work.
                if (scope.Epoch != null) return Task.FromResult(CaptureToken(scope, sequence));
                Initialization initializing;
                if (!state.Initializing.TryGetValue(key, out initializing))
                {
                    if (state.Pending.Count + state.Initializing.Count >= MaxPendingScopes) return Task.FromResult<string>(null);
                    initializing = new Initialization { Generation = scope.Generation, Owner = this };
                    state.Initializing.Add(key, initializing);
                    StartWorker();
                }
                else
                {
                    // One waiting capture per scope. Superseded first-save callers fail
                    // closed instead of retaining arbitrarily many lists during slow IO.
                    initializing.Completion.TrySetResult(null);
                    initializing.Completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                return CompleteCaptureAsync(key, scope.Generation, sequence, initializing.Completion.Task);
            }
        }
        private async Task<string> CompleteCaptureAsync(string key, string generation, long sequence, Task<string> initialized)
        {
            string epoch = await initialized.ConfigureAwait(false);
            if (epoch == null) return null;
            lock (state.Gate)
            {
                ScopeState scope = state.Scopes[key];
                if (scope.Generation != generation || scope.Epoch != epoch || sequence <= scope.AcceptedSequence) return null;
                return CaptureToken(scope, sequence);
            }
        }
        public bool Save(string key, string json) { return Save(key, json, CaptureGeneration(key)); }
        public bool Save(string key, string json, string generation)
        {
            if (!ValidKey(key) || generation == null || json == null || json.Length > MaxPayloadBytes) return false;
            string[] capture = generation.Split(':');
            long sequence;
            if (capture.Length != 3 || !long.TryParse(capture[2], NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) return false;
            try { if (Utf8.GetByteCount(json) > MaxPayloadBytes) return false; }
            catch (EncoderFallbackException) { return false; }
            lock (state.Gate)
            {
                ScopeState scope = GetScope(key);
                if (scope == null || scope.Epoch == null || scope.Generation != capture[0] || scope.Epoch != capture[1] ||
                    sequence <= scope.AcceptedSequence || sequence > scope.CaptureSequence ||
                    (!state.Pending.ContainsKey(key) && state.Pending.Count + state.Initializing.Count >= MaxPendingScopes)) return false;
                var snapshot = new Snapshot { Key = key, Generation = scope.Generation, Epoch = capture[1], Json = json, Owner = this };
                state.Pending[key] = snapshot; // Includes in-flight scopes; latest capture admitted wins across instances.
                scope.AcceptedSequence = sequence;
                scope.Revision++;
                scope.Revoked = false;
                if (scope.ClearPending) scope.ClearAttempts = 0;
                Remember(snapshot);
                StartWorker();
                return true; // Accepted, not a claim of durable commit. WaitForIdle reports failures.
            }
        }
        public bool Clear(string key)
        {
            if (!ValidKey(key)) return false;
            lock (state.Gate)
            {
                ScopeState scope = GetScope(key);
                if (scope == null) return false;
                scope.Generation = Guid.NewGuid().ToString("N");
                scope.Revision++;
                scope.Epoch = scope.Generation;
                scope.Revoked = true;
                scope.ClearPending = true;
                scope.ClearAttempts = 0;
                scope.ClearOwner = this;
                state.Pending.Remove(key);
                state.Memory.Remove(key);
                CancelInitialization(key);
                StartWorker();
                return true; // All live instances are revoked now; disk revocation is queued.
            }
        }
        private void Remember(Snapshot snapshot)
        {
            if (!state.Memory.ContainsKey(snapshot.Key) && state.Memory.Count >= MaxMemoryScopes)
            {
                string oldest = null;
                foreach (string key in state.Memory.Keys) { oldest = key; break; }
                if (oldest != null) state.Memory.Remove(oldest);
            }
            state.Memory[snapshot.Key] = snapshot;
        }
        private void CancelInitialization(string key)
        {
            Initialization initializing;
            if (!state.Initializing.TryGetValue(key, out initializing)) return;
            state.Initializing.Remove(key);
            initializing.Completion.TrySetResult(null);
        }
        private void RevokeForEpoch(string key, ScopeState scope, string epoch)
        {
            scope.Generation = Guid.NewGuid().ToString("N");
            scope.Revision++;
            scope.Epoch = epoch;
            scope.Revoked = true;
            state.Pending.Remove(key);
            state.Memory.Remove(key);
            CancelInitialization(key);
        }
        private void StartWorker()
        {
            if (state.Worker == null) state.Worker = Task.Run((Func<Task>)DrainAsync);
        }
        private async Task DrainAsync()
        {
            while (true)
            {
                string key = null, generation = null;
                ScopeState clearing = null;
                Initialization initializing = null;
                Snapshot snapshot = null;
                SessionSnapshotCache owner = null;
                lock (state.Gate)
                {
                    // Revocations have priority, including over a newer post-clear save.
                    foreach (var entry in state.Scopes)
                        if (entry.Value.ClearPending && entry.Value.ClearAttempts < MaxWriteAttempts)
                        { key = entry.Key; clearing = entry.Value; generation = clearing.Generation; owner = clearing.ClearOwner; break; }
                    if (clearing == null)
                        foreach (var entry in state.Initializing)
                            if (entry.Value.Attempts < MaxWriteAttempts)
                            { key = entry.Key; initializing = entry.Value; generation = initializing.Generation; owner = initializing.Owner; break; }
                    if (clearing == null && initializing == null)
                        foreach (var entry in state.Pending)
                            if (!state.Scopes[entry.Key].ClearPending && entry.Value.Attempts < MaxWriteAttempts)
                            { key = entry.Key; snapshot = entry.Value; generation = snapshot.Generation; owner = snapshot.Owner; break; }
                    if (key == null) { state.Worker = null; return; }
                }
                bool failed = false;
                int attempts = 0;
                try
                {
                    bool current = true;
                    EpochInitialization initialized = null;
                    if (clearing != null) await owner.EnsureEpochAsync(key, generation).ConfigureAwait(false);
                    else if (initializing != null) initialized = await owner.EnsureInitialEpochAsync(key).ConfigureAwait(false);
                    else current = await owner.WriteSnapshotAsync(snapshot).ConfigureAwait(false);
                    lock (state.Gate)
                    {
                        ScopeState scope = state.Scopes[key];
                        if (scope.Generation != generation) continue;
                        if (clearing != null)
                        {
                            scope.ClearPending = false;
                            scope.ClearOwner = null;
                        }
                        else if (initializing != null)
                        {
                            Initialization latest;
                            if (!state.Initializing.TryGetValue(key, out latest) || !ReferenceEquals(latest, initializing)) continue;
                            if (scope.Epoch != null && scope.Epoch != initialized.Epoch)
                                RevokeForEpoch(key, scope, initialized.Epoch);
                            else
                            {
                                scope.Epoch = initialized.Epoch;
                                state.Initializing.Remove(key);
                                // A request made while unbound cannot prove which foreign
                                // epoch existed at its start. Prime only; never replay its payload.
                                initializing.Completion.TrySetResult(initialized.Created ? initialized.Epoch : null);
                            }
                        }
                        else
                        {
                            Snapshot latest;
                            if (state.Pending.TryGetValue(key, out latest) && ReferenceEquals(latest, snapshot)) state.Pending.Remove(key);
                            if (!current) RevokeForEpoch(key, scope, null); // Never rebind a captured snapshot to a new epoch.
                        }
                    }
                }
                catch (Exception error)
                {
                    lock (state.Gate)
                    {
                        ScopeState scope = state.Scopes[key];
                        Snapshot latest;
                        Initialization latestInitialization;
                        if (scope.Generation == generation)
                        {
                            if (clearing != null) attempts = ++scope.ClearAttempts;
                            else if (initializing != null && state.Initializing.TryGetValue(key, out latestInitialization) && ReferenceEquals(latestInitialization, initializing))
                            {
                                attempts = ++initializing.Attempts;
                                if (attempts == MaxWriteAttempts)
                                {
                                    state.Initializing.Remove(key);
                                    initializing.Completion.TrySetResult(null);
                                }
                            }
                            else if (snapshot != null && state.Pending.TryGetValue(key, out latest) && ReferenceEquals(latest, snapshot)) attempts = ++snapshot.Attempts;
                        }
                        state.LastFailure = (clearing != null ? "clear" : initializing != null ? "initialize" : "write") + ": " + error.GetType().Name +
                            " (attempt " + attempts + "/" + MaxWriteAttempts + ")";
                    }
                    failed = attempts > 0;
                    System.Diagnostics.Debug.WriteLine("Session snapshot " + LastPersistenceFailure + "; latest work retained.");
                }
                // A finite retry burst. Exhausted writes/clears remain dirty. Failed
                // initialization completes with no token; a later explicit capture can retry.
                if (failed && attempts < MaxWriteAttempts)
                    await Task.Delay(100 * (1 << (attempts - 1))).ConfigureAwait(false);
            }
        }

        private string ReadEpoch(string key)
        {
            string path = FilePath(key, ".epoch");
            if (!File.Exists(path)) return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (file.Length != 32) throw new InvalidDataException();
                var bytes = new byte[32];
                if (file.Read(bytes, 0, bytes.Length) != bytes.Length) throw new InvalidDataException();
                string epoch = Encoding.ASCII.GetString(bytes);
                Guid parsed;
                if (!Guid.TryParseExact(epoch, "N", out parsed)) throw new InvalidDataException();
                return epoch;
            }
        }
        private async Task CommitAsync(string temporary, string destination)
        {
            if (File.Exists(destination)) await atomicReplace(temporary, destination).ConfigureAwait(false);
            else File.Move(temporary, destination);
        }
        private async Task<string> EnsureEpochAsync(string key, string replacement = null)
        {
            return (await EnsureEpochStateAsync(key, replacement).ConfigureAwait(false)).Epoch;
        }
        private Task<EpochInitialization> EnsureInitialEpochAsync(string key)
        {
            return EnsureEpochStateAsync(key, null);
        }
        private async Task<EpochInitialization> EnsureEpochStateAsync(string key, string replacement)
        {
            Directory.CreateDirectory(directory);
            // Retry is owned by DrainAsync, never by a caller/UI thread holding Gate.
            using (var catalog = new FileStream(Path.Combine(directory, "catalog.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                string current = ReadEpoch(key);
                if (replacement == null && current != null) return new EpochInitialization { Epoch = current };
                if (current == null && Directory.GetFiles(directory, "*.epoch").Length >= MaxScopes) throw new IOException("Scope capacity reached");
                string epoch = replacement ?? Guid.NewGuid().ToString("N");
                string temporary = FilePath(key, ".epoch.tmp");
                try
                {
                    File.WriteAllText(temporary, epoch, Encoding.ASCII);
                    await CommitAsync(temporary, FilePath(key, ".epoch")).ConfigureAwait(false);
                }
                finally { DeleteTemporary(temporary); }
                return new EpochInitialization { Epoch = epoch, Created = current == null && replacement == null };
            }
        }
        private async Task<bool> WriteSnapshotAsync(Snapshot snapshot)
        {
            string epoch = await EnsureEpochAsync(snapshot.Key).ConfigureAwait(false);
            lock (state.Gate)
            {
                ScopeState scope = state.Scopes[snapshot.Key];
                if (scope.Generation != snapshot.Generation || scope.ClearPending) return true;
                if (snapshot.Epoch == null || snapshot.Epoch != epoch) return false;
            }
            using (var writerLock = new FileStream(FilePath(snapshot.Key, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                if (ReadEpoch(snapshot.Key) != epoch) return false;
                string temporary = FilePath(snapshot.Key, ".snapshot.tmp");
                try
                {
                    byte[] payload = Utf8.GetBytes(snapshot.Json);
                    // The scope lock also owns recovery of a temp left by process termination.
                    using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var writer = new BinaryWriter(file, Utf8))
                    using (var sha = SHA256.Create())
                    {
                        writer.Write(Encoding.ASCII.GetBytes("CXSC1"));
                        writer.Write(Encoding.ASCII.GetBytes(epoch));
                        writer.Write(sha.ComputeHash(payload));
                        writer.Write(payload.Length);
                        writer.Write(payload);
                        writer.Flush();
                        file.Flush();
                    }
                    lock (state.Gate)
                    {
                        Snapshot latest;
                        if (state.Scopes[snapshot.Key].Generation != snapshot.Generation ||
                            !state.Pending.TryGetValue(snapshot.Key, out latest) || !ReferenceEquals(latest, snapshot)) return true;
                    }
                    if (ReadEpoch(snapshot.Key) != epoch) return false;
                    await CommitAsync(temporary, FilePath(snapshot.Key, ".snapshot")).ConfigureAwait(false);
                    return true;
                }
                finally { DeleteTemporary(temporary); }
            }
        }
        private static void DeleteTemporary(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Session snapshot temp cleanup failed: " + error.GetType().Name); }
        }

        public bool TryLoad(string key, out string json)
        {
            json = null;
            if (!ValidKey(key)) return false;
            string generation;
            long revision;
            Snapshot cached;
            lock (state.Gate)
            {
                ScopeState scope = GetScope(key);
                if (scope == null || scope.ClearPending) return false;
                generation = scope.Generation;
                revision = scope.Revision;
                if (!state.Pending.TryGetValue(key, out cached)) state.Memory.TryGetValue(key, out cached);
                if (scope.Revoked) cached = null; // Only a fully validated disk snapshot can recover a revoked reader.
            }
            try
            {
                string epoch = ReadEpoch(key);
                lock (state.Gate)
                {
                    ScopeState scope = state.Scopes[key];
                    if (scope.Generation != generation || scope.Revision != revision || scope.ClearPending) return false;
                    if (scope.Epoch != null && scope.Epoch != epoch)
                    {
                        RevokeForEpoch(key, scope, epoch);
                        generation = scope.Generation;
                        revision = scope.Revision;
                        cached = null;
                    }
                    else if (scope.Epoch == null && epoch != null) scope.Epoch = epoch;
                }
                if (epoch == null) return false;
                string loaded;
                if (cached != null && cached.Generation == generation && cached.Epoch == epoch) loaded = cached.Json;
                else
                {
                    using (var file = new FileStream(FilePath(key, ".snapshot"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new BinaryReader(file, Utf8))
                    {
                        if (file.Length > MaxPayloadBytes + HeaderAllowance || Encoding.ASCII.GetString(reader.ReadBytes(5)) != "CXSC1" ||
                            Encoding.ASCII.GetString(reader.ReadBytes(32)) != epoch) return false;
                        byte[] expected = reader.ReadBytes(32);
                        int length = reader.ReadInt32();
                        if (length < 0 || length > MaxPayloadBytes || file.Length - file.Position != length) return false;
                        byte[] payload = reader.ReadBytes(length);
                        using (var sha = SHA256.Create()) if (Hex(sha.ComputeHash(payload)) != Hex(expected)) return false;
                        loaded = Utf8.GetString(payload);
                    }
                }
                if (ReadEpoch(key) != epoch) return false;
                lock (state.Gate)
                {
                    ScopeState scope = state.Scopes[key];
                    if (scope.Generation != generation || scope.Revision != revision || scope.ClearPending) return false;
                    scope.Epoch = epoch;
                    scope.Revoked = false;
                    Remember(new Snapshot { Key = key, Generation = generation, Epoch = epoch, Json = loaded });
                    json = loaded;
                    return true;
                }
            }
            catch { return false; }
        }

        // Sanitized and queryable even in Release builds; never includes JSON, scope or exception text.
        public string LastPersistenceFailure { get { lock (state.Gate) return state.LastFailure; } }

        // Test/shutdown boundary only. True means all admitted work committed or was
        // invalidated; exhausted retries return false rather than pretending success.
        public bool WaitForIdle(int milliseconds)
        {
            Task worker;
            lock (state.Gate) worker = state.Worker;
            if (worker != null && !worker.Wait(milliseconds)) return false;
            lock (state.Gate)
            {
                if (state.Worker != null || state.Pending.Count != 0 || state.Initializing.Count != 0) return false;
                foreach (var scope in state.Scopes.Values) if (scope.ClearPending) return false;
                return true;
            }
        }
    }
}
