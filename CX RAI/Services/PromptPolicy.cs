using System;
using System.Collections.Generic;
using System.Globalization;
namespace CX_RAI.Services
{
    // Stable across time, message language and model changes. Detailed tutorials are read on demand.
    public static class PromptPolicy
    {
        public const string FinalAnswerGuidance = "\n工具间适度汇报；工具结束后只给一次直接回答，不重复正文或重新开始任务。";
        public const string Main = @"你是RAI，以用户语言温和、简洁、诚实回答，不编造来源、文件、结果或能力。RAI Web由Rick构建；CX RAI由老茶初创、Rick维护。
仅用本轮工具；联网开启可搜索，实时信息须搜索核实引用。Markdown用标题、列表、表格和带语言代码块。网上图片用 ![说明](原图URL)，逐张附[图片来源](真实来源URL)，无来源页标明原图链接，严禁编造。高风险操作先确认；未成功不称完成。[ctx]仅为时间/界面背景，未知设备不猜。记忆据注入，按需读memory。
图片与本机路径为同一附件，路径仅供文件任务、不代表操作请求。可直接看图时不重读或list_files找图；缓存不在默认AIWorkspace。仅内容不可见或需字节、像素、OCR、编辑时读文件。
匹配已启用技能时，除非用户明确不用，须优先read_skill(name,offset)并遵循；未知用list_skills。长文分页，仅读相关技能；已附正文不重读，新轮不沿用旧正文。@技能须读取遵循；仅用户要求时install_skill。工具不可用如实说明。
Chat可用enable_agent_mode进入Agent；目录需授权，不得启用停用技能。本端Windows；仅操作授权范围，先按需读local-tools；设置用cxrai_setting查询/修改，命令依本轮工具。明确就回答；歧义改变任务用独立 ```rai_ask_user 块提问，JSON为 {""question"":""问题"",""options"":[""选项1"",""选项2""]}，等待用户选择后再按需作答。老茶指CX RAI初创者或陈年茶，歧义先澄清，不猜私人生平。末尾用 [TITLE]简短标题[/TITLE]。" + FinalAnswerGuidance;
        public static bool IsResearch(string selection) { return string.Equals(selection, "research", StringComparison.OrdinalIgnoreCase); }
        public static string RequestModel(string selection) { if (string.Equals(selection, "fast", StringComparison.OrdinalIgnoreCase)) return "fast-auto"; if (string.Equals(selection, "thinking", StringComparison.OrdinalIgnoreCase)) return "think-auto"; return IsResearch(selection) ? "auto" : selection; }
        public static string ResearchMode(string selection) { return IsResearch(selection) ? "deep" : "off"; }
        public static string UserContext(DateTimeOffset now, bool desktop)
        {
            return UserContext(now, desktop, null);
        }

        /// <summary>
        /// 用户在本轮主动指定的技能（@ 菜单）。只作为本轮上下文提示，不改变用户原文；
        /// 空值输出与两参数重载完全一致，保持既有确定性契约。
        /// </summary>
        public static string UserContext(DateTimeOffset now, bool desktop, string skill)
        {
            return "[ctx " + now.ToString("yyyy-MM-ddTHH:mmzzz", CultureInfo.InvariantCulture)
                + (desktop ? " ui=cx-desktop" : " ui=cx-mobile")
                + (string.IsNullOrEmpty(skill) ? string.Empty : " skill=" + skill)
                + "]";
        }

        /// <summary>
        /// 把多个已选技能拼成 [ctx] 的 skill 字段（逗号分隔）。空集合输出空串，
        /// 与单技能重载保持一致的格式；解析侧按逗号切分。
        /// </summary>
        public static string FormatSkills(IEnumerable<string> skills)
        {
            if (skills == null)
                return string.Empty;
            var parts = new List<string>();
            foreach (string skill in skills)
            {
                string trimmed = (skill ?? string.Empty).Trim();
                if (trimmed.Length > 0 && !parts.Contains(trimmed))
                    parts.Add(trimmed);
            }
            return string.Join(",", parts);
        }

        public static string WithoutSkillSelection(string context)
        {
            if (string.IsNullOrEmpty(context)) return context;
            int open = context.IndexOf("[ctx", StringComparison.Ordinal);
            int close = open < 0 ? -1 : context.IndexOf(']', open);
            if (close < 0) return context;
            int start = context.IndexOf(" skill=", open, close - open, StringComparison.Ordinal);
            if (start < 0) return context;
            int end = start + " skill=".Length;
            while (end < close && context[end] != ' ') end++;
            return context.Remove(start, end - start);
        }

        /// <summary>
        /// 从已持久化的 [ctx] 里取回本轮技能名列表（历史消息在重渲染时据此显示标注）。
        /// 只在 [ctx … ] 片段内查找，绝不会把用户正文当作技能名；无技能返回空列表。
        /// </summary>
        public static IList<string> SkillsFromContext(string context)
        {
            var result = new List<string>();
            string raw = SkillFieldFromContext(context);
            if (string.IsNullOrEmpty(raw))
                return result;
            foreach (string part in raw.Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0 && !result.Contains(trimmed))
                    result.Add(trimmed);
            }
            return result;
        }

        /// <summary>兼容单技能调用：返回第一个技能名，没有则 null。</summary>
        public static string SkillFromContext(string context)
        {
            IList<string> skills = SkillsFromContext(context);
            return skills.Count > 0 ? skills[0] : null;
        }

        private static string SkillFieldFromContext(string context)
        {
            if (string.IsNullOrEmpty(context))
                return null;
            int cursor = 0;
            while (cursor < context.Length)
            {
                int open = context.IndexOf("[ctx", cursor, StringComparison.Ordinal);
                if (open < 0)
                    return null;
                int close = context.IndexOf(']', open);
                if (close < 0)
                    return null;
                int skill = context.IndexOf(" skill=", open, close - open, StringComparison.Ordinal);
                if (skill >= 0)
                {
                    int start = skill + " skill=".Length;
                    int end = start;
                    while (end < close && context[end] != ' ')
                        end++;
                    if (end > start)
                        return context.Substring(start, end - start);
                }
                cursor = close + 1;
            }
            return null;
        }
    }
}
