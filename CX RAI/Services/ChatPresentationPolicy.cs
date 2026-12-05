using System;
using System.Text.RegularExpressions;
using System.Text;
using System.Collections.Generic;
namespace CX_RAI.Services
{
    public static class ChatPresentationPolicy
    {
        public const string FinalAnswerMarker = "[RAI_FINAL]";

        public static string ToolRoundInstruction(int completedRounds)
        {
            return completedRounds > 8
                ? "Completed tool rounds: " + completedRounds + ". Continue if tools are still required. When done, give one final task summary in this continuation, after [RAI_FINAL]. Do not repeat an answer or restart the task."
                : "Completed tool rounds: " + completedRounds + ". Continue if tools are still required. When done, answer once normally, without a separate task summary or [RAI_FINAL].";
        }

        public static bool CanRetryToolStream(bool retryable, int retry, string content, string reasoning)
        {
            return retryable && retry < 3 && string.IsNullOrEmpty(content) && string.IsNullOrEmpty(reasoning);
        }
        public static int FinalAnswerOffset(string content, int minimumMarkerOffset = 0)
        {
            if (string.IsNullOrEmpty(content) || minimumMarkerOffset >= content.Length) return -1;
            int index = content.IndexOf(FinalAnswerMarker, minimumMarkerOffset, StringComparison.OrdinalIgnoreCase);
            return index < 0 ? -1 : VisibleContent(content.Substring(0, index)).Length;
        }

        public static string VisibleContent(string content)
        {
            string text = Regex.Replace(content ?? string.Empty,
                @"\[TITLE\][\s\S]*?(?:\[/TITLE\]|$)|\[/TITLE\]", string.Empty, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\[/?RAI_FINAL\]", string.Empty, RegexOptions.IgnoreCase);
            foreach (string marker in new[] { "[TITLE]", "[/TITLE]", FinalAnswerMarker, "[/RAI_FINAL]" })
                for (int length = Math.Min(marker.Length - 1, text.Length); length > 0; length--)
                    if (text.EndsWith(marker.Substring(0, length), StringComparison.OrdinalIgnoreCase))
                    {
                        text = text.Substring(0, text.Length - length);
                        break;
                    }
            return text;
        }

        public sealed class QuestionBlock
        {
            public int Index { get; set; }
            public int Length { get; set; }
            public string Json { get; set; }
        }

        // Only explicit ask-user fences are interactive, never arbitrary code.
        // Balanced JSON is independent of a provider's truncated closing fence.
        public static IList<QuestionBlock> QuestionBlocks(string content)
        {
            string text = content ?? string.Empty;
            var blocks = new List<QuestionBlock>();
            var pattern = new Regex(@"(?<fence>\x60{3,}|~{3,})[\t ]*rai_ask_user\b\s*", RegexOptions.IgnoreCase);
            int offset = 0;
            while (offset < text.Length)
            {
                var start = pattern.Match(text, offset);
                if (!start.Success) break;
                int jsonStart = start.Index + start.Length;
                while (jsonStart < text.Length && char.IsWhiteSpace(text[jsonStart])) jsonStart++;
                int depth = 0, jsonEnd = -1;
                bool quoted = false, escaped = false;
                if (jsonStart < text.Length && text[jsonStart] == '{')
                {
                    for (int index = jsonStart; index < text.Length; index++)
                    {
                        char ch = text[index];
                        if (quoted)
                        {
                            if (escaped) escaped = false;
                            else if (ch == '\\') escaped = true;
                            else if (ch == '"') quoted = false;
                        }
                        else if (ch == '"') quoted = true;
                        else if (ch == '{') depth++;
                        else if (ch == '}' && --depth == 0) { jsonEnd = index + 1; break; }
                    }
                }
                int end = jsonEnd < 0 ? text.Length : jsonEnd;
                if (jsonEnd >= 0)
                {
                    var close = Regex.Match(text.Substring(jsonEnd), @"^[\t \r\n]*(?:\x60{2,}|~{3,})[\t ]*(?:\r?\n)?");
                    if (close.Success) end += close.Length;
                }
                blocks.Add(new QuestionBlock { Index = start.Index, Length = end - start.Index,
                    Json = jsonEnd < 0 ? null : text.Substring(jsonStart, jsonEnd - jsonStart) });
                offset = end;
            }
            return blocks;
        }

        // Keep the original buffer for persistence, but never show partial question JSON to the user.
        public static string StreamingText(string content, string questionPlaceholder = "\n（问题选项将在生成结束后显示）\n")
        {
            string text = VisibleContent(content);
            var result = new StringBuilder();
            int offset = 0;
            foreach (var block in QuestionBlocks(text))
            {
                result.Append(text, offset, block.Index - offset);
                result.Append(questionPlaceholder);
                offset = block.Index + block.Length;
            }
            result.Append(text, offset, text.Length - offset);
            return result.ToString();
        }
        public static int StreamingOffset(string content, int visibleOffset, string questionPlaceholder = "\n（问题选项将在生成结束后显示）\n")
        {
            string visible = VisibleContent(content);
            return StreamingText(visible.Substring(0, Math.Max(0, Math.Min(visible.Length, visibleOffset))), questionPlaceholder).Length;
        }
        public static string ToolLabel(string name)
        {
            switch (name)
            {
                case "read_skill": return "读取技能";
                case "run_command": case "sandbox_exec": return "执行命令";
                case "web_search": case "search": return "联网搜索";
                case "generate_image": return "生成图片";
                case "read_file": return "读取文件";
                case "write_file": case "create_file": return "写入文件";
                case "list_files": case "list_directory": return "浏览文件";
                case "cxrai_setting": return "应用设置";
                default: return "工具操作";
            }
        }
        public static string ToolStatus(string status)
        {
            switch (status)
            {
                case "complete": case "completed": case "done": case "result": return "已完成";
                case "no_results": return "未找到结果";
                case "error": case "failed": case "timeout": return "未完成";
                case "denied": case "rejected": return "已拒绝";
                case "cancelled": case "canceled": return "已取消";
                case "unrecorded": return "状态未记录";
                case "interrupted": return "结果未确认";
                case "delivery_failed": return "结果回传失败";
                case "pending": case "tool_pending_client": return "等待本机处理";
                default: return "处理中";
            }
        }
    }
}
