using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;

internal static class DeveloperDiagnosticsHarness
{
    private static int checks;
    private static void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    private static JObject Run(params string[] payloads)
    {
        DeveloperRequestDiagnostics.Clear();
        var trace = new DiagnosticTrace { RequestedModel = "auto", HeaderMs = 12, HttpStatus = 200, Attempt = 0 };
        using (var scope = new DiagnosticStreamScope(trace, CancellationToken.None, null, DeveloperRequestDiagnostics.Publish))
            foreach (string payload in payloads) scope.ObservePayload(payload);
        return DeveloperRequestDiagnostics.Snapshot().Single();
    }
    private static void Cases()
    {
        const string canary = "PRIVATE-CANARY-secret-email@example.invalid-url-message";
        foreach (string label in new[] { "startup_preload", "settings_preload", "settings_cache", "scheduled", "settings_started", "settings_completed",
            "history_started", "history_pass_completed", "memory_yield", "memory_released", "memory_event_unavailable", "memory_release_unavailable" })
        {
            Check(DiagnosticPolicy.Label(label) == label, "Startup phase metadata disappeared from the closed label schema: " + label);
            var phase = DiagnosticRecord.Sanitize(new JObject { ["time"] = DateTimeOffset.UtcNow.ToString("o"), ["category"] = "startup_preload",
                ["action"] = label, ["count"] = 10, ["scope"] = canary, ["sessionId"] = canary, ["messages"] = canary });
            Check((string)phase["category"] == "startup_preload" && (string)phase["action"] == label && !phase.ToString().Contains(canary),
                "Startup metadata export lost its phase or admitted private data");
        }
        Check(DiagnosticPolicy.Label(canary) == "other" && DiagnosticPolicy.Label("startup_preload_" + canary) == "other",
            "Startup instrumentation broadened the fixed metadata allowlist to arbitrary strings");
        DeveloperRequestDiagnostics.SetEnabled(false);
        using (var scope = new DiagnosticStreamScope(new DiagnosticTrace(), CancellationToken.None, null, DeveloperRequestDiagnostics.Publish))
            scope.ObservePayload("{\"type\":\"content\",\"content\":\"hello\"}");
        Check(DeveloperRequestDiagnostics.Snapshot().Count == 0, "disabled panel collects no request history");
        DeveloperRequestDiagnostics.SetEnabled(true);
        Check(!DiagnosticPolicy.RetryWithoutTools(true, 400, true) && !DiagnosticPolicy.RetryWithoutTools(true, 422, true), "opt-in usage errors never trigger a model POST replay");
        Check(DiagnosticPolicy.RetryWithoutTools(true, 400, false) && !DiagnosticPolicy.RetryWithoutTools(true, 429, false) && !DiagnosticPolicy.RetryWithoutTools(false, 400, false), "existing tools fallback remains separate from usage diagnostics");
        DeveloperRequestDiagnostics.RecordFailure(new DiagnosticTrace { RequestedModel = "auto", HttpStatus = 400, Attempt = 0 });
        var failed = DeveloperRequestDiagnostics.Snapshot().Single();
        Check((string)failed["action"] == "error" && (long)failed["httpStatus"] == 400 && failed["inputTokens"] == null, "HTTP model failures retain status without invented usage");
        Check(DeveloperRequestDiagnostics.Summary().Contains("输入 未提供") && DeveloperRequestDiagnostics.Summary().Contains("输出 未提供"), "summary does not present missing usage as zero");
        DeveloperRequestDiagnostics.RecordFailure(new DiagnosticTrace { HttpStatus = 401 });
        Check(DeveloperRequestDiagnostics.Snapshot().Count == 1, "non-model authentication requests do not enter model diagnostics");
        var record = Run("{\"model\":\"deepseek-flash\",\"choices\":[{\"delta\":{\"content\":\"hello\",\"reasoning_content\":\"think\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":25,\"total_tokens\":125,\"prompt_tokens_details\":{\"cached_tokens\":80},\"completion_tokens_details\":{\"reasoning_tokens\":10}}}", "[DONE]");
        Check((long)record["inputTokens"] == 100 && (long)record["outputTokens"] == 25 && (long)record["totalTokens"] == 125, "OpenAI input/output/total tokens retained");
        Check((long)record["cacheHitBasisPoints"] == 8000 && (long)record["cacheMissTokens"] == 20, "cache ratio uses reported input denominator");
        Check((long)record["reasoningTokens"] == 10 && (long)record["reasoningChars"] == 5 && (long)record["contentChars"] == 5, "reasoning tokens and characters remain distinct");
        Check((string)record["finishReason"] == "stop" && (string)record["requestedModel"] == "auto" && (string)record["reportedModel"] == "deepseek-flash", "finish reason, requested and reported model retained");
        Check((long)record["headerMs"] == 12 && (long)record["httpStatus"] == 200 && (long)record["firstContentMs"] >= 0, "HTTP and first-content timing retained");
        Check(DeveloperRequestDiagnostics.Describe(record).Contains("80.00%"), "panel presents precise cache rate");
        record = Run("{\"type\":\"usage\",\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":2,\"prompt_cache_hit_tokens\":15}}", "{\"type\":\"usage\",\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":3,\"prompt_cache_hit_tokens\":15}}", "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 20 && (long)record["outputTokens"] == 3 && (long)record["cacheHitBasisPoints"] == 7500, "cumulative usage replaces previous values rather than double counting");
        const string requestUsage = "{\"type\":\"usage\",\"usage_scope\":\"request\",\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":5,\"total_tokens\":105,\"prompt_cache_hit_tokens\":80,\"cache_creation_input_tokens\":0,\"completion_tokens_details\":{\"reasoning_tokens\":2}}}";
        record = Run(requestUsage, requestUsage, "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 100 && (long)record["outputTokens"] == 5 && (long)record["cacheHitBasisPoints"] == 8000, "duplicate authoritative request snapshots replace rather than accumulate");
        record = Run(requestUsage, "{\"type\":\"usage\",\"usage_scope\":\"request\",\"usage\":{\"prompt_tokens\":300,\"completion_tokens\":15,\"total_tokens\":315}}", "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 300 && (long)record["outputTokens"] == 15 && (long)record["totalTokens"] == 315, "tool-round request snapshots retain fully reported aggregate counters");
        Check(record["cachedTokens"] == null && record["cacheHitBasisPoints"] == null && record["cacheMissTokens"] == null,
            "a tool call with unreported cache usage must clear earlier primary cache counts and ratios");
        Check(record["reasoningTokens"] == null && record["cacheWriteTokens"] == null, "authoritative unknown detail counts clear older request details");
        Check(DeveloperRequestDiagnostics.Describe(record).Contains("缓存命中率：未提供"), "unknown aggregate cache appears as unreported in the developer panel");
        record = Run(requestUsage, "{\"type\":\"usage\",\"usage_scope\":\"request\",\"usage\":{}}", "{\"type\":\"done\"}");
        foreach (string counter in new[] { "inputTokens", "outputTokens", "totalTokens", "cachedTokens", "cacheHitBasisPoints", "cacheMissTokens", "reasoningTokens", "cacheWriteTokens" })
            Check(record[counter] == null, "a tool call with no usage must clear stale aggregate counter " + counter);
        Check(DeveloperRequestDiagnostics.Summary().Contains("输入 未提供") && DeveloperRequestDiagnostics.Summary().Contains("输出 未提供"), "an authoritative empty snapshot never presents missing tool usage as zero");
        record = Run(requestUsage, "{\"type\":\"usage\",\"usage_scope\":\"request\",\"usage\":{}}", "{\"type\":\"usage\",\"usage_scope\":\"request\",\"usage\":{\"prompt_tokens\":300,\"completion_tokens\":15,\"prompt_cache_hit_tokens\":200}}", "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 300 && (long)record["cachedTokens"] == 200 && (long)record["cacheHitBasisPoints"] == 6666 && record["totalTokens"] == null,
            "later complete cache measurements replace unknowns without inventing a total");
        record = Run("{\"type\":\"usage\",\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":5,\"prompt_cache_hit_tokens\":80}}", "{\"type\":\"usage\",\"usage\":{\"completion_tokens\":8}}", "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 100 && (long)record["outputTokens"] == 8 && (long)record["cachedTokens"] == 80,
            "unmarked provider partial usage keeps its earlier input and cache fields");
        record = Run(requestUsage, "{\"type\":\"content\",\"usage_scope\":\"request\",\"content\":\"hello\",\"usage\":{\"completion_tokens\":8}}", "{\"type\":\"done\"}");
        Check((long)record["inputTokens"] == 100 && (long)record["cachedTokens"] == 80, "only a marked usage event replaces the authoritative request snapshot");
        record = Run("{\"choices\":[],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":2,\"prompt_tokens_details\":{\"cached_tokens\":90}}}", "[DONE]");
        Check((long)record["cachedTokens"] == 90, "trailing usage-only empty choices frame retained");
        record = Run("{\"type\":\"response.output_text.delta\",\"delta\":\"hello\"}", "{\"type\":\"response.completed\",\"response\":{\"model\":\"gpt-6.1-sol\",\"status\":\"completed\",\"usage\":{\"input_tokens\":200,\"output_tokens\":40,\"input_tokens_details\":{\"cached_tokens\":150},\"output_tokens_details\":{\"reasoning_tokens\":12}}}}");
        Check((string)record["protocol"] == "openai_responses" && (long)record["contentChars"] == 5 && (long)record["inputTokens"] == 200, "Responses usage and string delta remain readable");
        Check((string)record["action"] == "completed" && (long)record["reasoningTokens"] == 12, "Responses terminal event completes diagnostics");
        record = Run("{\"type\":\"message_start\",\"message\":{\"model\":\"claude-sonnet-5\",\"usage\":{\"input_tokens\":20,\"cache_read_input_tokens\":60,\"cache_creation_input_tokens\":20,\"output_tokens\":0}}}", "{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"hello\"}}", "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":8}}", "{\"type\":\"message_stop\"}");
        Check((long)record["inputTokens"] == 100 && (long)record["cacheWriteTokens"] == 20 && (long)record["cacheHitBasisPoints"] == 6000, "Anthropic input includes cache reads and cache writes exactly once");
        Check((string)record["finishReason"] == "end_turn" && (string)record["action"] == "completed" && (long)record["outputTokens"] == 8, "Anthropic final output count does not erase input cache usage");
        record = Run("{\"usageMetadata\":{\"promptTokenCount\":50,\"candidatesTokenCount\":10,\"cachedContentTokenCount\":25,\"thoughtsTokenCount\":3,\"totalTokenCount\":63},\"candidates\":[{\"finishReason\":\"STOP\"}]}", "[DONE]");
        Check((string)record["protocol"] == "gemini" && (long)record["cacheHitBasisPoints"] == 5000 && (long)record["totalTokens"] == 63, "Gemini usageMetadata fields retained without inventing totals");
        record = Run("{\"candidates\":[],\"usageMetadata\":{\"promptTokenCount\":50,\"candidatesTokenCount\":10,\"cachedContentTokenCount\":25}}", "[DONE]");
        Check((long)record["cacheHitBasisPoints"] == 5000, "Gemini trailing usage with empty candidates remains readable");
        record = Run("{\"type\":\"content\",\"content\":\"" + canary + "\",\"model\":\"" + canary + "\",\"finish_reason\":\"" + canary + "\",\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":-1,\"cached_tokens\":\"secret\"},\"url\":\"" + canary + "\",\"headers\":{\"Authorization\":\"" + canary + "\"}}", "[DONE]");
        Check(!DeveloperRequestDiagnostics.ExportJson().Contains(canary), "export omits body, credentials, URLs, arbitrary model and finish reason");
        Check(record["outputTokens"] == null && record["cacheHitBasisPoints"] == null && DeveloperRequestDiagnostics.Describe(record).Contains("未提供"), "missing/invalid counters remain unknown, never zero or character estimates");
        record = Run("{\"usage\":{\"prompt_tokens\":10,\"prompt_cache_hit_tokens\":20}}", "[DONE]");
        Check(record["cacheHitBasisPoints"] == null, "invalid cached count above input never produces a false percentage");
        record = Run("{\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":0,\"prompt_cache_hit_tokens\":0}}", "[DONE]");
        Check((long)record["cacheHitBasisPoints"] == 0 && (long)record["outputTokens"] == 0, "explicit zero differs from missing usage");
        record = Run("{\"type\":\"content\",\"content\":\"partial\"}");
        Check((string)record["action"] == "incomplete", "EOF without terminal event remains incomplete");
        var snapshot = DeveloperRequestDiagnostics.Snapshot(); snapshot[0]["action"] = "mutated";
        Check((string)DeveloperRequestDiagnostics.Snapshot()[0]["action"] == "incomplete", "UI snapshots do not mutate live state");
        DeveloperRequestDiagnostics.Clear();
        for (int i = 0; i < 45; i++)
            using (var scope = new DiagnosticStreamScope(new DiagnosticTrace(), CancellationToken.None, null, DeveloperRequestDiagnostics.Publish)) scope.ObservePayload("[DONE]");
        Check(DeveloperRequestDiagnostics.Snapshot().Count == 40, "request history is memory bounded");
        DeveloperRequestDiagnostics.SetEnabled(false);
        Check(DeveloperRequestDiagnostics.Snapshot().Count == 0 && !DeveloperRequestDiagnostics.ExportJson().Contains(canary), "opt-out clears retained request metadata");
    }
    private static int Main()
    {
        try { Cases(); Console.WriteLine("PASS: " + checks + " developer request/token/cache/privacy assertions"); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
