using System;
using System.Collections.Generic;

namespace CX_RAI.Services
{
    public static class SkillModePolicy
    {
        public static bool DefaultEnabled(string key, bool agentMode)
        {
            if (key == "humanizer") return false;
            if (key == "local-tools" || key == "ponytail" || key.StartsWith("ponytail-", StringComparison.Ordinal))
                return agentMode;
            return true;
        }

        public static bool Resolve(string key, bool agentMode, bool legacyEnabled,
            ISet<string> enabled, ISet<string> disabled)
        {
            if (disabled.Contains(key)) return false;
            if (enabled.Contains(key)) return true;
            return legacyEnabled && DefaultEnabled(key, agentMode);
        }

        // Public commands stay readable in either language; upstream names remain accepted aliases.
        public static string CommandSkill(string text)
        {
            string command = (text ?? string.Empty).TrimStart().Split(new[] { ' ', '\t', '\r', '\n' }, 2)[0].ToLowerInvariant();
            switch (command)
            {
                case "/极简编码": case "/minimal": case "/ponytail": return "ponytail";
                case "/审查变更": case "/review": case "/review-changes": case "/ponytail-review": return "ponytail-review";
                case "/审查代码": case "/审计仓库": case "/audit": case "/audit-code": case "/review-code": case "/ponytail-audit": return "ponytail-audit";
                case "/技术债务": case "/debt": case "/ponytail-debt": return "ponytail-debt";
                case "/节省基准": case "/gain": case "/ponytail-gain": return "ponytail-gain";
                case "/技能帮助": case "/skill-help": case "/ponytail-help": return "ponytail-help";
                default: return null;
            }
        }

        public static string PublicCommand(string skill, bool english)
        {
            switch (skill)
            {
                case "ponytail": return english ? "/minimal" : "/极简编码";
                case "ponytail-review": return english ? "/review" : "/审查变更";
                case "ponytail-audit": return english ? "/audit" : "/审查代码";
                case "ponytail-debt": return english ? "/debt" : "/技术债务";
                case "ponytail-gain": return english ? "/gain" : "/节省基准";
                default: return english ? "/skill-help" : "/技能帮助";
            }
        }

        public static string LocalizeCommands(string content, bool english)
        {
            foreach (string skill in new[] { "ponytail-review", "ponytail-audit", "ponytail-debt", "ponytail-gain", "ponytail-help", "ponytail" })
                content = content.Replace("/" + skill, PublicCommand(skill, english));
            return content;
        }
    }
}
