using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;
namespace CX_RAI.Services
{
    public static class FileLibraryService
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
        public static string AccountContext => ServerConfig.GetServerUrl() + "|" + ServerConfig.GetEmail();
        public static async Task<JObject> RequestAsync(HttpMethod method, string relativePath, CancellationToken ct)
        {
            string account = AccountContext;
            using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(Client, () => {
                if (account != AccountContext) throw new OperationCanceledException();
                var request = new HttpRequestMessage(method, ServerConfig.GetServerUrl().TrimEnd('/') + "/api/files" + relativePath);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerConfig.GetToken());
                ClientIdentity.AddHeaders(request); return request;
            }, HttpCompletionOption.ResponseContentRead, ct, () => { }))
            {
                ct.ThrowIfCancellationRequested();
                if (account != AccountContext) throw new OperationCanceledException();
                var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException(data.Value<string>("error") ?? "文件请求失败，请重试");
                DiagnosticLog.Write("files", method.Method, data["files"] is JArray files ? files.Count : 0, (int)response.StatusCode);
                return data;
            }
        }
        public static ChatAttachment AsAttachment(JObject file)
        {
            string id = file.Value<string>("id");
            if (string.IsNullOrWhiteSpace(id) || id.Contains("/") || id.Contains("\\") || id.Contains("..")) throw new InvalidOperationException("无效的文件标识");
            return new ChatAttachment { FileId = id, FileName = file.Value<string>("fileName"), OriginalName = file.Value<string>("originalName"),
                MimeType = file.Value<string>("mimeType"), Size = file.Value<long>("size"), Type = file.Value<string>("type") ?? "document", FilePath = "/api/uploads/" + Uri.EscapeDataString(id) };
        }
    }
}
