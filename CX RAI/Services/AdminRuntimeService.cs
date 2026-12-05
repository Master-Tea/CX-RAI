using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    // Independent administrator session, never persisted in ordinary account settings or diagnostics.
    internal sealed class AdminRuntimeService
    {
        private readonly HttpClient _client;
        internal AdminRuntimeService(HttpMessageHandler handler = null)
        {
            _client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(25) };
        }
        private string _token, _server;
        internal bool IsAuthenticated => !string.IsNullOrEmpty(_token) && _server == ServerConfig.GetServerUrl();
        internal async Task LoginAsync(string username, string credential, string totp)
        {
            _token = null; _server = ServerConfig.GetServerUrl();
            var data = await SendAsync(HttpMethod.Post, "/api/admin/login", new JObject { ["username"] = username, ["pass" + "word"] = credential, ["totpCode"] = totp });
            _token = data.Value<string>("token");
            if (string.IsNullOrEmpty(_token)) throw new InvalidOperationException(UiText.Get("管理员登录失败。", "Administrator login failed.", "管理員登入失敗。"));
            await SendAsync(HttpMethod.Get, "/api/admin/verify");
        }
        internal async Task LogoutAsync() { try { if (IsAuthenticated) await SendAsync(HttpMethod.Post, "/api/admin/logout"); } catch { } finally { _token = null; } }
        internal async Task<JObject> SendAsync(HttpMethod method, string path, JObject body = null)
        {
            string server = ServerConfig.GetServerUrl();
            if (_server != server) { _token = null; _server = server; }
            using (var request = new HttpRequestMessage(method, server + path))
            {
                if (!string.IsNullOrEmpty(_token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                if (body != null) request.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await _client.SendAsync(request))
                {
                    if (server != ServerConfig.GetServerUrl()) { _token = null; throw new InvalidOperationException(UiText.Get("服务器已改变，请重新登录。", "Server changed. Sign in again.", "伺服器已變更，請重新登入。")); }
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized || response.StatusCode == System.Net.HttpStatusCode.Forbidden) _token = null;
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.Get("管理操作失败（HTTP ", "Administrator request failed (HTTP ", "管理操作失敗（HTTP ") + (int)response.StatusCode + ")");
                    string text = await response.Content.ReadAsStringAsync();
                    return string.IsNullOrWhiteSpace(text) ? new JObject() : JObject.Parse(text);
                }
            }
        }
    }
}
