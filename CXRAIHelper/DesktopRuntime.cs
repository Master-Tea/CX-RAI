using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using CXDesktop;

namespace CXRAIHelper
{
    internal sealed class DesktopSelectionResult
    {
        internal bool Success;
        internal string Content, Error;
    }

    internal sealed class DesktopRequestException : InvalidOperationException
    {
        internal readonly HttpStatusCode Status;
        internal DesktopRequestException(HttpStatusCode status) : base(HelperUiText.T("服务器返回 ") + (int)status) { Status = status; }
    }

    // Network work and scheduling belong to the ordinary-user helper, never its UWP view.
    internal static class DesktopRuntime
    {
        private static readonly object Gate = new object();
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        private static readonly Random Random = new Random();
        private static readonly Func<DesktopRuntimeConfig, CancellationToken, Task<string>> RefreshExchange = RefreshUsingCookiesAsync;
        private static DesktopRuntimeStore _store;
        private static DesktopRuntimeConfig _config;
        private static CancellationTokenSource _authorization = new CancellationTokenSource();
        private static FileSystemWatcher _watcher;
        private static Timer _timer;
        private static int _ticking;
        private static bool _keepRunning;
        private static DateTime _nextLocal = DateTime.MinValue, _nextAi = DateTime.MinValue;
        private static string[] _quotes = new string[0];
        private static int _quote;
        private static string _translationSession;
        internal static string LoginMessage => HelperUiText.T("登录状态已失效，请打开 CX RAI 重新登录。");
        internal static bool KeepAlive
        {
            get { lock (Gate) return _keepRunning; }
        }

        internal static void Revoke()
        {
            _store?.Revoke();
            Stop();
        }

        internal static void Start(string directory)
        {
            _store = new DesktopRuntimeStore(directory);
            _watcher = new FileSystemWatcher(directory, "desktop-runtime.*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            _watcher.Created += (s, e) => ConfigurationChanged();
            _watcher.Changed += (s, e) => ConfigurationChanged();
            _watcher.Deleted += (s, e) => ConfigurationChanged();
            _watcher.Renamed += (s, e) => ConfigurationChanged();
            _watcher.EnableRaisingEvents = true;
            ReloadAsync().GetAwaiter().GetResult();
            _timer = new Timer(async _ =>
            {
                if (Interlocked.Exchange(ref _ticking, 1) != 0) return;
                try { await ReloadAsync(); await TickAsync(DateTime.UtcNow); }
                catch { /* No token, selected text or provider body in helper diagnostics. */ }
                finally { Volatile.Write(ref _ticking, 0); }
            }, null, 0, 1000);
        }

        private static void ConfigurationChanged()
        {
            lock (Gate)
            {
                if (!_store.IsCurrent(_config))
                {
                    _authorization.Cancel();
                    _config = null;
                }
            }
            _ = ReloadAsync(true);
        }

        private static async Task ReloadAsync(bool force = false)
        {
            lock (Gate) if (!force && _store.IsCurrent(_config)) return;
            DesktopRuntimeConfig config;
            try { config = await _store.ReadAsync(); } catch { return; }
            lock (Gate)
            {
                if (!_store.IsCurrent(config)) return;
                _keepRunning = config.KeepRunning;
                if (_store.IsCurrent(_config)) { _config = config; return; }
                _authorization.Cancel();
                _authorization = new CancellationTokenSource();
                _config = config;
                _translationSession = config.TranslationSession;
                _quotes = config.Quotes.OrderBy(_ => Random.Next()).ToArray();
                _quote = 0;
                if (_nextLocal == DateTime.MinValue) _nextLocal = DateTime.UtcNow.AddMinutes(Random.Next(3, 6));
                if (_nextAi == DateTime.MinValue) _nextAi = DateTime.UtcNow.AddMinutes(Random.Next(15, 31));
            }
        }

        internal static void Stop()
        {
            _watcher?.Dispose(); _watcher = null;
            _timer?.Dispose(); _timer = null;
            lock (Gate) { _authorization.Cancel(); _config = null; _keepRunning = false; }
        }

        private static CancellationTokenSource BeginRequest(out DesktopRuntimeConfig config, CancellationToken cancellationToken)
        {
            lock (Gate)
            {
                config = _config;
                if (!_store.IsCurrent(config) || string.IsNullOrWhiteSpace(config.Token)) throw new InvalidOperationException(LoginMessage);
                return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _authorization.Token);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(DesktopRuntimeConfig config, HttpMethod method, string path, object body, CancellationToken token)
        {
            config = await RefreshCredentialAsync(config, false, token);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (!_store.IsCurrent(config)) throw new OperationCanceledException();
                using (var request = new HttpRequestMessage(method, config.Origin.TrimEnd('/') + path))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.Token);
                    foreach (var header in config.Headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    if (body != null) request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Encoding.UTF8, "application/json");
                    var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || !_store.IsCurrent(config))
                    { response.Dispose(); throw new OperationCanceledException(); }
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        response.Dispose();
                        if (attempt > 0) throw new InvalidOperationException(LoginMessage);
                        config = await RefreshCredentialAsync(config, true, token);
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                    { var status = response.StatusCode; response.Dispose(); throw new DesktopRequestException(status); }
                    return response;
                }
            }
            throw new InvalidOperationException(LoginMessage);
        }

        internal static async Task<DesktopRuntimeConfig> RefreshCredentialAsync(DesktopRuntimeConfig expected, bool force, CancellationToken token)
        {
            if (!force && !CXRemote.RemoteCredentialPolicy.NeedsRefresh(expected.Token, DateTimeOffset.UtcNow)) return expected;
            using (await _store.LockRefreshAsync(token))
            {
                var latest = await _store.ReadAsync();
                if (latest == null || latest.Revision != expected.Revision || latest.Origin != expected.Origin || latest.Account != expected.Account)
                    throw new OperationCanceledException();
                if (latest.Token != expected.Token && CXRemote.RemoteCredentialPolicy.SameSession(expected.Token, latest.Token) &&
                    !CXRemote.RemoteCredentialPolicy.NeedsRefresh(latest.Token, DateTimeOffset.UtcNow)) return latest;
                if (!force && !CXRemote.RemoteCredentialPolicy.NeedsRefresh(latest.Token, DateTimeOffset.UtcNow)) return latest;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(30));
                    string refreshed = await RefreshExchange(latest, deadline.Token);
                    if (!CXRemote.RemoteCredentialPolicy.SameSession(latest.Token, refreshed)) throw new InvalidOperationException(LoginMessage);
                    if (!_store.IsCurrent(latest)) throw new OperationCanceledException();
                    var next = CXRemote.RemoteJson.Decode<DesktopRuntimeConfig>(CXRemote.RemoteJson.Encode(latest));
                    next.Token = refreshed;
                    await _store.SaveAsync(next);
                    if (!_store.IsCurrent(next)) throw new OperationCanceledException();
                    lock (Gate) if (_store.IsCurrent(_config)) _config = next;
                    return next;
                }
            }
        }

        private static async Task<string> RefreshUsingCookiesAsync(DesktopRuntimeConfig config, CancellationToken token)
        {
            using (var filter = new Windows.Web.Http.Filters.HttpBaseProtocolFilter { AllowAutoRedirect = false })
            using (var client = new Windows.Web.Http.HttpClient(filter))
            using (var request = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(config.Origin.TrimEnd('/') + "/api/auth/refresh")))
            {
                request.Headers.Append("X-RAI-Refresh", "1");
                request.Headers.Append("Origin", config.Origin);
                request.Headers.Append("Cache-Control", "no-store");
                foreach (var header in config.Headers) request.Headers.TryAppendWithoutValidation(header.Key, header.Value);
                string fingerprint, deviceName;
                config.Headers.TryGetValue("X-RAI-Device-Fingerprint", out fingerprint);
                config.Headers.TryGetValue("X-RAI-Device-Name", out deviceName);
                request.Content = new Windows.Web.Http.HttpStringContent(new JavaScriptSerializer().Serialize(new { fingerprint, deviceName }), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                using (var response = await client.SendRequestAsync(request).AsTask(token))
                {
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(LoginMessage);
                    string json = await response.Content.ReadAsStringAsync().AsTask(token);
                    var result = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                    object success;
                    if (!result.TryGetValue("success", out success) || !(success is bool) || !(bool)success || string.IsNullOrWhiteSpace(Field(result, "token"))) throw new InvalidOperationException(LoginMessage);
                    return Field(result, "token");
                }
            }
        }

        private static async Task<Dictionary<string, object>> ReadJsonAsync(HttpResponseMessage response, CancellationToken token)
        {
            using (token.Register(() => response.Dispose()))
            {
                string body = await response.Content.ReadAsStringAsync();
                token.ThrowIfCancellationRequested();
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
            }
        }

        internal static async Task<DesktopSelectionResult> SelectAsync(string action, string text, string input, string output, Action<string> partial, CancellationToken token)
        {
            try
            {
                await ReloadAsync();
                DesktopRuntimeConfig config;
                using (var request = BeginRequest(out config, token))
                {
                    request.CancelAfter(TimeSpan.FromSeconds(120));
                    bool translate = action == "translate";
                    if (translate ? !config.Translate : !config.Explain) throw new InvalidOperationException(HelperUiText.T("划词功能已关闭。"));
                    text = (text ?? "").Trim();
                    int limit = translate ? 3000 : 1500;
                    if (text.Length > limit) text = text.Substring(0, limit);
                    string rejectedSession = null;
                    for (int attempt = 0; attempt < (translate ? 2 : 1); attempt++)
                    {
                        string session = null;
                        try
                        {
                            string path;
                            object body;
                            if (translate)
                            {
                                session = await TranslationSessionAsync(config, request.Token, rejectedSession);
                                string prompt = "请把下面的文本从" + SelectionHookService.LanguageName(input) + "翻译成" + SelectionHookService.LanguageName(output) + "。只输出译文本身，不要添加解释。\n\n" + text;
                                path = "/api/chat/stream";
                                body = new { sessionId = session, messages = new[] { new { role = "user", content = prompt } }, model = "auto", internetMode = false, thinkingMode = false, temperature = 0.3, max_tokens = 2000, memoryMode = "off", agentMode = "off", client_file_execution = false, workdir_configured = false };
                            }
                            else
                            {
                                path = "/api/selection-explanations/stream";
                                body = new { selectedText = text, context = "", formulas = new string[0], uiLanguage = config.UiLanguage, sessionId = "", clientRequestId = Guid.NewGuid().ToString() };
                            }
                            DesktopSelectionResult result;
                            using (var response = await SendAsync(config, HttpMethod.Post, path, body, request.Token))
                                result = await ReadSelectionAsync(config, response, partial, request.Token);
                            if (translate && result.Success)
                            {
                                try { using (var response = await SendAsync(config, HttpMethod.Put, "/api/sessions/" + Uri.EscapeDataString(session), new { title = "划词翻译" }, request.Token)) { } }
                                catch { /* Keep a completed translation even if restoring its title fails. */ }
                            }
                            return result;
                        }
                        catch (DesktopRequestException ex) when (translate && attempt == 0 && (ex.Status == HttpStatusCode.NotFound || ex.Status == HttpStatusCode.Forbidden))
                        { rejectedSession = session; lock (Gate) _translationSession = null; }
                    }
                    throw new InvalidOperationException(HelperUiText.T("翻译请求失败，请重试。"));
                }
            }
            catch (OperationCanceledException) { return new DesktopSelectionResult { Error = token.IsCancellationRequested ? HelperUiText.T("请求已取消。") : HelperUiText.T("请求已取消或超时；请确认登录状态后重试。") }; }
            catch (Exception ex) { return new DesktopSelectionResult { Error = ex is InvalidOperationException ? ex.Message : HelperUiText.T("网络请求失败，请重试。") }; }
        }

        private static string Field(Dictionary<string, object> entry, string key)
        { object value; return entry.TryGetValue(key, out value) ? value as string : null; }

        private static async Task<DesktopSelectionResult> ReadSelectionAsync(DesktopRuntimeConfig config, HttpResponseMessage response, Action<string> partial, CancellationToken token)
        {
            using (var stream = await response.Content.ReadAsStreamAsync())
            using (token.Register(() => stream.Dispose()))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var answer = new StringBuilder();
                bool incomplete = false;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    string line = await reader.ReadLineAsync();
                    if (line == null) { incomplete = true; break; }
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;
                    var entry = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(data);
                    string type = Field(entry, "type");
                    if (type == "done")
                    {
                        object degraded;
                        incomplete |= entry.TryGetValue("degraded", out degraded) && true.Equals(degraded);
                        break;
                    }
                    if (type == "error") { incomplete = true; break; }
                    if (type == "stream_warning") incomplete = true;
                    if (type != "content") continue;
                    answer.Append(Field(entry, "content") ?? Field(entry, "delta") ?? Field(entry, "text"));
                    partial?.Invoke(answer.ToString());
                }
                token.ThrowIfCancellationRequested();
                if (!_store.IsCurrent(config)) throw new OperationCanceledException();
                return new DesktopSelectionResult
                {
                    Success = !incomplete && answer.Length > 0, Content = answer.ToString(),
                    Error = incomplete ? HelperUiText.T("生成未完成") : answer.Length > 0 ? null : HelperUiText.T("没有收到结果。")
                };
            }
        }

        private static async Task<string> TranslationSessionAsync(DesktopRuntimeConfig config, CancellationToken token, string rejected)
        {
            string session;
            lock (Gate) session = _translationSession;
            if (!string.IsNullOrEmpty(session)) return session;
            using (var response = await SendAsync(config, HttpMethod.Get, "/api/sessions?limit=50", null, token))
            {
                var list = await ReadJsonAsync(response, token);
                foreach (string key in new[] { "pinned", "sessions" })
                {
                    object items;
                    if (!list.TryGetValue(key, out items) || !(items is object[])) continue;
                    foreach (var item in (object[])items)
                    {
                        var entry = item as Dictionary<string, object>;
                        if (entry != null && Field(entry, "id") != rejected && (Field(entry, "title") == "划词翻译" ||
                            key == "pinned" && Field(entry, "session_kind") == "temporary_saved" && string.IsNullOrEmpty(Field(entry, "title"))))
                        { session = Field(entry, "id"); break; }
                    }
                    if (!string.IsNullOrEmpty(session)) break;
                }
            }
            if (string.IsNullOrEmpty(session))
            {
                using (var response = await SendAsync(config, HttpMethod.Post, "/api/sessions", new { title = "划词翻译", model = "auto", session_kind = "temporary_saved" }, token))
                {
                    var created = await ReadJsonAsync(response, token);
                    session = Field(created, "sessionId") ?? Field(created, "session_id") ?? Field(created, "id");
                    object nested;
                    if (session == null && created.TryGetValue("session", out nested) && nested is Dictionary<string, object>) session = Field((Dictionary<string, object>)nested, "id");
                }
                if (string.IsNullOrEmpty(session)) throw new InvalidOperationException(HelperUiText.T("无法创建翻译会话，请检查登录状态。"));
            }
            try { using (var response = await SendAsync(config, HttpMethod.Post, "/api/sessions/" + Uri.EscapeDataString(session) + "/pin", new { pinned = true }, token)) { } }
            catch (DesktopRequestException) { /* Pinning cannot block a translation. */ }
            lock (Gate) if (_store.IsCurrent(config)) _translationSession = session;
            return session;
        }

        internal static async Task TickAsync(DateTime now)
        {
            DesktopRuntimeConfig config;
            string quote = null;
            bool ai = false;
            lock (Gate)
            {
                config = _config;
                if (!_store.IsCurrent(config) || !config.PetEnabled || config.ChatterFrequency == "off" || DesktopPet.IsBusy) return;
                if (now >= _nextLocal && (config.ChatterFrequency == "local" || config.ChatterFrequency == "both") && _quotes.Length > 0)
                { quote = _quotes[_quote++ % _quotes.Length]; _nextLocal = now.AddMinutes(Random.Next(3, 6)); }
                if (now >= _nextAi && (config.ChatterFrequency == "ai" || config.ChatterFrequency == "both"))
                { ai = true; _nextAi = now.AddMinutes(Random.Next(15, 31)); }
            }
            if (quote != null) DesktopPet.ShowBubble(quote);
            if (!ai) return;
            using (var request = BeginRequest(out config, CancellationToken.None))
            {
                request.CancelAfter(TimeSpan.FromSeconds(30));
                using (var response = await SendAsync(config, HttpMethod.Get, "/api/pet/chitchat", null, request.Token))
                {
                    var result = await ReadJsonAsync(response, request.Token);
                    string text = Field(result, "text");
                    if (_store.IsCurrent(config) && !string.IsNullOrWhiteSpace(text)) DesktopPet.ShowBubble(text);
                }
            }
        }
    }
}
