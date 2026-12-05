using System;
using System.Collections.Generic;

namespace CX_RAI.Localization
{
    public static class UiLanguagePolicy
    {
        public const string SettingKey = "RAI_UiLanguage";
        public const string BridgeFileName = "ui-language.txt";

        public static string NormalizePreference(string value)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "en": case "en-us": return "en-US";
                case "zh": case "zh-cn": case "zh-hans": return "zh-CN";
                default: return "system";
            }
        }

        public static string ResolveLanguage(IEnumerable<string> languages)
        {
            if (languages != null)
                foreach (var preference in languages)
                {
                    if (string.IsNullOrWhiteSpace(preference)) continue;
                    var language = preference.Trim().Replace('_', '-').ToLowerInvariant();
                    if (language == "en" || language.StartsWith("en-", StringComparison.Ordinal)) return "en";
                    if (language != "zh" && !language.StartsWith("zh-", StringComparison.Ordinal)) continue;
                    var parts = language.Split('-');
                    if (Array.IndexOf(parts, "hans") >= 0) return "zh-Hans";
                    if (Array.IndexOf(parts, "hant") >= 0 || Array.IndexOf(parts, "tw") >= 0 ||
                        Array.IndexOf(parts, "hk") >= 0 || Array.IndexOf(parts, "mo") >= 0) return "zh-Hant";
                    return "zh-Hans";
                }
            return "en";
        }
    }
}
