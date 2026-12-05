using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    // The live panel has the same closed metadata schema as local diagnostic exports.
    // It retains no messages, request bodies, credentials, URLs or account identifiers.
    public static class DeveloperRequestDiagnostics
    {
        private sealed class Entry
        {
            internal string Id;
            internal JObject Record;
        }

        private const int Capacity = 40;
        private static readonly object Gate = new object();
        private static readonly List<Entry> Entries = new List<Entry>();
        public static bool Enabled { get; private set; }
        public static long Revision { get; private set; }

        public static void SetEnabled(bool enabled)
        {
            lock (Gate)
            {
                Enabled = enabled;
                if (!enabled) Entries.Clear();
                Revision++;
            }
        }

        public static void Clear()
        {
            lock (Gate) { Entries.Clear(); Revision++; }
        }

        internal static void RecordFailure(DiagnosticTrace trace, bool cancelled = false)
        {
            if (trace?.RequestedModel == null) return;
            Publish(cancelled ? "cancelled" : "error", trace.ElapsedMs, trace, null);
        }

        internal static void Publish(string action, long duration, DiagnosticTrace trace, IDictionary<string, long> metrics)
        {
            lock (Gate)
            {
                if (!Enabled || trace == null) return;
                var record = new JObject
                {
                    ["time"] = DateTimeOffset.UtcNow.ToString("o"), ["category"] = "stream",
                    ["action"] = action, ["durationMs"] = duration
                };
                foreach (var field in trace.Fields().Properties()) record[field.Name] = field.Value;
                if (metrics != null)
                    foreach (var metric in metrics)
                        if (DiagnosticRecord.Numbers.Contains(metric.Key)) record[metric.Key] = metric.Value;
                var safe = DiagnosticRecord.Sanitize(record);
                if (safe == null) return;
                var entry = Entries.FirstOrDefault(item => item.Id == trace.LocalId);
                if (entry == null)
                {
                    entry = new Entry { Id = trace.LocalId };
                    Entries.Insert(0, entry);
                    if (Entries.Count > Capacity) Entries.RemoveAt(Entries.Count - 1);
                }
                entry.Record = safe;
                Revision++;
            }
        }

        public static IReadOnlyList<JObject> Snapshot()
        {
            lock (Gate) return Entries.Select(item => (JObject)item.Record.DeepClone()).ToList();
        }

        public static string ExportJson()
        {
            return new JObject
            {
                ["schema"] = "rai.developer-requests.v1", ["generatedAt"] = DateTimeOffset.UtcNow.ToString("o"),
                ["privacy"] = "Local metadata only. No credentials, bodies, URLs or account identifiers.",
                ["requests"] = new JArray(Snapshot())
            }.ToString(Newtonsoft.Json.Formatting.Indented);
        }

        private static string Number(JObject record, string name, string suffix = "")
        {
            var value = record?[name];
            return value?.Type == JTokenType.Integer && (long)value >= 0
                ? ((long)value).ToString("N0", CultureInfo.InvariantCulture) + suffix : UiText.T("未提供");
        }

        private static string Text(JObject record, string name)
        {
            string value = record?[name]?.Type == JTokenType.String ? (string)record[name] : null;
            return string.IsNullOrEmpty(value) ? UiText.T("未提供") : value;
        }

        public static string Summary()
        {
            var records = Snapshot();
            var finished = records.Where(item => (string)item["action"] != "streaming").ToList();
            var input = finished.Where(item => item["inputTokens"]?.Type == JTokenType.Integer).ToList();
            var output = finished.Where(item => item["outputTokens"]?.Type == JTokenType.Integer).ToList();
            var cache = finished.Where(item => item["cacheHitBasisPoints"]?.Type == JTokenType.Integer).ToList();
            long cacheInput = cache.Sum(item => (long)item["inputTokens"]);
            long hits = cache.Sum(item => (long)item["cachedTokens"]);
            return UiText.T("最近 ") + records.Count + UiText.T(" 条模型请求（含工具轮次；最多 ") + Capacity + UiText.T(" 条） · 已结束 ") + finished.Count +
                UiText.T("\n输入 ") + (input.Count == 0 ? UiText.T("未提供") : input.Sum(item => (long)item["inputTokens"]).ToString("N0", CultureInfo.InvariantCulture)) + UiText.T(" token（已上报 ") + input.Count + "/" + finished.Count + UiText.T("） · 输出 ") +
                (output.Count == 0 ? UiText.T("未提供") : output.Sum(item => (long)item["outputTokens"]).ToString("N0", CultureInfo.InvariantCulture)) + UiText.T(" token（已上报 ") + output.Count + "/" + finished.Count + "）" +
                UiText.T("\n加权缓存命中率：") + (cacheInput > 0 ? (100d * hits / cacheInput).ToString("0.00", CultureInfo.InvariantCulture) + "%" : UiText.T("未提供")) +
                UiText.T("（仅使用同时上报输入与缓存 token 的 ") + cache.Count + UiText.T(" 条请求）");
        }

        public static string Describe(JObject record)
        {
            record = DiagnosticRecord.Sanitize(record);
            if (record == null) return UiText.T("无有效诊断记录。");
            var output = new StringBuilder();
            output.AppendLine(Text(record, "time") + " · " + Text(record, "action"));
            output.AppendLine(UiText.T("请求模型：") + Text(record, "requestedModel") + UiText.T(" · 返回模型：") + Text(record, "reportedModel"));
            output.AppendLine(UiText.T("输入 ") + Number(record, "inputTokens") + UiText.T(" · 输出 ") + Number(record, "outputTokens") + UiText.T(" · 总计 ") + Number(record, "totalTokens") + " token");
            output.AppendLine(UiText.T("缓存读取 ") + Number(record, "cachedTokens") + UiText.T(" · 未命中 ") + Number(record, "cacheMissTokens") + UiText.T(" · 缓存写入 ") + Number(record, "cacheWriteTokens") + " token");
            output.AppendLine(UiText.T("缓存命中率：") + (record["cacheHitBasisPoints"]?.Type == JTokenType.Integer
                ? ((long)record["cacheHitBasisPoints"] / 100d).ToString("0.00", CultureInfo.InvariantCulture) + "%" : UiText.T("未提供")) +
                UiText.T(" · 推理 token：") + Number(record, "reasoningTokens"));
            output.AppendLine(UiText.T("首字 ") + Number(record, "firstContentMs", " ms") + UiText.T(" · 首段推理 ") + Number(record, "firstReasoningMs", " ms") +
                UiText.T(" · 响应头 ") + Number(record, "headerMs", " ms") + UiText.T(" · 总耗时 ") + Number(record, "durationMs", " ms"));
            if (record["outputTokens"]?.Type == JTokenType.Integer && record["firstContentMs"]?.Type == JTokenType.Integer &&
                (long)record["firstContentMs"] >= 0 && (long?)record["durationMs"] > (long)record["firstContentMs"])
                output.AppendLine(UiText.T("输出速率：") + (1000d * (long)record["outputTokens"] / ((long)record["durationMs"] - (long)record["firstContentMs"]))
                    .ToString("0.00", CultureInfo.InvariantCulture) + UiText.T(" token/s（上报输出 / 首字后耗时）"));
            output.AppendLine("HTTP " + Number(record, "httpStatus") + UiText.T(" · 重试序号 ") + Number(record, "attempt") + UiText.T(" · 协议 ") + Text(record, "protocol") +
                UiText.T(" · 结束原因 ") + Text(record, "finishReason"));
            output.AppendLine(UiText.T("事件 ") + Number(record, "events") + UiText.T(" · 工具事件 ") + Number(record, "toolEvents") + UiText.T(" · 跳过事件 ") + Number(record, "skippedEvents") +
                UiText.T(" · 正文字符 ") + Number(record, "contentChars") + UiText.T(" · 推理字符 ") + Number(record, "reasoningChars"));
            output.AppendLine(UiText.T("操作 ID：") + Text(record, "operationId"));
            output.AppendLine(UiText.T("客户端请求 ID：") + Text(record, "clientRequestId"));
            output.AppendLine(UiText.T("服务器请求 ID：") + Text(record, "serverRequestId") + UiText.T(" · 对话请求 ID：") + Text(record, "chatRequestId"));
            return output.ToString().TrimEnd();
        }
    }
}
