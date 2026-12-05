using System;

namespace CX_RAI.Services
{
    public static class SkillMentionPolicy
    {
        public static int FindStart(string text, int caret)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return -1;
            int start = caret - 1;
            while (start >= 0 && text[start] != '@' && !char.IsWhiteSpace(text[start])) start--;
            if (start < 0 || text[start] != '@') return -1;
            if (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] < '\u2e80'
                && "([{（【，。；：！？".IndexOf(text[start - 1]) < 0) return -1;
            string query = text.Substring(start + 1, caret - start - 1);
            if (query.IndexOfAny(new[] { '@', '/', '\\', ':', '.' }) >= 0) return -1;
            return start;
        }

        public static bool Matches(string key, string displayName, string query)
        {
            return string.IsNullOrWhiteSpace(query)
                || (key ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (displayName ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
