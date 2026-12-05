using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.System;
using Windows.UI.Core;

namespace CX_RAI.Services
{
    internal static class ArtifactDelivery
    {
        internal const string Downloads = "shell:Downloads";
        internal const string Guidance = "Windows 本机文件交付：中间脚本和预览留在工作目录，不传 output_path。sandbox_exec 生成最终文件时传 output_path（真实相对路径）；默认安全工作区的文档或图片会另存到下载，用户选定目录则交付原件。其他工具生成的私有文件在最终编辑后用 copy_file(from=相对路径,to='shell:Downloads') 交付，只需一次。只引用成功结果的 artifact_path，不猜桌面、下载目录或 /mnt/data。用户明确要求打开时，单独调用 sandbox_exec，script 使用 Invoke-Item -LiteralPath '文件或目录'；在资源管理器定位文件使用 explorer.exe /select,\"文件\"。不要用后台脚本启动 GUI；只有 Windows 接受打开请求才报告已打开。";
        private static readonly SemaphoreSlim FolderGate = new SemaphoreSlim(1, 1);

        internal static bool ProducesFile(string tool) => tool == "create_artifact" || tool == "write_file" || tool == "write_document" ||
            tool == "edit_file" || tool == "insert_image" || tool == "update_sheet" || tool == "copy_file" || tool == "move_file" || tool == "sandbox_exec" || tool == "run_command";

        internal static List<string> ReferencedOutputs(string reply, JToken trace)
        {
            var files = new List<string>();
            if (string.IsNullOrWhiteSpace(reply) || trace == null) return files;
            foreach (var call in ToolActivityState.FromTrace(trace).Reverse())
            {
                if (!ProducesFile(call.Tool) || string.IsNullOrWhiteSpace(call.Result) || files.Count >= 8) continue;
                JObject receipt;
                try { receipt = JObject.Parse(call.Result); } catch (JsonException) { continue; }
                if (receipt["success"]?.Type != JTokenType.Boolean || !(bool)receipt["success"] || (receipt["exit_code"] != null && receipt["exit_code"].ToString() != "0")) continue;
                var candidates = new List<string>();
                foreach (string field in new[] { "artifact_path", "to", "file_id" })
                    if (receipt[field]?.Type == JTokenType.String) candidates.Add((string)receipt[field]);
                if (call.Tool == "sandbox_exec" || call.Tool == "run_command")
                {
                    if (!string.IsNullOrEmpty(call.Arguments))
                        try { var declared = JObject.Parse(call.Arguments)["output_path"]; if (declared?.Type == JTokenType.String) candidates.Add((string)declared); } catch (JsonException) { }
                    if (receipt["stdout"]?.Type == JTokenType.String) candidates.AddRange(((string)receipt["stdout"]).Split('\n'));
                }
                foreach (string candidate in candidates)
                {
                    string path = candidate?.Trim().Trim('"');
                    if (string.IsNullOrEmpty(path) || path.Length > 1024 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !CanOpen(path)) continue;
                    string name = Path.GetFileName(path);
                    if (reply.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0 || files.Any(item => string.Equals(Path.GetFileName(item), name, StringComparison.OrdinalIgnoreCase))) continue;
                    files.Add(path);
                    if (files.Count == 8) break;
                }
            }
            return files;
        }

        private static async Task<StorageFolder> DownloadsAsync(bool create)
        {
            string token = "CXRAI_Deliveries_" + SafeWorkspaceService.ScopeName;
            await FolderGate.WaitAsync();
            try
            {
                var access = StorageApplicationPermissions.FutureAccessList;
                if (access.ContainsItem(token))
                {
                    try { return await access.GetFolderAsync(token); }
                    catch (FileNotFoundException) { }
                }
                if (!create) return null;
                var folder = await DownloadsFolder.CreateFolderAsync("CX RAI", CreationCollisionOption.GenerateUniqueName);
                access.AddOrReplace(token, folder);
                return folder;
            }
            finally { FolderGate.Release(); }
        }

        internal static async Task<StorageFile> ResolveAsync(StorageFolder workspace, string path) => await ResolveItemAsync(workspace, path) as StorageFile;

        private static async Task<bool> IsPhysicalItemAsync(IStorageItem item, string expectedPath)
        {
            if (item == null || !string.Equals(item.Path, expectedPath, StringComparison.OrdinalIgnoreCase)) return false;
            var properties = item is StorageFolder folder ? folder.Properties : ((StorageFile)item).Properties;
            var attributes = await properties.RetrievePropertiesAsync(new[] { "System.FileAttributes" });
            return attributes.TryGetValue("System.FileAttributes", out object flags) && flags != null && (Convert.ToUInt32(flags) & (uint)System.IO.FileAttributes.ReparsePoint) == 0;
        }

        private static async Task<IStorageItem> ResolveItemAsync(StorageFolder workspace, string path)
        {
            if (workspace == null || string.IsNullOrWhiteSpace(path)) return null;
            if (path == "." || string.Equals(workspace.Path, path, StringComparison.OrdinalIgnoreCase)) return await IsPhysicalItemAsync(workspace, workspace.Path) ? workspace : null;
            int generation = Models.ServerConfig.AuthGeneration;
            string relative = SafeWorkspacePolicy.ArtifactRelativePath(workspace.Path, path);
            if (relative == null && Path.IsPathRooted(path))
            {
                workspace = await SafeWorkspaceService.GetDefaultFolderAsync();
                relative = SafeWorkspacePolicy.ArtifactRelativePath(workspace.Path, path);
                if (relative == null)
                {
                    workspace = await DownloadsAsync(false);
                    if (workspace != null && generation == Models.ServerConfig.AuthGeneration && string.Equals(workspace.Path, path, StringComparison.OrdinalIgnoreCase)) return await IsPhysicalItemAsync(workspace, path) ? workspace : null;
                    relative = SafeWorkspacePolicy.ArtifactRelativePath(workspace?.Path, path);
                }
            }
            if (relative == null) return null;
            try
            {
                string expected = workspace.Path;
                if (!await IsPhysicalItemAsync(workspace, expected)) return null;
                IStorageItem item = workspace;
                foreach (string part in relative.Split('\\'))
                {
                    if (!(item is StorageFolder parent)) return null;
                    expected = Path.Combine(expected, part);
                    item = await parent.TryGetItemAsync(part);
                    if (!await IsPhysicalItemAsync(item, expected)) return null;
                }
                return generation == Models.ServerConfig.AuthGeneration ? item : null;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static async Task<string> PublishAsync(StorageFolder workspace, string source)
        {
            int generation = Models.ServerConfig.AuthGeneration;
            if (SafeWorkspacePolicy.ArtifactRelativePath(workspace?.Path, source) == null) throw new ArgumentException("请选择工作目录内的交付文件。");
            var file = await ResolveAsync(workspace, source);
            if (file == null) throw new FileNotFoundException("交付文件不存在。", source);
            var downloads = await DownloadsAsync(true);
            if (generation != Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
            if (!await IsPhysicalItemAsync(downloads, downloads.Path)) throw new IOException("下载目录不是授权的普通文件夹。");
            var target = await file.CopyAsync(downloads, file.Name, NameCollisionOption.GenerateUniqueName);
            return new JObject { ["success"] = true, ["from"] = source, ["to"] = target.Path, ["file_id"] = source,
                ["source_path"] = file.Path, ["artifact_path"] = target.Path, ["output"] = target.Path }.ToString(Formatting.None);
        }

        internal static async Task RecordOutputAsync(JObject receipt, StorageFolder workspace, string id, bool finalOutput)
        {
            string relative = SafeWorkspacePolicy.ArtifactRelativePath(workspace?.Path, id);
            var file = relative == null ? null : await ResolveAsync(workspace, relative);
            if (file == null) return;
            string path = file.Path;
            if (finalOutput && SafeWorkspaceService.IsDefault(workspace) && CanOpen(file.Name))
            {
                try
                {
                    var export = JObject.Parse(await PublishAsync(workspace, relative));
                    receipt["source_path"] = path;
                    path = (string)export["artifact_path"];
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { receipt["export_error"] = "下载副本未保存，原件仍在工作区，可从卡片另存为。"; }
            }
            receipt.AddFirst(new JProperty("artifact_path", path));
            receipt["file_id"] = relative;
        }

        internal static bool CanOpen(string name) => new[] { ".docx", ".xlsx", ".pptx", ".pdf", ".txt", ".md", ".csv", ".json", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".wav", ".mp3", ".mp4" }
            .Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

        internal static async Task<bool> RevealAsync(StorageFile file)
        {
            var folder = await file.GetParentAsync();
            if (folder == null) return false;
            var options = new FolderLauncherOptions();
            options.ItemsToSelect.Add(file);
            return await Launcher.LaunchFolderAsync(folder, options);
        }

        internal static bool ParseOpen(string command, out string path, out bool reveal)
        {
            var match = Regex.Match((command ?? "").Trim(), @"\A(?:(?:Invoke-Item|ii)(?:[ \t]+-LiteralPath)?[ \t]+|Start-Process(?:[ \t]+-FilePath)?[ \t]+|start[ \t]+""""[ \t]+|explorer(?:\.exe)?[ \t]+(?:(?<select>/select,)[ \t]*)?)(?:'(?<single>(?:[^'\r\n]|'')+)'|""(?<double>[^""$`%\r\n]+)""|(?<plain>[\w.\\:/-]+))\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            reveal = match.Groups["select"].Success;
            path = match.Groups["single"].Success ? match.Groups["single"].Value.Replace("''", "'") : match.Groups["double"].Success ? match.Groups["double"].Value : match.Groups["plain"].Value;
            return match.Success;
        }

        internal static async Task<string> TryOpenAsync(string command, StorageFolder workspace, CancellationToken cancellation)
        {
            if (!ParseOpen(command, out string path, out bool reveal)) return null;
            var dispatcher = CoreApplication.MainView.CoreWindow.Dispatcher;
            var result = new TaskCompletionSource<bool>();
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    var item = await ResolveItemAsync(workspace, path);
                    cancellation.ThrowIfCancellationRequested();
                    if (item is StorageFile file)
                        result.SetResult(reveal ? await RevealAsync(file) : CanOpen(file.Name) && await Launcher.LaunchFileAsync(file));
                    else if (item is StorageFolder folder && !reveal) result.SetResult(await Launcher.LaunchFolderAsync(folder));
                    else result.SetResult(false);
                }
                catch (Exception ex) { result.SetException(ex); }
            });
            bool accepted = await result.Task;
            return new JObject { ["success"] = accepted, ["output"] = accepted ? "Windows 已接受打开请求。" : "未打开：文件不存在、不支持直接打开或 Windows 未接受请求。请使用交付卡片。" }.ToString(Formatting.None);
        }
    }
}
