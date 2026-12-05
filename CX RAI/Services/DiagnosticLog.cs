using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.ApplicationModel;
namespace CX_RAI.Services
{
    // Metadata only. Export rebuilds each record through the same closed schema.
    public static class DiagnosticLog
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly string Run = Guid.NewGuid().ToString("D");
        private static int Pending;
        private static long Sequence, Dropped;

        public static void Write(string category, string action, long count = 0, long status = 0, long durationMs = 0, DiagnosticTrace trace = null, IDictionary<string, long> metrics = null)
        {
            UserActivityLog.Diagnostic(category, action, trace, status, durationMs, metrics);
            if (Interlocked.Increment(ref Pending) > 128) { Interlocked.Decrement(ref Pending); Interlocked.Increment(ref Dropped); return; }
            var record = new JObject { ["time"] = DateTimeOffset.UtcNow.ToString("o"), ["run"] = Run, ["seq"] = Interlocked.Increment(ref Sequence),
                ["category"] = DiagnosticPolicy.Label(category), ["action"] = DiagnosticPolicy.Label(action), ["count"] = count, ["status"] = status, ["durationMs"] = durationMs };
            if (trace != null) foreach (var field in trace.Fields().Properties()) record[field.Name] = field.Value;
            if (metrics != null) foreach (var metric in metrics) if (DiagnosticRecord.Numbers.Contains(metric.Key)) record[metric.Key] = metric.Value;
            _ = WriteAsync(record);
        }
        private static async Task WriteAsync(JObject record)
        {
            await Gate.WaitAsync();
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("Diagnostics", CreationCollisionOption.OpenIfExists);
                var file = await folder.CreateFileAsync("events.jsonl", CreationCollisionOption.OpenIfExists);
                if ((await file.GetBasicPropertiesAsync()).Size > 2 * 1024 * 1024)
                {
                    await file.RenameAsync("events.previous.jsonl", NameCollisionOption.ReplaceExisting);
                    file = await folder.CreateFileAsync("events.jsonl", CreationCollisionOption.ReplaceExisting);
                }
                var safe = DiagnosticRecord.Sanitize(record);
                if (safe != null) await FileIO.AppendTextAsync(file, safe.ToString(Formatting.None) + "\n");
            }
            catch { Interlocked.Increment(ref Dropped); }
            finally { Gate.Release(); Interlocked.Decrement(ref Pending); }
        }
        public static DiagnosticStreamScope Stream(DiagnosticTrace trace, CancellationToken cancellation)
        {
            return new DiagnosticStreamScope(trace, cancellation, (action, duration, context, values) =>
                Write("stream", action, durationMs: duration, trace: context, metrics: values), DeveloperRequestDiagnostics.Publish);
        }
        public static ChatTurnDiagnostics BeginChatTurn(string model)
        {
            return new ChatTurnDiagnostics(model, (action, duration, context, values) =>
                Write("chat_latency", action, durationMs: duration, trace: context, metrics: values));
        }
        public static JObject SanitizeRecord(JObject record) { return DiagnosticRecord.Sanitize(record); }
        public static async Task ExportAsync(StorageFile target)
        {
            var records = new Queue<JObject>();
            int skipped = 0;
            await Gate.WaitAsync();
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("Diagnostics", CreationCollisionOption.OpenIfExists);
                foreach (string name in new[] { "events.previous.jsonl", "events.jsonl" })
                {
                    var file = await folder.TryGetItemAsync(name) as StorageFile;
                    if (file == null) continue;
                    if ((await file.GetBasicPropertiesAsync()).Size > 3 * 1024 * 1024) { skipped++; continue; }
                    foreach (string line in (await FileIO.ReadTextAsync(file)).Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try { var safe = SanitizeRecord(JObject.Parse(line)); if (safe != null) records.Enqueue(safe); else skipped++; }
                        catch { skipped++; }
                        if (records.Count > 2000) { records.Dequeue(); skipped++; }
                    }
                }
            }
            finally { Gate.Release(); }
            var version = Package.Current.Id.Version;
            var report = new JObject { ["schema"] = DiagnosticPolicy.Schema, ["product"] = "cx-rai", ["version"] = version.Major + "." + version.Minor + "." + version.Build + "." + version.Revision,
                ["generatedAt"] = DateTimeOffset.UtcNow.ToString("o"), ["dropped"] = Interlocked.Read(ref Dropped), ["skipped"] = skipped,
                ["privacy"] = "Metadata only; no credentials, messages, file names, URLs, account identifiers or tool payloads. Export is local and never auto-uploaded.", ["events"] = new JArray(records) };
            await FileIO.WriteTextAsync(target, report.ToString(Formatting.Indented));
        }
    }
}
