using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;
using CX_RAI.Views;
using CXRemote;

namespace CX_RAI.Services
{
    public static class NativeConversationService
    {
        private static bool opening;
        public static async Task OpenAsync(Uri activation)
        {
            if (opening) return;
            opening = true;
            try
            {
                string origin = ServerConfig.GetServerUrl(), token = ServerConfig.GetToken(), scope = ServerConfig.GetCacheScope();
                string id = NativeConversationLink.Parse(activation, origin);
                if (id == null) throw new InvalidOperationException(UiText.T("云对话链接无效或不是当前服务器；不会切换服务器或授权目录。"));
                if (!ServerConfig.IsLoggedIn()) throw new InvalidOperationException(UiText.T("请先在 CX RAI 登录与 Web 相同的账号，然后重新打开此链接。"));
                if (RemoteCredentialPolicy.NeedsRefresh(token, DateTimeOffset.UtcNow))
                {
                    bool refreshed = await AuthService.Instance.TryRefreshAuthenticationAsync();
                    string next = ServerConfig.GetToken();
                    if (!refreshed || origin != ServerConfig.GetServerUrl() || scope != ServerConfig.GetCacheScope() ||
                        !RemoteCredentialPolicy.SameSession(token, next))
                        throw new InvalidOperationException(UiText.T("登录续期未完成或账号已改变，请重新打开链接。"));
                    token = next;
                }
                // Confirm ownership using the CURRENT account against the pinned origin. Not a share import.
                using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) })
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                {
                    int offset = 0;
                    while (offset >= 0)
                    using (var request = new HttpRequestMessage(HttpMethod.Get, origin + "/api/sessions?limit=100&offset=" + offset))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        ClientIdentity.AddHeaders(request);
                        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token))
                        {
                            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.T("无法核实此云对话的账号权限，请检查登录。"));
                            using (var input = await response.Content.ReadAsStreamAsync())
                            using (var output = new MemoryStream())
                            {
                                var buffer = new byte[8192]; int length;
                                while ((length = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token)) > 0)
                                {
                                    if (output.Length + length > 4 * 1024 * 1024) throw new InvalidOperationException(UiText.T("云对话列表过大，请在 CX RAI 内打开该对话。"));
                                    output.Write(buffer, 0, length);
                                }
                                var data = JObject.Parse(Encoding.UTF8.GetString(output.ToArray()));
                                var owned = (data["sessions"] as JArray ?? new JArray()).Concat(data["pinned"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault(s => s.Value<string>("id") == id);
                                if (origin != ServerConfig.GetServerUrl() || token != ServerConfig.GetToken() || scope != ServerConfig.GetCacheScope())
                                    throw new InvalidOperationException(UiText.T("登录状态已改变，请重新打开链接。"));
                                if (owned == null)
                                {
                                    offset = NativeConversationLink.NextOffset(offset, (data["sessions"] as JArray)?.Count ?? 0,
                                        data["hasMore"]?.Type == JTokenType.Boolean && data.Value<bool>("hasMore"));
                                    continue;
                                }
                                var session = owned.ToObject<SessionInfo>();
                                var frame = Window.Current.Content as Frame;
                                if (frame == null) throw new InvalidOperationException(UiText.T("主窗口不可用。"));
                                if (!(frame.Content is MainPage)) frame.Navigate(typeof(MainPage));
                                // ChatPage restores the existing local binding by this ORIGINAL cloud ID.
                                // Never import a read-only copy or apply the server's working_directory value as a grant.
                                (frame.Content as MainPage)?.OpenImportedSession(session);
                                Window.Current.Activate();
                                return;
                            }
                        }
                    }
                    throw new InvalidOperationException(UiText.T("当前账号中未找到此云对话；请确认两端是同一账号。"));
                }
            }
            catch (Exception ex)
            {
                try { await new ContentDialog { Title = UiText.T("无法打开原生云对话"), Content = ex is InvalidOperationException ? ex.Message : UiText.T("网络异常；没有授予目录或工具权限。"), CloseButtonText = UiText.T("关闭") }.ShowAsync(); } catch { }
            }
            finally { opening = false; }
        }
    }
}
