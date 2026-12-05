using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
namespace CX_RAI.Services
{
    // The single allowlist boundary used before writing and again when exporting historical records.
    public static class DiagnosticRecord
    {
        public static readonly string[] Numbers = { "seq", "count", "status", "durationMs", "events", "contentChars", "reasoningChars", "toolEvents", "firstContentMs", "firstReasoningMs", "inputTokens", "outputTokens", "totalTokens", "reasoningTokens", "cachedTokens", "cacheWriteTokens", "cacheMissTokens", "cacheHitBasisPoints", "skippedEvents", "headerMs", "httpStatus", "attempt", "firstRequestPreparedMs", "firstReceivedContentMs", "firstReceivedReasoningMs", "firstUiContentMs", "firstUiReasoningMs", "contentUiDelayMs", "reasoningUiDelayMs", "materialChars", "fallback" };
        private static string Text(JObject record, string name) { return record[name]?.Type == JTokenType.String ? (string)record[name] : null; }
        public static JObject Sanitize(JObject record)
        {
            DateTimeOffset time;
            if (record == null) return null;
            var timestamp = record["time"] as JValue;
            // Json.NET automatically parses ISO strings into Date tokens when reloading JSONL.
            if (timestamp != null && timestamp.Type == JTokenType.Date)
            {
                if (timestamp.Value is DateTimeOffset) time = (DateTimeOffset)timestamp.Value;
                else if (timestamp.Value is DateTime) time = new DateTimeOffset((DateTime)timestamp.Value);
                else return null;
            }
            else if (!DateTimeOffset.TryParse(Text(record, "time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time)) return null;
            var safe = new JObject { ["time"] = time.ToUniversalTime().ToString("o"), ["run"] = DiagnosticPolicy.Id(Text(record, "run")),
                ["category"] = DiagnosticPolicy.Label(Text(record, "category")), ["action"] = DiagnosticPolicy.Label(Text(record, "action")),
                ["method"] = DiagnosticPolicy.Label(Text(record, "method")), ["endpoint"] = DiagnosticPolicy.Label(Text(record, "endpoint")) };
            foreach (string key in Numbers)
            {
                long value;
                if (record[key]?.Type == JTokenType.Integer && long.TryParse(record[key].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                    && value >= (key == "status" ? int.MinValue : key.StartsWith("first", StringComparison.Ordinal) ? -1 : 0) && value <= 1000000000000L) safe[key] = value;
            }
            foreach (string key in new[] { "operationId", "clientRequestId", "serverRequestId" }) safe[key] = DiagnosticPolicy.Id(Text(record, key));
            safe["chatRequestId"] = DiagnosticPolicy.ChatId(Text(record, "chatRequestId"));
            safe["model"] = DiagnosticPolicy.Model(Text(record, "model"));
            foreach (string key in new[] { "requestedModel", "reportedModel" })
                if (Text(record, key) != null) safe[key] = DiagnosticPolicy.Model(Text(record, key));
            safe["finishReason"] = DiagnosticPolicy.FinishReason(Text(record, "finishReason"));
            safe["protocol"] = DiagnosticPolicy.Protocol(Text(record, "protocol"));
            return safe;
        }
    }
}
