using System;
using System.Collections.Generic;
using System.Text;

namespace CX_RAI.Services
{
    public static class SkillPresentationPolicy
    {
        public static string MenuSignature(IEnumerable<SkillDescriptor> skills)
        {
            var result = new StringBuilder();
            if (skills != null)
            {
                foreach (SkillDescriptor skill in skills)
                {
                    if (skill == null || !skill.IsEnabled)
                        continue;
                    AppendField(result, skill.Key);
                    AppendField(result, skill.DisplayName);
                    AppendField(result, skill.Glyph);
                    AppendField(result, skill.Description);
                }
            }
            return result.ToString();
        }

        public static IList<string> EnabledSelection(IEnumerable<string> selected, IEnumerable<SkillDescriptor> skills)
        {
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (skills != null)
                foreach (SkillDescriptor skill in skills)
                    if (skill != null && skill.IsEnabled && !string.IsNullOrWhiteSpace(skill.Key))
                        enabled.Add(skill.Key);

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (selected != null)
                foreach (string key in selected)
                    if (key != null && enabled.Contains(key) && seen.Add(key))
                        result.Add(key);
            return result;
        }

        private static void AppendField(StringBuilder result, string value)
        {
            string text = value ?? string.Empty;
            result.Append(text.Length).Append(':').Append(text);
        }
    }
}
