using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>上下文压缩结果。</summary>
    internal sealed class ContextCompressionResult
    {
        public bool Success { get; set; }
        public string Error { get; set; }
        /// <summary>压缩后的新消息列表（摘要 + 最近消息）。</summary>
        public List<ChatMessage> Messages { get; set; }
        public int CompressedMessageCount { get; set; }
        /// <summary>摘要接口不可用时是否退化为本地提取式摘要。</summary>
        public bool UsedFallback { get; set; }
    }

    /// <summary>
    /// 长对话上下文压缩：把较早的消息交给模型归纳成结构化摘要，
    /// 之后用「摘要 + 最近消息」继续对话，避免超出模型上下文窗口。
    /// 摘要以带 <see cref="ChatMessage.IsContextSummary"/> 标记的 system 消息存在会话中，
    /// 再次压缩时会把旧摘要与新消息合并成新摘要。
    /// </summary>
    internal static class ContextCompressionService
    {
        /// <summary>压缩时保留原文的最近消息条数（保证当前任务细节不丢失）。</summary>
        public const int KeepRecentMessages = 12;

        /// <summary>没有历史摘要时，至少要有这么多条候选消息才值得压缩。</summary>
        public const int MinimumMessagesToCompress = 6;

        /// <summary>估算 token 超过该值时，发送前自动压缩上下文。</summary>
        public const int ContextWindowTokens = 272000;
        public const int AutoCompressThresholdTokens = 258000;

        /// <summary>中英文混合场景下较保守的字符/token 估算比。</summary>
        private const int EstimateCharsPerToken = 2;

        private const int MaxMessageCharsInTranscript = 2000;
        private const int MaxTranscriptChars = 48000;
        private const int MaxFallbackSummaryChars = 4000;

        private const string SummarySystemPrompt =
            "你是对话历史压缩器。请把用户提供的对话记录压缩成结构化摘要，必须保留：" +
            "1) 用户的目标、偏好与约束；2) 已完成的文件/文档操作与结果（文件名、关键改动、生成内容要点）；" +
            "3) 尚未完成的任务与待办；4) 重要事实、结论与决策。要求：使用简体中文，条目式，" +
            "省略寒暄与重复内容，不要编造未出现的信息，长度控制在 800 字以内。直接输出摘要正文，不要添加额外说明。";

        private static readonly HttpClient HttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };

        // ── 估算 ─────────────────────────────────────────────────────────────

        internal static int EstimateTokens(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;
            return Encoding.UTF8.GetByteCount(text);
        }

        internal static int EstimateTokens(IEnumerable<ChatMessage> messages)
        {
            if (messages == null)
                return 0;
            int chars = 0;
            foreach (ChatMessage message in messages)
            {
                if (message == null)
                    continue;
                chars += 20; // 每条消息的固定开销
                chars += (message.Content ?? string.Empty).Length;
                if (message.ToolCalls != null)
                    foreach (ChatToolCall call in message.ToolCalls)
                        chars += (call?.Name ?? string.Empty).Length + (call?.Arguments ?? string.Empty).Length;
                if (message.Attachments != null)
                    foreach (ChatAttachment attachment in message.Attachments)
                        chars += (attachment?.FileName ?? string.Empty).Length + (attachment?.OriginalName ?? string.Empty).Length;
            }
            return chars;
        }

        internal static int EstimateTokens(IEnumerable<JObject> messages)
        {
            if (messages == null)
                return 0;
            int chars = 0;
            foreach (JObject message in messages)
            {
                if (message == null)
                    continue;
                chars += 20;
                chars += (message.Value<string>("content") ?? string.Empty).Length;
                if (message["tool_calls"] is JArray toolCalls)
                {
                    foreach (JToken call in toolCalls)
                    {
                        chars += (call.SelectToken("function.name")?.Value<string>() ?? string.Empty).Length;
                        chars += (call.SelectToken("function.arguments")?.Value<string>() ?? string.Empty).Length;
                    }
                }
            }
            return chars / EstimateCharsPerToken;
        }

        // ── 触发判断 ─────────────────────────────────────────────────────────

        internal static bool ShouldAutoCompress(List<ChatMessage> messages, string model = null)
        {
            int threshold = string.IsNullOrEmpty(model) ? AutoCompressThresholdTokens : RuntimeModelCatalog.Resolve(model).SoftLimit;
            return CanCompress(messages) && EstimateTokens(messages) >= threshold;
        }

        internal static bool CanCompress(List<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
                return false;

            int summaryIndex = FindSummaryIndex(messages);
            int start = summaryIndex + 1;
            int cut = messages.Count - KeepRecentMessages;
            if (cut <= start)
                return false;

            // 已有摘要时允许把新消息并入摘要；没有摘要时要求达到最小候选数。
            return summaryIndex >= 0 || cut - start >= MinimumMessagesToCompress;
        }

        internal static int FindSummaryIndex(List<ChatMessage> messages)
        {
            if (messages == null)
                return -1;
            for (int index = 0; index < messages.Count; index++)
                if (messages[index]?.IsContextSummary == true)
                    return index;
            return -1;
        }

        // ── 压缩 ─────────────────────────────────────────────────────────────

        /// <summary>
        /// 执行一次压缩：把「已有摘要（如有）+ 较早消息」归纳为新摘要，保留最近消息原文。
        /// 失败时返回 Success=false 且不修改输入列表。
        /// </summary>
        internal static async Task<ContextCompressionResult> CompressAsync(
            CustomApiConfig api,
            List<ChatMessage> messages,
            CancellationToken cancellationToken)
        {
            if (api?.IsConfigured != true)
                return Failed("自定义 API 未配置，无法压缩上下文。");
            if (messages == null || messages.Count == 0)
                return Failed("当前对话没有可压缩的消息。");

            messages = SkillPromptPolicy.PrepareHistory(messages);

            int summaryIndex = FindSummaryIndex(messages);
            int start = summaryIndex + 1;
            int cut = messages.Count - KeepRecentMessages;
            if (cut <= start)
                return Failed("当前对话消息较少，无需压缩。");

            var older = messages.GetRange(start, cut - start);
            if (older.Count == 0)
                return Failed("当前对话消息较少，无需压缩。");
            if (summaryIndex < 0 && older.Count < MinimumMessagesToCompress)
                return Failed("当前对话消息较少，无需压缩。");

            string previousSummary = summaryIndex >= 0 ? messages[summaryIndex].Content : null;
            string transcript = BuildTranscript(previousSummary, older);

            bool usedFallback = false;
            string summary;
            try
            {
                summary = await RequestSummaryAsync(api, transcript, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(summary))
                    throw new InvalidOperationException("摘要接口返回空内容");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 摘要失败不阻断对话：退化为本地提取式摘要。
                ToolCallEngine.LogToolEvent("context_compress_fallback", status: ex.HResult);
                summary = BuildFallbackSummary(previousSummary, older);
                usedFallback = true;
            }

            var summaryMessage = new ChatMessage
            {
                Role = "system",
                IsContextSummary = true,
                Content = "【对话上下文摘要】以下为此前对话的压缩摘要（由较早的 " + older.Count
                    + " 条消息归纳而来），请基于该摘要与后续消息继续对话：\n\n" + summary.Trim()
            };

            var newMessages = new List<ChatMessage>(messages.Count - older.Count)
            {
                summaryMessage
            };
            newMessages.AddRange(messages.Skip(cut));

            ToolCallEngine.LogToolEvent("context_compressed", older.Count);

            return new ContextCompressionResult
            {
                Success = true,
                Messages = newMessages,
                CompressedMessageCount = older.Count,
                UsedFallback = usedFallback
            };
        }

        private static ContextCompressionResult Failed(string error)
        {
            return new ContextCompressionResult { Success = false, Error = error };
        }

        // ── 模型摘要 ─────────────────────────────────────────────────────────

        private static async Task<string> RequestSummaryAsync(CustomApiConfig api, string transcript, CancellationToken cancellationToken)
        {
            await AuthService.Instance.RequireCustomApiAccountAsync(cancellationToken).ConfigureAwait(false);
            var body = new JObject
            {
                ["model"] = api.ModelName,
                ["stream"] = false,
                ["temperature"] = 0.3,
                ["messages"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "system",
                        ["content"] = SummarySystemPrompt
                    },
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = transcript
                    }
                }
            };

            using (var request = new HttpRequestMessage(HttpMethod.Post, api.ApiUrl))
            {
                if (!string.IsNullOrEmpty(api.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", api.ApiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

                UserActivityLog.ConfigureRequest(request, context: new JObject { ["actualModel"] = api.ModelName,
                    ["provider"] = PromptCachePolicy.IsOfficial(api.ApiUrl) ? "openai_official" : "custom_api", ["cacheTtl"] = "provider_default" });
                using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(HttpClient, request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
                {
                    string responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("摘要请求返回 " + (int)response.StatusCode + ": " + ExtractApiError(responseBody));

                    var payload = JObject.Parse(responseBody);
                    using (var diagnostic = DiagnosticLog.Stream(DiagnosticTrace.FromResponse(response), cancellationToken))
                        diagnostic.ObservePayload(responseBody, true);
                    return ExtractAssistantText(payload);
                }
            }
        }

        private static string ExtractAssistantText(JObject payload)
        {
            if (payload == null)
                return null;
            return GetText(
                payload.SelectToken("choices[0].message.content"),
                payload.SelectToken("choices[0].delta.content"),
                payload.SelectToken("choices[0].text"),
                payload.SelectToken("output_text"),
                payload.SelectToken("response"));
        }

        private static string GetText(params JToken[] tokens)
        {
            foreach (JToken token in tokens)
            {
                if (token == null || token.Type == JTokenType.Null)
                    continue;
                if (token.Type == JTokenType.String)
                {
                    string value = token.Value<string>();
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;
                }
                else if (token.Type == JTokenType.Array)
                {
                    var parts = new List<string>();
                    foreach (JToken item in token)
                    {
                        string text = GetText(item.SelectToken("text") ?? item.SelectToken("content") ?? item);
                        if (!string.IsNullOrEmpty(text))
                            parts.Add(text);
                    }
                    if (parts.Count > 0)
                        return string.Join(string.Empty, parts);
                }
                else if (token.Type == JTokenType.Object)
                {
                    string text = GetText(token.SelectToken("text") ?? token.SelectToken("content"));
                    if (!string.IsNullOrEmpty(text))
                        return text;
                }
            }
            return null;
        }

        private static string ExtractApiError(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return "无错误详情";
            try
            {
                var payload = JObject.Parse(responseBody);
                return payload.SelectToken("error.message")?.Value<string>()
                    ?? payload.SelectToken("message")?.Value<string>()
                    ?? responseBody;
            }
            catch (JsonException)
            {
                return responseBody;
            }
        }

        // ── 文本构建与本地兜底 ───────────────────────────────────────────────

        private static string BuildTranscript(string previousSummary, List<ChatMessage> older)
        {
            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(previousSummary))
                builder.AppendLine("【此前摘要】").AppendLine(Truncate(previousSummary, MaxMessageCharsInTranscript)).AppendLine();

            builder.AppendLine("【待压缩的对话记录】");
            foreach (ChatMessage message in older)
            {
                string role = string.Equals(message?.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "助手"
                    : string.Equals(message?.Role, "system", StringComparison.OrdinalIgnoreCase) ? "系统"
                    : !string.IsNullOrEmpty(message?.ToolCallId) ? "工具结果"
                    : "用户";
                string content = (message?.Content ?? string.Empty).Trim();
                if (content.Length == 0)
                    continue;
                builder.Append(role).Append("：").AppendLine(Truncate(content, MaxMessageCharsInTranscript));
            }

            string transcript = builder.ToString();
            if (transcript.Length <= MaxTranscriptChars)
                return transcript;

            // 超长时保留开头（用户最初的目标）与结尾（最近进展）。
            int headLength = MaxTranscriptChars / 3;
            int tailLength = MaxTranscriptChars - headLength;
            return transcript.Substring(0, headLength)
                + "\n…（中间内容过长已省略）…\n"
                + transcript.Substring(transcript.Length - tailLength);
        }

        private static string BuildFallbackSummary(string previousSummary, List<ChatMessage> older)
        {
            var builder = new StringBuilder();
            builder.AppendLine("（摘要接口暂不可用，以下为本地压缩的对话要点，可能不如模型摘要完整）");
            if (!string.IsNullOrWhiteSpace(previousSummary))
                builder.AppendLine("【此前摘要】").AppendLine(Truncate(previousSummary, 800)).AppendLine();

            // 优先保留最初目标与最近进展：前 8 条 + 后 20 条。
            var selected = older.Count <= 28
                ? older
                : older.Take(8).Concat(older.Skip(older.Count - 20)).ToList();

            foreach (ChatMessage message in selected)
            {
                string content = (message?.Content ?? string.Empty).Trim().Replace("\r", " ").Replace("\n", " ");
                if (content.Length == 0)
                    continue;
                string role = string.Equals(message?.Role, "user", StringComparison.OrdinalIgnoreCase) ? "用户" : "助手";
                builder.Append("- ").Append(role).Append("：").AppendLine(Truncate(content, 160));
            }

            return Truncate(builder.ToString().TrimEnd(), MaxFallbackSummaryChars);
        }

        private static string Truncate(string value, int length)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= length)
                return value ?? string.Empty;
            return value.Substring(0, length) + "…";
        }
    }
}
