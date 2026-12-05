using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;

namespace CX_RAI.Services
{
    public sealed class SharedFileChatRequest
    {
        public List<StorageFile> Files { get; } = new List<StorageFile>();
        public StorageFolder StagingFolder { get; set; }
        public string Text { get; set; }
        internal StorageFolder SearchFolder { get; set; }
        internal bool CreateHere { get; set; }
        internal TaskCompletionSource<bool> Prepared { get; set; }
    }

    public sealed class ShareTargetService
    {
        public static ShareTargetService Instance { get; } = new ShareTargetService();
        private static Task<StorageFolder> InboxAsync() => ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("QuickAsk", CreationCollisionOption.OpenIfExists).AsTask();

        internal async Task StageFolderAsync(StorageFolder folder, bool createHere = false)
        {
            string token = Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Add(folder);
            try { await StageAsync(new List<StorageFile>(), null, token, createHere); }
            catch { if (Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(token)) Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Remove(token); throw; }
        }

        public async Task StageAsync(IReadOnlyList<StorageFile> files, string text, string folderToken = null, bool createHere = false)
        {
            if (files.Count > 9 || (text?.Length ?? 0) > 64000) throw new InvalidDataException("最多 9 个附件、64000 字。");
            var inbox = await InboxAsync();
            string name = Shared.QuickAskDraftName.Create();
            var folder = await inbox.CreateFolderAsync("pending-" + name);
            try
            {
                for (int index = 0; index < files.Count; index++)
                {
                    var source = files[index];
                    CheckAvailable(source);
                    var size = (await source.GetBasicPropertiesAsync()).Size;
                    if (size == 0 || size > 20 * 1024 * 1024) throw new InvalidDataException(source.Name + ": 文件为空或超过 20 MB。");
                    var item = await folder.CreateFolderAsync(index.ToString("D2"));
                    await source.CopyAsync(item, source.Name, NameCollisionOption.FailIfExists);
                }
                if (!string.IsNullOrEmpty(text)) await FileIO.WriteTextAsync(await folder.CreateFileAsync("text.txt"), text);
                if (folderToken != null) await FileIO.WriteTextAsync(await folder.CreateFileAsync("folder.token"), folderToken);
                if (createHere) await folder.CreateFileAsync("create-here");
                await folder.RenameAsync(name, NameCollisionOption.FailIfExists);
            }
            catch { await DeleteStagingFolderAsync(folder); throw; }
        }

        public async Task<SharedFileChatRequest> GetPendingFileAsync()
        {
            var inbox = await InboxAsync();
            var folder = (await inbox.GetFoldersAsync()).Select(entry => new { Entry = entry, Order = Shared.QuickAskDraftName.Order(entry.Name, entry.DateCreated) }).Where(item => item.Order >= 0).OrderBy(item => item.Order).Select(item => item.Entry).FirstOrDefault();
            if (folder == null)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                if (!(settings.TryGetValue("RAI_PendingShareFolder", out var legacyKey) && legacyKey is string name)) return null;
                var legacy = await GetStagingFolderAsync(name);
                if (legacy != null && settings.TryGetValue("RAI_PendingShareFile", out var entry) && entry is string fileName && Path.GetFileName(fileName) == fileName && await legacy.TryGetItemAsync(fileName) is StorageFile file)
                    return new SharedFileChatRequest { StagingFolder = legacy, Files = { file } };
                ClearLegacyReference(name); return null;
            }
            var request = new SharedFileChatRequest { StagingFolder = folder };
            foreach (var slot in (await folder.GetFoldersAsync()).OrderBy(entry => entry.Name, StringComparer.Ordinal))
                request.Files.AddRange(await slot.GetFilesAsync());
            if (await folder.TryGetItemAsync("text.txt") is StorageFile text) request.Text = await FileIO.ReadTextAsync(text);
            if (await folder.TryGetItemAsync("folder.token") is StorageFile token)
            {
                try { request.SearchFolder = await Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.GetFolderAsync(await FileIO.ReadTextAsync(token)); }
                catch (Exception error) when (error is FileNotFoundException || error is UnauthorizedAccessException) { request.Text = "所选目录已移动或不再可读，请重新选择。"; }
                request.CreateHere = request.SearchFolder != null && await folder.TryGetItemAsync("create-here") != null;
            }
            return request;
        }

        public async Task<StorageFolder> GetStagingFolderAsync(string name)
        {
            if (!Guid.TryParseExact(name, "N", out _)) return null;
            var root = await ApplicationData.Current.LocalFolder.TryGetItemAsync("SharedFiles") as StorageFolder;
            return root == null ? null : await root.TryGetItemAsync(name) as StorageFolder;
        }

        public async Task DeleteStagingFolderAsync(StorageFolder folder)
        {
            if (folder == null) return;
            try
            {
                if (await folder.TryGetItemAsync("folder.token") is StorageFile token)
                {
                    string key = await FileIO.ReadTextAsync(token);
                    if (Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(key)) Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Remove(key);
                }
                string name = folder.Name;
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                ClearLegacyReference(name);
            }
            catch (FileNotFoundException) { }
        }

        internal static void CheckAvailable(StorageFile file)
        {
            if (((uint)file.Attributes & (0x1000u | 0x400000u)) != 0 || !file.IsAvailable)
                throw new IOException(file.Name + "：请先下载到本地再选择。");
        }

        private static void ClearLegacyReference(string name)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (settings.TryGetValue("RAI_PendingShareFolder", out var key) && name == key as string)
                foreach (string field in new[] { "RAI_PendingShareFolder", "RAI_PendingShareFile", "RAI_PendingShareSessionId" }) settings.Remove(field);
        }
    }
}
