using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using CX_RAI.Models;
using Windows.Storage;

namespace CX_RAI.Services
{
    public class ChatFolderService
    {
        private const string FolderCacheKeyPrefix = "RAI_FoldersCache_";
        private static readonly Lazy<ChatFolderService> _instance = new Lazy<ChatFolderService>(() => new ChatFolderService());
        public static ChatFolderService Instance => _instance.Value;
        private readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };

        private ChatFolderService()
        {
        }

        public List<ChatFolder> LoadFoldersFromCache(IList<SessionInfo> sessions)
        {
            try
            {
                string key = GetFolderCacheKey();
                if (string.IsNullOrEmpty(key))
                    return new List<ChatFolder>();
                string json = ApplicationData.Current.LocalSettings.Values[key] as string;
                var entries = JsonConvert.DeserializeObject<List<CachedFolder>>(json ?? string.Empty);
                if (entries == null)
                    return new List<ChatFolder>();
                var sessionsById = new Dictionary<string, SessionInfo>(StringComparer.Ordinal);
                foreach (SessionInfo session in sessions ?? new List<SessionInfo>())
                    if (!string.IsNullOrEmpty(session?.Id))
                        sessionsById[session.Id] = session;
                return entries.Select(entry => new ChatFolder
                {
                    Id = entry.Id,
                    Name = entry.Name,
                    SessionCount = entry.SessionCount,
                    IsExpanded = entry.IsExpanded,
                    Sessions = (entry.SessionIds ?? new List<string>())
                        .Where(id => sessionsById.ContainsKey(id))
                        .Select(id => sessionsById[id]).ToList()
                }).ToList();
            }
            catch
            {
                return new List<ChatFolder>();
            }
        }

        public void SaveFoldersToCache(IList<ChatFolder> folders)
        {
            try
            {
                string key = GetFolderCacheKey();
                if (string.IsNullOrEmpty(key))
                    return;
                var entries = (folders ?? new List<ChatFolder>()).Select(folder => new CachedFolder
                {
                    Id = folder.Id,
                    Name = folder.Name,
                    SessionCount = folder.SessionCount,
                    IsExpanded = folder.IsExpanded,
                    SessionIds = (folder.Sessions ?? new List<SessionInfo>())
                        .Where(session => !string.IsNullOrEmpty(session?.Id))
                        .Select(session => session.Id).ToList()
                }).ToList();
                ApplicationData.Current.LocalSettings.Values[key] = JsonConvert.SerializeObject(entries);
            }
            catch
            {
            }
        }

        private static string GetFolderCacheKey()
        {
            string scope = ServerConfig.GetCacheScope();
            if (string.IsNullOrEmpty(scope))
                return string.Empty;
            unchecked
            {
                int hash = 17;
                foreach (char character in scope)
                    hash = hash * 31 + character;
                return FolderCacheKeyPrefix + hash.ToString("X8");
            }
        }

        private sealed class CachedFolder
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public int SessionCount { get; set; }
            public bool IsExpanded { get; set; }
            public List<string> SessionIds { get; set; }
        }

        public async Task<List<ChatFolder>> GetFoldersAsync()
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using (var request = CreateRequest(HttpMethod.Get, "/conversation-folders"))
                    using (var response = await _httpClient.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            var result = JsonConvert.DeserializeObject<ChatFolderListResponse>(await response.Content.ReadAsStringAsync());
                            return result?.Folders ?? new List<ChatFolder>();
                        }

                        if ((response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                            response.StatusCode == System.Net.HttpStatusCode.Forbidden) && attempt == 0 &&
                            await AuthService.Instance.TryRefreshAuthenticationAsync())
                            continue;
                        return null;
                    }
                }
            }
            catch { }
            return null;
        }

        public async Task<ChatFolder> CreateFolderAsync(string name)
        {
            try
            {
                using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(
                    _httpClient,
                    () => CreateJsonRequest(HttpMethod.Post, "/conversation-folders", new { name }),
                    HttpCompletionOption.ResponseContentRead,
                    CancellationToken.None,
                    null))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    var result = JsonConvert.DeserializeObject<ChatFolderResponse>(await response.Content.ReadAsStringAsync());
                    return result?.Folder ?? (string.IsNullOrEmpty(result?.Id) ? null : new ChatFolder { Id = result.Id, Name = name });
                }
            }
            catch { }
            return null;
        }

        public async Task<bool> RenameFolderAsync(string folderId, string name)
        {
            return await SendFolderMutationAsync(new HttpMethod("PATCH"), folderId, new { name });
        }

        public async Task<bool> DeleteFolderAsync(string folderId)
        {
            return await SendFolderMutationAsync(HttpMethod.Delete, folderId, null);
        }

        public async Task<List<SessionInfo>> GetFolderSessionsAsync(string folderId)
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using (var request = CreateRequest(HttpMethod.Get, "/conversation-folders/" + Uri.EscapeDataString(folderId) + "/sessions?limit=100"))
                    using (var response = await _httpClient.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            var result = JsonConvert.DeserializeObject<FolderSessionsResponse>(await response.Content.ReadAsStringAsync());
                            return result?.Sessions ?? new List<SessionInfo>();
                        }

                        if ((response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                            response.StatusCode == System.Net.HttpStatusCode.Forbidden) && attempt == 0 &&
                            await AuthService.Instance.TryRefreshAuthenticationAsync())
                            continue;
                        return null;
                    }
                }
            }
            catch { }
            return null;
        }

        public async Task<bool> ReplaceFolderSessionsAsync(string folderId, List<string> sessionIds)
        {
            return await SendFolderMutationAsync(HttpMethod.Put, folderId, "/sessions", new { sessionIds = sessionIds ?? new List<string>() });
        }

        private Task<bool> SendFolderMutationAsync(HttpMethod method, string folderId, object body)
        {
            return SendFolderMutationAsync(method, folderId, string.Empty, body);
        }

        private async Task<bool> SendFolderMutationAsync(HttpMethod method, string folderId, string suffix, object body)
        {
            try
            {
                string path = "/conversation-folders/" + Uri.EscapeDataString(folderId) + suffix;
                using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(
                    _httpClient,
                    () => body == null ? CreateRequest(method, path) : CreateJsonRequest(method, path, body),
                    HttpCompletionOption.ResponseContentRead,
                    CancellationToken.None,
                    null))
                    return response.IsSuccessStatusCode;
            }
            catch { }
            return false;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, ServerConfig.GetServerUrl().TrimEnd('/') + "/api" + path);
            string token = ServerConfig.GetToken();
            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        private HttpRequestMessage CreateJsonRequest(HttpMethod method, string path, object body)
        {
            var request = CreateRequest(method, path);
            request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
            return request;
        }

        private sealed class ChatFolderListResponse
        {
            [JsonProperty("folders")]
            public List<ChatFolder> Folders { get; set; }
        }

        private sealed class ChatFolderResponse
        {
            [JsonProperty("folder")]
            public ChatFolder Folder { get; set; }
            [JsonProperty("id")]
            public string Id { get; set; }
        }

        private sealed class FolderSessionsResponse
        {
            [JsonProperty("sessions")]
            public List<SessionInfo> Sessions { get; set; }
        }
    }
}
