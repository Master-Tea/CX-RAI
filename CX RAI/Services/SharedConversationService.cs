using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using CX_RAI.Models;
using CX_RAI.Views;
namespace CX_RAI.Services
{
    public static class SharedConversationService
    {
        private static bool Showing;
        private static Uri PendingActivation;
        public static async Task ResumePendingAsync()
        {
            if (Showing || PendingActivation == null || !ServerConfig.IsLoggedIn()) return;
            Uri activation = PendingActivation;
            PendingActivation = null;
            await OpenAsync(activation);
        }
        public static async Task OpenAsync(Uri activation)
        {
            if (Showing) return;
            Showing = true;
            try
            {
                var query = new WwwFormUrlDecoder(activation.Query);
                string key = query.GetFirstValueByName("key");
                string origin = query.GetFirstValueByName("origin").TrimEnd('/');
                Uri server;
                if (!Regex.IsMatch(key ?? "", @"^[A-Za-z0-9_-]{43}$") ||
                    !Uri.TryCreate(origin, UriKind.Absolute, out server) || server.Scheme != "https" ||
                    !string.IsNullOrEmpty(server.UserInfo) || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
                    throw new InvalidOperationException(UiText.T("分享链接格式不正确。"));
                bool known = string.Equals(origin, ServerConfig.GetServerUrl().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
                    (server.IsDefaultPort && (server.Host == "rai.rick.sarl" || server.Host == "rai.rick.quest" || server.Host == "rai.000339.xyz") && server.AbsolutePath == "/");
                if (!known) throw new InvalidOperationException(UiText.T("分享来源不是当前服务器或 RAI 官方站点，请在浏览器核实来源后打开。"));
                // Anonymous isolated request: never send the current account's credentials to a URI from activation.
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 * 1024 * 1024 })
                using (var body = new StringContent(new JObject { ["key"] = key }.ToString(), Encoding.UTF8, "application/json"))
                using (var response = await client.PostAsync(origin + "/api/shares/read", body))
                {
                    DiagnosticLog.Write("share", "read", 0, (int)response.StatusCode);
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.T("分享已过期、撤销或暂时无法读取。"));
                    var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                    var panel = new StackPanel();
                    panel.Children.Add(new TextBlock { Text = UiText.T("只读快照 · 不会自动导入或执行任何工具"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
                    foreach (var message in data["messages"] as JArray ?? new JArray())
                    {
                        var block = new StackPanel();
                        block.Children.Add(new TextBlock { Text = message.Value<string>("role") == "user" ? UiText.T("用户") : "RAI", FontWeight = Windows.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
                        block.Children.Add(new TextBlock { Text = message.Value<string>("content") ?? "", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        panel.Children.Add(new Border { Child = block, Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1), BorderBrush = Application.Current.Resources["SystemControlForegroundBaseLowBrush"] as Windows.UI.Xaml.Media.Brush });
                    }
                    bool sameServer = string.Equals(origin, ServerConfig.GetServerUrl().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
                    panel.Children.Add(new TextBlock { Text = sameServer
                        ? UiText.T("无需登录即可阅读；登录后可选择导入自己的对话列表并继续交流。")
                        : UiText.T("请在分享来源的 RAI Web 登录并导入，或先在 CX RAI 设置相同的服务器。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
                    var dialog = new ContentDialog {
                        Title = new TextBlock { Text = data.Value<string>("title") ?? UiText.T("分享的对话"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 },
                        Content = new ScrollViewer { Content = panel, MaxHeight = 540 },
                        PrimaryButtonText = sameServer ? (ServerConfig.IsLoggedIn() ? UiText.T("导入并继续") : UiText.T("登录后导入")) : UiText.T("关闭"),
                        SecondaryButtonText = sameServer ? UiText.T("关闭") : string.Empty
                    };
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary || !sameServer) return;
                    if (!ServerConfig.IsLoggedIn())
                    {
                        PendingActivation = activation;
                        (Window.Current.Content as Frame)?.Navigate(typeof(LoginPage));
                        return;
                    }
                    await ImportAsync(origin, key);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("share", ex.GetType().Name);
                await new ContentDialog { Title = UiText.T("无法打开分享"), Content = ex is InvalidOperationException ? ex.Message : UiText.T("链接无效或网络异常，请稍后重试。"), PrimaryButtonText = UiText.T("关闭") }.ShowAsync();
            }
            finally { Showing = false; }
        }

        private static async Task ImportAsync(string origin, string key)
        {
            string account = FileLibraryService.AccountContext;
            if (!ServerConfig.IsLoggedIn() || !string.Equals(origin, ServerConfig.GetServerUrl().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.T("登录状态或服务器已变化，请重新打开分享。"));
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) })
            using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(client, () => {
                if (account != FileLibraryService.AccountContext || !string.Equals(origin, ServerConfig.GetServerUrl().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiText.T("账号或服务器已变化，请重新打开分享。"));
                var request = new HttpRequestMessage(HttpMethod.Post, origin + "/api/shares/import");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerConfig.GetToken());
                ClientIdentity.AddHeaders(request);
                request.Content = new StringContent(new JObject { ["key"] = key }.ToString(), Encoding.UTF8, "application/json");
                return request;
            }, HttpCompletionOption.ResponseContentRead, CancellationToken.None, () => { }))
            {
                if (account != FileLibraryService.AccountContext) throw new InvalidOperationException(UiText.T("账号已变化，请重新打开分享。"));
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.T("无法导入，请检查登录状态或分享是否已过期。"));
                var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                var session = data["session"]?.ToObject<SessionInfo>();
                if (session == null || string.IsNullOrEmpty(session.Id)) throw new InvalidOperationException(UiText.T("服务器未返回有效的导入对话。"));
                var frame = Window.Current.Content as Frame;
                if (frame == null) return;
                if (!(frame.Content is MainPage)) frame.Navigate(typeof(MainPage));
                (frame.Content as MainPage)?.OpenImportedSession(session);
            }
        }
    }
}
