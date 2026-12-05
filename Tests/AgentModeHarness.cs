using System;
using System.Collections.Generic;
using CX_RAI.Services;

class AgentModeHarness
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static void Reject(Action action, string message)
    {
        try { action(); } catch (ArgumentException) { checks++; return; } catch (InvalidOperationException) { checks++; return; }
        throw new Exception(message);
    }

    static int Main()
    {
        try
        {
            var empty = new HashSet<string>();
            foreach (bool agent in new[] { false, true })
            {
                Check(!SkillModePolicy.DefaultEnabled("humanizer", agent), "Humanizer must default off in both modes");
                Check(SkillModePolicy.DefaultEnabled("documents", agent), "Existing Chat skills remain available");
                foreach (string key in new[] { "ponytail", "ponytail-audit", "ponytail-review", "ponytail-gain", "ponytail-debt", "local-tools" })
                    Check(SkillModePolicy.DefaultEnabled(key, agent) == agent, "Agent skill default leaked into Chat: " + key);
            }
            Check(SkillModePolicy.Resolve("humanizer", false, true, new HashSet<string> { "humanizer" }, empty), "Manual Chat opt-in must work");
            Check(!SkillModePolicy.Resolve("ponytail", true, true, empty, new HashSet<string> { "ponytail" }), "Agent disable must survive auto activation");
            Check(!SkillModePolicy.Resolve("documents", true, false, empty, empty), "Legacy explicit disables must survive");
            Check(SkillModePolicy.Resolve("documents", true, false, new HashSet<string> { "documents" }, empty), "New explicit mode choice overrides legacy setting");
            foreach (string command in new[] { "/审查代码", "/audit", "/review-code", "/ponytail-audit" })
                Check(SkillModePolicy.CommandSkill(command + " src") == "ponytail-audit", "Audit command mapping: " + command);
            foreach (string key in new[] { "ponytail", "ponytail-review", "ponytail-audit", "ponytail-debt", "ponytail-gain", "ponytail-help" })
                foreach (bool english in new[] { false, true })
                {
                    string command = SkillModePolicy.PublicCommand(key, english);
                    Check(!command.Contains("ponytail"), "Internal command exposed to users");
                    Check(SkillModePolicy.CommandSkill(command) == key, "Public command does not round trip");
                }
            Check(SkillModePolicy.CommandSkill("please /audit this") == null, "Only a leading command should map");
            Check(SkillModePolicy.LocalizeCommands("Use /ponytail-audit then /ponytail", false) == "Use /审查代码 then /极简编码", "Skill text uses readable Chinese commands");
            Check(SkillModePolicy.LocalizeCommands("Use /ponytail-review /ponytail-help", true) == "Use /review /skill-help", "Long command aliases replaced before base command");

            Check(OpenCodeEdit.Replace("a\r\nb\r\nc\n", "b\nc", "B\nC") == "a\r\nB\r\nC\n", "Mixed line endings and untouched context must survive");
            Check(OpenCodeEdit.Replace("const title = “old”;\n", "const title = \"old\";", "const title = \"new\";") == "const title = \"new\";\n", "OpenCode unicode-normalized edit tier");
            Check(OpenCodeEdit.Replace("a old b old", "old", "new", true) == "a new b new", "Explicit replace_all");
            Check(OpenCodeEdit.Replace("xx", "xx", "") == "", "Deletion of an exact region");
            Reject(() => OpenCodeEdit.Replace("same same", "same", "new"), "Ambiguous edit must fail");
            Reject(() => OpenCodeEdit.Replace("aaa", "aa", "new"), "Overlapping ambiguous edit must fail");
            Check(OpenCodeEdit.Replace("aaa", "aa", "b", true) == "ba", "Replace all uses non-overlapping matches");
            Reject(() => OpenCodeEdit.Replace("source", "missing", "new"), "Missing source must fail");
            Reject(() => OpenCodeEdit.Replace("source", "", "new"), "Empty search must fail");
            Reject(() => OpenCodeEdit.Replace("source", "source", "source"), "No-op edit must fail");
            Check(PromptCachePolicy.Fields("https://api.openai.com/v1/chat/completions", "conversation-one").ToString()
                == PromptCachePolicy.Fields("https://api.openai.com/v1/chat/completions", "conversation-one").ToString(), "Cache key must be stable");
            Check(PromptCachePolicy.Fields("https://api.openai.com/v1/chat/completions", "conversation-one").ToString()
                != PromptCachePolicy.Fields("https://api.openai.com/v1/chat/completions", "conversation-two").ToString(), "Different conversations need separate keys");
            Check(PromptCachePolicy.Fields("https://relay.example/v1/chat/completions", "one") == null, "Arbitrary providers must not receive unsupported options");
            Check(!PromptCachePolicy.IsOfficial("https://api.openai.com.example/v1/chat/completions"), "Official host boundary");
            Console.WriteLine("PASS: " + checks + " Agent defaults, explicit settings, localized commands, real edit algorithm and cache key assertions");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
