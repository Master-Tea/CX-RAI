using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace CX_RAI.Services
{
    // Only interrupted turns are recovery data. Never merge arbitrary stale cache history.
    internal sealed class InterruptedTurnArchive
    {
        private readonly string root;
        private readonly Func<string, string, Task> replace;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        internal InterruptedTurnArchive(string root, Func<string, string, Task> replace)
        { this.root = root; this.replace = replace; }

        private sealed class Turn
        {
            public string Before;
            public int Index;
            public ChatMessage User;
            public ChatMessage Reply;
            public bool ObservedOnServer;
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty)).Select(b => b.ToString("x2")));
        }
        private string FileName(string scope, string session) => Path.Combine(root, Hash(scope).Substring(0, 32), Hash(session).Substring(0, 32) + ".json");
        private static string Advance(string before, ChatMessage user) => string.Join("\n",
            (before ?? string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Concat(new[] { Hash(user.Content ?? string.Empty) }).Reverse().Take(8).Reverse());
        private static bool User(ChatMessage m) => m?.Role == "user";
        private static List<Turn> Capture(IList<ChatMessage> messages)
        {
            var result = new List<Turn>();
            string before = string.Empty;
            int index = 0;
            for (int i = 0; i < messages.Count; i++)
            {
                var user = messages[i];
                if (!User(user)) continue;
                if (user.IsInterrupted)
                    result.Add(new Turn { Before = before, Index = index, User = user,
                        Reply = i + 1 < messages.Count && messages[i + 1]?.Role == "assistant" && messages[i + 1].IsInterrupted
                            ? messages[i + 1] : null });
                before = Advance(before, user);
                index++;
            }
            return result;
        }

        internal async Task SaveAsync(string scope, string session, IList<ChatMessage> messages, Func<bool> current)
        {
            if (messages == null || string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(session)) return;
            // Detach before waiting: a later turn must not mutate an in-flight disk write.
            string json = JsonConvert.SerializeObject(Capture(messages));
            if (Encoding.UTF8.GetByteCount(json) > 8 * 1024 * 1024) throw new IOException("Recovery snapshot exceeds limit.");
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!current()) return;
                string file = FileName(scope, session);
                var old = await Task.Run(() => Read(file)).ConfigureAwait(false);
                var turns = JsonConvert.DeserializeObject<List<Turn>>(json);
                foreach (var turn in turns)
                    turn.ObservedOnServer = old.Any(t => t.Before == turn.Before && t.User?.Content == turn.User?.Content && t.ObservedOnServer);
                await WriteAsync(file, turns, current).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        internal async Task RestoreAsync(string scope, string session, List<ChatMessage> messages, Func<bool> current)
        {
            if (messages == null || string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(session)) return;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!current()) return;
                string file = FileName(scope, session);
                var turns = await Task.Run(() => Read(file)).ConfigureAwait(false);
                var retained = new List<Turn>();
                foreach (var turn in turns.OrderBy(t => t.Index))
                {
                    if (turn.User == null || !User(turn.User)) continue;
                    string before = string.Empty;
                    var positions = new List<int>();
                    for (int i = 0; i <= messages.Count; i++)
                    {
                        if (i < messages.Count && !User(messages[i])) continue;
                        if (before == turn.Before) positions.Add(i);
                        if (i == messages.Count) break;
                        before = Advance(before, messages[i]);
                    }
                    // Bounded suffix anchors survive mobile history trimming. Ambiguous or
                    // changed/deleted prefixes are never guessed back into history.
                    if (positions.Count != 1) continue;
                    int position = positions[0];
                    bool found = position < messages.Count && messages[position].Content == turn.User.Content;
                    if (!found && turn.ObservedOnServer) continue;
                    if (!found) messages.Insert(position, turn.User);
                    else
                    {
                        turn.ObservedOnServer = true;
                        var user = messages[position];
                        if (position + 1 < messages.Count && messages[position + 1]?.Role == "assistant" &&
                            !string.IsNullOrEmpty(messages[position + 1].Content) && !messages[position + 1].IsInterrupted) continue;
                        user.IsInterrupted = true;
                    }
                    if (turn.Reply != null && !(position + 1 < messages.Count && messages[position + 1].IsInterrupted && messages[position + 1].Role == "assistant"))
                        messages.Insert(position + 1, turn.Reply);
                    retained.Add(turn);
                }
                if (current()) await WriteAsync(file, retained, current).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }

        private static List<Turn> Read(string file)
        {
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8 * 1024 * 1024) return new List<Turn>();
                return (JsonConvert.DeserializeObject<List<Turn>>(File.ReadAllText(file), new JsonSerializerSettings { MaxDepth = 32 }) ?? new List<Turn>())
                    .Where(t => t != null && t.User?.IsInterrupted == true && User(t.User)).ToList();
            }
            catch (JsonException) { return new List<Turn>(); }
        }
        private async Task WriteAsync(string file, List<Turn> turns, Func<bool> current)
        {
            if (!current()) return;
            if (turns.Count == 0) { if (File.Exists(file)) File.Delete(file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temporary = file + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp";
            try
            {
                await Task.Run(() => File.WriteAllText(temporary, JsonConvert.SerializeObject(turns), new UTF8Encoding(false))).ConfigureAwait(false);
                if (current()) await replace(temporary, file).ConfigureAwait(false);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        internal async Task DeleteAsync(string scope, string session)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try { string file = FileName(scope, session); if (File.Exists(file)) File.Delete(file); }
            finally { gate.Release(); }
        }
    }
}
