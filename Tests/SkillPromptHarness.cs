using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    public sealed class SkillDescriptor
    {
        public string Key { get; set; }
        public string Description { get; set; }
        public string DisplayName { get; set; }
        public bool IsEnabled { get; set; } = true;
    }
    public sealed class ChatToolCall
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Arguments { get; set; }
    }
    public sealed class ChatMessage
    {
        public string Id { get; set; }
        public string Role { get; set; }
        public string Content { get; set; }
        public string ReasoningContent { get; set; }
        public string ToolCallId { get; set; }
        public List<ChatToolCall> ToolCalls { get; set; }
    }
}

public static class SkillPromptHarness
{
    private static int assertions;
    private static void Check(bool ok, string name)
    {
        assertions++;
        if (!ok) throw new InvalidOperationException(name);
    }

    public static void Main() { Run().GetAwaiter().GetResult(); }
    private static async Task Run()
    {
        var skills = Enumerable.Range(0, 400).Select(i => new SkillDescriptor
        { Key = "skill-" + i, Description = new string('d', 300) }).ToList();
        skills.Add(new SkillDescriptor { Key = "disabled", Description = "hidden", IsEnabled = false });
        JArray catalog = SkillPromptPolicy.Catalog(skills, new[] { "skill-399" });
        Check(catalog.ToString(Newtonsoft.Json.Formatting.None).Length <= SkillPromptPolicy.MaxCatalogChars, "Catalog budget");
        Check(catalog[0].Value<string>("name") == "skill-399", "Explicit selection kept in bounded catalog");
        Check(catalog.All(item => item.Value<string>("description").Length <= 72), "Description budget");
        Check(!catalog.Any(item => item.Value<string>("name") == "disabled"), "Disabled absent");
        Check(SkillPromptPolicy.Catalog(new[] { skills.Last() }).Count == 0, "Disabled-only catalog absent");
        Check(SkillPromptPolicy.Catalog(null).Count == 0, "Null catalog");
        Check(SkillPromptPolicy.CatalogHint(new JArray()) == null, "Empty catalog hint");
        JObject listPage = JObject.Parse(SkillPromptPolicy.ListResult(skills, 0));
        Check(((JArray)listPage["skills"]).Count == 24 && listPage.Value<int>("next_offset") == 24, "Discovery is paged");
        Check(listPage.ToString().Length < 16000, "Discovery stays bounded");
        Check(SkillPromptPolicy.OneLine("first\nsecond\tlast", 80) == "first second last", "Single line metadata");

        string body = "SKILL_BODY_SENTINEL" + new string('x', 119900);
        Check(!SkillPromptPolicy.CatalogHint(catalog).Contains("SKILL_BODY_SENTINEL"), "Unused bodies absent");
        string combined = string.Empty;
        int offset = 0, pages = 0;
        while (true)
        {
            string json = SkillPromptPolicy.ReadResult("documents", body, offset);
            JObject page = JObject.Parse(json);
            Check(json.Length <= SkillPromptPolicy.MaxReadResultChars, "Serialized result budget");
            Check(page.Value<string>("content").Length <= SkillPromptPolicy.MaxReadChars, "Read page budget");
            Check(page.Value<int>("offset") == offset, "Page offset");
            combined += page.Value<string>("content");
            pages++;
            if (page.Value<bool>("complete")) break;
            int next = page.Value<int>("next_offset");
            Check(next > offset, "Paging progress");
            offset = next;
        }
        Check(combined == body && pages > 1, "Lossless long-skill pagination");
        Check(JObject.Parse(SkillPromptPolicy.ReadResult("documents", body, -1)).Value<bool>("success") == false, "Negative offset rejected");
        string escaped = string.Concat(Enumerable.Repeat("\u0001\\\"", 20000));
        Check(SkillPromptPolicy.ReadResult("odd", escaped, 0).Length <= SkillPromptPolicy.MaxReadResultChars, "Escaped JSON stays bounded");

        string fullResult = SkillPromptPolicy.ReadResult("documents", body, 0);
        var messages = new List<ChatMessage>
        {
            new ChatMessage { Role = "assistant", ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "skill-call", Name = "read_skill" } } },
            new ChatMessage { Role = "tool", ToolCallId = "skill-call", Content = fullResult },
            new ChatMessage { Role = "tool", ToolCallId = "file-call", Content = "real file result" },
            new ChatMessage { Role = "user", Content = "Continue unrelated chat" }
        };
        List<ChatMessage> prepared = SkillPromptPolicy.PrepareHistory(messages);
        Check(!prepared[1].Content.Contains("SKILL_BODY_SENTINEL"), "Past skill body omitted from new turn");
        Check(prepared[1].ToolCallId == "skill-call" && prepared[0].ToolCalls[0].Id == "skill-call", "Tool pair retained");
        Check(prepared[2].Content == "real file result", "Non-skill results unchanged");
        Check(messages[1].Content == fullResult, "Persisted original not mutated");
        Check(SkillPromptPolicy.PrepareHistory(prepared)[1].Content == prepared[1].Content, "History preparation idempotent");
        Check(SkillPromptPolicy.SelectedContext(new JArray()) == null, "No selected skill costs no body");

        var anchor = new JObject { ["role"] = "system", ["content"] = "selected-context" };
        var request = new List<JObject> { anchor };
        var selected = new JArray(JObject.Parse(fullResult));
        var session = new SkillReadSession(request, selected, anchor);
        int reads = 0;
        Func<Task<string>> reader = () => { reads++; return Task.FromResult(fullResult); };
        string repeated = await session.ReadAsync("documents", 0, reader);
        Check(reads == 0 && JObject.Parse(repeated).Value<bool>("already_loaded"), "Selected body reused without read");
        Check(!repeated.Contains("SKILL_BODY_SENTINEL"), "Repeated body not appended");
        await session.ReadAsync("documents", 12000, reader);
        Check(reads == 1, "New page reads normally");
        request.Clear();
        await session.ReadAsync("documents", 0, reader);
        Check(reads == 2, "Compacted anchor permits reread");
        request.Add(new JObject { ["role"] = "assistant", ["tool_calls"] = new JArray(new JObject
        { ["id"] = "live", ["function"] = new JObject { ["name"] = "read_skill" } }) });
        request.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = "live", ["content"] = fullResult });
        await session.ReadAsync("DOCUMENTS", 0, reader);
        Check(reads == 2, "Tool result deduplicates case-insensitively");
        request.Clear();
        await session.ReadAsync("documents", 0, reader);
        Check(reads == 3, "Removed tool result permits reread");

        string activation = new JObject { ["success"] = true, ["agent_mode"] = true,
            ["client_skills"] = new JObject { ["selected"] = new JArray(JObject.Parse(fullResult)) } }.ToString();
        string compactActivation = SkillPromptPolicy.CompactResult(activation);
        Check(!compactActivation.Contains("SKILL_BODY_SENTINEL"), "Agent activation history omits nested skill bodies");
        Check(JObject.Parse(compactActivation).Value<bool>("agent_mode"), "Agent activation state retained in history");
        Check(SkillPromptPolicy.CompactResult(compactActivation) == compactActivation, "Agent history compaction idempotent");
        request.Add(new JObject { ["role"] = "assistant", ["tool_calls"] = new JArray(new JObject
        { ["id"] = "activate", ["function"] = new JObject { ["name"] = "enable_agent_mode" } }) });
        request.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = "activate", ["content"] = activation });
        await session.ReadAsync("documents", 0, reader);
        Check(reads == 3, "Agent activation reuses nested skill pages within the turn");
        request[1]["content"] = compactActivation;
        await session.ReadAsync("documents", 0, reader);
        Check(reads == 4, "Compacted Agent history permits fresh reading");
        var activationHistory = SkillPromptPolicy.PrepareHistory(new List<ChatMessage> {
            new ChatMessage { Role = "assistant", ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "activate", Name = "enable_agent_mode" } } },
            new ChatMessage { Role = "tool", ToolCallId = "activate", Content = activation }
        });
        Check(!activationHistory[1].Content.Contains("SKILL_BODY_SENTINEL"), "New turns compact Agent tool history");

        Check(SkillMentionPolicy.FindStart("@", 1) == 0, "Bare at trigger");
        Check(SkillMentionPolicy.FindStart("\u5e2e\u6211@doc", 6) == 2, "Mention after Chinese text");
        Check(SkillMentionPolicy.FindStart("Make @doc", 9) == 5, "Skill filter trigger");
        Check(SkillMentionPolicy.FindStart("user@example.com", 16) == -1, "Email does not trigger");
        Check(SkillMentionPolicy.FindStart("https://site/@doc", 17) == -1, "URL does not trigger");
        Check(SkillMentionPolicy.FindStart("@two words", 10) == -1, "Whitespace closes mention");
        Check(SkillMentionPolicy.FindStart("@doc", 0) == -1, "Start caret");
        Check(SkillMentionPolicy.Matches("documents", "Word", "DOC"), "Case-insensitive key filter");
        Check(SkillMentionPolicy.Matches("documents", "Word", "word"), "Display name filter");
        Check(!SkillMentionPolicy.Matches("documents", "Word", "slides"), "Unmatched filter");
        Console.WriteLine("PASS: skill prompt/history/paging/cache/mention policy, " + assertions + " executable assertions");
    }
}
