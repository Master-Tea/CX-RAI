using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Storage;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public sealed class CustomLocalChatService
    {
        public const string SessionKind = "custom_local";
        private const string SessionIdPrefix = "local-custom-";
        private const string StorageFolderName = "CustomApiConversations";
        private const string SessionIndexFileName = "sessions.json";
        private static readonly Lazy<CustomLocalChatService> _instance = new Lazy<CustomLocalChatService>(() => new CustomLocalChatService());
        private readonly Lazy<SessionMessageCache> _messageMemory = new Lazy<SessionMessageCache>(() =>
            new SessionMessageCache(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "CustomLocalMessageMemory"),
                (temporary, destination) => Task.CompletedTask));
        private int _prefetchCount;
        private readonly SemaphoreSlim _migrationGate = new SemaphoreSlim(1, 1);

        public static CustomLocalChatService Instance => _instance.Value;

        private CustomLocalChatService()
        {
        }

        public static bool IsLocalSession(SessionInfo session)
        {
            return string.Equals(session?.SessionKind, SessionKind, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsLocalSessionId(string sessionId)
        {
            return !string.IsNullOrWhiteSpace(sessionId) &&
                sessionId.StartsWith(SessionIdPrefix, StringComparison.OrdinalIgnoreCase);
        }

        public async Task<List<SessionInfo>> GetSessionsAsync()
        {
            await _migrationGate.WaitAsync();
            try
            {
            var sessions = await LoadSessionIndexAsync();
            string scope = ServerConfig.GetCacheScope();
            foreach (var session in sessions.Where(item => item.CloudSyncScope == null || item.CloudSyncScope == scope))
            {
                if (!ServerConfig.IsLoggedIn() || scope != ServerConfig.GetCacheScope()) break;
                if (session.CloudSyncScope == null)
                {
                    session.CloudSyncScope = scope;
                    await SaveSessionIndexAsync(sessions);
                }
                var messages = await GetMessagesAsync(session.Id);
                if (!messages.Any(message => string.IsNullOrEmpty(message.SyncHash))) continue;
                try
                {
                    await ChatService.Instance.SyncCustomApiMessagesAsync(session.Id, session.Model, messages);
                    if (scope == ServerConfig.GetCacheScope()) await SaveMessagesAsync(session.Id, messages);
                }
                catch { DiagnosticLog.Write("custom_sync", "legacy_sync_failed"); }
            }
            return sessions.Where(session => session.CloudSyncScope == null || session.CloudSyncScope == scope)
                .OrderByDescending(session => session.UpdatedAt ?? string.Empty).ToList();
            }
            finally { _migrationGate.Release(); }
        }

        public async Task<SessionInfo> GetSessionAsync(string sessionId)
        {
            if (!IsLocalSessionId(sessionId))
                return null;

            var sessions = await LoadSessionIndexAsync();
            return sessions.FirstOrDefault(session => string.Equals(session.Id, sessionId, StringComparison.Ordinal)
                && (session.CloudSyncScope == null || session.CloudSyncScope == ServerConfig.GetCacheScope()));
        }

        public async Task<SessionInfo> CreateSessionAsync(string title, string model)
        {
            var session = new SessionInfo
            {
                Id = SessionIdPrefix + Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(title) ? "新对话" : title,
                Model = model,
                SessionKind = SessionKind,
                CloudSyncScope = ServerConfig.GetCacheScope(),
                UpdatedAt = DateTimeOffset.UtcNow.ToString("o")
            };
            var sessions = await LoadSessionIndexAsync();
            sessions.Add(session);
            await SaveSessionIndexAsync(sessions);
            await SaveMessagesAsync(session.Id, new List<ChatMessage>());
            return session;
        }

        public async Task<SessionInfo> ImportSessionAsync(string title, string model, List<ChatMessage> messages)
        {
            var session = await CreateSessionAsync(title, model);
            if (session == null)
                return null;

            await SaveMessagesAsync(session.Id, messages ?? new List<ChatMessage>());
            return session;
        }

        public Task<List<ChatMessage>> GetMessagesAsync(string sessionId) => ReadMessagesAsync(sessionId, false);

        private async Task<List<ChatMessage>> ReadMessagesAsync(string sessionId, bool prefetch)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return new List<ChatMessage>();

            string scope = ServerConfig.GetCacheScope();
            if (IsLocalSessionId(sessionId) && await GetSessionAsync(sessionId) == null) return new List<ChatMessage>();
            var cache = _messageMemory.Value;
            if (cache.TryGetMemory(scope, sessionId, out List<ChatMessage> memory)) return memory;
            var version = cache.Capture(scope, sessionId);
            try
            {
                StorageFolder folder = await GetStorageFolderAsync(false);
                if (folder == null)
                    return new List<ChatMessage>();

                StorageFile file = await folder.GetFileAsync(GetMessagesFileName(sessionId));
                if (prefetch && (await file.GetBasicPropertiesAsync()).Size > SessionMessageCache.MaximumWarmPayloadBytes)
                    return new List<ChatMessage>();
                string json = await FileIO.ReadTextAsync(file);
                var messages = await Task.Run(() => JsonConvert.DeserializeObject<List<ChatMessage>>(json) ?? new List<ChatMessage>());
                if (scope == ServerConfig.GetCacheScope())
                {
                    if (!cache.IsCurrent(version) && cache.TryGetMemory(scope, sessionId, out memory)) return memory;
                    cache.TryStore(version, messages, true, true, out _, out _);
                }
                return messages;
            }
            catch
            {
                return new List<ChatMessage>();
            }
        }

        public async Task PrefetchMessagesAsync(string sessionId)
        {
            if (Interlocked.Increment(ref _prefetchCount) > 2)
            {
                Interlocked.Decrement(ref _prefetchCount);
                return;
            }
            try { await ReadMessagesAsync(sessionId, true); }
            finally { Interlocked.Decrement(ref _prefetchCount); }
        }

        public void TrimMessageMemory()
        {
            if (_messageMemory.IsValueCreated) _messageMemory.Value.TrimMemory();
        }

        public async Task SaveMessagesAsync(string sessionId, List<ChatMessage> messages)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || messages == null)
                return;

            foreach (var message in messages)
                if (string.IsNullOrEmpty(message.ClientMessageId)) message.ClientMessageId = Guid.NewGuid().ToString("N");

            StorageFolder folder = await GetStorageFolderAsync(true);
            StorageFile file = await folder.CreateFileAsync(GetMessagesFileName(sessionId), CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, JsonConvert.SerializeObject(messages));
            var cache = _messageMemory.Value;
            await cache.ClearAsync(ServerConfig.GetCacheScope(), sessionId);
            cache.TryStore(cache.Capture(ServerConfig.GetCacheScope(), sessionId), messages, true, true, out _, out _);

            var sessions = await LoadSessionIndexAsync();
            var session = sessions.FirstOrDefault(item => string.Equals(item.Id, sessionId, StringComparison.Ordinal));
            if (session != null)
            {
                session.UpdatedAt = DateTimeOffset.UtcNow.ToString("o");
                var lastMessage = messages.LastOrDefault(message =>
                    !string.IsNullOrWhiteSpace(message?.Content) && !message.IsToolHistory && !message.IsContextSummary);
                session.LastMessage = lastMessage?.Content;
                await SaveSessionIndexAsync(sessions);
            }
        }

        public async Task<bool> DeleteSessionAsync(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return false;

            var sessions = await LoadSessionIndexAsync();
            int removed = sessions.RemoveAll(item => string.Equals(item.Id, sessionId, StringComparison.Ordinal));
            if (removed == 0)
                return false;

            await SaveSessionIndexAsync(sessions);
            try
            {
                StorageFolder folder = await GetStorageFolderAsync(false);
                StorageFile file = await folder.GetFileAsync(GetMessagesFileName(sessionId));
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
            if (_messageMemory.IsValueCreated) await _messageMemory.Value.ClearAsync(ServerConfig.GetCacheScope(), sessionId);
            return true;
        }

        public async Task<bool> RenameSessionAsync(string sessionId, string title)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(title))
                return false;

            var sessions = await LoadSessionIndexAsync();
            var session = sessions.FirstOrDefault(item => string.Equals(item.Id, sessionId, StringComparison.Ordinal));
            if (session == null)
                return false;

            session.Title = title;
            await SaveSessionIndexAsync(sessions);
            return true;
        }

        public async Task<int> ClearAsync()
        {
            if (_messageMemory.IsValueCreated) _messageMemory.Value.RevokeMemory(ServerConfig.GetCacheScope());
            try
            {
                StorageFolder folder = await GetStorageFolderAsync(false);
                if (folder == null)
                    return 0;

                var files = await folder.GetFilesAsync();
                int count = (int)files.Count;
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private static string GetMessagesFileName(string sessionId)
        {
            return Uri.EscapeDataString(sessionId) + ".json";
        }

        private async Task<List<SessionInfo>> LoadSessionIndexAsync()
        {
            try
            {
                StorageFolder folder = await GetStorageFolderAsync(false);
                if (folder == null)
                    return new List<SessionInfo>();

                StorageFile file = await folder.GetFileAsync(SessionIndexFileName);
                string json = await FileIO.ReadTextAsync(file);
                var sessions = JsonConvert.DeserializeObject<List<SessionInfo>>(json) ?? new List<SessionInfo>();
                sessions.RemoveAll(session => !IsLocalSession(session) || string.IsNullOrWhiteSpace(session.Id));
                return sessions;
            }
            catch
            {
                return new List<SessionInfo>();
            }
        }

        private async Task SaveSessionIndexAsync(List<SessionInfo> sessions)
        {
            StorageFolder folder = await GetStorageFolderAsync(true);
            StorageFile file = await folder.CreateFileAsync(SessionIndexFileName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, JsonConvert.SerializeObject(sessions ?? new List<SessionInfo>()));
        }

        private static async Task<StorageFolder> GetStorageFolderAsync(bool create)
        {
            try
            {
                return create
                    ? await ApplicationData.Current.LocalFolder.CreateFolderAsync(StorageFolderName, CreationCollisionOption.OpenIfExists)
                    : await ApplicationData.Current.LocalFolder.GetFolderAsync(StorageFolderName);
            }
            catch
            {
                return null;
            }
        }
    }
}
