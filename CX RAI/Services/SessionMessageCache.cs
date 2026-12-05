using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    // Detached snapshots make a warm conversation available without disk IO or
    // JSON parsing on the view thread. Captured revisions reject late refreshes.
    public sealed class SessionMessageCache
    {
        public const int MemoryCapacity = 10;
        public const int DiskCapacity = 50;
        public const int MaximumPayloadBytes = 8 * 1024 * 1024;
        public const int MaximumWarmPayloadBytes = 512 * 1024;
        public const int MaximumWarmMessages = 512;
        public const long MaximumMemoryEstimateBytes = 8 * 1024 * 1024;
        private const long MaximumPendingEstimateBytes = 4L * MaximumPayloadBytes;
        private const int MaximumPendingWrites = 10;
        private readonly string directory;
        private readonly Func<string, string, Task> atomicReplace;
        private readonly object gate = new object();
        private readonly SemaphoreSlim diskGate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, Entry> memory = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> revisions = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<List<ChatMessage>>> reads = new Dictionary<string, Task<List<ChatMessage>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingWrite> pendingWrites = new Dictionary<string, PendingWrite>(StringComparer.Ordinal);
        private string scope, scopeKey, generation = Guid.NewGuid().ToString("N");
        private bool rejectPriorGeneration;
        private long access, memoryEstimateBytes, pendingEstimateBytes;
        private Task writer;
        public string LastPersistenceFailure { get; private set; }

        public enum WarmResult { Missing, Present, Skipped }

        private sealed class PendingWrite
        {
            internal Version Version;
            internal List<ChatMessage> Snapshot;
            internal long EstimateBytes;
            internal readonly TaskCompletionSource<bool> Completion =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public sealed class Version
        {
            internal string Scope, ScopeKey, Generation, SessionId, SessionKey;
            internal long Revision;
        }

        private sealed class Entry
        {
            internal List<ChatMessage> Messages;
            internal long Access, EstimateBytes;
        }

        private sealed class Envelope
        {
            public int Schema = 2;
            public string ScopeKey, SessionId, Generation;
            public long Revision;
            public List<ChatMessage> Messages;
        }

        public SessionMessageCache(string directory, Func<string, string, Task> atomicReplace)
        {
            this.directory = Path.GetFullPath(directory);
            this.atomicReplace = atomicReplace ?? throw new ArgumentNullException(nameof(atomicReplace));
        }

        public static string Hash(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }

        private void Activate(string accountScope)
        {
            if (string.Equals(scope, accountScope, StringComparison.Ordinal)) return;
            scope = accountScope;
            scopeKey = Hash(accountScope);
            generation = Guid.NewGuid().ToString("N");
            memory.Clear();
            memoryEstimateBytes = 0;
            revisions.Clear();
            reads.Clear();
            ReleasePendingWrites();
            rejectPriorGeneration = false;
        }

        public Version Capture(string accountScope, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(accountScope) || string.IsNullOrWhiteSpace(sessionId)) return null;
            lock (gate)
            {
                Activate(accountScope);
                long revision;
                revisions.TryGetValue(sessionId, out revision);
                return new Version { Scope = scope, ScopeKey = scopeKey, Generation = generation,
                    SessionId = sessionId, SessionKey = Hash(sessionId), Revision = revision };
            }
        }

        private bool IsCurrentCore(Version version)
        {
            long revision;
            return version != null && version.Scope == scope && version.Generation == generation &&
                (revisions.TryGetValue(version.SessionId, out revision) ? revision : 0) == version.Revision;
        }

        public bool IsCurrent(Version version)
        {
            lock (gate) return IsCurrentCore(version);
        }

        private bool IsScopeCurrent(Version version)
        {
            return version != null && version.Scope == scope && version.Generation == generation;
        }

        public bool TryGetMemory(string accountScope, string sessionId, out List<ChatMessage> messages)
        {
            List<ChatMessage> snapshot = null;
            lock (gate)
            {
                Activate(accountScope);
                Entry entry;
                if (!string.IsNullOrWhiteSpace(accountScope) && sessionId != null && memory.TryGetValue(sessionId, out entry))
                {
                    entry.Access = ++access;
                    snapshot = entry.Messages;
                }
            }
            messages = CloneMessages(snapshot);
            return snapshot != null;
        }

        private bool Remember(string sessionId, List<ChatMessage> snapshot)
        {
            long estimate;
            RemoveMemory(sessionId);
            if (!TryEstimateMessages(snapshot, MaximumMemoryEstimateBytes, out estimate)) return false;
            while (memory.Count >= MemoryCapacity || memoryEstimateBytes + estimate > MaximumMemoryEstimateBytes)
                RemoveMemory(memory.OrderBy(item => item.Value.Access).First().Key);
            memory[sessionId] = new Entry { Messages = snapshot, Access = ++access, EstimateBytes = estimate };
            memoryEstimateBytes += estimate;
            return true;
        }

        private void RemoveMemory(string sessionId)
        {
            Entry prior;
            if (!memory.TryGetValue(sessionId, out prior)) return;
            memoryEstimateBytes -= prior.EstimateBytes;
            memory.Remove(sessionId);
        }

        public void TrimMemory()
        {
            lock (gate)
            {
                memory.Clear();
                memoryEstimateBytes = 0;
            }
        }

        public async Task<WarmResult> WarmAsync(Version version, bool retainInMemory,
            CancellationToken cancellationToken = default(CancellationToken), Func<bool> canContinue = null)
        {
            if (version == null) return WarmResult.Skipped;
            cancellationToken.ThrowIfCancellationRequested();
            if (canContinue != null && !canContinue()) return WarmResult.Skipped;
            lock (gate)
            {
                if (!IsCurrentCore(version)) return WarmResult.Skipped;
                Entry existing;
                if (memory.TryGetValue(version.SessionId, out existing))
                {
                    existing.Access = ++access;
                    return WarmResult.Present;
                }
                // A foreground read owns its full-fidelity result; do not join it and clone it for warming.
                if (reads.ContainsKey(version.SessionId)) return WarmResult.Skipped;
            }
            bool oversized;
            try
            {
                oversized = await Task.Run(() => {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path = FilePath(version);
                    return File.Exists(path) && new FileInfo(path).Length > MaximumWarmPayloadBytes;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch { return WarmResult.Skipped; }
            if (oversized) return WarmResult.Skipped;
            var snapshot = await Task.Run(() => ReadDisk(version, MaximumWarmPayloadBytes, cancellationToken, canContinue),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (canContinue != null && !canContinue()) return WarmResult.Skipped;
            lock (gate)
            {
                if (!IsCurrentCore(version) || cancellationToken.IsCancellationRequested ||
                    (canContinue != null && !canContinue())) return WarmResult.Skipped;
                if (snapshot == null) return WarmResult.Missing;
                if (retainInMemory && !Remember(version.SessionId, snapshot)) return WarmResult.Skipped;
                return WarmResult.Present;
            }
        }

        public async Task<List<ChatMessage>> LoadAsync(Version version, bool retainInMemory = true)
        {
            if (version == null) return null;
            Task<List<ChatMessage>> pending;
            lock (gate)
            {
                if (!IsCurrentCore(version)) return null;
                Entry entry;
                if (memory.TryGetValue(version.SessionId, out entry))
                {
                    entry.Access = ++access;
                    return CloneMessages(entry.Messages);
                }
                if (!reads.TryGetValue(version.SessionId, out pending))
                {
                    pending = Task.Run(() => ReadDisk(version));
                    reads[version.SessionId] = pending;
                }
            }
            List<ChatMessage> snapshot = await pending.ConfigureAwait(false);
            lock (gate)
            {
                Task<List<ChatMessage>> current;
                if (reads.TryGetValue(version.SessionId, out current) && ReferenceEquals(current, pending))
                    reads.Remove(version.SessionId);
                if (!IsCurrentCore(version))
                {
                    Entry latest;
                    return IsScopeCurrent(version) && memory.TryGetValue(version.SessionId, out latest)
                        ? CloneMessages(latest.Messages) : null;
                }
                if (snapshot != null && retainInMemory) Remember(version.SessionId, snapshot);
            }
            return CloneMessages(snapshot);
        }

        private string ScopeDirectory(Version version) { return Path.Combine(directory, version.ScopeKey); }
        private string FilePath(Version version) { return Path.Combine(ScopeDirectory(version), version.SessionKey + ".json"); }

        private List<ChatMessage> ReadDisk(Version version, int maximumBytes = MaximumPayloadBytes,
            CancellationToken cancellationToken = default(CancellationToken), Func<bool> canContinue = null)
        {
            try
            {
                string path = FilePath(version);
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(path) || new FileInfo(path).Length > maximumBytes) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var text = new StreamReader(stream, Encoding.UTF8))
                using (var json = new JsonTextReader(text) { MaxDepth = 64 })
                {
                    if (stream.Length > maximumBytes || (canContinue != null && !canContinue())) return null;
                    var serializer = maximumBytes <= MaximumWarmPayloadBytes ? CreateWarmSerializer() : new JsonSerializer();
                    var envelope = serializer.Deserialize<Envelope>(json);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (json.Read() || envelope == null || envelope.Schema != 2 || envelope.ScopeKey != version.ScopeKey ||
                        envelope.SessionId != version.SessionId || envelope.Messages == null || envelope.Messages.Any(message => message == null))
                        return null;
                    lock (gate)
                        if (!IsCurrentCore(version) || ((rejectPriorGeneration || version.Revision > 0) &&
                            (envelope.Generation != version.Generation || envelope.Revision != version.Revision))) return null;
                    return envelope.Messages;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        public bool TryStore(Version expected, IList<ChatMessage> messages, bool retainInMemory,
            out Version accepted, out List<ChatMessage> snapshot)
        {
            return TryStore(expected, messages, retainInMemory, false, out accepted, out snapshot);
        }

        public bool TryStore(Version expected, IList<ChatMessage> messages, bool retainInMemory, bool background,
            out Version accepted, out List<ChatMessage> snapshot, Func<bool> canContinue = null)
        {
            accepted = null;
            snapshot = null;
            long estimate;
            if (background && !TryEstimateMessages(messages, MaximumMemoryEstimateBytes, out estimate)) return false;
            lock (gate) if (!IsCurrentCore(expected)) return false;
            if (canContinue != null && !canContinue()) return false;
            snapshot = CloneMessages(messages);
            if (snapshot == null) return false;
            lock (gate)
            {
                if (!IsCurrentCore(expected) || (canContinue != null && !canContinue()))
                {
                    snapshot = null;
                    return false;
                }
                Entry prior;
                if (memory.TryGetValue(expected.SessionId, out prior))
                    ResearchHistoryPolicy.MergeHistory(snapshot, prior.Messages);
                if (background && !TryEstimateMessages(snapshot, MaximumMemoryEstimateBytes, out estimate))
                {
                    snapshot = null;
                    return false;
                }
                long revision = expected.Revision + 1;
                revisions[expected.SessionId] = revision;
                accepted = new Version { Scope = expected.Scope, ScopeKey = expected.ScopeKey,
                    Generation = expected.Generation, SessionId = expected.SessionId, SessionKey = expected.SessionKey, Revision = revision };
                if (retainInMemory || memory.ContainsKey(expected.SessionId)) Remember(expected.SessionId, snapshot);
                return true;
            }
        }

        public Task PersistAsync(Version version, List<ChatMessage> snapshot)
        {
            return QueueWriteAsync(version, snapshot);
        }

        public Task<bool> PersistWithResultAsync(Version version, List<ChatMessage> snapshot)
        {
            return ObservePersistenceAsync(version, QueueWriteAsync(version, snapshot));
        }

        private async Task<bool> ObservePersistenceAsync(Version version, Task<bool> persistence)
        {
            // A shared latest-wins queue completion must not certify an older revision.
            return await persistence.ConfigureAwait(false) && IsCurrent(version);
        }

        private Task<bool> QueueWriteAsync(Version version, List<ChatMessage> snapshot)
        {
            if (version == null || snapshot == null) return Task.FromResult(false);
            long estimate;
            if (!TryEstimateMessages(snapshot, MaximumPendingEstimateBytes, out estimate))
            {
                LastPersistenceFailure = "PendingPayloadEstimateExceeded";
                return Task.FromResult(false);
            }
            lock (gate)
            {
                if (!IsCurrentCore(version)) return Task.FromResult(false);
                PendingWrite prior;
                pendingWrites.TryGetValue(version.SessionId, out prior);
                long replacedBytes = prior?.EstimateBytes ?? 0;
                if ((prior == null && pendingWrites.Count >= MaximumPendingWrites) ||
                    pendingEstimateBytes - replacedBytes + estimate > MaximumPendingEstimateBytes)
                {
                    LastPersistenceFailure = "PendingCapacityExceeded";
                    return Task.FromResult(false);
                }
                // Coalesced callers share the latest write's completion, not an early successful return.
                var pending = prior ?? new PendingWrite();
                pending.Version = version;
                pending.Snapshot = snapshot;
                pending.EstimateBytes = estimate;
                pendingWrites[version.SessionId] = pending;
                pendingEstimateBytes += estimate - replacedBytes;
                if (writer == null) writer = Task.Run((Func<Task>)DrainWritesAsync);
                return pending.Completion.Task;
            }
        }

        private void ReleasePendingWrites()
        {
            foreach (var pending in pendingWrites.Values) pending.Completion.TrySetResult(false);
            pendingWrites.Clear();
            pendingEstimateBytes = 0;
        }

        private async Task DrainWritesAsync()
        {
            while (true)
            {
                PendingWrite pending;
                lock (gate)
                {
                    if (pendingWrites.Count == 0) { writer = null; return; }
                    var first = pendingWrites.First();
                    pending = first.Value;
                    pendingWrites.Remove(first.Key);
                    pendingEstimateBytes -= pending.EstimateBytes;
                }
                bool persisted = false;
                try { persisted = await WriteSnapshotAsync(pending.Version, pending.Snapshot).ConfigureAwait(false); }
                catch (Exception error) { LastPersistenceFailure = error.GetType().Name; }
                finally { pending.Completion.TrySetResult(persisted); }
            }
        }

        private async Task<bool> WriteSnapshotAsync(Version version, List<ChatMessage> snapshot)
        {
            if (version == null || snapshot == null) return false;
            await diskGate.WaitAsync().ConfigureAwait(false);
            string temporary = null;
            try
            {
                if (!IsCurrent(version)) return false;
                string folder = ScopeDirectory(version);
                temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                string destination = FilePath(version);
                await Task.Run(() => {
                    Directory.CreateDirectory(folder);
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var bounded = new PayloadLimitStream(file, MaximumPayloadBytes))
                    using (var text = new StreamWriter(bounded, new UTF8Encoding(false), 1024))
                    using (var json = new JsonTextWriter(text))
                        new JsonSerializer().Serialize(json, new Envelope {
                            ScopeKey = version.ScopeKey, SessionId = version.SessionId, Generation = version.Generation,
                            Revision = version.Revision, Messages = snapshot });
                }).ConfigureAwait(false);
                if (!IsCurrent(version)) return false;
                if (File.Exists(destination)) await atomicReplace(temporary, destination).ConfigureAwait(false);
                else File.Move(temporary, destination);
                temporary = null;
                await Task.Run(() => PruneDirectory(folder, null)).ConfigureAwait(false);
                return IsCurrent(version);
            }
            catch (Exception error)
            {
                LastPersistenceFailure = error.GetType().Name;
                System.Diagnostics.Debug.WriteLine("Session message cache persistence unavailable: " + LastPersistenceFailure);
                return false;
            }
            finally
            {
                if (temporary != null) try { File.Delete(temporary); } catch { }
                diskGate.Release();
            }
        }

        private static void PruneDirectory(string folder, HashSet<string> retained)
        {
            if (!Directory.Exists(folder)) return;
            var files = new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc).ToList();
            int kept = 0;
            foreach (var file in files)
            {
                if ((retained == null || retained.Contains(Path.GetFileNameWithoutExtension(file.Name))) && kept++ < DiskCapacity) continue;
                try { file.Delete(); } catch { }
            }
        }

        public async Task RetainRecentAsync(string accountScope, IEnumerable<string> sessionIds)
        {
            Version version = Capture(accountScope, "cache-maintenance");
            if (version == null) return;
            var retained = new HashSet<string>(sessionIds.Where(id => !string.IsNullOrWhiteSpace(id)).Take(DiskCapacity).Select(Hash), StringComparer.Ordinal);
            await diskGate.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (gate) if (!IsScopeCurrent(version)) return;
                await Task.Run(() => PruneDirectory(ScopeDirectory(version), retained)).ConfigureAwait(false);
            }
            finally { diskGate.Release(); }
        }

        public void RevokeMemory(string accountScope)
        {
            lock (gate)
            {
                Activate(accountScope);
                generation = Guid.NewGuid().ToString("N");
                memory.Clear();
                memoryEstimateBytes = 0;
                revisions.Clear();
                reads.Clear();
                ReleasePendingWrites();
            }
        }

        public async Task<int> ClearAsync(string accountScope)
        {
            RevokeMemory(accountScope);
            lock (gate) rejectPriorGeneration = true;
            Version version = Capture(accountScope, "cache-maintenance");
            if (version == null) return 0;
            await diskGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() => {
                    string folder = ScopeDirectory(version);
                    if (!Directory.Exists(folder)) return 0;
                    int count = 0;
                    foreach (string path in Directory.GetFiles(folder, "*.json"))
                    {
                        // A post-clear save may have reached disk first. Keep it.
                        if (BelongsToGeneration(path, version.Generation)) continue;
                        try { File.Delete(path); count++; } catch { }
                    }
                    return count;
                }).ConfigureAwait(false);
            }
            finally { diskGate.Release(); }
        }

        public async Task ClearAsync(string accountScope, string sessionId)
        {
            Version version = Capture(accountScope, sessionId);
            if (version == null) return;
            lock (gate)
            {
                revisions[sessionId] = version.Revision + 1;
                version.Revision++;
                RemoveMemory(sessionId);
                reads.Remove(sessionId);
            }
            await diskGate.WaitAsync().ConfigureAwait(false);
            try { if (IsCurrent(version)) await Task.Run(() => { try { File.Delete(FilePath(version)); } catch { } }).ConfigureAwait(false); }
            finally { diskGate.Release(); }
        }

        private static bool BelongsToGeneration(string path, string expected)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var stream = new StreamReader(file, Encoding.UTF8))
                using (var reader = new JsonTextReader(stream) { MaxDepth = 64 })
                {
                    while (reader.Read())
                        if (reader.TokenType == JsonToken.PropertyName && (string)reader.Value == "Generation")
                            return reader.Read() && reader.TokenType == JsonToken.String && (string)reader.Value == expected;
                }
            }
            catch { }
            return false;
        }

        public static bool TryEstimateMessages(IList<ChatMessage> messages, long maximumBytes, out long estimate)
        {
            estimate = 0;
            if (messages == null || maximumBytes < 0) return false;
            estimate = 64L + messages.Count * 8L;
            if (estimate > maximumBytes) return false;
            foreach (ChatMessage message in messages)
            {
                if (message == null) continue;
                estimate += 256 + StringCost(message.Id) + StringCost(message.ClientMessageId) + StringCost(message.SyncHash) + StringCost(message.Model) + StringCost(message.Role) + StringCost(message.Content) +
                    StringCost(message.RequestContext) + StringCost(message.ReasoningContent) + StringCost(message.ToolCallId);
                if (estimate > maximumBytes || !EstimateTrace(message.ProcessTrace, maximumBytes, ref estimate)) return false;
                if (message.ResearchProgress != null)
                {
                    estimate += 64 + LimitedStringCost(message.ResearchProgress.Summary, 1800);
                    var steps = message.ResearchProgress.Steps;
                    for (int index = 0; steps != null && index < steps.Length && index < 16; index++)
                    {
                        var step = steps[index];
                        if (step == null) continue;
                        estimate += 96 + LimitedStringCost(step.Key, 128) + LimitedStringCost(step.Role, 80) +
                            LimitedStringCost(step.Status, 32) + LimitedStringCost(step.Detail, 1200) + LimitedStringCost(step.Content, 12000);
                    }
                }
                if (message.ToolCalls != null)
                    foreach (ChatToolCall call in message.ToolCalls)
                    {
                        if (call != null) estimate += 96 + StringCost(call.Id) + StringCost(call.Name) + StringCost(call.Arguments);
                        if (estimate > maximumBytes) return false;
                    }
                if (!EstimateAttachments(message.Attachments, maximumBytes, ref estimate) ||
                    !EstimateAttachments(message.AttachmentRefs, maximumBytes, ref estimate) || estimate > maximumBytes) return false;
            }
            return estimate <= maximumBytes;
        }

        private static long StringCost(string value) { return value == null ? 0 : 24L + value.Length * 2L; }
        private static long LimitedStringCost(string value, int maximumLength)
        {
            return value == null ? 24 : 24L + Math.Min(value.Length, maximumLength) * 2L;
        }

        private static bool EstimateAttachments(IList<ChatAttachment> attachments, long maximumBytes, ref long estimate)
        {
            if (attachments == null) return true;
            estimate += 32L + attachments.Count * 8L;
            foreach (ChatAttachment attachment in attachments)
            {
                if (attachment == null) continue;
                estimate += 128 + StringCost(attachment.Type) + StringCost(attachment.FileName) + StringCost(attachment.OriginalName) +
                    StringCost(attachment.MimeType) + StringCost(attachment.FileId) + StringCost(attachment.FilePath);
                if (estimate > maximumBytes) return false;
            }
            return estimate <= maximumBytes;
        }

        private static bool EstimateTrace(JToken root, long maximumBytes, ref long estimate)
        {
            JToken token = root;
            int depth = 0;
            // Traverse links instead of building a second tree or an unbounded stack for wide traces.
            while (token != null)
            {
                estimate += 96;
                var property = token as JProperty;
                if (property != null) estimate += StringCost(property.Name);
                var value = token as JValue;
                if (value != null)
                {
                    estimate += StringCost(value.Value as string);
                    var bytes = value.Value as byte[];
                    if (bytes != null) estimate += 24L + bytes.Length;
                }
                if (estimate > maximumBytes) return false;
                var container = token as JContainer;
                if (container != null && container.First != null)
                {
                    if (++depth > 64) return false;
                    token = container.First;
                    continue;
                }
                while (!ReferenceEquals(token, root) && token.Next == null) { token = token.Parent; depth--; }
                if (ReferenceEquals(token, root)) break;
                token = token.Next;
            }
            return true;
        }

        private sealed class PayloadLimitStream : Stream
        {
            private readonly Stream inner;
            private readonly long maximumBytes;
            private long written;
            internal PayloadLimitStream(Stream inner, long maximumBytes) { this.inner = inner; this.maximumBytes = maximumBytes; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => written;
            public override long Position { get => written; set => throw new NotSupportedException(); }
            public override void Flush() { inner.Flush(); }
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (count < 0 || written + count > maximumBytes) throw new InvalidDataException("Cache payload limit exceeded.");
                inner.Write(buffer, offset, count);
                written += count;
            }
            public override void WriteByte(byte value)
            {
                if (written >= maximumBytes) throw new InvalidDataException("Cache payload limit exceeded.");
                inner.WriteByte(value);
                written++;
            }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }

        internal static JsonSerializer CreateWarmSerializer()
        {
            var serializer = new JsonSerializer { MaxDepth = 32 };
            serializer.Converters.Add(new WarmListConverter<ChatMessage>(MaximumWarmMessages));
            serializer.Converters.Add(new WarmListConverter<ChatAttachment>(128));
            serializer.Converters.Add(new WarmListConverter<ChatToolCall>(128));
            return serializer;
        }

        internal sealed class WarmListConverter<T> : JsonConverter
        {
            private readonly int maximumCount;
            internal WarmListConverter(int maximumCount) { this.maximumCount = maximumCount; }
            public override bool CanConvert(Type objectType) { return objectType == typeof(List<T>); }
            public override bool CanWrite => false;
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) { throw new NotSupportedException(); }
            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return null;
                if (reader.TokenType != JsonToken.StartArray) throw new JsonSerializationException("Expected warm cache array.");
                var values = new List<T>();
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndArray) return values;
                    if (reader.TokenType == JsonToken.Comment) continue;
                    if (values.Count >= maximumCount) throw new JsonSerializationException("Warm cache item limit exceeded.");
                    values.Add(serializer.Deserialize<T>(reader));
                }
                throw new JsonSerializationException("Incomplete warm cache array.");
            }
        }

        public static List<ChatMessage> CloneMessages(IList<ChatMessage> messages)
        {
            if (messages == null) return null;
            return messages.Where(message => message != null).Select(message => new ChatMessage {
                Id = message.Id, Role = message.Role, Content = message.Content, RequestContext = message.RequestContext,
                DecisionChoices = (JObject)message.DecisionChoices?.DeepClone(),
                ClientMessageId = message.ClientMessageId, SyncHash = message.SyncHash, Model = message.Model,
                CreatedAt = message.CreatedAt, ReasoningProfile = message.ReasoningProfile, ThinkingMode = message.ThinkingMode,
                EnableSearch = message.EnableSearch, InternetMode = message.InternetMode,
                ReasoningContent = message.ReasoningContent, IsContextSummary = message.IsContextSummary, IsInterrupted = message.IsInterrupted,
                ToolCallId = message.ToolCallId, ProcessTrace = message.ProcessTrace?.DeepClone(),
                ResearchProgress = ResearchProgressState.Bounded(message.ResearchProgress),
                ToolCalls = message.ToolCalls?.Where(call => call != null).Select(call => new ChatToolCall {
                    Id = call.Id, Name = call.Name, Arguments = call.Arguments }).ToList(),
                Attachments = CloneAttachments(message.Attachments), AttachmentRefs = CloneAttachments(message.AttachmentRefs)
            }).ToList();
        }

        public static bool AreEquivalent(IReadOnlyList<ChatMessage> left, IReadOnlyList<ChatMessage> right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;
            for (int index = 0; index < left.Count; index++)
            {
                ChatMessage first = left[index], second = right[index];
                if (ReferenceEquals(first, second)) continue;
                if (first == null || second == null || first.Id != second.Id || first.Role != second.Role || first.Content != second.Content ||
                    first.ClientMessageId != second.ClientMessageId || first.SyncHash != second.SyncHash || first.Model != second.Model || !JToken.DeepEquals(first.DecisionChoices, second.DecisionChoices) ||
                    first.CreatedAt != second.CreatedAt || first.ReasoningProfile != second.ReasoningProfile || first.ThinkingMode != second.ThinkingMode ||
                    first.EnableSearch != second.EnableSearch || first.InternetMode != second.InternetMode ||
                    first.RequestContext != second.RequestContext || first.ReasoningContent != second.ReasoningContent ||
                    first.ToolCallId != second.ToolCallId || first.IsContextSummary != second.IsContextSummary || first.IsInterrupted != second.IsInterrupted ||
                    !Newtonsoft.Json.Linq.JToken.DeepEquals(first.ProcessTrace, second.ProcessTrace) ||
                    !EquivalentProgress(first.ResearchProgress, second.ResearchProgress) ||
                    !EquivalentAttachments(first.Attachments, second.Attachments) || !EquivalentAttachments(first.AttachmentRefs, second.AttachmentRefs))
                    return false;
                if (!EquivalentTools(first.ToolCalls, second.ToolCalls)) return false;
            }
            return true;
        }

        private static bool EquivalentTools(IList<ChatToolCall> left, IList<ChatToolCall> right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;
            for (int index = 0; index < left.Count; index++)
            {
                var first = left[index]; var second = right[index];
                if (ReferenceEquals(first, second)) continue;
                if (first == null || second == null || first.Id != second.Id || first.Name != second.Name || first.Arguments != second.Arguments) return false;
            }
            return true;
        }

        private static bool EquivalentProgress(ResearchProgressRecord left, ResearchProgressRecord right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || (left.Summary ?? "") != (right.Summary ?? "")) return false;
            var first = left.Steps ?? new ResearchProgressStep[0]; var second = right.Steps ?? new ResearchProgressStep[0];
            if (first.Length != second.Length) return false;
            for (int index = 0; index < first.Length; index++)
            {
                if (ReferenceEquals(first[index], second[index])) continue;
                if (first[index] == null || second[index] == null || first[index].Key != second[index].Key ||
                    (first[index].Role ?? "") != (second[index].Role ?? "") || (first[index].Status ?? "") != (second[index].Status ?? "") ||
                    (first[index].Detail ?? "") != (second[index].Detail ?? "") || (first[index].Content ?? "") != (second[index].Content ?? "") || first[index].Round != second[index].Round) return false;
            }
            return true;
        }

        private static bool EquivalentAttachments(IList<ChatAttachment> left, IList<ChatAttachment> right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;
            for (int index = 0; index < left.Count; index++)
            {
                var first = left[index]; var second = right[index];
                if (ReferenceEquals(first, second)) continue;
                if (first == null || second == null || first.Type != second.Type || first.FileId != second.FileId ||
                    first.FileName != second.FileName || first.OriginalName != second.OriginalName || first.MimeType != second.MimeType ||
                    first.Size != second.Size || first.FilePath != second.FilePath || first.LocalPath != second.LocalPath) return false;
            }
            return true;
        }

        private static List<ChatAttachment> CloneAttachments(IList<ChatAttachment> attachments)
        {
            return attachments?.Where(attachment => attachment != null).Select(attachment => new ChatAttachment {
                Type = attachment.Type, FileName = attachment.FileName, OriginalName = attachment.OriginalName,
                MimeType = attachment.MimeType, Size = attachment.Size, FileId = attachment.FileId,
                FilePath = attachment.FilePath, LocalPath = attachment.LocalPath, LocalFile = attachment.LocalFile }).ToList();
        }
    }
}
