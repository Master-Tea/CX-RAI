using System.Collections.Generic;
using System.Diagnostics;
namespace CX_RAI.Services
{
    public sealed class StreamDiagnostics
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly long priorMs;
        private long events, content, reasoning, tools, firstContent = -1, firstReasoning = -1;
        private bool done, failed, cancelled;
        private long skipped;
        private long? inputTokens, outputTokens, cachedTokens, totalTokens, reasoningTokens, cacheWriteTokens;
        public StreamDiagnostics(long priorMs = 0) { this.priorMs = System.Math.Max(0, priorMs); }
        public void Skip() { skipped++; }
        public void Usage(long? input, long? output, long? cached) { inputTokens = input ?? inputTokens; outputTokens = output ?? outputTokens; cachedTokens = cached ?? cachedTokens; }
        public void UsageDetails(long? total, long? reasoning, long? cacheWrite)
        { totalTokens = total ?? totalTokens; reasoningTokens = reasoning ?? reasoningTokens; cacheWriteTokens = cacheWrite ?? cacheWriteTokens; }
        // RAI request snapshots cover all upstream/tool calls. Missing counters in
        // a newer snapshot are unknown and must replace previously known values.
        public void ReplaceUsage(long? input, long? output, long? cached, long? total, long? reasoning, long? cacheWrite)
        {
            inputTokens = input; outputTokens = output; cachedTokens = cached;
            totalTokens = total; reasoningTokens = reasoning; cacheWriteTokens = cacheWrite;
        }
        public void Observe(string type, int contentLength, int reasoningLength)
        {
            events++;
            if (type == "cancelled") cancelled = true;
            if (type == "done") done = true;
            if (type == "error" || type == "stream_warning") failed = true;
            if ((type ?? "").StartsWith("tool") || type == "local_agent_tool_call") tools++;
            if (type == "content" || type == "delta") { content += contentLength; if (contentLength > 0 && firstContent < 0) firstContent = DurationMs; }
            if (type == "reasoning" || type == "thinking") reasoningLength = System.Math.Max(reasoningLength, contentLength);
            reasoning += reasoningLength;
            if (reasoningLength > 0 && firstReasoning < 0) firstReasoning = DurationMs;
        }
        public string Outcome(bool cancelled) { return (cancelled || this.cancelled) ? "cancelled" : failed ? "error" : !done || (content == 0 && reasoning > 0) ? "incomplete" : "completed"; }
        public long DurationMs { get { return priorMs + clock.ElapsedMilliseconds; } }
        public Dictionary<string, long> Metrics()
        {
            var result = new Dictionary<string, long> { { "events", events }, { "contentChars", content }, { "reasoningChars", reasoning }, { "toolEvents", tools }, { "firstContentMs", firstContent }, { "firstReasoningMs", firstReasoning }, { "skippedEvents", skipped } };
            if (inputTokens.HasValue) result["inputTokens"] = inputTokens.Value;
            if (outputTokens.HasValue) result["outputTokens"] = outputTokens.Value;
            if (cachedTokens.HasValue) result["cachedTokens"] = cachedTokens.Value;
            if (totalTokens.HasValue) result["totalTokens"] = totalTokens.Value;
            if (reasoningTokens.HasValue) result["reasoningTokens"] = reasoningTokens.Value;
            if (cacheWriteTokens.HasValue) result["cacheWriteTokens"] = cacheWriteTokens.Value;
            if (inputTokens.HasValue && inputTokens.Value > 0 && cachedTokens.HasValue && cachedTokens.Value <= inputTokens.Value)
            {
                result["cacheHitBasisPoints"] = cachedTokens.Value * 10000 / inputTokens.Value;
                result["cacheMissTokens"] = inputTokens.Value - cachedTokens.Value;
            }
            return result;
        }
    }
}
