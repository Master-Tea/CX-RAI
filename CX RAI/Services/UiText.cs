using System;
using System.Collections.Generic;
using System.Globalization;
using Windows.Globalization;
using Windows.System.UserProfile;
using Windows.Storage;
using System.Threading.Tasks;
using CX_RAI.Localization;

namespace CX_RAI.Services
{
    // Only application-owned UI strings are translated. User content and protocol values stay unchanged.
    internal static class UiText
    {
        private static readonly Lazy<string> Language = new Lazy<string>(() => ResolveLanguage(PreferredLanguages()));
        private static readonly Lazy<CultureInfo> DisplayCulture = new Lazy<CultureInfo>(() =>
            new CultureInfo(IsEnglish ? "en-US" : CurrentLanguage == "zh-Hant" ? "zh-TW" : "zh-CN"));

        public static string CurrentLanguage => Language.Value;
        public static bool IsEnglish => CurrentLanguage == "en";
        public static CultureInfo Culture => DisplayCulture.Value;

        public static string T(string source) => IsEnglish ? EnglishUiCatalog.Translate(source) : source;
        public static string ProgressSummary(string source) => IsEnglish ? EnglishUiCatalog.TranslateProgressSummary(source) : source;

        public static string Format(string source, params object[] values)
        {
            return string.Format(Culture, T(source), values);
        }

        public static string LanguagePreference
        {
            get
            {
                try { return UiLanguagePolicy.NormalizePreference(ApplicationData.Current.LocalSettings.Values[UiLanguagePolicy.SettingKey] as string); }
                catch { return "system"; }
            }
            set { ApplicationData.Current.LocalSettings.Values[UiLanguagePolicy.SettingKey] = UiLanguagePolicy.NormalizePreference(value); }
        }

        public static void Initialize()
        {
            // Apply before constructing any XAML. A saved change takes effect on next launch,
            // so active streams, drafts and cached pages are not destroyed or mixed-language.
            // Resolve the system fallback ourselves so XAML and code never choose different languages.
            try { ApplicationLanguages.PrimaryLanguageOverride = IsEnglish ? "en-US" : "zh-CN"; }
            catch { }
        }

        public static async Task PublishHelperLanguageAsync()
        {
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("CommandBridge", CreationCollisionOption.OpenIfExists);
                var file = await folder.CreateFileAsync(UiLanguagePolicy.BridgeFileName + ".tmp", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, CurrentLanguage);
                await file.RenameAsync(UiLanguagePolicy.BridgeFileName, NameCollisionOption.ReplaceExisting);
            }
            catch (Exception error) { DiagnosticLog.Write("language", "helper-sync-failed", 0, error.HResult); }
        }

        public static string Get(string simplified, string english, string traditional)
        {
            switch (CurrentLanguage)
            {
                case "en": return english;
                case "zh-Hant": return traditional;
                default: return simplified;
            }
        }

        public static string FormatLanguages(string simplified, string english, string traditional, params object[] values)
        {
            return string.Format(Culture, Get(simplified, english, traditional), values);
        }

        private static IEnumerable<string> PreferredLanguages()
        {
            var languages = new List<string>();
            string preference = LanguagePreference;
            if (preference != "system") return new[] { preference };
            // Do not include PrimaryLanguageOverride or manifest fallbacks: they can
            // retain yesterday's app language after selecting Follow system.
            try { languages.AddRange(GlobalizationPreferences.Languages); } catch { }
            return languages;
        }

        internal static string ResolveLanguage(IEnumerable<string> languages)
        {
            return UiLanguagePolicy.ResolveLanguage(languages);
        }
    }
}
