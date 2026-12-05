using System;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;
namespace CX_RAI.Services
{
    // Observes only already-read SSE/JSON. No extra read, retry, body persistence or model request.
    public sealed class DiagnosticStreamScope : IDisposable
    {
        private readonly StreamDiagnostics metrics;
        private readonly DiagnosticTrace trace;
        private readonly CancellationToken cancellation;
        private readonly Action<string, long, DiagnosticTrace, IDictionary<string, long>> emit;
        private readonly Action<string, long, DiagnosticTrace, IDictionary<string, long>> publish;
        private long lastPublished = -1000;
        private int disposed;
        private JObject activityUsage;
        public DiagnosticStreamScope(DiagnosticTrace trace, CancellationToken cancellation,
            Action<string, long, DiagnosticTrace, IDictionary<string, long>> emit,
            Action<string, long, DiagnosticTrace, IDictionary<string, long>> publish = null)
        {
            this.trace = trace ?? new DiagnosticTrace(); this.cancellation = cancellation; this.emit = emit; this.publish = publish;
            metrics = new StreamDiagnostics(this.trace.ElapsedMs);
            Publish(false);
        }
        public void Fail(bool cancelled = false) { metrics.Observe(cancelled ? "cancelled" : "error", 0, 0); Publish(true); }
        private void Publish(bool force)
        {
            if (publish == null || !force && metrics.DurationMs - lastPublished < 250) return;
            lastPublished = metrics.DurationMs;
            try { publish("streaming", metrics.DurationMs, trace, metrics.Metrics()); } catch { }
        }
        public void ObserveLine(string line)
        {
            if (line == null || !line.StartsWith("data:", StringComparison.Ordinal)) return;
            ObservePayload(line.Substring(5).Trim(), false);
        }
        public void ObservePayload(string payload, bool completeJson = false)
        {
            if (disposed != 0 || string.IsNullOrWhiteSpace(payload)) return;
            if (payload == "[DONE]") { metrics.Observe("done", 0, 0); Publish(true); return; }
            if (payload.Length > 262144) { metrics.Skip(); return; }
            try
            {
                var obj = JObject.Parse(payload);
                if (Text(obj["type"]) == "model_info")
                    Activity("model_info", new JObject { ["actualModel"] = ActivityLabel(Text(obj["actualModel"]) ?? Text(obj["model"])),
                        ["actualReasoningProfile"] = ActivityLabel(Text(obj["reasoningProfile"]) ?? Text(obj["reasoning_effort"])) });
                if (Text(obj["type"]) == "tool_status" || Text(obj["type"]) == "tool_result")
                    Activity("tool_status", new JObject { ["loadedSkills"] = Text(obj["tool"]) == "read_skill" && Text(obj["status"]) == "complete" ? new JArray(ActivityLabel(Text(obj["skill"]))) : new JArray() },
                        ActivityLabel(Text(obj["tool"])), ActivityLabel(Text(obj["status"])));
                var choice = (obj["choices"] as JArray)?.First as JObject;
                var delta = choice?["delta"] as JObject ?? choice?["message"] as JObject;
                var payloadDelta = obj["delta"] as JObject;
                var candidate = (obj["candidates"] as JArray)?.First as JObject;
                var part = (candidate?["content"]?["parts"] as JArray)?.First as JObject;
                string type = Text(obj["type"]) ?? (delta != null ? "content" : "other");
                string content = Text(obj["content"]) ?? Text(obj["delta"]) ?? Text(obj["text"]) ?? Text(delta?["content"]) ?? Text(payloadDelta?["text"]) ?? Text(part?["text"]);
                string reasoning = Text(obj["reasoning_content"]) ?? Text(obj["reasoning"]) ?? Text(obj["thinking"]) ?? Text(delta?["reasoning_content"]) ?? Text(payloadDelta?["thinking"]);
                if (type == "response.output_text.delta" || type == "content_block_delta") type = "content";
                if (candidate != null && content != null) type = "content";
                if (type == "response.reasoning_summary_text.delta" || type == "response.reasoning_text.delta") { reasoning = content; content = null; type = "reasoning"; }
                metrics.Observe(type, content?.Length ?? 0, reasoning?.Length ?? 0);
                if (obj["error"] != null && obj["error"].Type != JTokenType.Null) metrics.Observe("error", 0, 0);
                if (delta?["tool_calls"] is JArray) metrics.Observe("tool", 0, 0);
                var response = obj["response"] as JObject;
                var message = obj["message"] as JObject;
                var model = Text(obj["model"]) ?? Text(response?["model"]) ?? Text(message?["model"]);
                if (model != null) { trace.Model = DiagnosticPolicy.Model(model); trace.ReportedModel = model; }
                if (obj["choices"] is JArray) trace.Protocol = "openai_chat";
                else if ((Text(obj["type"]) ?? "").StartsWith("response.", StringComparison.Ordinal)) trace.Protocol = "openai_responses";
                else if (Text(obj["type"]) == "message_start" || Text(obj["type"]) == "message_delta") trace.Protocol = "anthropic";
                else if (obj["usageMetadata"] is JObject || obj["candidates"] is JArray) trace.Protocol = "gemini";
                else if (trace.Protocol == null) trace.Protocol = completeJson ? "json" : "rai_sse";
                trace.FinishReason = DiagnosticPolicy.FinishReason(Text(choice?["finish_reason"]) ??
                    Text(obj["finish_reason"]) ?? Text(obj["stop_reason"]) ?? Text(payloadDelta?["stop_reason"]) ??
                    Text(candidate?["finishReason"]) ?? Text(response?["status"])) ?? trace.FinishReason;
                var usage = (obj["usage"] ?? response?["usage"] ?? message?["usage"] ?? (type == "usage" ? obj : null)) as JObject;
                bool requestUsageSnapshot = type == "usage" && Text(obj["usage_scope"]) == "request";
                long? input = Number(usage?["prompt_tokens"] ?? usage?["input_tokens"]);
                long? output = Number(usage?["completion_tokens"] ?? usage?["output_tokens"]);
                long? cached = Number(usage?["prompt_cache_hit_tokens"] ?? usage?["prompt_tokens_details"]?["cached_tokens"] ?? usage?["input_tokens_details"]?["cached_tokens"] ?? usage?["cache_read_input_tokens"]);
                long? cacheWrite = Number(usage?["input_tokens_details"]?["cache_write_tokens"] ?? usage?["cache_write_tokens"] ?? usage?["cache_creation_input_tokens"]);
                if (!requestUsageSnapshot && trace.Protocol == "anthropic" && input.HasValue) input += (cached ?? 0) + (cacheWrite ?? 0);
                if (usage != null)
                {
                    if (requestUsageSnapshot || activityUsage == null) activityUsage = new JObject();
                    var values = new JObject { ["inputTokens"] = input, ["outputTokens"] = output,
                        ["cacheReadTokens"] = cached, ["cacheWriteTokens"] = cacheWrite,
                        ["cacheWrite30mTokens"] = Number(usage["input_tokens_details"]?["cache_write_tokens_details"]?["ttl_30m_tokens"] ?? usage["cache_write_30m_tokens"]),
                        ["cacheWrite12hTokens"] = Number(usage["input_tokens_details"]?["cache_write_tokens_details"]?["ttl_12h_tokens"] ?? usage["cache_write_12h_tokens"]),
                        ["cacheWrite5mTokens"] = Number(usage["cache_creation"]?["ephemeral_5m_input_tokens"]),
                        ["cacheWrite1hTokens"] = Number(usage["cache_creation"]?["ephemeral_1h_input_tokens"]) };
                    foreach (var pair in values) if (pair.Value.Type != JTokenType.Null) activityUsage[pair.Key] = pair.Value;
                    string tier = ActivityLabel(Text(obj["service_tier"]) ?? Text(response?["service_tier"]));
                    if (tier != null) activityUsage["serviceTier"] = tier;
                    JToken cost = usage["total_cost"] ?? usage["cost"];
                    decimal amount;
                    if ((cost?.Type == JTokenType.Integer || cost?.Type == JTokenType.Float) && decimal.TryParse(cost.ToString(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out amount) && amount >= 0 && amount <= 1000000000)
                        activityUsage["reportedCost"] = amount;
                    if (Text(usage["currency"]) is string currency && System.Text.RegularExpressions.Regex.IsMatch(currency, "^[A-Z]{3}$"))
                        activityUsage["reportedCurrency"] = currency;
                }
                var gemini = obj["usageMetadata"] as JObject;
                long? total = Number(usage?["total_tokens"] ?? gemini?["totalTokenCount"]);
                long? reasoningTokens = Number(usage?["completion_tokens_details"]?["reasoning_tokens"] ?? usage?["output_tokens_details"]?["reasoning_tokens"] ?? gemini?["thoughtsTokenCount"]);
                if (requestUsageSnapshot)
                    metrics.ReplaceUsage(input, output, cached, total, reasoningTokens, cacheWrite);
                else
                {
                    metrics.Usage(input ?? Number(gemini?["promptTokenCount"]), output ?? Number(gemini?["candidatesTokenCount"]), cached ?? Number(gemini?["cachedContentTokenCount"]));
                    metrics.UsageDetails(total, reasoningTokens, cacheWrite);
                }
                if (type == "response.completed" || type == "message_stop") metrics.Observe("done", 0, 0);
                if (type == "response.failed") metrics.Observe("error", 0, 0);
                if (completeJson) metrics.Observe("done", 0, 0);
                Publish(usage != null || gemini != null || completeJson || type == "done");
            }
            catch { metrics.Skip(); }
        }
        private static string Text(JToken value) { return value?.Type == JTokenType.String ? (string)value : null; }
        private static string ActivityLabel(string value) { return value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9_.:/-]{1,160}$") ? value : null; }
        private void Activity(string action, JObject context, string control = null, string stage = null)
        {
            // Kept optional so the metadata parser remains usable by offline diagnostic harnesses.
            try { ActivityObserver?.Invoke(action, trace, context, control, stage); } catch { }
        }
        public static Action<string, DiagnosticTrace, JObject, string, string> ActivityObserver;
        private static long? Number(JToken token)
        {
            long value;
            return token?.Type == JTokenType.Integer && long.TryParse(token.ToString(), out value) && value >= 0 && value <= 1000000000000L ? (long?)value : null;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            string outcome = metrics.Outcome(cancellation.IsCancellationRequested);
            if (activityUsage != null)
            {
                activityUsage["model"] = trace.ActivityContext?["actualModel"] ?? ActivityLabel(trace.ReportedModel ?? trace.RequestedModel);
                activityUsage["provider"] = trace.ActivityContext?["provider"];
                activityUsage["cacheTtl"] = trace.ActivityContext?["cacheTtl"];
                Activity("token_usage", new JObject { ["tokenUsage"] = activityUsage });
            }
            try { publish?.Invoke(outcome, metrics.DurationMs, trace, metrics.Metrics()); } catch { }
            try { emit?.Invoke(outcome, metrics.DurationMs, trace, metrics.Metrics()); } catch { }
        }
    }
}
