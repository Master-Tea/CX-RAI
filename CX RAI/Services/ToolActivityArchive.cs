using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    // Local presentation history, separate from the evictable 50-conversation cache.
    // Only hashes identify turns; no extra conversation text is duplicated here.
    internal sealed class ToolActivityArchive
    {
        private readonly string root;
        private readonly Func<string, string, Task> replace;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

        private sealed class Entry
        {
            public string Key, Timeline, UserId, ReplyId;
            public JObject Trace;
            [JsonIgnore] public ChatMessage Message;
        }

        internal ToolActivityArchive(string root, Func<string, string, Task> replace)
        {
            this.root = root;
            this.replace = replace;
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty))).Replace("-", "").ToLowerInvariant();
        }

        private string Folder(string scope, string session) { return Path.Combine(root, Hash(scope + "\n" + session).Substring(0, 32)); }

        private static List<Entry> Entries(IList<ChatMessage> messages)
        {
            var entries = new List<Entry>();
            var users = messages.Where(m => m?.Role == "user").Select(m => Hash(m.Content)).ToArray();
            string timeline = Hash(string.Join("\n", users));
            ChatMessage user = null;
            foreach (var message in messages)
            {
                if (message?.Role == "user") user = message;
                else if (message?.Role == "assistant" && user != null && !string.IsNullOrEmpty(message.Content))
                    entries.Add(new Entry { Key = Hash(Hash(user.Content) + "\n" + Hash(message.Content)),
                        Timeline = timeline, UserId = user.Id, ReplyId = message.Id, Message = message });
            }
            // Identical repeated prompts/replies without stable server ids cannot be safely guessed.
            var counts = entries.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.Count());
            return entries.Where(e => counts[e.Key] == 1).ToList();
        }

        internal async Task SaveAsync(string scope, string session, IList<ChatMessage> messages, Func<bool> current)
        {
            if (messages == null || string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(session)) return;
            var entries = Entries(messages);
            foreach (var entry in entries)
            {
                var activities = ToolActivityState.FromTrace(entry.Message.ProcessTrace);
                string error = ToolActivityState.ErrorFromTrace(entry.Message.ProcessTrace);
                if (!activities.Any(a => !string.IsNullOrEmpty(a.Arguments) || !string.IsNullOrEmpty(a.Result)) && string.IsNullOrEmpty(error)) continue;
                var state = new ToolActivityState();
                foreach (var row in activities) state.Record(row.Tool, row.Id, row.Status, row.Detail, row.Arguments, row.Result, row.ContentOffset);
                JToken original = entry.Message.ProcessTrace;
                if (original?.Type == JTokenType.String) original = JToken.Parse((string)original);
                state.MarkFinalAnswer(ToolActivityState.ReadOffset(original?["finalAnswerOffset"]));
                entry.Trace = state.Capture(error);
            }
            entries = entries.Where(e => e.Trace != null).ToList();
            if (entries.Count == 0) return;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var entry in entries)
                {
                    if (!current()) return;
                    string folder = Folder(scope, session);
                    string destination = Path.Combine(folder, entry.Key.Substring(0, 32) + ".json");
                    string temporary = destination + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp";
                    try
                    {
                        await Task.Run(() => { Directory.CreateDirectory(folder); File.WriteAllText(temporary,
                            JsonConvert.SerializeObject(entry), new UTF8Encoding(false)); }).ConfigureAwait(false);
                        if (!current()) return;
                        await replace(temporary, destination).ConfigureAwait(false);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            finally { gate.Release(); }
        }

        internal async Task RestoreAsync(string scope, string session, IList<ChatMessage> messages, Func<bool> current)
        {
            if (messages == null || string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(session)) return;
            var entries = Entries(messages);
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var target in entries)
                {
                    if (!current()) return;
                    string file = Path.Combine(Folder(scope, session), target.Key.Substring(0, 32) + ".json");
                    if (!File.Exists(file) || new FileInfo(file).Length > 12 * 1024 * 1024) continue;
                    Entry saved;
                    try { saved = await Task.Run(() => JsonConvert.DeserializeObject<Entry>(File.ReadAllText(file),
                        new JsonSerializerSettings { MaxDepth = 32 })).ConfigureAwait(false); }
                    catch (JsonException) { continue; }
                    bool userId = !string.IsNullOrEmpty(saved?.UserId) && !string.IsNullOrEmpty(target.UserId);
                    bool replyId = !string.IsNullOrEmpty(saved?.ReplyId) && !string.IsNullOrEmpty(target.ReplyId);
                    if (saved?.Key != target.Key || (userId && saved.UserId != target.UserId) || (replyId && saved.ReplyId != target.ReplyId) ||
                        (!userId && !replyId && saved.Timeline != target.Timeline) || !current()) continue;
                    if (ToolActivityState.FromTrace(saved.Trace).Count == 0 && string.IsNullOrEmpty(ToolActivityState.ErrorFromTrace(saved.Trace))) continue;
                    JObject trace = target.Message.ProcessTrace as JObject;
                    if (trace == null && target.Message.ProcessTrace?.Type == JTokenType.String)
                        try { trace = JObject.Parse((string)target.Message.ProcessTrace); } catch (JsonException) { }
                    trace = trace == null ? new JObject() : (JObject)trace.DeepClone();
                    trace["tools"] = saved.Trace["tools"].DeepClone();
                    if (saved.Trace["finalAnswerOffset"] != null) trace["finalAnswerOffset"] = saved.Trace["finalAnswerOffset"].DeepClone();
                    if (saved.Trace["error"] != null) trace["error"] = saved.Trace["error"].DeepClone();
                    target.Message.ProcessTrace = trace;
                }
            }
            finally { gate.Release(); }
        }

        internal async Task DeleteAsync(string scope, string session)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                string folder = Folder(scope, session);
                if (Directory.Exists(folder))
                    foreach (string file in Directory.GetFiles(folder, "*.json")) File.Delete(file);
            }
            finally { gate.Release(); }
        }
    }
}
