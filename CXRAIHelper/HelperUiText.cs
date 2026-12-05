using System;
using System.Globalization;
using System.IO;
using CX_RAI.Localization;

namespace CXRAIHelper
{
    internal static class HelperUiText
    {
        private static readonly object Sync = new object();
        private static DateTime _nextCheck;
        private static string _language;

        public static string T(string source)
        {
            lock (Sync)
            {
                if (_language == null || DateTime.UtcNow >= _nextCheck)
                {
                    _language = UiLanguagePolicy.ResolveLanguage(new[] { CultureInfo.CurrentUICulture.Name });
                    try
                    {
                        string path = Path.Combine(CommandEngine.BridgeDirectory, UiLanguagePolicy.BridgeFileName);
                        if (File.Exists(path)) _language = UiLanguagePolicy.ResolveLanguage(new[] { File.ReadAllText(path).Trim() });
                    }
                    catch { }
                    _nextCheck = DateTime.UtcNow.AddSeconds(2);
                }
                return _language == "en" ? EnglishUiCatalog.Translate(source) : source;
            }
        }

        public static string Format(string source, params object[] values)
        {
            return string.Format(CultureInfo.CurrentCulture, T(source), values);
        }
    }
}
