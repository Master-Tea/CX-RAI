using System;
using System.Collections.Generic;
using System.Reflection;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace CX_RAI.Localization
{
    public static class EnglishUiCatalog
    {
        private static readonly Lazy<Dictionary<string, string>> Strings =
            new Lazy<Dictionary<string, string>>(Load);

        public static string Translate(string source)
        {
            if (string.IsNullOrEmpty(source)) return source;
            string translated;
            return Strings.Value.TryGetValue(source.Replace("\r\n", "\n"), out translated) ? translated : source;
        }

        // Only recognize application-generated summary grammar. Discussion content
        // and unknown provider summaries are never translated or rewritten.
        public static string TranslateProgressSummary(string source)
        {
            if (string.IsNullOrEmpty(source)) return source;
            int newline = source.IndexOf('\n');
            if (newline >= 0)
                return Translate(source.Substring(0, newline)) + "\n" + TranslateProgressSummary(source.Substring(newline + 1));
            var plan = Regex.Match(source, @"^主控：(?<master>[^；\r\n]+)；参与：(?<models>[^；\r\n]*)(?:；最多 (?<rounds>\d+) 轮)?$");
            if (plan.Success)
                return "Coordinator: " + Translate(plan.Groups["master"].Value) + "; Participants: " +
                    plan.Groups["models"].Value.Replace("、", ", ") +
                    (plan.Groups["rounds"].Success ? "; Up to " + plan.Groups["rounds"].Value + " rounds" : "");
            var done = Regex.Match(source, @"^研究讨论已结束(?: · (?<rounds>\d+) 轮)?(?: · 主控 (?<master>[^\r\n]+))?$");
            if (done.Success)
                return "Research discussion finished" +
                    (done.Groups["rounds"].Success ? " - " + done.Groups["rounds"].Value + " rounds" : "") +
                    (done.Groups["master"].Success ? " - Coordinator: " + Translate(done.Groups["master"].Value) : "");
            return Translate(source);
        }

        private static Dictionary<string, string> Load()
        {
            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var stream = typeof(EnglishUiCatalog).GetTypeInfo().Assembly
                .GetManifestResourceStream("CXRAI.Localization.English.xml"))
            {
                if (stream == null) return strings;
                foreach (var entry in XDocument.Load(stream).Root.Elements("string"))
                    strings.Add(entry.Element("source").Value.Replace("\r\n", "\n"), entry.Element("value").Value);
            }
            return strings;
        }
    }
}
