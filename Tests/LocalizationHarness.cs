using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using CX_RAI.Localization;
using CX_RAI.Services;
using CX_RAI.Views;
using Newtonsoft.Json;

namespace Windows.Globalization
{
    public static class ApplicationLanguages { public static string PrimaryLanguageOverride { get; set; } }
}
namespace Windows.System.UserProfile
{
    public static class GlobalizationPreferences { public static IEnumerable<string> Languages { get; set; } }
}
namespace Windows.Storage
{
    public enum CreationCollisionOption { OpenIfExists, ReplaceExisting }
    public enum NameCollisionOption { ReplaceExisting }
    public sealed class ApplicationData
    {
        public static readonly ApplicationData Current = new ApplicationData();
        public readonly Settings LocalSettings = new Settings();
        public readonly StorageFolder LocalCacheFolder = new StorageFolder();
    }
    public sealed class Settings { public readonly Dictionary<string, object> Values = new Dictionary<string, object>(); }
    public sealed class StorageFolder
    {
        public Task<StorageFolder> CreateFolderAsync(string name, CreationCollisionOption option) { return Task.FromResult(this); }
        public Task<StorageFile> CreateFileAsync(string name, CreationCollisionOption option) { return Task.FromResult(new StorageFile()); }
    }
    public sealed class StorageFile
    {
        public Task RenameAsync(string name, NameCollisionOption option) { return Task.FromResult(0); }
    }
    public static class FileIO { public static Task WriteTextAsync(StorageFile file, string text) { return Task.FromResult(0); } }
}
namespace CX_RAI.Services
{
    internal static class DiagnosticLog { public static void Write(string area, string action, int value, int error) { } }
}
namespace CXRAIHelper
{
    internal static class CommandEngine { public static string BridgeDirectory; }
}

internal static class LocalizationHarness
{
    private static void Equal(string actual, string expected)
    {
        if (actual != expected) throw new Exception("Expected [" + expected + "], got [" + actual + "]");
    }

    public static int Main(string[] args)
    {
        Equal(UiLanguagePolicy.NormalizePreference(" EN-us "), "en-US");
        Equal(UiLanguagePolicy.NormalizePreference("zh-Hans"), "zh-CN");
        Equal(UiLanguagePolicy.NormalizePreference(null), "system");
        Equal(UiLanguagePolicy.NormalizePreference("fr"), "system");
        Equal(UiLanguagePolicy.ResolveLanguage(new[] { "fr-FR", "zh_HK", "en-US" }), "zh-Hant");
        Equal(UiLanguagePolicy.ResolveLanguage(new[] { "zh-Hans-TW" }), "zh-Hans");
        Equal(UiLanguagePolicy.ResolveLanguage(new[] { "en-GB", "zh-CN" }), "en");
        Equal(UiLanguagePolicy.ResolveLanguage(null), "en");
        Equal(EnglishUiCatalog.Translate("\u8bbe\u7f6e"), "Settings");
        Equal(EnglishUiCatalog.Translate(null), null);
        Equal(EnglishUiCatalog.Translate(""), "");
        const string userText = "user: \u8bbe\u7f6e gpt-6.1-sol {0} https://example.invalid/?q=\u4e2d\u6587";
        Equal(EnglishUiCatalog.Translate(userText), userText);
        Equal(EnglishUiCatalog.TranslateProgressSummary(userText), userText);
        Equal(EnglishUiCatalog.TranslateProgressSummary("\u4e3b\u63a7\uff1agpt-6.1-sol\uff1b\u53c2\u4e0e\uff1adeepseek-v4.1-flash\u3001gpt-6-luna\uff1b\u6700\u591a 3 \u8f6e"),
            "Coordinator: gpt-6.1-sol; Participants: deepseek-v4.1-flash, gpt-6-luna; Up to 3 rounds");
        Equal(EnglishUiCatalog.TranslateProgressSummary("\u7814\u7a76\u8ba8\u8bba\u5df2\u7ed3\u675f \u00b7 2 \u8f6e \u00b7 \u4e3b\u63a7 gpt-6.1-sol"),
            "Research discussion finished - 2 rounds - Coordinator: gpt-6.1-sol");

        string scenario = args[0];
        string expected = args[1];
        Windows.System.UserProfile.GlobalizationPreferences.Languages = new[] { scenario == "system-hant" ? "zh-TW" : "en-US" };
        Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "zh-CN";
        UiText.LanguagePreference = scenario == "saved-zh" ? "zh" : scenario == "saved-en" ? "en" : "system";
        UiText.Initialize();
        Equal(UiText.CurrentLanguage, expected);
        Equal(Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride, expected == "en" ? "en-US" : "zh-CN");
        Equal(UiText.T("\u8bbe\u7f6e"), expected == "en" ? "Settings" : "\u8bbe\u7f6e");
        Equal(UiText.Format("{0} / {1}", "\u7528\u6237\u5185\u5bb9", "gpt-6.1-sol"), "\u7528\u6237\u5185\u5bb9 / gpt-6.1-sol");
        Equal(UiText.Get("simplified", "english", "traditional"), expected == "en" ? "english" : expected == "zh-Hant" ? "traditional" : "simplified");
        var truncated = JsonConvert.DeserializeObject<ChatEvent>("{\"type\":\"context_compressed\",\"truncatedToolResults\":1,\"message\":\"server Chinese\"}");
        Equal(truncated.TruncatedToolResults.ToString(), "1");
        Equal(CompressionNoticeProbe.ContextCompressionNotice(truncated, "policy"), expected == "en"
            ? "The tool output was too long and has been shortened for the model. The task will continue without automatically repeating completed operations."
            : expected == "zh-Hant" ? "工具輸出過長，傳送給模型的內容已截取；任務將繼續，已執行的操作不會自動重放。"
            : "工具输出过长，发送给模型的内容已截取；任务将继续，已执行的操作不会自动重放。");
        var compressed = JsonConvert.DeserializeObject<ChatEvent>("{\"type\":\"context_compressed\"}");
        Equal(CompressionNoticeProbe.ContextCompressionNotice(compressed, "policy"), expected == "en"
            ? "Context was compressed; original history is preserved. policy"
            : expected == "zh-Hant" ? "上下文已自動壓縮，原始歷史仍然保留。 policy"
            : "上下文已自动压缩，原始历史仍然保留。 policy");
        UiText.LanguagePreference = expected == "en" ? "zh" : "en";
        Equal(UiText.CurrentLanguage, expected); // Saved changes must not reset active streams or cached views.

        string bridge = args[2];
        CXRAIHelper.CommandEngine.BridgeDirectory = bridge;
        File.WriteAllText(Path.Combine(bridge, UiLanguagePolicy.BridgeFileName), expected);
        CultureInfo.CurrentUICulture = new CultureInfo(expected == "en" ? "zh-CN" : "en-US");
        Equal(CXRAIHelper.HelperUiText.T("\u8bbe\u7f6e"), expected == "en" ? "Settings" : "\u8bbe\u7f6e");
        Console.WriteLine("PASS: real UiText/catalog/helper, " + scenario + ", restart-only preference and user-data preservation");
        return 0;
    }
}
