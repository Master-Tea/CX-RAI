using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.System.Profile;

namespace CX_RAI.Services
{
    public sealed class LocalComputerService
    {
        private const int MaximumListedFolders = 50;
        private const int MaximumListedFiles = 200;
        private const string WorkingDirectorySettingsKeyPrefix = "RAI_WorkingDirectory_";

        private static readonly Lazy<LocalComputerService> _instance =
            new Lazy<LocalComputerService>(() => new LocalComputerService());

        public static LocalComputerService Instance => _instance.Value;

        private LocalComputerService()
        {
        }

        /// <summary>
        /// 工作目录文件操作完全基于 UWP Storage API（FolderPicker / FutureAccessList /
        /// StorageFolder / StorageFile / FileIO），桌面与 Windows 10 Mobile（14393+）
        /// 均可用，因此始终返回 true。full-trust 命令执行（run_command / sandbox_exec）
        /// 由 CommandBridgeService.IsSupported 单独判定（仅桌面端支持）。
        /// </summary>
        public static bool IsSupported => true;

        public async Task<StorageFolder> PickWorkingDirectoryAsync()
        {
            if (!IsSupported)
                throw new NotSupportedException(UiText.T("当前设备不支持 Agent 工作目录。"));

            var picker = new FolderPicker
            {
                // 移动端没有"桌面"位置，使用文档库作为起始位置，避免选择器异常
                SuggestedStartLocation = IsMobileDevice
                    ? PickerLocationId.DocumentsLibrary
                    : PickerLocationId.Desktop,
                CommitButtonText = UiText.T("选择此文件夹作为工作目录")
            };
            picker.FileTypeFilter.Add("*");
            return await picker.PickSingleFolderAsync();
        }

        private static bool IsMobileDevice => DeviceCompatibilityService.IsWindowsMobile;

        public string SaveWorkingDirectory(string sessionId, StorageFolder folder, string reuseToken = null)
        {
            WorkingDirectoryBinding previous = GetBinding(sessionId);
            string token = string.IsNullOrEmpty(reuseToken)
                ? "CXRAI_WD_" + Guid.NewGuid().ToString("N")
                : reuseToken;
            if (previous != null && !string.Equals(previous.Token, token, StringComparison.Ordinal))
            {
                try
                {
                    StorageApplicationPermissions.FutureAccessList.Remove(previous.Token);
                }
                catch
                {
                }
            }

            StorageApplicationPermissions.FutureAccessList.AddOrReplace(token, folder, folder.Path);
            PersistBinding(sessionId, token, folder.Path, folder.Name);
            SaveLastWorkingDirectory(folder);
            MarkSessionWorkingDirectoryUsed(sessionId);
            return token;
        }

        // ── 会话「使用过本地电脑」永久标记（关闭/切换思考后仍保留，用于列表图标）──

        private const string WorkingDirectoryUsedPrefix = "RAI_WDUsed_";

        public static void MarkSessionWorkingDirectoryUsed(string sessionId)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(sessionId))
                    ApplicationData.Current.LocalSettings.Values[GetSettingsKey(sessionId, WorkingDirectoryUsedPrefix)] = true;
            }
            catch
            {
            }
        }

        public static bool HasSessionUsedWorkingDirectory(string sessionId)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(sessionId)
                    && (ApplicationData.Current.LocalSettings.Values.ContainsKey(GetSettingsKey(sessionId, WorkingDirectoryUsedPrefix))
                        || GetBinding(sessionId) != null);
            }
            catch
            {
                return false;
            }
        }

        // ── 最近使用的工作目录记忆（切换思考/本地电脑后免重新选择路径）──────────

        private const string LastWorkingDirectoryToken = "CXRAI_LastWorkingDirectory";

        public void SaveLastWorkingDirectory(StorageFolder folder)
        {
            try
            {
                StorageApplicationPermissions.FutureAccessList.AddOrReplace(LastWorkingDirectoryToken, folder, folder.Path);
                ApplicationData.Current.LocalSettings.Values["RAI_LastWorkingDirectoryScope"] = CX_RAI.Models.ServerConfig.GetCacheScope();
            }
            catch
            {
            }
        }

        public async Task<StorageFolder> TryGetLastWorkingDirectoryAsync()
        {
            try
            {
                int generation = CX_RAI.Models.ServerConfig.AuthGeneration;
                if ((ApplicationData.Current.LocalSettings.Values["RAI_LastWorkingDirectoryScope"] as string) != CX_RAI.Models.ServerConfig.GetCacheScope()) return null;
                var folder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(LastWorkingDirectoryToken);
                return generation == CX_RAI.Models.ServerConfig.AuthGeneration ? folder : null;
            }
            catch
            {
                return null;
            }
        }

        public bool HasWorkingDirectoryBinding(string sessionId) => !string.IsNullOrWhiteSpace(sessionId) &&
            (ApplicationData.Current.LocalSettings.Values.ContainsKey(GetSettingsKey(sessionId)) || GetBinding(sessionId) != null);

        public async Task<StorageFolder> TryGetWorkingDirectoryAsync(string sessionId, bool requireAccountScope = true)
        {
            int generation = CX_RAI.Models.ServerConfig.AuthGeneration;
            WorkingDirectoryBinding binding = GetBinding(sessionId);
            if (binding == null || (requireAccountScope && binding.Scope != CX_RAI.Models.ServerConfig.GetCacheScope()))
                return null;

            try
            {
                var folder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(binding.Token);
                return generation == CX_RAI.Models.ServerConfig.AuthGeneration ? folder : null;
            }
            catch
            {
                return null;
            }
        }

        public async Task<StorageFolder> GetToolWorkingDirectoryAsync(string sessionId)
        {
            int generation = CX_RAI.Models.ServerConfig.AuthGeneration;
            var folder = await TryGetWorkingDirectoryAsync(sessionId) ?? await SafeWorkspaceService.GetDefaultFolderAsync();
            if (generation != CX_RAI.Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
            return folder;
        }

        /// <summary>解析工作目录内的相对路径文件（用于点击打开本地文档）。</summary>
        public async Task<StorageFile> ResolveWorkingDirectoryFileAsync(string sessionId, string relativePath)
        {
            StorageFolder folder = await GetToolWorkingDirectoryAsync(sessionId);
            if (folder == null || string.IsNullOrWhiteSpace(relativePath))
                return null;
            var segments = SafeRelativeSegments(relativePath);
            if (segments == null)
                return null;
            try
            {
                StorageFolder parent = await WalkFoldersAsync(folder, segments, segments.Count - 1, false);
                return await parent.GetFileAsync(segments[segments.Count - 1]);
            }
            catch
            {
                return null;
            }
        }

        public void RemoveWorkingDirectory(string sessionId)
        {
            WorkingDirectoryBinding binding = GetBinding(sessionId);
            if (binding != null)
            {
                try
                {
                    StorageApplicationPermissions.FutureAccessList.Remove(binding.Token);
                }
                catch
                {
                }
            }
            ApplicationData.Current.LocalSettings.Values.Remove(GetSettingsKey(sessionId));
        }

        public async Task<WorkingDirectorySummary> GetWorkingDirectorySummaryAsync(StorageFolder folder)
        {
            var summary = new WorkingDirectorySummary
            {
                Name = folder.Name,
                Path = folder.Path
            };
            try
            {
                IReadOnlyList<StorageFolder> folders = await folder.GetFoldersAsync();
                summary.SubfolderCount = (int)folders.Count;
                summary.Subfolders = folders
                    .Select(item => item.Name)
                    .Take(MaximumListedFolders)
                    .ToList();

                IReadOnlyList<StorageFile> files = await folder.GetFilesAsync();
                summary.FileCount = (int)files.Count;
                foreach (StorageFile file in files.Take(MaximumListedFiles))
                {
                    long size = 0;
                    try
                    {
                        size = (long)(await file.GetBasicPropertiesAsync()).Size;
                    }
                    catch
                    {
                    }
                    summary.Files.Add(new WorkingDirectoryFileEntry { Name = file.Name, Size = size });
                }
            }
            catch
            {
            }
            return summary;
        }

        // ── 工作目录文件操作（供 AI 工具调用，全部限定在已授权的工作目录内）────────

        public async Task<string> ListDirectoryAsync(StorageFolder folder, string path)
        {
            try
            {
                StorageFolder target = await ResolveFolderWithinWorkingDirectoryAsync(folder, path);
                var items = await target.GetItemsAsync();
                var builder = new StringBuilder();
                builder.Append(UiText.T("目录: ")).Append(target.Path).Append("  (").Append(items.Count).Append(UiText.T(" 项)"));
                builder.AppendLine();
                foreach (IStorageItem item in items.Where(i => i.IsOfType(StorageItemTypes.Folder)).OrderBy(i => i.Name))
                    builder.AppendLine(UiText.T("  [目录] ") + item.Name + "/");
                foreach (IStorageItem item in items.Where(i => i.IsOfType(StorageItemTypes.File)).OrderBy(i => i.Name))
                {
                    long size = 0;
                    try
                    {
                        size = (long)(await ((StorageFile)item).GetBasicPropertiesAsync()).Size;
                    }
                    catch
                    {
                    }
                    builder.AppendLine(UiText.T("  [文件] ") + item.Name + "  (" + FormatFileSize(size) + ")");
                }
                return builder.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return UiText.T("目录列出失败: ") + ex.Message;
            }
        }

        public async Task<string> ReadFileAsync(StorageFolder folder, string name)
        {
            string safeName = SafeFileName(name, null);
            if (safeName == null)
                return UiText.T("错误：文件名无效");
            try
            {
                StorageFile file = await folder.GetFileAsync(safeName);
                if (DocumentTextExtractor.IsSupportedDocument(safeName))
                    return await DocumentTextExtractor.ExtractTextAsync(file);
                string text = await FileIO.ReadTextAsync(file);
                if (text.Length > 8000)
                    text = text.Substring(0, 8000) + UiText.T("\n\n[内容过长，已截断]");
                return text;
            }
            catch (FileNotFoundException)
            {
                return UiText.T("工作目录中找不到文件：") + safeName + UiText.T("。可先用 list_files 查看有哪些文件。");
            }
            catch (Exception ex)
            {
                return UiText.T("读取失败: ") + ex.Message;
            }
        }

        public async Task<string> ReadDocumentAsync(StorageFolder folder, string name)
        {
            string safeName = SafeFileName(name, null);
            if (safeName == null)
                return UiText.T("错误：文件名无效");
            try
            {
                StorageFile file = await folder.GetFileAsync(safeName);
                return await DocumentTextExtractor.ExtractTextAsync(file);
            }
            catch (FileNotFoundException)
            {
                return UiText.T("工作目录中找不到文件：") + safeName + UiText.T("。可先用 list_files 查看有哪些文件。");
            }
            catch (Exception ex)
            {
                return UiText.T("读取文档失败: ") + ex.Message;
            }
        }

        public async Task<string> WriteDocumentAsync(StorageFolder folder, string name, string content)
        {
            string safeName = SafeFileName(name, null);
            if (safeName == null)
                return UiText.T("错误：文件名无效");
            try
            {
                string result = await DocumentWriter.WriteAsync(folder, safeName, content ?? string.Empty);
                if (result == null || !result.StartsWith("错误", StringComparison.Ordinal))
                    return result;
            }
            catch
            {
            }

            // 工作目录不可写（位于受保护位置如 C:\）→ 先生成到临时目录，再提权复制到目标（弹一次 UAC）
            return await WriteElevatedFallbackAsync(folder, safeName, content ?? string.Empty, isDocument: true);
        }

        public async Task<string> WriteFileAsync(StorageFolder folder, string name, string ext, string content)
        {
            string safeName = SafeFileName(name, ext);
            if (safeName == null)
                return UiText.T("错误：文件名无效");
            try
            {
                StorageFile file = await folder.CreateFileAsync(safeName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, content ?? string.Empty);
                return UiText.T("已写入 ") + safeName + "（" + (content?.Length ?? 0) + UiText.T(" 字符）到工作目录");
            }
            catch
            {
            }

            // 工作目录不可写 → 以管理员权限直接写入（弹一次 UAC）
            return await WriteElevatedFallbackAsync(folder, safeName, content ?? string.Empty, isDocument: false);
        }

        /// <summary>降级写入：文档先生成到 UWP 临时目录再提权复制；文本直接提权写入。</summary>
        private async Task<string> WriteElevatedFallbackAsync(StorageFolder folder, string safeName, string content, bool isDocument)
        {
            if (SafeWorkspaceService.IsDefault(folder))
                return UiText.Get("安全工作区写入失败，请检查文件占用和剩余空间。", "Could not write to the safe workspace. Check file locks and free space.", "安全工作區寫入失敗，請檢查檔案佔用和剩餘空間。");
            if (!CommandBridgeService.IsSupported || folder == null)
                return UiText.T("写入失败：当前环境不支持提权写入。请使用官方模型对话（create_artifact / run_command）操作受保护位置。");

            string targetPath;
            try
            {
                targetPath = Path.GetFullPath(Path.Combine(folder.Path, safeName));
            }
            catch (Exception ex)
            {
                return UiText.T("写入失败：") + ex.Message;
            }

            try
            {
                if (isDocument)
                {
                    // 文档：生成到 UWP 可写临时目录，再提权复制
                    StorageFolder tempFolder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("ArtifactTemp", CreationCollisionOption.OpenIfExists);
                    string tempResult = await DocumentWriter.WriteAsync(tempFolder, safeName, content);
                    if (tempResult != null && tempResult.StartsWith("错误", StringComparison.Ordinal))
                        return tempResult;
                    StorageFile tempFile = await tempFolder.GetFileAsync(safeName);
                    try
                    {
                        string elevatedError = await CommandBridgeService.CopyFileElevatedAsync(tempFile.Path, targetPath, CancellationToken.None);
                        if (elevatedError != null)
                            return UiText.T("写入文档失败: ") + elevatedError + UiText.T("（如需在受保护位置写入，请在系统授权窗口点击\"是\"后重试）");
                    }
                    finally
                    {
                        try { await tempFile.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                    }
                }
                else
                {
                    string elevatedError = await CommandBridgeService.WriteTextElevatedAsync(targetPath, content, CancellationToken.None);
                    if (elevatedError != null)
                        return UiText.T("写入失败: ") + elevatedError + UiText.T("（如需在受保护位置写入，请在系统授权窗口点击\"是\"后重试）");
                }

                return UiText.T("已写入 ") + safeName + UiText.T(" 到工作目录（以管理员权限完成）");
            }
            catch (Exception ex)
            {
                return UiText.T("写入失败: ") + ex.Message;
            }
        }

        public async Task<string> CreateFolderAsync(StorageFolder folder, string path)
        {
            var segments = SafeRelativeSegments(path);
            if (segments == null)
                return UiText.T("错误：路径无效（不允许绝对路径、盘符或 .. 穿越）");
            try
            {
                await WalkFoldersAsync(folder, segments, segments.Count, true);
                return UiText.T("已创建文件夹：") + string.Join("/", segments);
            }
            catch (Exception ex)
            {
                return UiText.T("创建文件夹失败: ") + ex.Message;
            }
        }

        public async Task<string> DeleteFileAsync(StorageFolder folder, string path)
        {
            var segments = SafeRelativeSegments(path);
            if (segments == null)
                return UiText.T("错误：路径无效（不允许绝对路径、盘符或 .. 穿越）");
            try
            {
                StorageFolder parent = await WalkFoldersAsync(folder, segments, segments.Count - 1, false);
                StorageFile file = await parent.GetFileAsync(segments[segments.Count - 1]);
                await file.DeleteAsync(StorageDeleteOption.Default);
                return UiText.T("已删除文件：") + string.Join("/", segments);
            }
            catch (FileNotFoundException)
            {
                return UiText.T("文件不存在：") + string.Join("/", segments);
            }
            catch (Exception ex)
            {
                return UiText.T("删除失败: ") + ex.Message;
            }
        }

        public async Task<string> DeleteFolderAsync(StorageFolder folder, string path)
        {
            var segments = SafeRelativeSegments(path);
            if (segments == null)
                return UiText.T("错误：路径无效（不允许绝对路径、盘符或 .. 穿越）");
            try
            {
                StorageFolder target = await WalkFoldersAsync(folder, segments, segments.Count, false);
                var items = await target.GetItemsAsync();
                int count = items.Count;
                await target.DeleteAsync(StorageDeleteOption.Default);
                return UiText.T("已删除文件夹 ") + string.Join("/", segments) + UiText.T("（含 ") + count + UiText.T(" 项）");
            }
            catch (FileNotFoundException)
            {
                return UiText.T("文件夹不存在：") + string.Join("/", segments);
            }
            catch (Exception ex)
            {
                return UiText.T("删除文件夹失败: ") + ex.Message;
            }
        }

        public async Task<string> MoveFileAsync(StorageFolder folder, string from, string to)
        {
            var fromSegments = SafeRelativeSegments(from);
            var toSegments = SafeRelativeSegments(to);
            if (fromSegments == null)
                return UiText.T("错误：源路径无效");
            if (toSegments == null)
                return UiText.T("错误：目标路径无效");
            try
            {
                StorageFolder sourceParent = await WalkFoldersAsync(folder, fromSegments, fromSegments.Count - 1, false);
                StorageFile file = await sourceParent.GetFileAsync(fromSegments[fromSegments.Count - 1]);
                StorageFolder targetParent = await WalkFoldersAsync(folder, toSegments, toSegments.Count - 1, true);
                string newName = toSegments[toSegments.Count - 1];
                await file.MoveAsync(targetParent, newName, NameCollisionOption.ReplaceExisting);
                return UiText.T("已移动：") + string.Join("/", fromSegments) + " → " + string.Join("/", toSegments);
            }
            catch (FileNotFoundException)
            {
                return UiText.T("源文件不存在：") + string.Join("/", fromSegments);
            }
            catch (Exception ex)
            {
                return UiText.T("移动失败: ") + ex.Message;
            }
        }

        private static async Task<StorageFolder> ResolveFolderWithinWorkingDirectoryAsync(StorageFolder root, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path == "/" || path == "\\")
                return root;
            var segments = SafeRelativeSegments(path);
            if (segments == null)
                throw new ArgumentException(UiText.T("路径无效（不允许绝对路径、盘符或 .. 穿越）"));
            return await WalkFoldersAsync(root, segments, segments.Count, false);
        }

        internal static async Task<StorageFolder> WalkFoldersAsync(StorageFolder root, List<string> segments, int count, bool create)
        {
            StorageFolder current = root;
            for (int index = 0; index < count; index++)
            {
                current = create
                    ? await current.CreateFolderAsync(segments[index], CreationCollisionOption.OpenIfExists)
                    : await current.GetFolderAsync(segments[index]);
            }
            return current;
        }

        /// <summary>
        /// 把 AI 给的文件名净化为安全的纯文件名（去掉目录/盘符/非法字符），按需补后缀。
        /// </summary>
        private static string SafeFileName(string name, string ext)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            name = name.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0)
                name = name.Substring(slash + 1);
            name = name.Trim().TrimStart('.');
            char[] invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
            foreach (char c in invalid)
                name = name.Replace(c.ToString(), string.Empty);
            name = name.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return null;
            if (!string.IsNullOrWhiteSpace(ext))
            {
                ext = ext.Trim().TrimStart('.');
                if (ext.Length > 0 && !name.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase))
                    name = name + "." + ext;
            }
            return name;
        }

        /// <summary>
        /// 把相对路径拆成安全的路径段。拒绝绝对路径、盘符、UNC、任何 ".." 段。
        /// 返回 null 表示路径不可接受。
        /// </summary>
        internal static List<string> SafeRelativeSegments(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            path = path.Replace('\\', '/').Trim();
            if (path.StartsWith("/") || path.Contains(":"))
                return null;

            var segments = new List<string>();
            foreach (string raw in path.Split('/'))
            {
                string segment = raw.Trim();
                if (segment.Length == 0 || segment == ".")
                    continue;
                if (segment == "..")
                    return null;
                segment = segment.TrimStart('.');
                char[] invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
                foreach (char c in invalid)
                    segment = segment.Replace(c.ToString(), string.Empty);
                segment = segment.Trim();
                if (segment.Length == 0)
                    return null;
                segments.Add(segment);
            }
            return segments.Count > 0 ? segments : null;
        }

        public static string BuildWorkingDirectoryContext(WorkingDirectorySummary summary)
        {
            if (summary == null)
                return null;

            var builder = new StringBuilder();
            builder.AppendLine(UiText.T("当前对话已绑定 Agent 工作目录：") + (string.IsNullOrEmpty(summary.Path) ? summary.Name : summary.Path));
            builder.AppendLine(UiText.T("你可以通过工具（list_files / read_file / write_file / create_folder / delete_file / delete_folder / move_file）在工作目录内读写文件，路径由 App 管理，直接给文件名或相对路径即可："));
            if (summary.SubfolderCount > 0)
            {
                builder.Append(UiText.T("- 子目录（共 ")).Append(summary.SubfolderCount).Append(UiText.T(" 个）："));
                builder.AppendLine(summary.Subfolders.Count > 0
                    ? string.Join("、", summary.Subfolders)
                    : UiText.T("（已省略部分）"));
            }
            if (summary.FileCount > 0)
            {
                builder.Append(UiText.T("- 文件（共 ")).Append(summary.FileCount).Append(UiText.T(" 个）："));
                if (summary.Files.Count > 0)
                {
                    builder.AppendLine();
                    foreach (WorkingDirectoryFileEntry file in summary.Files)
                    {
                        builder.Append("  - ").Append(file.Name);
                        builder.AppendLine(file.Size > 0 ? "（" + FormatFileSize(file.Size) + "）" : string.Empty);
                    }
                }
                else
                {
                    builder.AppendLine(UiText.T("（已省略部分）"));
                }
            }
            builder.AppendLine(UiText.T("本机 CX RAI 应用设置类操作（清理缓存、通知开关、开机自启、自定义 API 列表等）由客户端工具 cxrai_setting 在本机直接执行，直接调用该工具即可，不要指导用户手动操作或输出教程。"));
            return builder.ToString().TrimEnd();
        }

        private static string FormatFileSize(long size)
        {
            if (size >= 1024 * 1024)
                return (size / 1024.0 / 1024.0).ToString("0.#") + " MB";
            if (size >= 1024)
                return (size / 1024.0).ToString("0.#") + " KB";
            return size + " B";
        }

        private static string GetSettingsKey(string sessionId, string prefix = WorkingDirectorySettingsKeyPrefix)
        {
            return prefix + "v2_" + SafeWorkspaceService.ScopeName + "_" + sessionId;
        }

        private static WorkingDirectoryBinding GetBinding(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return null;

            var settings = ApplicationData.Current.LocalSettings.Values;
            string key = GetSettingsKey(sessionId);
            string legacyKey = WorkingDirectorySettingsKeyPrefix + sessionId;
            bool legacy = !settings.ContainsKey(key);
            object value = settings[legacy ? legacyKey : key];
            if (!(value is string json) || string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                var binding = JsonConvert.DeserializeObject<WorkingDirectoryBinding>(json);
                if (binding == null || binding.Scope != CX_RAI.Models.ServerConfig.GetCacheScope()) return null;
                if (legacy)
                {
                    if (string.IsNullOrWhiteSpace(binding.Scope)) return null;
                    settings[key] = json;
                    settings.Remove(legacyKey);
                }
                return binding;
            }
            catch
            {
                return null;
            }
        }

        private static void PersistBinding(string sessionId, string token, string path, string name)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                return;

            var binding = new WorkingDirectoryBinding
            {
                Scope = CX_RAI.Models.ServerConfig.GetCacheScope(),
                Token = token,
                Path = path,
                Name = name
            };
            ApplicationData.Current.LocalSettings.Values[GetSettingsKey(sessionId)] =
                JsonConvert.SerializeObject(binding);
        }

        private sealed class WorkingDirectoryBinding
        {
            [JsonProperty("scope")] public string Scope { get; set; }
            [JsonProperty("token")]
            public string Token { get; set; }

            [JsonProperty("path")]
            public string Path { get; set; }

            [JsonProperty("name")]
            public string Name { get; set; }
        }
    }

    public sealed class WorkingDirectorySummary
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public int SubfolderCount { get; set; }
        public List<string> Subfolders { get; set; } = new List<string>();
        public int FileCount { get; set; }
        public List<WorkingDirectoryFileEntry> Files { get; set; } = new List<WorkingDirectoryFileEntry>();
    }

    public sealed class WorkingDirectoryFileEntry
    {
        public string Name { get; set; }
        public long Size { get; set; }
    }
}
