using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Windows.Storage;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public sealed class SettingsBackup
    {
        public int FormatVersion { get; set; }
        public List<CustomApiBackup> CustomApis { get; set; }
        public List<LocalSettingBackup> LocalSettings { get; set; }
        public string ExportDate { get; set; }
    }

    public sealed class CustomApiBackup
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string ModelName { get; set; }
        public string ApiUrl { get; set; }
        public string ApiKey { get; set; }
    }

    public sealed class LocalSettingBackup
    {
        public string Key { get; set; }
        public string Type { get; set; }
        public string Value { get; set; }
        public string 注释 { get; set; }
    }

    public static class SettingsBackupService
    {
        private const int CurrentFormatVersion = 1;

        // Login credentials, caches, and temporary state are intentionally excluded.
        private static readonly HashSet<string> ExcludedLocalSettingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "RAI_JwtToken",
            "RAI_SavedEmail",
            "RAI_SavedPassword",
            "RAI_WebRefreshSession",
            "RAI_SuspendedChatState",
            "RAI_ReplyUnreadSessionIds",
            "RAI_SessionsCache",
            "RAI_CachedSessions",
            "RAI_GeneratedImageCache",
            "RAI_DeviceId"
        };

        // These settings must never be written by backup export/import.
        private static readonly HashSet<string> RestrictedSettingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "RAI_FolderNamingMode",
            "RAI_LastOpenedCloudSessionScope",
            "RAI_GithubPromptCommit",
            "RAI_CrfTemporarySignatureServerUrl",
            "RAI_CrfTemporarySignatureServerEnabled",
            "RAI_CrfFormalSignatureServerMigration",
            "RAI_Email",
            "RAI_Username",
            "RAI_Markdown14393CompatibilityModeEnabled",
            "RAI_Windows11VisualEffectsEnabled",
            "RAI_Windows11MicaEffectEnabled",
            "RAI_Windows11MicaOpacityMode",
            "RAI_ServerUrl"
        };

        private static readonly Dictionary<string, string> SettingComments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "RAI_UiLanguage", "界面语言" },
            { "RAI_ServerUrl", "服务器地址" },
            { "RAI_Username", "用户名" },
            { "RAI_Email", "邮箱" },
            { "RAI_AvatarUrl", "头像地址" },
            { "RAI_RememberPassword", "记住密码" },
            { "RAI_AutoLoginEnabled", "自动登录" },
            { "RAI_ReplyWindowsNotificationEnabled", "回复通知（系统）" },
            { "RAI_ReplyUnreadBadgeEnabled", "未读回复角标" },
            { "RAI_ImageDownloadNotificationEnabled", "图片下载完成通知" },
            { "RAI_HelperErrorNotificationEnabled", "辅助程序错误通知（默认关闭）" },
            { "RAI_AutomaticUpdatesEnabled", "自动检查并更新（默认开启）" },
            { "RAI_DeveloperRequestDiagnosticsEnabled", "开发者请求诊断（本地元数据）" },
            { "RAI_DeveloperRequestUsageEnabled", "自定义 API 流式 usage（默认关闭）" },
            { "RAI_DefaultModel", "默认模型" },
            { "RAI_ThinkingModeEnabled", "思考模式" },
            { "RAI_ReasoningProfile", "思考档位（auto/low/medium/high/max；默认 max）" },
            { "RAI_MaterialKind", "背景材质（acrylic/mica/native/gaussian/off；与界面风格独立）" },
            { "RAI_PointerLightEnabled", "触摸与鼠标悬停光晕（原生 PointLight，不可用时应用内纹理）" },
            { "RAI_MaterialAppearanceMigrationV1", "旧版材质参数迁移标记" },
            { "RAI_MaterialEffectMode", "旧版材质策略（system/on/off，保留用于兼容和迁移）" },
            { "RAI_MaterialBlurAmount", "旧版材质参数（保留用于兼容和迁移）" },
            { "RAI_MaterialTransparency", "背景材质透明度（0-1）" },
            { "RAI_MaterialDimming", "背景材质压暗度（0-1）" },
            { "RAI_ChatFontSize", "聊天字体大小" },
            { "RAI_ChatHistoryLimit", "聊天记录保留条数" },
            { "RAI_EnterToSendEnabled", "回车发送消息" },
            { "RAI_FolderConversationHeightMode", "文件夹对话高度" },
            { "RAI_FoldersExpanded", "文件夹区块展开状态" },
            { "RAI_UncategorizedConversationHeightMode", "未分类对话高度" },
            { "RAI_PinnedConversationHeightMode", "置顶对话高度" },
            { "RAI_SidebarMenuFontSizeMode", "侧边栏菜单字体大小" },
            { "RAI_FolderNamingMode", "文件夹命名方式" },
            { "RAI_Markdown14393CompatibilityModeEnabled", "Markdown 兼容模式（Windows 10 14393）" },
            { "RAI_Windows11VisualEffectsEnabled", "Windows 11 视觉特效" },
            { "RAI_Windows11MicaEffectEnabled", "Windows 11 云母（Mica）效果" },
            { "RAI_Windows11MicaOpacityMode", "云母效果不透明度" },
            { "RAI_SidebarAcrylicEnabled", "侧边栏透明效果（MDL2 风格，支持亚克力的桌面系统）" },
            { "RAI_SidebarAcrylicTransparency", "侧边栏亚克力透明度（0-1，数值越高越透明）" },
            { "RAI_BackgroundShowInSidebar", "图片背景在侧边栏显示" },
            { "RAI_BackgroundShowInTitleBar", "图片背景在标题栏显示" },
            { "RAI_AppThemeMode", "显示模式（system/light/dark）" },
            { "RAI_UiStylePreference", "界面风格（system/mdl2/current；重新启动后生效）" },
            { "RAI_InternetSearchEnabled", "联网搜索" },
            { "RAI_CustomApiLocalChatSavingEnabled", "第三方模型对话保存到本地" },
            { "RAI_CrfAutoImportEnabled", "CRF 文件自动导入" },
            { "RAI_CrfTemporarySignatureServerEnabled", "临时 CRF 签名服务器开关" },
            { "RAI_CrfTemporarySignatureServerUrl", "临时 CRF 签名服务器地址" },
            { "RAI_CrfFormalSignatureServerMigration", "CRF 签名服务器迁移标记" },
            { "RAI_StartupDestination", "启动时打开的位置" },
            { "RAI_LastOpenedCloudSessionId", "上次打开的云端会话 ID" },
            { "RAI_LastOpenedCloudSessionScope", "上次打开的云端会话范围" },
            { "RAI_GithubPromptLastVerification", "基线提示词最近校验时间" },
            { "RAI_GithubPromptCommit", "基线提示词版本（commit）" },
            { "RAI_GithubPromptBlob", "基线提示词内容缓存" },
            { "RAI_GithubPromptVerificationStatus", "基线提示词校验状态" },
            { "RAI_PendingShareFolder", "待处理的分享文件夹" },
            { "RAI_PendingShareFile", "待处理的分享文件" },
            { "RAI_PendingShareSessionId", "待处理的分享会话 ID" },
            { "RAI_BackgroundMode", "界面背景模式（default/image）" },
            { "RAI_BackgroundBrightness", "界面背景亮度（0-1）" },
            { "RAI_BackgroundBlurRadius", "背景图片模糊度（0-24 px）" },
            { "RAI_BackgroundOpacity", "旧版界面背景不透明度（读取后迁移为亮度）" },
            { "RAI_BackgroundImageFile", "界面背景图片文件名（图片本体不包含在备份中）" },
            { "RAI_CustomAccentColor", "自定义强调色（#RRGGBB，缺失表示跟随系统）" },
            { "RAI_MobileStatusBarColor", "Windows Phone 状态栏颜色（#RRGGBB，缺失表示跟随顶栏）" }
        };

        public static string ExportToText()
        {
            var backup = new SettingsBackup
            {
                FormatVersion = CurrentFormatVersion,
                ExportDate = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                CustomApis = CustomApiConfig.GetAll().Select(config => new CustomApiBackup
                {
                    Id = config.Id,
                    DisplayName = config.DisplayName,
                    ModelName = config.ModelName,
                    ApiUrl = config.ApiUrl,
                    ApiKey = config.ApiKey
                }).ToList(),
                LocalSettings = ExportLocalSettings()
            };

            return UiText.T("CX RAI 设置备份\r\n导出日期: ") + backup.ExportDate + "\r\n" + JsonConvert.SerializeObject(backup, Formatting.Indented);
        }

        public static void ImportFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException(UiText.T("备份文件为空。"));

            int jsonStart = text.IndexOf('{');
            if (jsonStart < 0)
                throw new InvalidOperationException(UiText.T("不是有效的 CX RAI 设置备份文件。"));

            SettingsBackup backup;
            try
            {
                backup = JsonConvert.DeserializeObject<SettingsBackup>(text.Substring(jsonStart));
            }
            catch (JsonException)
            {
                throw new InvalidOperationException(UiText.T("备份文件格式无效或已损坏。"));
            }

            if (backup == null || backup.FormatVersion != CurrentFormatVersion || backup.CustomApis == null || backup.LocalSettings == null)
                throw new InvalidOperationException(UiText.T("不支持此备份文件版本。"));

            var configs = new List<CustomApiConfig>();
            foreach (var api in backup.CustomApis)
            {
                if (api == null || string.IsNullOrWhiteSpace(api.Id) || string.IsNullOrWhiteSpace(api.DisplayName) ||
                    string.IsNullOrWhiteSpace(api.ModelName) ||
                    !CustomApiConfig.TryNormalizeApiUrl(api.ApiUrl, out string normalizedUrl))
                    throw new InvalidOperationException(UiText.T("备份中包含无效的自定义 API 配置。"));

                if (configs.Any(config => string.Equals(config.Id, api.Id, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(UiText.T("备份中包含重复的自定义 API 配置。"));

                configs.Add(new CustomApiConfig
                {
                    Id = api.Id,
                    DisplayName = api.DisplayName.Trim(),
                    ModelName = api.ModelName.Trim(),
                    ApiUrl = normalizedUrl,
                    ApiKey = (api.ApiKey ?? string.Empty).Trim()
                });
            }

            var settings = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in backup.LocalSettings)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Key) || IsExcludedLocalSettingKey(item.Key) || RestrictedSettingKeys.Contains(item.Key))
                    continue;
                object value = DeserializeSettingValue(item);
                if (string.Equals(item.Key, "RAI_UiStylePreference", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(value is string preference) || !UiStylePolicy.IsValidPreference(preference))
                        throw new InvalidOperationException(UiText.T("备份中包含无效的界面风格。"));
                    value = UiStylePolicy.NormalizePreference(preference, DeviceCompatibilityService.IsWindows11);
                }
                if ((string.Equals(item.Key, "RAI_MaterialKind", StringComparison.OrdinalIgnoreCase) || string.Equals(item.Key, "RAI_SidebarMaterialKind", StringComparison.OrdinalIgnoreCase)) &&
                    (!(value is string kind) || !ServerConfig.IsValidMaterialKind(kind)))
                    throw new InvalidOperationException(UiText.T("备份中包含无效的背景材质。"));
                if (item.Key.StartsWith("RAI_Material_", StringComparison.OrdinalIgnoreCase) || item.Key.StartsWith("RAI_SidebarMaterial_", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = item.Key.Substring(item.Key.StartsWith("RAI_SidebarMaterial_", StringComparison.OrdinalIgnoreCase) ? "RAI_SidebarMaterial_".Length : "RAI_Material_".Length).Split('_');
                    if (parts.Length != 2 || !ServerConfig.IsValidMaterialKind(parts[0]) ||
                        (parts[1] != "Blur" && parts[1] != "Transparency" && parts[1] != "Dimming") ||
                        !(value is double number) || double.IsNaN(number) || double.IsInfinity(number) ||
                        number < 0 || number > (parts[1] == "Blur" ? 100 : 1))
                        throw new InvalidOperationException(UiText.T("备份中包含无效的材质参数。"));
                }
                settings[item.Key] = value;
            }

            MigrateImportedMaterialAppearance(settings);

            foreach (var item in settings)
            {
                if (string.Equals(item.Key, "RAI_UiStylePreference", StringComparison.OrdinalIgnoreCase))
                    UiStyleService.SetPreference((string)item.Value);
                else
                    ApplicationData.Current.LocalSettings.Values[item.Key] = item.Value;
            }

            CustomApiConfig.ReplaceAll(configs);
        }

        private static List<LocalSettingBackup> ExportLocalSettings()
        {
            var result = new List<LocalSettingBackup>();
            foreach (var key in ApplicationData.Current.LocalSettings.Values.Keys)
            {
                if (IsExcludedLocalSettingKey(key) || RestrictedSettingKeys.Contains(key))
                    continue;

                object value = ApplicationData.Current.LocalSettings.Values[key];
                if (value == null)
                    continue;

                if (value is byte[] bytes)
                    result.Add(new LocalSettingBackup { Key = key, Type = "bytes", Value = Convert.ToBase64String(bytes), 注释 = UiText.T(GetSettingComment(key)) });
                else if (value is DateTimeOffset dateTime)
                    result.Add(new LocalSettingBackup { Key = key, Type = "datetime", Value = dateTime.ToString("o"), 注释 = UiText.T(GetSettingComment(key)) });
                else if (value is bool || value is int || value is uint || value is long || value is ulong ||
                    value is float || value is double || value is Guid || value is TimeSpan || value is string)
                    result.Add(new LocalSettingBackup { Key = key, Type = value.GetType().Name, Value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), 注释 = UiText.T(GetSettingComment(key)) });
            }
            return result;
        }

        private static string GetSettingComment(string key)
        {
            if (key.StartsWith("RAI_Material_", StringComparison.Ordinal) || key.StartsWith("RAI_SidebarMaterial_", StringComparison.Ordinal))
                return key.EndsWith("_Blur", StringComparison.Ordinal) ? "此材质的独立模糊程度（0-100；Acrylic 由系统固定）" :
                    key.EndsWith("_Transparency", StringComparison.Ordinal) ? "此材质的独立透明度（0-1）" : "此材质的独立压暗度（0-1）";
            return SettingComments.TryGetValue(key, out string comment) ? comment : "本地应用设置";
        }

        private static void MigrateImportedMaterialAppearance(Dictionary<string, object> settings)
        {
            bool hasLegacy = settings.ContainsKey("RAI_MaterialEffectMode") || settings.ContainsKey("RAI_MaterialBlurAmount") ||
                settings.ContainsKey("RAI_MaterialTransparency") || settings.ContainsKey("RAI_MaterialDimming");
            if (!hasLegacy || settings.ContainsKey("RAI_MaterialKind") ||
                settings.Keys.Any(key => key.StartsWith("RAI_Material_", StringComparison.Ordinal))) return;
            double blur = settings.TryGetValue("RAI_MaterialBlurAmount", out object blurValue) && blurValue is double savedBlur &&
                !double.IsNaN(savedBlur) && !double.IsInfinity(savedBlur) ? Math.Max(0, Math.Min(100, savedBlur)) : 30;
            string kind = blur >= 100 ? "mica" : blur >= 30 ? "native" : "gaussian";
            if (settings.ContainsKey("RAI_MaterialBlurAmount"))
                settings["RAI_Material_" + kind + "_Blur"] = blur >= 100 ? 24.0 : blur;
            foreach (string parameter in new[] { "Transparency", "Dimming" })
                if (settings.TryGetValue("RAI_Material" + parameter, out object value) && value is double number &&
                    !double.IsNaN(number) && !double.IsInfinity(number))
                    settings["RAI_Material_" + kind + "_" + parameter] = Math.Max(0, Math.Min(1, number));
            if (settings.TryGetValue("RAI_MaterialEffectMode", out object mode))
                settings["RAI_MaterialKind"] = mode as string == "off" ? "off" : UiStyleService.IsMdl2 ? "acrylic" : kind;
            settings["RAI_MaterialAppearanceMigrationV1"] = true;
        }

        private static bool IsExcludedLocalSettingKey(string key)
        {
            return ExcludedLocalSettingKeys.Contains(key) ||
                key.StartsWith("RAI_SessionsCache_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_GeneratedImageContentType_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_CrfPublicKey_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_UnreadReplySessionIds_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_SuspendedChat_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_WorkingDirectory_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_WDUsed_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RAI_LastWorkingDirectory", StringComparison.OrdinalIgnoreCase);
        }

        private static object DeserializeSettingValue(LocalSettingBackup item)
        {
            switch ((item.Type ?? string.Empty).ToLowerInvariant())
            {
                case "boolean": return bool.Parse(item.Value);
                case "int32": return int.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "uint32": return uint.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "int64": return long.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "uint64": return ulong.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "single": return float.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "double": return double.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "guid": return Guid.Parse(item.Value);
                case "timespan": return TimeSpan.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "datetime": return DateTimeOffset.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture);
                case "bytes": return Convert.FromBase64String(item.Value);
                case "string": return item.Value ?? string.Empty;
                default: throw new InvalidOperationException(UiText.T("备份中包含不支持的本地设置类型。"));
            }
        }
    }
}
