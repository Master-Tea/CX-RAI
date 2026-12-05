using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json;
using Windows.Storage;

namespace CX_RAI.Services
{
    public partial class ChatService
    {
        private static readonly Lazy<SessionMessageCache> MessageSnapshots = new Lazy<SessionMessageCache>(() =>
            new SessionMessageCache(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "SessionMessagesV2"),
                async (temporary, destination) => {
                    var file = await StorageFile.GetFileFromPathAsync(temporary).AsTask().ConfigureAwait(false);
                    await file.RenameAsync(Path.GetFileName(destination), NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                }));
        private readonly object _preloadLock = new object();
        private readonly HashSet<string> _clearedLegacyMessageScopes = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _clearedLegacyMessageSessions = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<List<ChatMessage>>> _sessionMessageRequests = new Dictionary<string, Task<List<ChatMessage>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, CancellationTokenSource> _preloadMessageRequests = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<ChatMessage>, SessionMessageCache.Version> _fetchedMessageVersions =
            new System.Runtime.CompilerServices.ConditionalWeakTable<List<ChatMessage>, SessionMessageCache.Version>();
        private Task _sessionPreload;
        private string _sessionPreloadScope;
        private readonly Dictionary<string, Task> _interactionPrefetches = new Dictionary<string, Task>(StringComparer.Ordinal);

        public Task PrefetchSessionAsync(string sessionId, bool localOnly = false)
        {
            string scope = ServerConfig.GetCacheScope();
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(scope)) return Task.CompletedTask;
            string key = scope + "\n" + sessionId;
            lock (_preloadLock)
            {
                if (_interactionPrefetches.TryGetValue(key, out Task pending)) return pending;
                // Pointer sweeps must not queue a sidebar's worth of network requests.
                if (_interactionPrefetches.Count >= 2) return Task.CompletedTask;
                var work = Task.Run(async () =>
                {
                    try
                    {
                        Func<bool> allowed = () => IsMessageCacheScopeCurrent(scope);
                        if (!allowed()) return;
                        var version = MessageSnapshots.Value.Capture(scope, sessionId);
                        var cached = await MessageSnapshots.Value.WarmAsync(version, true, CancellationToken.None, allowed).ConfigureAwait(false);
                        if (cached == SessionMessageCache.WarmResult.Missing)
                            cached = await WarmLegacySessionMessagesAsync(scope, sessionId, version, true, CancellationToken.None, allowed).ConfigureAwait(false);
                        if (cached != SessionMessageCache.WarmResult.Missing || localOnly || !allowed()) return;
                        var fetched = await FetchSessionMessagesForPreloadAsync(scope, sessionId, CancellationToken.None, allowed).ConfigureAwait(false);
                        if (fetched != null && allowed())
                            await SaveSessionMessagesForScopeAsync(scope, sessionId, fetched, version, true, true, allowed).ConfigureAwait(false);
                    }
                    catch (Exception error) { DiagnosticLog.Write("session_prefetch", "unavailable", 0, error.HResult); }
                    finally { lock (_preloadLock) _interactionPrefetches.Remove(key); }
                });
                _interactionPrefetches[key] = work;
                return work;
            }
        }

        public void TrimSessionMessageMemory()
        {
            if (MessageSnapshots.IsValueCreated) MessageSnapshots.Value.TrimMemory();
        }

        public bool TryGetSessionMessagesFromMemory(string sessionId, out List<ChatMessage> messages)
        {
            messages = null;
            if (string.IsNullOrWhiteSpace(sessionId)) return false;
            return MessageSnapshots.Value.TryGetMemory(ServerConfig.GetCacheScope(), sessionId, out messages);
        }

        private static bool IsMessageCacheScopeCurrent(string scope)
        {
            return !string.IsNullOrWhiteSpace(scope) && string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal);
        }

        private async Task<List<ChatMessage>> LoadSessionMessagesForScopeAsync(string scope, string sessionId, bool retainInMemory)
        {
            if (!IsMessageCacheScopeCurrent(scope)) return null;
            var cache = MessageSnapshots.Value;
            var version = cache.Capture(scope, sessionId);
            var messages = await cache.LoadAsync(version, retainInMemory).ConfigureAwait(false);
            if (!IsMessageCacheScopeCurrent(scope) || !cache.IsCurrent(version)) return null;
            if (messages != null) return messages;

            // Read the existing cache once, then migrate to collision-resistant names.
            messages = await ReadLegacySessionMessagesAsync(scope, sessionId).ConfigureAwait(false);
            if (messages == null || !IsMessageCacheScopeCurrent(scope)) return null;
            SessionMessageCache.Version accepted;
            List<ChatMessage> snapshot;
            if (CanReadLegacyMessageCache(scope, sessionId) && cache.TryStore(version, messages, retainInMemory, out accepted, out snapshot))
            {
                _ = cache.PersistAsync(accepted, snapshot);
                return messages;
            }
            List<ChatMessage> latest;
            return cache.TryGetMemory(scope, sessionId, out latest) ? latest : null;
        }

        private bool CanReadLegacyMessageCache(string scope, string sessionId)
        {
            lock (_preloadLock)
                return !_clearedLegacyMessageScopes.Contains(scope) && !_clearedLegacyMessageSessions.Contains(scope + "\n" + sessionId);
        }

        private void RevokeLegacyMessageCache(string scope, string sessionId = null)
        {
            lock (_preloadLock)
            {
                if (sessionId == null) _clearedLegacyMessageScopes.Add(scope);
                else _clearedLegacyMessageSessions.Add(scope + "\n" + sessionId);
            }
        }

        private async Task<List<ChatMessage>> ReadLegacySessionMessagesAsync(string scope, string sessionId)
        {
            if (!CanReadLegacyMessageCache(scope, sessionId)) return null;
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync(
                    SessionMessagesCacheFolderName + "_" + GetCacheScopeHash(scope)).AsTask().ConfigureAwait(false);
                var file = await folder.GetFileAsync(GetSessionMessagesCacheFileName(sessionId)).AsTask().ConfigureAwait(false);
                if ((await file.GetBasicPropertiesAsync().AsTask().ConfigureAwait(false)).Size > SessionMessageCache.MaximumPayloadBytes)
                    return null;
                string json = await FileIO.ReadTextAsync(file).AsTask().ConfigureAwait(false);
                var messages = Newtonsoft.Json.JsonConvert.DeserializeObject<List<ChatMessage>>(json);
                if (messages == null || messages.Any(message => message == null) || !CanReadLegacyMessageCache(scope, sessionId)) return null;
                NormalizeMessageAttachments(messages);
                return messages;
            }
            catch { return null; }
        }

        private Task SaveSessionMessagesForScopeAsync(string scope, string sessionId, List<ChatMessage> messages,
            SessionMessageCache.Version expected = null, bool retainInMemory = true, bool background = false, Func<bool> canContinue = null)
        {
            if (messages == null || !IsMessageCacheScopeCurrent(scope) || (canContinue != null && !canContinue())) return Task.CompletedTask;
            var cache = MessageSnapshots.Value;
            expected = expected ?? cache.Capture(scope, sessionId);
            // Admit the detached local snapshot before the first await. A second
            // local save supersedes this one instead of losing to a slow disk read.
            // Server refreshes already carry their original revision and merged
            // metadata, so a late refresh cannot overwrite a newer local turn.
            SessionMessageCache.Version accepted;
            List<ChatMessage> snapshot;
            bool stored = background
                ? cache.TryStore(expected, messages, retainInMemory, true, out accepted, out snapshot, canContinue)
                : cache.TryStore(expected, messages, retainInMemory, out accepted, out snapshot);
            // Return the queue task directly: an async frame would retain a
            // superseded detached snapshot while the coalesced latest save waits.
            if (stored) return cache.PersistAsync(accepted, snapshot);
            return Task.CompletedTask;
        }

        private Task<bool> SaveSessionMessagesForScopeWithResultAsync(string scope, string sessionId,
            List<ChatMessage> messages, SessionMessageCache.Version expected)
        {
            if (messages == null || !IsMessageCacheScopeCurrent(scope)) return Task.FromResult(false);
            var cache = MessageSnapshots.Value;
            expected = expected ?? cache.Capture(scope, sessionId);
            SessionMessageCache.Version accepted;
            List<ChatMessage> snapshot;
            if (!cache.TryStore(expected, messages, true, out accepted, out snapshot)) return Task.FromResult(false);
            return ObserveScopedPersistenceAsync(scope, cache.PersistWithResultAsync(accepted, snapshot));
        }

        private static async Task<bool> ObserveScopedPersistenceAsync(string scope, Task<bool> persistence)
        {
            return await persistence.ConfigureAwait(false) && IsMessageCacheScopeCurrent(scope);
        }

        public Task PreloadRecentSessionMessagesAsync(IEnumerable<SessionInfo> sessions,
            CancellationToken cancellationToken = default(CancellationToken), Func<bool> canContinue = null)
        {
            string scope = ServerConfig.GetCacheScope();
            if (string.IsNullOrWhiteSpace(scope)) return Task.CompletedTask;
            var availableSessions = sessions == null ? null : sessions.Where(session => session != null &&
                !string.IsNullOrWhiteSpace(session.Id) && !string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase)).ToList();
            var recent = (availableSessions ?? LoadSessionsFromCache()).Where(session => session != null && !string.IsNullOrWhiteSpace(session.Id) &&
                    !string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(session => ParseSessionTimestamp(session.UpdatedAt ?? session.CreatedAt))
                .GroupBy(session => session.Id, StringComparer.Ordinal).Select(group => group.First()).Take(SessionMessageCache.DiskCapacity)
                .Select(session => new SessionInfo { Id = session.Id, SessionKind = session.SessionKind }).ToList();
            lock (_preloadLock)
            {
                if (_sessionPreload != null && !_sessionPreload.IsCompleted && _sessionPreloadScope == scope) return _sessionPreload;
                _sessionPreloadScope = scope;
                _sessionPreload = Task.Run(() => PreloadRecentSessionMessagesCoreAsync(scope, recent, cancellationToken, canContinue));
                return _sessionPreload;
            }
        }

        private static DateTimeOffset ParseSessionTimestamp(string value)
        {
            DateTimeOffset timestamp;
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out timestamp)
                ? timestamp : DateTimeOffset.MinValue;
        }

        private async Task PreloadRecentSessionMessagesCoreAsync(string scope, List<SessionInfo> recent,
            CancellationToken cancellationToken, Func<bool> canContinue)
        {
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            try
            {
                budget.CancelAfter(TimeSpan.FromSeconds(30));
                CancellationToken token = budget.Token;
                Func<bool> allowed = () => !token.IsCancellationRequested && IsMessageCacheScopeCurrent(scope) &&
                    (canContinue == null || canContinue());
                if (!allowed()) return;
                if (recent.Count == 0)
                {
                    var available = await FetchPreloadSessionsAsync(scope, token, allowed).ConfigureAwait(false);
                    if (!allowed()) return;
                    if (available == null) return;
                    available = available.Where(session => session != null && !string.IsNullOrWhiteSpace(session.Id) &&
                            !string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (available.Count == 0) return;
                    recent = available.Where(session => session != null && !string.IsNullOrWhiteSpace(session.Id) &&
                            !string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(session => ParseSessionTimestamp(session.UpdatedAt ?? session.CreatedAt))
                        .GroupBy(session => session.Id, StringComparer.Ordinal).Select(group => group.First())
                        .Take(SessionMessageCache.DiskCapacity).ToList();
                }
                // One network fetch at a time on WP; missing bodies never delay a
                // cached first paint, and normal on-open refresh remains authoritative.
                for (int index = 0; index < recent.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!allowed()) return;
                    string sessionId = recent[index].Id;
                    bool retainInMemory = index < SessionMessageCache.MemoryCapacity;
                    var version = MessageSnapshots.Value.Capture(scope, sessionId);
                    var cached = await MessageSnapshots.Value.WarmAsync(version, retainInMemory, token, allowed).ConfigureAwait(false);
                    if (!allowed()) return;
                    if (cached == SessionMessageCache.WarmResult.Missing)
                        cached = await WarmLegacySessionMessagesAsync(scope, sessionId, version, retainInMemory, token, allowed).ConfigureAwait(false);
                    if (!allowed()) return;
                    if (cached == SessionMessageCache.WarmResult.Missing && recent[index].SessionKind != ImportedOfficialSessionKind)
                    {
                        var messages = await FetchSessionMessagesForPreloadAsync(scope, sessionId, token, allowed).ConfigureAwait(false);
                        if (!allowed()) return;
                        if (messages != null && MessageSnapshots.Value.IsCurrent(version))
                            await SaveSessionMessagesForScopeAsync(scope, sessionId, messages, version, retainInMemory, true, allowed).ConfigureAwait(false);
                    }
                    if (!allowed()) return;
                    await Task.Delay(75, token).ConfigureAwait(false);
                }
                if (!allowed()) return;
                // Do not prune from a cached sidebar list: an offline/partial list is not authoritative.
                // Each successful snapshot write independently enforces the 50-file disk ceiling.
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Session preload unavailable: " + error.GetType().Name); }
        }

        private async Task<SessionMessageCache.WarmResult> WarmLegacySessionMessagesAsync(string scope, string sessionId,
            SessionMessageCache.Version version, bool retainInMemory, CancellationToken token, Func<bool> allowed)
        {
            if (!CanReadLegacyMessageCache(scope, sessionId) || !allowed()) return SessionMessageCache.WarmResult.Skipped;
            string path = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path,
                SessionMessagesCacheFolderName + "_" + GetCacheScopeHash(scope), GetSessionMessagesCacheFileName(sessionId));
            List<ChatMessage> messages = null;
            bool oversized = false;
            await Task.Run(() => {
                token.ThrowIfCancellationRequested();
                if (!allowed() || !File.Exists(path)) return;
                oversized = new FileInfo(path).Length > SessionMessageCache.MaximumWarmPayloadBytes;
                if (oversized) return;
                try
                {
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var text = new StreamReader(file, Encoding.UTF8))
                    using (var reader = new JsonTextReader(text) { MaxDepth = 32 })
                    {
                        if (file.Length > SessionMessageCache.MaximumWarmPayloadBytes || !allowed()) { oversized = true; return; }
                        messages = SessionMessageCache.CreateWarmSerializer().Deserialize<List<ChatMessage>>(reader);
                        if (reader.Read() || messages == null || messages.Any(message => message == null)) messages = null;
                    }
                }
                catch (JsonException) { messages = null; }
                catch (IOException) { messages = null; }
            }, token).ConfigureAwait(false);
            if (oversized || !allowed()) return SessionMessageCache.WarmResult.Skipped;
            if (messages == null) return SessionMessageCache.WarmResult.Missing;
            if (!CanReadLegacyMessageCache(scope, sessionId)) return SessionMessageCache.WarmResult.Skipped;
            NormalizeMessageAttachments(messages);
            await SaveSessionMessagesForScopeAsync(scope, sessionId, messages, version, retainInMemory, true, allowed).ConfigureAwait(false);
            return SessionMessageCache.WarmResult.Present;
        }

        private async Task<List<SessionInfo>> FetchPreloadSessionsAsync(string scope, CancellationToken token, Func<bool> allowed)
        {
            string url = ServerConfig.GetServerUrl().TrimEnd('/') + "/api/sessions?limit=50";
            return await FetchPreloadResponseAsync(scope, url, token, allowed, reader => {
                var serializer = SessionMessageCache.CreateWarmSerializer();
                serializer.Converters.Add(new SessionMessageCache.WarmListConverter<SessionInfo>(SessionMessageCache.DiskCapacity));
                var result = serializer.Deserialize<SessionListResponse>(reader);
                if (reader.Read() || result?.Sessions == null) return null;
                return (result.Pinned ?? new List<SessionInfo>()).Concat(result.Sessions).ToList();
            }).ConfigureAwait(false);
        }

        private async Task<List<ChatMessage>> FetchSessionMessagesForPreloadAsync(string scope, string sessionId,
            CancellationToken token, Func<bool> allowed)
        {
            string key = scope + "\n" + sessionId;
            using (var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                lock (_preloadLock)
                {
                    if (_sessionMessageRequests.ContainsKey(key) || _preloadMessageRequests.ContainsKey(key)) return null;
                    _preloadMessageRequests[key] = requestCancellation;
                }
                try
                {
                    string url = ServerConfig.GetServerUrl().TrimEnd('/') + "/api/sessions/" + Uri.EscapeDataString(sessionId) + "/messages";
                    return await FetchPreloadResponseAsync(scope, url, requestCancellation.Token, allowed, reader => {
                        var serializer = SessionMessageCache.CreateWarmSerializer();
                        if (!reader.Read()) return null;
                        List<ChatMessage> messages;
                        if (reader.TokenType == JsonToken.StartArray) messages = serializer.Deserialize<List<ChatMessage>>(reader);
                        else if (reader.TokenType == JsonToken.StartObject) messages = serializer.Deserialize<SessionMessagesResponse>(reader)?.Messages;
                        else return null;
                        if (reader.Read() || messages == null || messages.Any(message => message == null)) return null;
                        NormalizeMessageAttachments(messages);
                        return messages;
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
                finally
                {
                    lock (_preloadLock)
                    {
                        CancellationTokenSource current;
                        if (_preloadMessageRequests.TryGetValue(key, out current) && ReferenceEquals(current, requestCancellation))
                            _preloadMessageRequests.Remove(key);
                    }
                }
            }
        }

        private async Task<T> FetchPreloadResponseAsync<T>(string scope, string url, CancellationToken token,
            Func<bool> allowed, Func<JsonTextReader, T> deserialize) where T : class
        {
            if (!allowed()) return null;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(_httpClient, () => {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (!allowed()) throw new OperationCanceledException();
                        return CreateRequest(HttpMethod.Get, url);
                    }, HttpCompletionOption.ResponseHeadersRead, timeout.Token, HandleUnauthorized, cancelRefreshWait: true).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode || !allowed() ||
                            response.Content.Headers.ContentLength > SessionMessageCache.MaximumWarmPayloadBytes) return null;
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var payload = new MemoryStream())
                        {
                            var buffer = new byte[8192];
                            int count = 0;
                            while (true)
                            {
                                if (!allowed()) return null;
                                int read = await input.ReadAsync(buffer, 0,
                                    Math.Min(buffer.Length, SessionMessageCache.MaximumWarmPayloadBytes - count + 1), timeout.Token).ConfigureAwait(false);
                                if (read == 0) break;
                                count += read;
                                if (count > SessionMessageCache.MaximumWarmPayloadBytes) return null;
                                payload.Write(buffer, 0, read);
                            }
                            timeout.Token.ThrowIfCancellationRequested();
                            if (!allowed()) return null;
                            payload.Position = 0;
                            using (var text = new StreamReader(payload, Encoding.UTF8))
                            using (var reader = new JsonTextReader(text) { MaxDepth = 32 })
                                return deserialize(reader);
                        }
                    }
                }
                // End this speculative pass on its request deadline instead of queuing
                // another request (and possibly another shared authentication refresh).
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException("Session preload request exceeded its time budget.");
                }
                catch (JsonException) { return null; }
                catch (IOException) { return null; }
            }
        }

        private async Task<List<ChatMessage>> FetchSessionMessagesForCacheAsync(string scope, string sessionId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = scope + "\n" + sessionId;
            Task<List<ChatMessage>> pending;
            CancellationTokenSource warming;
            lock (_preloadLock)
            {
                _preloadMessageRequests.TryGetValue(key, out warming);
                if (!_sessionMessageRequests.TryGetValue(key, out pending))
                {
                    pending = FetchSessionMessagesCoreAsync(scope, sessionId);
                    _sessionMessageRequests[key] = pending;
                    _ = RemoveSessionMessageRequestAsync(key, pending);
                }
            }
            if (warming != null) try { warming.Cancel(); } catch (ObjectDisposedException) { }
            if (!cancellationToken.CanBeCanceled) return await pending.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false) != pending)
                    throw new OperationCanceledException(cancellationToken);
                return await pending.ConfigureAwait(false);
            }
        }

        private async Task RemoveSessionMessageRequestAsync(string key, Task<List<ChatMessage>> pending)
        {
            try { await pending.ConfigureAwait(false); } catch { }
            lock (_preloadLock)
            {
                Task<List<ChatMessage>> current;
                if (_sessionMessageRequests.TryGetValue(key, out current) && ReferenceEquals(current, pending))
                    _sessionMessageRequests.Remove(key);
            }
        }

        private async Task<List<ChatMessage>> FetchSessionMessagesCoreAsync(string scope, string sessionId)
        {
            if (!IsMessageCacheScopeCurrent(scope)) return null;
            string url = ServerConfig.GetServerUrl().TrimEnd('/') + "/api/sessions/" + Uri.EscapeDataString(sessionId) + "/messages";
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
            using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(_httpClient, () => {
                timeout.Token.ThrowIfCancellationRequested();
                if (!IsMessageCacheScopeCurrent(scope)) throw new OperationCanceledException();
                return CreateRequest(System.Net.Http.HttpMethod.Get, url);
            }, System.Net.Http.HttpCompletionOption.ResponseContentRead, timeout.Token, HandleUnauthorized).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode || !IsMessageCacheScopeCurrent(scope)) return null;
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var token = Newtonsoft.Json.Linq.JToken.Parse(json);
                var array = token as Newtonsoft.Json.Linq.JArray ?? (token as Newtonsoft.Json.Linq.JObject)?["messages"] as Newtonsoft.Json.Linq.JArray;
                if (array == null) return null;
                var messages = array.ToObject<List<ChatMessage>>();
                if (messages == null || messages.Any(message => message == null)) return null;
                NormalizeMessageAttachments(messages);
                return messages;
            }
        }
    }
}
