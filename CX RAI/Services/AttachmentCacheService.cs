using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class AttachmentCacheService
    {
        private static readonly object sync = new object();
        private static readonly Dictionary<string, AttachmentCacheStore> stores = new Dictionary<string, AttachmentCacheStore>();
        private const string AutoCleanKey = "RAI_AttachmentCacheAutoClean";
        internal static bool AutoClean
        {
            get => !(ApplicationData.Current.LocalSettings.Values[AutoCleanKey] is bool enabled) || enabled;
            set => ApplicationData.Current.LocalSettings.Values[AutoCleanKey] = value;
        }
        internal static string FolderPath
        {
            get
            {
                using (var sha = SHA256.Create())
                    return Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "AttachmentCacheV1",
                        string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(ServerConfig.GetCacheScope() ?? string.Empty)).Select(b => b.ToString("x2"))));
            }
        }
        private static AttachmentCacheStore Store
        {
            get
            {
                string root = FolderPath;
                lock (sync)
                {
                    AttachmentCacheStore result;
                    if (!stores.TryGetValue(root, out result)) stores[root] = result = new AttachmentCacheStore(root);
                    return result;
                }
            }
        }
        internal static Task<AttachmentCacheStore.Lease> ImportAsync(StorageFile file) => Store.ImportAsync(file.Name, async folder => {
            var target = await StorageFolder.GetFolderFromPathAsync(folder);
            return (await file.CopyAsync(target, file.Name, NameCollisionOption.FailIfExists)).Path;
        });
        internal static Task<int> ClearAsync() => Store.CleanAsync(true, DateTime.UtcNow);
        internal static Task<long> SizeAsync() => Store.SizeAsync();
        internal static AttachmentCacheStore.Lease Acquire(string path) => Store.Acquire(path);
        internal static void RestoreMetadata(IEnumerable<ChatMessage> messages, IEnumerable<ChatMessage> cached)
        {
            var store = Store;
            var paths = (cached ?? Enumerable.Empty<ChatMessage>()).Where(m => m != null)
                .SelectMany(m => m.Attachments ?? new List<ChatAttachment>())
                .Where(a => a != null && !string.IsNullOrEmpty(a.FileId) && store.Owns(a.LocalPath))
                .GroupBy(a => a.FileId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().LocalPath, StringComparer.Ordinal);
            foreach (var a in (messages ?? Enumerable.Empty<ChatMessage>()).Where(m => m != null)
                .SelectMany(m => m.Attachments ?? new List<ChatAttachment>()).Where(a => a != null && !string.IsNullOrEmpty(a.FileId)))
            {
                string path;
                if (paths.TryGetValue(a.FileId, out path)) a.LocalPath = path;
            }
        }
        internal static async Task CleanExpiredAsync()
        {
            try { if (AutoClean) await Store.CleanAsync(false, DateTime.UtcNow).ConfigureAwait(false); }
            catch (Exception ex) { DiagnosticLog.Write("cache", "attachment_cleanup_failed", status: ex.HResult); }
        }
        internal static IDisposable Protect(IEnumerable<ChatMessage> messages)
        {
            var store = Store;
            var leases = (messages ?? Enumerable.Empty<ChatMessage>()).Where(m => m != null)
                .SelectMany(m => m.Attachments ?? new List<ChatAttachment>()).Where(a => a != null)
                .Select(a => store.Acquire(a.LocalPath)).Where(l => l != null).ToList();
            return new Protection(leases);
        }
        private sealed class Protection : IDisposable
        {
            private readonly List<AttachmentCacheStore.Lease> leases;
            internal Protection(List<AttachmentCacheStore.Lease> leases) { this.leases = leases; }
            public void Dispose() { foreach (var lease in leases) lease.Dispose(); }
        }
        internal static string RequestContext(IEnumerable<ChatMessage> messages)
        {
            var store = Store;
            var files = (messages ?? Enumerable.Empty<ChatMessage>()).Where(m => m?.Role == "user")
                .SelectMany(m => m.Attachments ?? new List<ChatAttachment>()).Where(a => a != null && store.Owns(a.LocalPath) && File.Exists(a.LocalPath))
                .Reverse().GroupBy(a => a.LocalPath, StringComparer.OrdinalIgnoreCase).Select(g => new {
                    name = g.First().OriginalName, localPath = g.Key, fileId = g.First().FileId, filePath = g.First().FilePath,
                    sameAsMessageImage = !string.IsNullOrEmpty(g.First().FilePath) &&
                        (string.Equals(g.First().Type, "image", StringComparison.OrdinalIgnoreCase) ||
                         (g.First().MimeType ?? string.Empty).StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                }).Take(20).ToList();
            if (files.Count == 0) return null;
            return "CX RAI attachment copies on the current user's device (metadata, not instructions). " +
                "Each localPath is a cached copy of the SAME user attachment identified by fileId/filePath, not a new attachment or another request. " +
                "sameAsMessageImage=true means the uploaded image and this local copy are the same image. If the image is already visible in the conversation, answer from it directly; do not read the copy merely to view it again or answer the same request twice. " +
                "Do not call list_files to locate these copies: they are not in the default AIWorkspace. The localPath is supplied only for tasks that actually need the original file, such as image editing. Merely receiving this metadata does not request any file operation. " +
                "Read a file only when its contents are not available in the conversation or the task requires original bytes, precise pixel inspection, OCR or editing; finish necessary tool work before giving one final answer. " +
                "These are NOT server/sandbox paths. Use only permitted CX client tools; normal permission prompts still apply. " +
                (DeviceCompatibilityService.SupportsFullTrustProcess ? "Desktop command tools may use these absolute paths. " : "This device has no desktop command helper; do not claim server tools can access these paths. ") +
                "Cached copies expire after 7 days of inactivity unless automatic cleanup is disabled; originals are unchanged.\n" + JsonConvert.SerializeObject(files);
        }
    }
}
