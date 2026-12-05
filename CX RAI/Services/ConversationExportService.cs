using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;
using Windows.Storage.Streams;

namespace CX_RAI.Services
{
    public sealed class ConversationExportResult
    {
        public bool IsSigned { get; set; }
    }

    public static class ConversationExportService
    {
        private static readonly HttpClient HttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public static async Task ExportOfficialAsync(StorageFile file, string sessionId, bool asJson)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));
            if (string.IsNullOrWhiteSpace(sessionId))
                throw new ArgumentException(UiText.T("会话标识不能为空。"), nameof(sessionId));

            string token = ServerConfig.GetToken();
            if (string.IsNullOrWhiteSpace(token))
            {
                if (!await AuthService.Instance.TryRefreshAuthenticationAsync())
                    throw new InvalidOperationException(UiText.T("请先登录后再导出官方对话。"));
                token = ServerConfig.GetToken();
                if (string.IsNullOrWhiteSpace(token))
                    throw new InvalidOperationException(UiText.T("请先登录后再导出官方对话。"));
            }

            OfficialExportAttempt attempt = await SendOfficialExportRequestAsync(sessionId, asJson, token);
            if (attempt.Unauthorized && await AuthService.Instance.TryRefreshAuthenticationAsync())
            {
                string refreshedToken = ServerConfig.GetToken();
                if (!string.IsNullOrWhiteSpace(refreshedToken))
                    attempt = await SendOfficialExportRequestAsync(sessionId, asJson, refreshedToken);
            }
            if (string.IsNullOrWhiteSpace(attempt.Content))
                throw new InvalidOperationException(attempt.ErrorMessage ?? UiText.T("无法从服务器导出对话，请稍后重试。"));

            await WriteTextAsync(file, attempt.Content);
        }

        public static async Task<ConversationExportResult> ExportThirdPartyJsonAsync(StorageFile file, string title, string model, IList<ChatMessage> messages)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));

            var payload = new JObject();
            payload["title"] = string.IsNullOrWhiteSpace(title) ? UiText.T("新对话") : title.Trim();
            payload["model"] = model ?? string.Empty;
            payload["messages"] = BuildMessages(messages);
            payload["crf_verify"] = ServerConfig.GetCrfVerifyUrl();

            string jsonWithoutSignature = payload.ToString(Formatting.Indented);
            string contentHash = ComputeSha256Hex(RemoveSignatureLines(CrfSignatureService.Normalize(jsonWithoutSignature)));

            CrfSignatureData signature = await CrfSignatureService.TrySignAsync(null, contentHash);
            if (signature != null)
                payload["crf_signature"] = "v1." + signature.KeyId + "." + signature.Signature + "." +
                    signature.Timestamp.ToString(CultureInfo.InvariantCulture);

            await WriteTextAsync(file, payload.ToString(Formatting.Indented));
            return new ConversationExportResult { IsSigned = signature != null };
        }

        private static JArray BuildMessages(IList<ChatMessage> messages)
        {
            var result = new JArray();
            foreach (ChatMessage message in messages ?? new List<ChatMessage>())
            {
                if (message == null)
                    continue;

                bool isUser = string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase);
                bool isAssistant = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase);
                if (!isUser && !isAssistant)
                    continue;

                string content = (message.Content ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
                if (string.IsNullOrWhiteSpace(content))
                    continue;

                var entry = new JObject();
                entry["role"] = isUser ? "user" : "assistant";
                entry["content"] = content;
                result.Add(entry);
            }
            return result;
        }

        private static string RemoveSignatureLines(string content)
        {
            string[] lines = content.Split('\n');
            return string.Join("\n", lines.Where(line =>
                line.IndexOf("crf_signature", StringComparison.Ordinal) < 0 &&
                line.IndexOf("crf_verify", StringComparison.Ordinal) < 0));
        }

        private static async Task<OfficialExportAttempt> SendOfficialExportRequestAsync(string sessionId, bool asJson, string token)
        {
            string url = ServerConfig.GetServerUrl().TrimEnd('/') + "/api/sessions/" +
                Uri.EscapeDataString(sessionId) + "/export-crf" + (asJson ? "?format=json" : string.Empty);
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                ClientIdentity.AddHeaders(request);
                using (HttpResponseMessage response = await HttpClient.SendAsync(request))
                {
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        return new OfficialExportAttempt { Unauthorized = true };
                    if (!response.IsSuccessStatusCode)
                    {
                        string body = await TryReadBodyAsync(response);
                        return new OfficialExportAttempt
                        {
                            ErrorMessage = UiText.T("服务器返回 ") + (int)response.StatusCode +
                                (string.IsNullOrWhiteSpace(body) ? string.Empty : "：" + body)
                        };
                    }

                    string json = await response.Content.ReadAsStringAsync();
                    JObject result = JsonConvert.DeserializeObject<JObject>(json);
                    if (result == null)
                        return new OfficialExportAttempt { ErrorMessage = UiText.T("服务器响应无法解析。") };

                    if (!(result.Value<bool?>("success") ?? true))
                        return new OfficialExportAttempt { ErrorMessage = GetServerErrorMessage(result) };

                    string content = result.Value<string>("content");
                    if (content == null && result["data"] is JObject data)
                        content = data.Value<string>("content");
                    return new OfficialExportAttempt { Content = content };
                }
            }
        }

        private static string GetServerErrorMessage(JObject result)
        {
            string message = result.Value<string>("message");
            if (string.IsNullOrWhiteSpace(message))
                message = result.Value<string>("error");
            return string.IsNullOrWhiteSpace(message) ? UiText.T("服务器拒绝了导出请求。") : message;
        }

        private static async Task<string> TryReadBodyAsync(HttpResponseMessage response)
        {
            try
            {
                return await response.Content.ReadAsStringAsync();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ComputeSha256Hex(string content)
        {
            IBuffer contentBuffer = CryptographicBuffer.ConvertStringToBinary(content, BinaryStringEncoding.Utf8);
            IBuffer hash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).HashData(contentBuffer);
            return CryptographicBuffer.EncodeToHexString(hash).ToLowerInvariant();
        }

        private static async Task WriteTextAsync(StorageFile file, string content)
        {
            using (var stream = await file.OpenStreamForWriteAsync())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                stream.SetLength(0);
                await writer.WriteAsync(content);
                await writer.FlushAsync();
            }
        }

        private sealed class OfficialExportAttempt
        {
            public bool Unauthorized { get; set; }
            public string Content { get; set; }
            public string ErrorMessage { get; set; }
        }
    }
}
