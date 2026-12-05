using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class ReplyNotificationService
    {
        private const string UnreadReplySessionIdsKeyPrefix = "RAI_UnreadReplySessionIds_";
        private static readonly object HelperErrorToastLock = new object();
        private static DateTimeOffset _lastHelperErrorToastUtc = DateTimeOffset.MinValue;

        public static void NotifyUnviewedReply(string sessionId)
        {
            MarkReplyUnread(sessionId);

            if (!ServerConfig.GetReplyWindowsNotificationEnabled())
                return;

            ShowToast(UiText.T("RAI 已回复"), UiText.T("你的回复已经生成，点击 CX RAI 查看。"));
        }

        public static void NotifyGeneratedImageDownloadCompleted()
        {
            if (!ServerConfig.GetImageDownloadNotificationEnabled())
                return;

            ShowToast(UiText.T("图片已下载"), UiText.T("Image 2 生成的图片已准备好。"));
        }

        /// <summary>AI 请求工具授权时弹出 Windows 通知（可在设置-通知中关闭）。</summary>
        public static void NotifyToolPermissionRequested(string toolName, string description)
        {
            if (!ServerConfig.GetToolPermissionNotificationEnabled())
                return;

            string preview = description ?? string.Empty;
            preview = preview.Replace("\r", " ").Replace("\n", " ");
            if (preview.Length > 120)
                preview = preview.Substring(0, 120) + "…";
            ShowToast(UiText.T("AI 请求工具授权"), (string.IsNullOrWhiteSpace(toolName) ? UiText.T("敏感操作") : toolName) + "：" + preview);
        }

        /// <summary>文件生成或修改完成时弹出 Windows 通知（可在设置-通知中关闭）。</summary>
        public static void NotifyToolFileCompleted(string message)
        {
            if (!ServerConfig.GetToolFileNotificationEnabled())
                return;

            string text = message ?? string.Empty;
            text = text.Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 120)
                text = text.Substring(0, 120) + "…";
            ShowToast(UiText.T("文件操作完成"), text);
        }

        /// <summary>辅助进程/桥接层失败时显示 Windows 通知；默认关闭且 30 秒内最多提示一次。</summary>
        public static void NotifyHelperError()
        {
            if (!ServerConfig.GetHelperErrorNotificationEnabled())
                return;

            lock (HelperErrorToastLock)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (now - _lastHelperErrorToastUtc < TimeSpan.FromSeconds(30))
                    return;
                _lastHelperErrorToastUtc = now;
            }

            ShowToast(
                UiText.Get("辅助程序操作失败", "Helper operation failed", "輔助程式操作失敗"),
                UiText.Get("本地辅助程序未能完成操作，请查看 CX RAI 内的错误提示。", "The local helper could not complete an operation. Check the error shown in CX RAI.", "本機輔助程式未能完成操作，請查看 CX RAI 內的錯誤提示。"));
        }

        /// <summary>思考模式与本地电脑互斥切换时弹出 Windows 通知（ToastText02，14393 可用）。</summary>
        public static void NotifyToolModeSwitch(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            string text = EscapeToastXml(message).Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 120)
                text = text.Substring(0, 120) + "…";
            ShowToast(UiText.T("模式已自动切换"), text);
        }

        /// <summary>多线路自动择优完成切换时弹出轻提示（不打断对话）。</summary>
        public static void NotifyEndpointSwitched(string newBase)
        {
            string text = string.IsNullOrWhiteSpace(newBase)
                ? UiText.T("已自动切换线路")
                : UiText.T("已切换线路：") + newBase.Replace("https://", string.Empty).TrimEnd('/');
            ShowToast(UiText.T("线路已切换"), text);
        }

        private static string EscapeToastXml(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        private static void ShowToast(string title, string message)
        {
            try
            {
                var toastXml = new XmlDocument();
                toastXml.LoadXml("<toast><visual><binding template=\"ToastText02\"><text id=\"1\">" + title + "</text><text id=\"2\">" + message + "</text></binding></visual></toast>");
                ToastNotificationManager.CreateToastNotifier().Show(new ToastNotification(toastXml));
            }
            catch { }
        }

        public static void MarkReplyUnread(string sessionId)
        {
            try
            {
                var unreadSessionIds = LoadUnreadSessionIds();
                unreadSessionIds.Add(sessionId ?? string.Empty);
                SaveUnreadSessionIds(unreadSessionIds);
            }
            catch { }
        }

        public static void MarkReplyRead(string sessionId)
        {
            try
            {
                var unreadSessionIds = LoadUnreadSessionIds();
                if (unreadSessionIds.Remove(sessionId ?? string.Empty))
                    SaveUnreadSessionIds(unreadSessionIds);
            }
            catch { }
        }

        public static bool HasUnreadReplies()
        {
            try
            {
                return LoadUnreadSessionIds().Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsReplyUnread(string sessionId)
        {
            try
            {
                return !string.IsNullOrEmpty(sessionId) && LoadUnreadSessionIds().Contains(sessionId);
            }
            catch
            {
                return false;
            }
        }

        private static HashSet<string> LoadUnreadSessionIds()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string key = GetUnreadReplySessionIdsKey();
            if (!settings.Values.ContainsKey(key))
                return new HashSet<string>();

            string json = settings.Values[key]?.ToString();
            var sessionIds = JsonConvert.DeserializeObject<List<string>>(json) ?? new List<string>();
            return new HashSet<string>(sessionIds);
        }

        private static void SaveUnreadSessionIds(HashSet<string> unreadSessionIds)
        {
            var settings = ApplicationData.Current.LocalSettings;
            string key = GetUnreadReplySessionIdsKey();
            if (unreadSessionIds.Count == 0)
            {
                settings.Values.Remove(key);
                return;
            }

            settings.Values[key] = JsonConvert.SerializeObject(new List<string>(unreadSessionIds));
        }

        private static string GetUnreadReplySessionIdsKey()
        {
            string scope = ServerConfig.GetCacheScope();
            unchecked
            {
                int hash = 17;
                foreach (char character in scope)
                    hash = hash * 31 + character;
                return UnreadReplySessionIdsKeyPrefix + hash.ToString("X8");
            }
        }
    }
}
