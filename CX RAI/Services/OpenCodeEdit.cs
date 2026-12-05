// Adapted from anomalyco/opencode packages/core/src/tool/plugin/edit.ts
// commit fe046564650854594c4c5aa22270f46d9de6cace, MIT, Copyright (c) 2025 opencode.
// The full license is packaged in Assets/Skills/THIRD-PARTY-NOTICES.txt.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CX_RAI.Services
{
    public static class OpenCodeEdit
    {
        private static string Normalize(string text)
        {
            var result = new StringBuilder(text.Length);
            foreach (char ch in text)
                result.Append("‘’‚‛".Contains(ch) ? '\'' : "“”„‟".Contains(ch) ? '"'
                    : "‐‑‒–—―−".Contains(ch) ? '-' : ch == '\u00a0' || ch >= '\u2002' && ch <= '\u200a'
                    || ch == '\u202f' || ch == '\u205f' || ch == '\u3000' ? ' ' : ch);
            return result.ToString();
        }

        private static List<int> Occurrences(string content, string search, bool replaceAll)
        {
            var result = new List<int>();
            int offset = 0;
            while ((offset = content.IndexOf(search, offset, StringComparison.Ordinal)) >= 0)
            {
                result.Add(offset);
                offset += replaceAll ? search.Length : 1;
            }
            return result;
        }

        public static string Replace(string source, string oldText, string newText, bool replaceAll = false)
        {
            if (string.IsNullOrEmpty(oldText)) throw new ArgumentException("old_text must not be empty.");
            string search = oldText.Replace("\r\n", "\n");
            string replacement = (newText ?? string.Empty).Replace("\r\n", "\n");
            if (search == replacement) throw new ArgumentException("old_text and new_text must differ.");
            string view = source.Replace("\r\n", "\n");
            var matches = Occurrences(view, search, replaceAll);
            if (matches.Count == 0) matches = Occurrences(Normalize(view), Normalize(search), replaceAll);
            if (matches.Count == 0) throw new InvalidOperationException("old_text was not found. Read the file again and use exact text.");
            if (!replaceAll && matches.Count != 1)
                throw new InvalidOperationException("old_text matches multiple locations. Include more surrounding lines or set replace_all explicitly.");

            // Map LF offsets back to original bytes; untouched CRLF and mixed endings survive.
            var offsets = new int[view.Length + 1];
            int cursor = 0;
            for (int index = 0; index < source.Length; index++)
            {
                offsets[cursor++] = index;
                if (source[index] == '\r' && index + 1 < source.Length && source[index + 1] == '\n') index++;
            }
            offsets[view.Length] = source.Length;
            int crlf = source.Split(new[] { "\r\n" }, StringSplitOptions.None).Length - 1;
            string fallback = crlf > view.Count(ch => ch == '\n') - crlf ? "\r\n" : "\n";
            var result = new StringBuilder(source);
            foreach (int start in matches.AsEnumerable().Reverse())
            {
                int from = offsets[start], to = offsets[start + search.Length];
                string region = source.Substring(from, to - from);
                var endings = System.Text.RegularExpressions.Regex.Matches(region, "\\r?\\n");
                string[] lines = replacement.Split('\n');
                var value = new StringBuilder();
                for (int line = 0; line < lines.Length; line++)
                {
                    value.Append(lines[line]);
                    if (line < lines.Length - 1) value.Append(line < endings.Count ? endings[line].Value : fallback);
                }
                result.Remove(from, to - from).Insert(from, value.ToString());
            }
            return result.ToString();
        }
    }
}
