using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public partial class ChatService
    {
        private readonly SemaphoreSlim _customSyncGate = new SemaphoreSlim(1, 1);

        public async Task SyncCustomApiMessagesAsync(string sessionId, string model, List<ChatMessage> messages)
        {
            if (string.IsNullOrEmpty(sessionId) || messages == null || messages.Count == 0) return;
            string scope = ServerConfig.GetCacheScope();
            await _customSyncGate.WaitAsync();
            try
            {
                if (scope != ServerConfig.GetCacheScope() || !ServerConfig.IsLoggedIn()) throw new OperationCanceledException();
                foreach (var batch in messages.Select((message, index) => new { message, index }).GroupBy(item => item.index / 100))
                {
                    var entries = batch.Select(item => item.message).ToList();
                    var payload = new JArray();
                    foreach (ChatMessage message in entries)
                    {
                        if (string.IsNullOrEmpty(message.ClientMessageId)) message.ClientMessageId = Guid.NewGuid().ToString("N");
                        payload.Add(new JObject
                        {
                            ["client_message_id"] = message.ClientMessageId, ["sync_hash"] = message.SyncHash,
                            ["client_order"] = messages.IndexOf(message),
                            ["role"] = message.Role, ["content"] = message.Content ?? string.Empty,
                            ["model"] = message.Model ?? model,
                            ["reasoning_content"] = message.ReasoningContent, ["process_trace"] = message.ProcessTrace,
                            ["cx_context"] = message.RequestContext, ["cx_interrupted"] = message.IsInterrupted,
                            ["is_context_summary"] = message.IsContextSummary,
                            ["tool_calls"] = message.ToolCalls == null ? null : JArray.FromObject(message.ToolCalls),
                            ["tool_call_id"] = message.ToolCallId
                        });
                    }
                    string body = new JObject { ["model"] = model, ["messages"] = payload }.ToString(Formatting.None);
                    using (HttpResponseMessage response = await ApiRequestHelper.SendWithAuthRetryAsync(_httpClient,
                        () =>
                        {
                            if (scope != ServerConfig.GetCacheScope()) throw new OperationCanceledException();
                            var request = CreateRequest(HttpMethod.Put, ServerConfig.GetServerUrl().TrimEnd('/') + "/api/sessions/" + Uri.EscapeDataString(sessionId) + "/client-messages");
                            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                            return request;
                        }, HttpCompletionOption.ResponseContentRead, CancellationToken.None, HandleUnauthorized))
                    {
                        if (scope != ServerConfig.GetCacheScope()) throw new OperationCanceledException();
                        if (!response.IsSuccessStatusCode)
                            throw new InvalidOperationException(UiText.T("第三方对话同步失败，已有内容保留在本机。请刷新会话后重试。"));
                        var result = JObject.Parse(await response.Content.ReadAsStringAsync());
                        if (result.Value<bool?>("success") != true || !(result["messages"] is JArray saved))
                            throw new InvalidOperationException(UiText.T("第三方对话同步失败，已有内容保留在本机。请刷新会话后重试。"));
                        foreach (JObject item in saved.OfType<JObject>())
                        {
                            ChatMessage message = entries.FirstOrDefault(entry => entry.ClientMessageId == item.Value<string>("client_message_id"));
                            if (message != null) message.SyncHash = item.Value<string>("sync_hash");
                        }
                    }
                }
            }
            finally { _customSyncGate.Release(); }
        }
    }
}
