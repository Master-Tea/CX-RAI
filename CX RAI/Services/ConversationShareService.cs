using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class ConversationShareService
    {
        private static bool Showing;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64 * 1024 };

        public static async Task ShowAsync(SessionInfo session, bool revoke)
        {
            if (Showing || session == null || string.IsNullOrEmpty(session.Id) || CustomLocalChatService.IsLocalSession(session) || !ConversationSharePolicy.IsShareableKind(session.SessionKind)) return;
            Showing = true;
            string origin = ServerConfig.GetServerUrl().TrimEnd('/');
            string account = FileLibraryService.AccountContext;
            try
            {
                // Consent precedes the mutation: links are bearer access to a public snapshot.
                var confirm = new ContentDialog
                {
                    Title = revoke ? UiText.T("撤销分享") : UiText.T("分享对话"),
                    Content = revoke ? UiText.T("撤销后，已发出的分享链接将无法查看。是否继续？")
                        : UiText.T("将生成有效期 7 天的公开只读快照，持有链接的人均可查看用户问题与 RAI 正文。不会分享思考、工具记录、系统提示词或附件文件，但正文可能仍包含个人信息，请先检查。创建新链接会替换旧链接。"),
                    PrimaryButtonText = revoke ? UiText.T("撤销链接") : UiText.T("创建分享"), SecondaryButtonText = UiText.T("取消")
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                if (account != FileLibraryService.AccountContext) throw new OperationCanceledException();
                Uri server;
                if (!Uri.TryCreate(origin, UriKind.Absolute, out server) || server.Scheme != "https" ||
                    !string.IsNullOrEmpty(server.UserInfo) || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
                    throw new InvalidOperationException(UiText.T("分享需要安全的 HTTPS 服务器地址。"));
                string url = origin + "/api/sessions/" + Uri.EscapeDataString(session.Id) + "/share";
                using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(Client, () =>
                {
                    if (account != FileLibraryService.AccountContext) throw new OperationCanceledException();
                    var request = new HttpRequestMessage(revoke ? HttpMethod.Delete : HttpMethod.Post, url);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerConfig.GetToken());
                    ClientIdentity.AddHeaders(request);
                    if (!revoke) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                    return request;
                }, HttpCompletionOption.ResponseContentRead, CancellationToken.None, () => { }))
                {
                    if (account != FileLibraryService.AccountContext) throw new OperationCanceledException();
                    DiagnosticLog.Write("share", revoke ? "revoke" : "create", 0, (int)response.StatusCode);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException(response.StatusCode == System.Net.HttpStatusCode.NotFound
                            ? UiText.T("当前服务器尚不支持分享，或该对话已删除。") : UiText.T("分享操作未成功，请检查登录状态后重试。"));
                    var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                    if (revoke)
                    {
                        await new ContentDialog { Title = UiText.T("已撤销分享"), Content = UiText.T("旧链接已失效。"), PrimaryButtonText = UiText.T("关闭") }.ShowAsync();
                        return;
                    }
                    string key = data.Value<string>("key");
                    if (!Regex.IsMatch(key ?? "", @"^[A-Za-z0-9_-]{43}$")) throw new InvalidOperationException(UiText.T("服务器返回的分享链接无效。"));
                    // Never launch or copy a server-supplied arbitrary URL. Use the configured origin and validated key.
                    string link = origin + "/share.html#" + key;
                    var panel = new StackPanel();
                    panel.Children.Add(new TextBlock { Text = UiText.T("链接 7 天有效；可从会话更多菜单随时撤销。接收方可在网页查看，或通过网页打开 CX RAI。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
                    var linkBox = new TextBox { Text = link, IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
                    Windows.UI.Xaml.Automation.AutomationProperties.SetName(linkBox, UiText.T("分享链接"));
                    panel.Children.Add(linkBox);
                    var result = await new ContentDialog { Title = UiText.T("分享已创建"), Content = panel, PrimaryButtonText = UiText.T("复制链接"), SecondaryButtonText = UiText.T("关闭") }.ShowAsync();
                    if (result == ContentDialogResult.Primary && account == FileLibraryService.AccountContext)
                    {
                        var package = new DataPackage(); package.SetText(link); Clipboard.SetContent(package);
                    }
                }
            }
            catch (OperationCanceledException) { /* Account/server changed. Do not expose a stale link. */ }
            catch (Exception ex)
            {
                DiagnosticLog.Write("share", ex.GetType().Name);
                if (account == FileLibraryService.AccountContext)
                    await new ContentDialog { Title = UiText.T("分享操作未完成"), Content = ex is InvalidOperationException ? ex.Message : UiText.T("网络或服务异常，请稍后重试。"), PrimaryButtonText = UiText.T("关闭") }.ShowAsync();
            }
            finally { Showing = false; }
        }
    }
}
