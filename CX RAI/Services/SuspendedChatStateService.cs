using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;

namespace CX_RAI.Services
{
    public sealed class SuspendedChatState
    {
        public string SessionId { get; set; }
        public string SessionKind { get; set; }
        public string Draft { get; set; }
        public StorageFile Attachment { get; set; }
        public string SharedStagingFolderName { get; set; }
        public string ClipboardAttachmentFolderName { get; set; }
        public List<SuspendedImageAttachment> AdditionalAttachments { get; set; } = new List<SuspendedImageAttachment>();
    }

    public sealed class SuspendedImageAttachment
    {
        [JsonIgnore]
        public StorageFile File { get; set; }
        public string Token { get; set; }
        public string ClipboardFolderName { get; set; }
    }

    public static class SuspendedChatStateService
    {
        private const string HasStateKey = "RAI_SuspendedChat_HasState";
        private const string ScopeKey = "RAI_SuspendedChat_Scope";
        private const string SessionIdKey = "RAI_SuspendedChat_SessionId";
        private const string SessionKindKey = "RAI_SuspendedChat_SessionKind";
        private const string DraftKey = "RAI_SuspendedChat_Draft";
        private const string AttachmentTokenKey = "RAI_SuspendedChat_AttachmentToken";
        private const string SharedStagingFolderNameKey = "RAI_SuspendedChat_SharedStagingFolderName";
        private const string ClipboardAttachmentFolderNameKey = "RAI_SuspendedChat_ClipboardAttachmentFolderName";
        private const string AdditionalAttachmentsKey = "RAI_SuspendedChat_AdditionalAttachments";

        public static void Save(string sessionId, string sessionKind, string draft, StorageFile attachment, string sharedStagingFolderName, string clipboardAttachmentFolderName, int viewId = 0, IEnumerable<SuspendedImageAttachment> additionalAttachments = null)
        {
            Clear(viewId);

            var settings = ApplicationData.Current.LocalSettings.Values;
            settings[GetKey(HasStateKey, viewId)] = true;
            settings[GetKey(ScopeKey, viewId)] = Models.ServerConfig.GetCacheScope();
            settings[GetKey(SessionIdKey, viewId)] = sessionId ?? string.Empty;
            settings[GetKey(SessionKindKey, viewId)] = sessionKind ?? string.Empty;
            settings[GetKey(DraftKey, viewId)] = draft ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(sharedStagingFolderName))
                settings[GetKey(SharedStagingFolderNameKey, viewId)] = sharedStagingFolderName;
            if (!string.IsNullOrWhiteSpace(clipboardAttachmentFolderName))
                settings[GetKey(ClipboardAttachmentFolderNameKey, viewId)] = clipboardAttachmentFolderName;

            if (attachment != null)
            {
                try
                {
                    settings[GetKey(AttachmentTokenKey, viewId)] = StorageApplicationPermissions.FutureAccessList.Add(attachment);
                }
                catch
                {
                    // The draft remains recoverable when a picker source cannot be retained.
                }
            }
            var retained = new List<SuspendedImageAttachment>();
            foreach (var item in additionalAttachments ?? new SuspendedImageAttachment[0])
            {
                if (item?.File == null || retained.Count >= 8) continue;
                try
                {
                    retained.Add(new SuspendedImageAttachment { Token = StorageApplicationPermissions.FutureAccessList.Add(item.File), ClipboardFolderName = item.ClipboardFolderName });
                }
                catch { }
            }
            settings[GetKey(AdditionalAttachmentsKey, viewId)] = JsonConvert.SerializeObject(retained);
        }

        public static async Task<SuspendedChatState> TakeAsync(int viewId = 0)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (!(settings[GetKey(HasStateKey, viewId)] is bool hasState) || !hasState)
                return null;

            string scope = settings[GetKey(ScopeKey, viewId)] as string;
            if (!string.Equals(scope, Models.ServerConfig.GetCacheScope(), StringComparison.Ordinal))
            {
                Clear(viewId);
                return null;
            }

            var state = new SuspendedChatState
            {
                SessionId = settings[GetKey(SessionIdKey, viewId)] as string ?? string.Empty,
                SessionKind = settings[GetKey(SessionKindKey, viewId)] as string ?? string.Empty,
                Draft = settings[GetKey(DraftKey, viewId)] as string ?? string.Empty,
                SharedStagingFolderName = settings[GetKey(SharedStagingFolderNameKey, viewId)] as string,
                ClipboardAttachmentFolderName = settings[GetKey(ClipboardAttachmentFolderNameKey, viewId)] as string
            };

            string attachmentToken = settings[GetKey(AttachmentTokenKey, viewId)] as string;
            if (!string.IsNullOrWhiteSpace(attachmentToken))
            {
                try
                {
                    state.Attachment = await StorageApplicationPermissions.FutureAccessList.GetFileAsync(attachmentToken);
                }
                catch
                {
                }
            }

            foreach (var item in ReadAdditionalAttachments(settings[GetKey(AdditionalAttachmentsKey, viewId)] as string))
            {
                try
                {
                    item.File = await StorageApplicationPermissions.FutureAccessList.GetFileAsync(item.Token);
                    state.AdditionalAttachments.Add(item);
                }
                catch { }
            }

            Clear(viewId);
            return state;
        }

        public static void Clear(int viewId = 0)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            string attachmentToken = settings[GetKey(AttachmentTokenKey, viewId)] as string;
            foreach (var item in ReadAdditionalAttachments(settings[GetKey(AdditionalAttachmentsKey, viewId)] as string))
                try { StorageApplicationPermissions.FutureAccessList.Remove(item.Token); } catch { }
            if (!string.IsNullOrWhiteSpace(attachmentToken))
            {
                try
                {
                    StorageApplicationPermissions.FutureAccessList.Remove(attachmentToken);
                }
                catch
                {
                }
            }

            settings.Remove(GetKey(HasStateKey, viewId));
            settings.Remove(GetKey(ScopeKey, viewId));
            settings.Remove(GetKey(SessionIdKey, viewId));
            settings.Remove(GetKey(SessionKindKey, viewId));
            settings.Remove(GetKey(DraftKey, viewId));
            settings.Remove(GetKey(AttachmentTokenKey, viewId));
            settings.Remove(GetKey(SharedStagingFolderNameKey, viewId));
            settings.Remove(GetKey(ClipboardAttachmentFolderNameKey, viewId));
            settings.Remove(GetKey(AdditionalAttachmentsKey, viewId));
        }

        private static List<SuspendedImageAttachment> ReadAdditionalAttachments(string json)
        {
            try { return JsonConvert.DeserializeObject<List<SuspendedImageAttachment>>(json ?? "[]") ?? new List<SuspendedImageAttachment>(); }
            catch { return new List<SuspendedImageAttachment>(); }
        }

        private static string GetKey(string key, int viewId)
        {
            return viewId == 0 ? key : key + "_" + viewId;
        }
    }
}
