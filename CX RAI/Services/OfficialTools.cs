using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.Streams;

namespace CX_RAI.Services
{
    /// <summary>
    /// 官方对话（网页版服务端）的 5 个工具契约实现。
    /// 工具全部在客户端执行，file_id 对应本地工作目录内的相对路径，
    /// 返回结构统一为 {success:true,...} 或 {success:false,error:"错误码"}。
    /// </summary>
    internal static class OfficialTools
    {
        private const long MaximumFileSize = 10 * 1024 * 1024;

        public static async Task<string> ExecuteAsync(string name, JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken, bool localDelivery = false)
        {
            string result = await ExecuteCoreAsync(name, args, workingFolder, cancellationToken, localDelivery);
            if (!localDelivery || !ArtifactDelivery.ProducesFile(name)) return result;
            var receipt = JObject.Parse(result);
            if (receipt.Value<bool?>("success") != true || receipt["artifact_path"] != null) return result;
            string id = name == "sandbox_exec" ? Value(args, "output_path") :
                (string)(receipt["to"] ?? receipt["file_id"]);
            if (string.IsNullOrWhiteSpace(id) || (name == "sandbox_exec" && receipt.Value<int?>("exit_code") != 0)) return result;
            try
            {
                await ArtifactDelivery.RecordOutputAsync(receipt, workingFolder, id, name == "sandbox_exec");
                if (receipt["artifact_path"] != null)
                {
                    if (name != "sandbox_exec") receipt["output"] = receipt.Value<string>("artifact_path");
                }
                else if (receipt.Value<bool?>("elevated") == true)
                {
                    string target = ResolveTargetAbsolutePath(workingFolder, id, out _);
                    receipt["output"] = target;
                    receipt["written_path"] = target;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[ArtifactDelivery] " + ex.HResult); }
            if (receipt["artifact_path"] == null)
            {
                receipt["artifact_error"] = "未能在授权目录中验证交付文件，请勿声称文件已交付。";
                if (name == "sandbox_exec") receipt["success"] = false;
            }
            return receipt.ToString(Formatting.None);
        }

        private static async Task<string> ExecuteCoreAsync(string name, JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken, bool localDelivery)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AgentFileTools.IsTool(name)) return await AgentFileTools.ExecuteAsync(name, args, workingFolder, cancellationToken);
                // cxrai_setting：工具名大小写不敏感（服务端按规格可能发送大写）
                if (string.Equals(name, "cxrai_setting", StringComparison.OrdinalIgnoreCase))
                    return await SettingsToolService.ExecuteAsync(args, cancellationToken);
                switch (name)
                {
                    case "read_file":
                        return await ReadFileAsync(args, workingFolder, cancellationToken, localDelivery);
                    case "transform_file":
                        return await TransformFileAsync(args, workingFolder);
                    case "edit_file":
                        return await EditFileAsync(args, workingFolder);
                    case "create_artifact":
                        return await CreateArtifactAsync(args, workingFolder, cancellationToken);
                    case "sandbox_exec":
                        return await SandboxExecAsync(args, workingFolder, cancellationToken, localDelivery);
                    case "list_files":
                        return await ListFilesAsync(args, workingFolder);
                    case "write_file":
                        return await WriteFileAsync(args, workingFolder, cancellationToken);
                    case "copy_file":
                        return await CopyFileAsync(args, workingFolder, cancellationToken, localDelivery);
                    case "move_file":
                        return await MoveFileAsync(args, workingFolder);
                    case "delete_file":
                        return await DeleteFileAsync(args, workingFolder);
                    case "insert_image":
                        return await InsertImageAsync(args, workingFolder, cancellationToken);
                    case "update_sheet":
                        return await UpdateSheetAsync(args, workingFolder);
                    default:
                        return Json(new { success = false, error = "UNKNOWN_TOOL" });
                }
            }
            catch (OperationCanceledException)
            {
                return Json(new { success = false, error = "user_cancelled" });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[OfficialTools] " + name + " 执行异常: " + ex);
                return Json(new { success = false, error = "TOOL_FAILED", message = ex.Message });
            }
        }

        // ── 文件管理（全部限定在授权工作目录内）─────────────────────────────

        private static async Task<string> ListFilesAsync(JObject args, StorageFolder workingFolder)
        {
            string path = Value(args, "path");
            try
            {
                StorageFolder target = workingFolder;
                var segments = LocalComputerService.SafeRelativeSegments(path);
                if (segments != null && segments.Count > 0)
                {
                    target = await LocalComputerService.WalkFoldersAsync(workingFolder, segments, segments.Count, false);
                }

                var folders = await target.GetFoldersAsync();
                var files = await target.GetFilesAsync();
                var entries = new JArray();
                foreach (IStorageItem item in folders.OrderBy(i => i.Name))
                    entries.Add(new JObject { ["name"] = item.Name, ["type"] = "folder" });
                foreach (IStorageItem item in files.OrderBy(i => i.Name))
                {
                    long size = 0;
                    try
                    {
                        size = (long)(await ((StorageFile)item).GetBasicPropertiesAsync()).Size;
                    }
                    catch
                    {
                    }
                    entries.Add(new JObject { ["name"] = item.Name, ["type"] = "file", ["size"] = size });
                }
                var listBuilder = new System.Text.StringBuilder();
                listBuilder.Append("目录: " + target.Path + "  (" + (folders.Count + files.Count) + " 项)");
                foreach (JObject entry in entries)
                {
                    if (string.Equals(entry.Value<string>("type"), "folder", StringComparison.OrdinalIgnoreCase))
                        listBuilder.Append("\n  [目录] " + entry.Value<string>("name") + "/");
                    else
                        listBuilder.Append("\n  [文件] " + entry.Value<string>("name"));
                }
                return Json(new { success = true, path = target.Path, entries, output = listBuilder.ToString() });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "READ_FAILED", message = ex.Message });
            }
        }

        private static async Task<string> WriteFileAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken)
        {
            string fileId = Value(args, "file_id");
            string content = Value(args, "content");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });

            // 解析目标路径：工作目录内相对路径 → 先走正常 UWP 写入；工作目录外（绝对路径/盘符/穿越）
            // 或 UWP 写入权限不足（如工作目录位于 C:\ 等受保护位置）→ 自动降级为管理员权限写入（弹 UAC）
            string targetAbsolutePath = ResolveTargetAbsolutePath(workingFolder, fileId, out bool insideWorkingFolder);
            if (insideWorkingFolder)
            {
                try
                {
                    StorageFile file = await ResolveOrCreateFileAsync(workingFolder, fileId);
                    await FileIO.WriteTextAsync(file, content ?? string.Empty);
                    var properties = await file.GetBasicPropertiesAsync();
                    return Json(new { success = true, file_id = fileId, size = (long)properties.Size, output = fileId });
                }
                catch
                {
                }
            }

            if (targetAbsolutePath == null || !CommandBridgeService.IsSupported)
                return Json(new { success = false, error = "WRITE_FAILED", message = "写入失败：路径无效或当前环境不支持提权写入。如需在工作目录外写入，请使用 run_command 工具执行 PowerShell 命令并设置 elevated: true。" });

            if (insideWorkingFolder && SafeWorkspaceService.IsDefault(workingFolder))
                return Json(new { success = false, error = "WORKSPACE_WRITE_FAILED" });
            string elevatedError = await CommandBridgeService.WriteTextElevatedAsync(targetAbsolutePath, content ?? string.Empty, cancellationToken);
            if (elevatedError == null)
                return Json(new { success = true, file_id = fileId, output = fileId, elevated = true });
            return Json(new { success = false, error = "WRITE_FAILED", message = elevatedError + "（如需在受保护位置写入，请在系统授权窗口点击\"是\"后重试）" });
        }

        private static async Task<string> CopyFileAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken, bool localDelivery)
        {
            string from = Value(args, "from");
            string to = Value(args, "to");
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
                return Json(new { success = false, error = "INVALID_ARGS", message = "from 与 to 不能为空" });

            try
            {
                if (localDelivery && string.Equals(to, ArtifactDelivery.Downloads, StringComparison.OrdinalIgnoreCase))
                    return await ArtifactDelivery.PublishAsync(workingFolder, from);
                StorageFile source = await ResolveFileAsync(workingFolder, from);
                if (source == null)
                    return Json(new { success = false, error = "NOT_FOUND", message = "源文件不存在：" + from });
                var copyTarget = await ResolveOrCreateFolderAsync(workingFolder, to);
                try { await source.CopyAsync(copyTarget.Item1, copyTarget.Item2, NameCollisionOption.ReplaceExisting); }
                catch (Exception ex) when (ex.HResult == unchecked((int)0x80070005))
                {
                    if (!CommandBridgeService.IsSupported || SafeWorkspaceService.IsDefault(workingFolder)) throw;
                    string sourcePath = SafeWorkspacePolicy.ResolveContainedPath(workingFolder.Path, from);
                    string targetPath = SafeWorkspacePolicy.ResolveContainedPath(workingFolder.Path, to);
                    string error = await CommandBridgeService.CopyFileAsync(sourcePath, targetPath, cancellationToken);
                    if (error != null) throw new UnauthorizedAccessException(error);
                }
                return Json(new { success = true, from, to, output = to });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "COPY_FAILED", message = ex.Message });
            }
        }

        private static async Task<string> MoveFileAsync(JObject args, StorageFolder workingFolder)
        {
            string from = Value(args, "from");
            string to = Value(args, "to");
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
                return Json(new { success = false, error = "INVALID_ARGS", message = "from 与 to 不能为空" });

            try
            {
                StorageFile source = await ResolveFileAsync(workingFolder, from);
                if (source == null)
                    return Json(new { success = false, error = "NOT_FOUND", message = "源文件不存在：" + from });
                var moveTarget = await ResolveOrCreateFolderAsync(workingFolder, to);
                await source.MoveAsync(moveTarget.Item1, moveTarget.Item2, NameCollisionOption.ReplaceExisting);
                return Json(new { success = true, from, to, output = to });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "MOVE_FAILED", message = ex.Message });
            }
        }

        private static async Task<string> DeleteFileAsync(JObject args, StorageFolder workingFolder)
        {
            string fileId = Value(args, "file_id");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });

            StorageFile file = await ResolveFileAsync(workingFolder, fileId);
            if (file == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "文件不存在：" + fileId });
            try
            {
                await file.DeleteAsync(StorageDeleteOption.Default);
                return Json(new { success = true, file_id = fileId, output = fileId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "DELETE_FAILED", message = ex.Message });
            }
        }

        // ── read_file：metadata / text / markdown ────────────────────────────

        private static async Task<string> ReadFileAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken, bool localDelivery)
        {
            string fileId = Value(args, "file_id");
            string mode = Value(args, "mode");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });
            if (mode.Length == 0)
                mode = "text";
            if (mode != "metadata" && mode != "text" && mode != "markdown")
                return Json(new { success = false, error = "INVALID_ARGS", message = "mode 仅支持 metadata/text/markdown" });

            StorageFile file = await ResolveFileAsync(workingFolder, fileId);
            if (file == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "工作目录中找不到文件：" + fileId });

            try
            {
                if (mode == "metadata")
                {
                    var properties = await file.GetBasicPropertiesAsync();
                    return Json(new
                    {
                        success = true,
                        name = file.Name,
                        file_id = fileId,
                        path = localDelivery ? file.Path : null,
                        size = (long)properties.Size,
                        modified = properties.DateModified.ToString("yyyy-MM-dd HH:mm:ss"),
                        embedded_image_count = GetExtension(fileId) == ".docx"
                            ? (int?)CountDocumentImages(await ReadOfficeBytesAsync(file, workingFolder, fileId, cancellationToken)) : null
                    });
                }

                string content = await ReadContentAsync(file);
                return Json(new { success = true, file_id = fileId, mode, content, output = content });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "READ_FAILED", message = ex.Message });
            }
        }

        private static async Task<string> ReadContentAsync(StorageFile file)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > MaximumFileSize)
                throw new InvalidDataException("文件超过 10MB 限制");
            if (DocumentTextExtractor.IsSupportedDocument(file.Name))
                return await DocumentTextExtractor.ExtractTextAsync(file);
            return await FileIO.ReadTextAsync(file);
        }

        // ── transform_file：extract_markdown / csv_to_markdown / json_pretty / text_to_markdown ──

        private static async Task<string> TransformFileAsync(JObject args, StorageFolder workingFolder)
        {
            string fileId = Value(args, "file_id");
            string operation = Value(args, "operation");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });
            if (operation.Length == 0)
                return Json(new { success = false, error = "INVALID_ARGS", message = "operation 不能为空" });

            StorageFile file = await ResolveFileAsync(workingFolder, fileId);
            if (file == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "工作目录中找不到文件：" + fileId });

            try
            {
                switch (operation)
                {
                    case "extract_markdown":
                    {
                        string text = await ReadContentAsync(file);
                        return Json(new { success = true, file_id = fileId, operation, content = ToMarkdown(text), output = ToMarkdown(text) });
                    }
                    case "csv_to_markdown":
                    {
                        string text = await FileIO.ReadTextAsync(file);
                        string markdown = CsvToMarkdown(text);
                        return Json(new { success = true, file_id = fileId, operation, content = markdown, output = markdown });
                    }
                    case "json_pretty":
                    {
                        string text = await FileIO.ReadTextAsync(file);
                        try
                        {
                            string pretty = JToken.Parse(text).ToString(Formatting.Indented);
                            return Json(new { success = true, file_id = fileId, operation, content = pretty, output = pretty });
                        }
                        catch (JsonException)
                        {
                            return Json(new { success = false, error = "INVALID_JSON", message = "文件内容不是有效的 JSON" });
                        }
                    }
                    case "text_to_markdown":
                    {
                        string text = await FileIO.ReadTextAsync(file);
                        string markdown = ToMarkdown(text);
                        return Json(new { success = true, file_id = fileId, operation, content = markdown, output = markdown });
                    }
                    default:
                        return Json(new { success = false, error = "INVALID_ARGS", message = "operation 仅支持 extract_markdown/csv_to_markdown/json_pretty/text_to_markdown" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "READ_FAILED", message = ex.Message });
            }
        }

        private static string ToMarkdown(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;
            var builder = new StringBuilder();
            foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = rawLine.TrimEnd();
                if (line.Length == 0)
                    continue;
                if (line.StartsWith("|", StringComparison.Ordinal))
                    builder.AppendLine(line);
                else if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("-", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
                    builder.AppendLine(line);
                else
                    builder.AppendLine(line);
            }
            return builder.ToString().TrimEnd();
        }

        private static string CsvToMarkdown(string csv)
        {
            var lines = csv.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();
            if (lines.Count == 0)
                return string.Empty;

            var rows = new List<List<string>>();
            foreach (string line in lines)
            {
                var row = ParseCsvLine(line);
                if (row != null)
                    rows.Add(row);
            }
            if (rows.Count == 0)
                return string.Empty;

            int columnCount = rows.Max(row => row.Count);
            var builder = new StringBuilder();
            builder.AppendLine("| " + string.Join(" | ", PadRow(rows[0], columnCount)) + " |");
            builder.AppendLine("| " + string.Join(" | ", Enumerable.Repeat("---", columnCount)) + " |");
            for (int index = 1; index < rows.Count; index++)
                builder.AppendLine("| " + string.Join(" | ", PadRow(rows[index], columnCount)) + " |");
            return builder.ToString().TrimEnd();
        }

        private static List<string> PadRow(List<string> row, int count)
        {
            var result = new List<string>(row);
            while (result.Count < count)
                result.Add(string.Empty);
            return result.Select(cell => (cell ?? string.Empty).Replace("|", "\\|")).ToList();
        }

        private static List<string> ParseCsvLine(string line)
        {
            var cells = new List<string>();
            var current = new StringBuilder();
            bool inQuotes = false;
            for (int index = 0; index < line.Length; index++)
            {
                char c = line[index];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (index + 1 < line.Length && line[index + 1] == '"')
                        {
                            current.Append('"');
                            index++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    cells.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            cells.Add(current.ToString().Trim());
            return cells;
        }

        // ── edit_file：精确文本替换（文本 + Word/PPT/Excel）─────────────────

        private static async Task<string> EditFileAsync(JObject args, StorageFolder workingFolder)
        {
            string fileId = Value(args, "file_id");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });

            var replacementsToken = args?["replacements"];
            if (!(replacementsToken is JArray replacements) || replacements.Count == 0 || replacements.Count > 32)
                return Json(new { success = false, error = "INVALID_ARGS", message = "replacements 需为 1-32 组 {old_text,new_text}" });

            var items = new List<KeyValuePair<string, string>>();
            foreach (JToken token in replacements)
            {
                if (!(token is JObject item))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "replacements 每一项需为对象" });
                string oldText = item.Value<string>("old_text");
                if (string.IsNullOrEmpty(oldText))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "old_text 不能为空" });
                items.Add(new KeyValuePair<string, string>(oldText, item.Value<string>("new_text") ?? string.Empty));
            }

            StorageFile file = await ResolveFileAsync(workingFolder, fileId);
            if (file == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "工作目录中找不到文件：" + fileId });

            try
            {
                var sizeProperties = await file.GetBasicPropertiesAsync();
                if (sizeProperties.Size > MaximumFileSize)
                    return Json(new { success = false, error = "FILE_TOO_LARGE", message = "文件超过 10MB 限制" });

                string extension = GetExtension(file.Name);
                int applied;
                switch (extension)
                {
                    case ".docx":
                    case ".pptx":
                    case ".xlsx":
                        applied = await EditDocumentAsync(file, extension, items);
                        break;
                    case ".txt":
                    case ".md":
                    case ".markdown":
                    case ".json":
                    case ".csv":
                    case ".xml":
                    case ".html":
                    case ".htm":
                    case ".css":
                    case ".js":
                    case ".ts":
                    case ".cs":
                    case ".py":
                    case ".java":
                    case ".cpp":
                    case ".c":
                    case ".h":
                    case ".sh":
                    case ".ps1":
                    case ".bat":
                    case ".yml":
                    case ".yaml":
                    case ".ini":
                    case ".log":
                        applied = await EditTextFileAsync(file, items);
                        break;
                    default:
                        return Json(new { success = false, error = "UNSUPPORTED_FORMAT", message = "不支持编辑该格式：" + extension });
                }

                return Json(new { success = true, file_id = fileId, replacements_applied = applied, output = "已应用 " + applied + " 组替换" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "EDIT_FAILED", message = ex.Message });
            }
        }

        private static async Task<int> EditTextFileAsync(StorageFile file, List<KeyValuePair<string, string>> items)
        {
            string content = await FileIO.ReadTextAsync(file);
            int applied = 0;
            foreach (var pair in items)
            {
                string next = content.Replace(pair.Key, pair.Value);
                if (!string.Equals(next, content, StringComparison.Ordinal))
                    applied++;
                content = next;
            }
            await FileIO.WriteTextAsync(file, content);
            return applied;
        }

        private static async Task<int> EditDocumentAsync(StorageFile file, string extension, List<KeyValuePair<string, string>> items)
        {
            byte[] bytes;
            using (Stream stream = await file.OpenStreamForReadAsync())
            using (var memory = new MemoryStream())
            {
                await stream.CopyToAsync(memory);
                bytes = memory.ToArray();
            }

            // 读取全部条目（条目名归一化为正斜杠），修改目标 XML 后重建 zip
            var entries = ReadZipEntries(bytes);

            int applied;
            if (extension == ".docx")
                applied = ReplaceInEntries(entries, "word/document.xml", "w", "t", items);
            else if (extension == ".pptx")
                applied = ReplaceInEntries(entries, "ppt/slides/", "a", "t", items);
            else
                applied = ReplaceInEntries(entries, "xl/sharedStrings.xml", "x", "t", items)
                    + ReplaceInEntries(entries, "xl/worksheets/", "x", "t", items);

            byte[] resultBytes = RebuildZip(entries);

            using (Stream output = await file.OpenStreamForWriteAsync())
            {
                output.SetLength(0);
                await output.WriteAsync(resultBytes, 0, resultBytes.Length);
                await output.FlushAsync();
            }
            return applied;
        }

        /// <summary>读取 zip 全部条目到字典（条目名归一化为正斜杠）。</summary>
        private static Dictionary<string, byte[]> ReadZipEntries(byte[] bytes)
        {
            var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var memory = new MemoryStream(bytes))
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    using (Stream stream = entry.Open())
                    using (var partMemory = new MemoryStream())
                    {
                        stream.CopyTo(partMemory);
                        entries[name] = partMemory.ToArray();
                    }
                }
            }
            return entries;
        }

        /// <summary>从条目字典重建 zip。</summary>
        private static byte[] RebuildZip(Dictionary<string, byte[]> entries)
        {
            using (var memory = new MemoryStream())
            {
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    foreach (var pair in entries)
                    {
                        ZipArchiveEntry entry = zip.CreateEntry(pair.Key, CompressionLevel.Optimal);
                        using (Stream stream = entry.Open())
                            stream.Write(pair.Value, 0, pair.Value.Length);
                    }
                }
                return memory.ToArray();
            }
        }

        private static int ReplaceInEntries(Dictionary<string, byte[]> entries, string pathPrefix, string namespacePrefix, string elementName, List<KeyValuePair<string, string>> items)
        {
            int applied = 0;
            var matches = new List<string>();
            bool exactFile = pathPrefix.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
            foreach (string name in entries.Keys)
            {
                if (exactFile)
                {
                    if (string.Equals(name, pathPrefix, StringComparison.OrdinalIgnoreCase))
                        matches.Add(name);
                }
                else if (name.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(name);
                }
            }

            foreach (string name in matches)
            {
                XDocument document;
                using (var memory = new MemoryStream(entries[name]))
                    document = XDocument.Load(memory);

                XNamespace ns = document.Root?.GetDefaultNamespace() ?? XNamespace.None;
                XName element = ns == XNamespace.None ? elementName : XName.Get(elementName, ns.NamespaceName);

                bool changed = false;
                foreach (XElement node in document.Descendants(element).ToList())
                {
                    string value = node.Value ?? string.Empty;
                    string next = value;
                    foreach (var pair in items)
                        next = next.Replace(pair.Key, pair.Value);
                    if (!string.Equals(next, value, StringComparison.Ordinal))
                    {
                        node.Value = next;
                        changed = true;
                        applied++;
                    }
                }

                if (changed)
                {
                    using (var memory = new MemoryStream())
                    {
                        document.Save(memory);
                        entries[name] = memory.ToArray();
                    }
                }
            }
            return applied;
        }

        // ── create_artifact：format + content（text/markdown/json/csv + docx/xlsx/pptx）──

        private static async Task<string> CreateArtifactAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken)
        {
            string format = Value(args, "format");
            string content = Value(args, "content");
            string fileName = null;
            if (format.Length == 0)
                format = "text";
            string extension;
            switch (format)
            {
                case "text": extension = ".txt"; break;
                case "markdown": extension = ".md"; break;
                case "json": extension = ".json"; break;
                case "csv": extension = ".csv"; break;
                case "docx": extension = ".docx"; break;
                case "xlsx": extension = ".xlsx"; break;
                case "pptx": extension = ".pptx"; break;
                default:
                    return Json(new { success = false, error = "INVALID_ARGS", message = "format 仅支持 text/markdown/json/csv/docx/xlsx/pptx" });
            }

            if (format == "json")
            {
                try
                {
                    JToken.Parse(content ?? string.Empty);
                }
                catch (JsonException)
                {
                    return Json(new { success = false, error = "INVALID_JSON", message = "content 不是有效的 JSON" });
                }
            }

            try
            {
                fileName = Value(args, "file_name");
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    // 未指定文件名时自动命名（向后兼容）
                    fileName = "artifact_" + DateTime.Now.ToString("yyyyMMddHHmmss") + extension;
                }
                else
                {
                    // 未带扩展名则按 format 补齐；路径经安全校验（可含子目录）
                    if (GetExtension(fileName).Length == 0)
                        fileName += extension;
                }

                // Office 文档：复用 DocumentWriter（Markdown 风格 → docx / Tab 分隔 → xlsx / --- 分页 → pptx）
                if (format == "docx" || format == "xlsx" || format == "pptx")
                {
                    string writeResult = null;
                    try
                    {
                        var destination = await ResolveOrCreateFolderAsync(workingFolder, fileName);
                        writeResult = await DocumentWriter.WriteAsync(workingFolder, destination.Item2, content ?? string.Empty, destination.Item1);
                    }
                    catch (Exception dwEx)
                    {
                        writeResult = "错误：" + dwEx.Message;
                    }
                    if (writeResult == null || !writeResult.StartsWith("错误", StringComparison.Ordinal))
                        return Json(new { success = true, file_id = fileName, output = fileName });

                    if (SafeWorkspaceService.CanExecute(workingFolder, "create_artifact", args))
                        return Json(new { success = false, error = "WORKSPACE_WRITE_FAILED" });

                    // 工作目录不可写（位于受保护位置）→ 先生成到 UWP 可写临时目录，再提权复制到目标（弹 UAC）
                    try
                    {
                        StorageFolder tempFolder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("ArtifactTemp", CreationCollisionOption.OpenIfExists);
                        string tempResult = await DocumentWriter.WriteAsync(tempFolder, fileName, content ?? string.Empty);
                        if (tempResult != null && tempResult.StartsWith("错误", StringComparison.Ordinal))
                            return Json(new { success = false, error = "WRITE_FAILED", message = tempResult });

                        StorageFile tempFile = await tempFolder.GetFileAsync(fileName);
                        string targetAbsolutePath = ResolveTargetAbsolutePath(workingFolder, fileName, out _);
                        if (targetAbsolutePath == null || !CommandBridgeService.IsSupported)
                            return Json(new { success = false, error = "WRITE_FAILED", message = "写入失败：路径无效或当前环境不支持提权写入。" });

                        string elevatedError = await CommandBridgeService.CopyFileElevatedAsync(tempFile.Path, targetAbsolutePath, cancellationToken);
                        if (elevatedError == null)
                            return Json(new { success = true, file_id = fileName, output = fileName, elevated = true });
                        return Json(new { success = false, error = "WRITE_FAILED", message = elevatedError + "（如需在受保护位置写入，请在系统授权窗口点击\"是\"后重试）" });
                    }
                    catch (Exception tempEx)
                    {
                        System.Diagnostics.Debug.WriteLine("[OfficialTools] create_artifact 提权降级异常: " + tempEx);
                        return Json(new { success = false, error = "WRITE_FAILED", message = tempEx.Message });
                    }
                    finally
                    {
                        try
                        {
                            StorageFolder tempFolder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("ArtifactTemp");
                            StorageFile stale = await tempFolder.GetFileAsync(fileName);
                            await stale.DeleteAsync(StorageDeleteOption.PermanentDelete);
                        }
                        catch
                        {
                        }
                    }
                }

                StorageFile file = await ResolveOrCreateFileAsync(workingFolder, fileName);
                await FileIO.WriteTextAsync(file, content ?? string.Empty);
                var properties = await file.GetBasicPropertiesAsync();
                return Json(new { success = true, file_id = fileName, size = (long)properties.Size, output = fileName });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[OfficialTools] create_artifact 执行异常: " + ex);
                if (SafeWorkspaceService.CanExecute(workingFolder, "create_artifact", args))
                    return Json(new { success = false, error = "WORKSPACE_WRITE_FAILED" });
                // 文本类 artifact 写入失败（受保护位置/工作目录在 C:\ 等）→ 自动降级为管理员权限写入
                if (format == "text" || format == "markdown" || format == "json" || format == "csv")
                {
                    string targetAbsolutePath = ResolveTargetAbsolutePath(workingFolder, fileName, out _);
                    if (targetAbsolutePath != null && CommandBridgeService.IsSupported)
                    {
                        string elevatedError = await CommandBridgeService.WriteTextElevatedAsync(targetAbsolutePath, content ?? string.Empty, cancellationToken);
                        if (elevatedError == null)
                            return Json(new { success = true, file_id = fileName, output = fileName, elevated = true });
                        return Json(new { success = false, error = "WRITE_FAILED", message = elevatedError + "（如需在受保护位置写入，请在系统授权窗口点击\"是\"后重试）" });
                    }
                }
                string guidance = format == "docx" || format == "xlsx" || format == "pptx"
                    ? "（如需在受保护位置生成 Office 文档，请改用 write_file 或 create_artifact 的 text/markdown 格式，或使用 run_command 工具执行 PowerShell 命令并设置 elevated: true）"
                    : "（如需在工作目录外写入，请使用 run_command 工具执行 PowerShell 命令并设置 elevated: true）";
                return Json(new { success = false, error = "WRITE_FAILED", message = ex.Message + guidance });
            }
        }

        /// <summary>
        /// 解析写入目标绝对路径。工作目录内的合法相对路径 → insideWorkingFolder=true（此时也返回
        /// 拼接后的绝对路径，供 UWP 写入失败时降级提权）；否则（绝对路径/盘符/穿越）→ 返回规范化绝对路径。
        /// </summary>
        private static string ResolveTargetAbsolutePath(StorageFolder workingFolder, string fileId, out bool insideWorkingFolder)
        {
            insideWorkingFolder = false;
            try
            {
                if (LocalComputerService.SafeRelativeSegments(fileId) != null)
                {
                    insideWorkingFolder = true;
                    if (workingFolder != null)
                        return Path.GetFullPath(Path.Combine(workingFolder.Path, fileId));
                    return Path.GetFullPath(Path.Combine(Path.GetTempPath(), fileId));
                }
            }
            catch
            {
            }

            try
            {
                string full;
                if (fileId.Contains(":") || fileId.StartsWith("\\", StringComparison.Ordinal))
                    full = Path.GetFullPath(fileId);
                else if (workingFolder != null)
                    full = Path.GetFullPath(Path.Combine(workingFolder.Path, fileId));
                else
                    full = Path.GetFullPath(Path.Combine(Path.GetTempPath(), fileId));
                return full;
            }
            catch
            {
                return null;
            }
        }

        // ── sandbox_exec：PowerShell 脚本（UWP 端，区别于网页版 POSIX shell）────

        private static async Task<string> SandboxExecAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken, bool localDelivery)
        {
            string script = Value(args, "script");
            string outputPath = Value(args, "output_path");
            if (string.IsNullOrWhiteSpace(script))
                return Json(new { success = false, error = "INVALID_ARGS", message = "script 不能为空" });

            // file_ids：校验存在性（宽松提示，不阻断执行）
            var missing = new List<string>();
            if (args?["file_ids"] is JArray fileIds)
            {
                foreach (JToken token in fileIds)
                {
                    string fileId = token?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(fileId) && await ResolveFileAsync(workingFolder, fileId) == null)
                        missing.Add(fileId);
                }
            }

            if (!CommandBridgeService.IsSupported)
                return Json(new { success = false, error = "EXEC_FAILED", message = "当前环境（移动端）不支持执行脚本" });

            int timeoutSeconds = 180;
            string timeoutText = Value(args, "timeout_seconds");
            if (!string.IsNullOrWhiteSpace(timeoutText) && int.TryParse(timeoutText, out int parsedTimeout))
                timeoutSeconds = parsedTimeout;
            int timeoutMs = Math.Max(1000, Math.Min(timeoutSeconds * 1000, 600000));

            bool elevated = false;
            JToken elevatedToken = args?["elevated"];
            if (elevatedToken != null)
            {
                if (elevatedToken.Type == JTokenType.Boolean)
                    elevated = elevatedToken.Value<bool>();
                else
                    bool.TryParse(elevatedToken.Value<string>(), out elevated);
            }

            try
            {
                if (localDelivery && !elevated)
                {
                    string opened = await ArtifactDelivery.TryOpenAsync(script, workingFolder, cancellationToken);
                    if (opened != null) return opened;
                }
                // PowerShell -EncodedCommand（UTF-16LE base64）：避免命令行引号转义问题
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                string command = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;

                var result = await CommandBridgeService.Instance.RunCommandAsync(command, workingFolder.Path, timeoutMs, cancellationToken, elevated);
                if (!result.Success)
                {
                    string message = result.Error ?? "脚本执行失败";
                    if (result.ElevationRequired)
                        message += "（需要管理员权限，请在系统授权窗口点击\"是\"后重试）";
                    return Json(new { success = false, error = "EXEC_FAILED", message });
                }

                var payload = new JObject
                {
                    ["success"] = result.ExitCode == 0,
                    ["exit_code"] = result.ExitCode,
                    ["stdout"] = result.Stdout ?? string.Empty,
                    ["stderr"] = result.Stderr ?? string.Empty,
                    ["output"] = (result.Stdout + (string.IsNullOrWhiteSpace(result.Stderr) ? string.Empty : "\n[stderr]\n" + result.Stderr)).Trim()
                };
                if (missing.Count > 0)
                    payload["warnings"] = new JArray(missing.Select(id => "file_id 不存在：" + id));

                // output_path：执行后读取结果文件内容
                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    StorageFile outputFile = await ResolveFileAsync(workingFolder, outputPath);
                    if (outputFile != null)
                    {
                        try
                        {
                            payload["content"] = await ReadContentAsync(outputFile);
                        }
                        catch
                        {
                            payload["content"] = null;
                        }
                    }
                }

                return payload.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "EXEC_FAILED", message = ex.Message });
            }
        }

        // ── insert_image：向 Word / PPT 文档插入图片（原生 zip+XML，勿用 PowerShell 绕道）──

        private static async Task<byte[]> ReadStorageBytesAsync(StorageFile file)
        {
            using (Stream stream = await file.OpenStreamForReadAsync())
            using (var memory = new MemoryStream())
            {
                await stream.CopyToAsync(memory);
                return memory.ToArray();
            }
        }

        private static async Task<byte[]> ReadOfficeBytesAsync(StorageFile file, StorageFolder workingFolder, string fileId, System.Threading.CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await ReadStorageBytesAsync(file); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070005))
            {
                // FolderPicker metadata can succeed while the UWP broker rejects the actual bytes.
                if (!CommandBridgeService.IsSupported || SafeWorkspaceService.IsDefault(workingFolder)) throw;
                string source = SafeWorkspacePolicy.ResolveContainedPath(workingFolder.Path, fileId);
                StorageFile staged = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(Guid.NewGuid().ToString("N") + GetExtension(fileId));
                try
                {
                    string error = await CommandBridgeService.CopyFileAsync(source, staged.Path, cancellationToken);
                    if (error != null) throw new UnauthorizedAccessException(error);
                    cancellationToken.ThrowIfCancellationRequested();
                    return await ReadStorageBytesAsync(staged);
                }
                finally { try { await staged.DeleteAsync(); } catch { } }
            }
        }

        private static async Task SaveOfficeBytesAsync(StorageFile file, byte[] bytes, StorageFolder workingFolder, string fileId, System.Threading.CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using (Stream output = await file.OpenStreamForWriteAsync())
                {
                    output.SetLength(0);
                    await output.WriteAsync(bytes, 0, bytes.Length, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                }
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070005))
            {
                if (!CommandBridgeService.IsSupported || SafeWorkspaceService.IsDefault(workingFolder)) throw;
                string target = SafeWorkspacePolicy.ResolveContainedPath(workingFolder.Path, fileId);
                StorageFile staged = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(Guid.NewGuid().ToString("N") + GetExtension(fileId));
                try
                {
                    using (Stream output = await staged.OpenStreamForWriteAsync())
                        await output.WriteAsync(bytes, 0, bytes.Length, cancellationToken);
                    string error = await CommandBridgeService.CopyFileAsync(staged.Path, target, cancellationToken);
                    if (error != null) throw new UnauthorizedAccessException(error);
                }
                finally { try { await staged.DeleteAsync(); } catch { } }
            }
        }

        private static XDocument ReadXmlEntry(Dictionary<string, byte[]> entries, string name)
        {
            using (var stream = new MemoryStream(entries[name])) return XDocument.Load(stream);
        }

        private static void SaveXmlEntry(Dictionary<string, byte[]> entries, string name, XDocument document)
        {
            using (var stream = new MemoryStream())
            {
                document.Save(stream);
                entries[name] = stream.ToArray();
            }
        }

        private static void AddImageRelationship(Dictionary<string, byte[]> entries, string name, string id, string target, string extension, string mime)
        {
            XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
            var document = entries.ContainsKey(name) ? ReadXmlEntry(entries, name) : new XDocument(new XElement(rel + "Relationships"));
            document.Root.Add(new XElement(rel + "Relationship", new XAttribute("Id", id),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"), new XAttribute("Target", target)));
            SaveXmlEntry(entries, name, document);
            XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
            var types = ReadXmlEntry(entries, "[Content_Types].xml");
            if (!types.Root.Elements(ct + "Default").Any(e => string.Equals((string)e.Attribute("Extension"), extension, StringComparison.OrdinalIgnoreCase)))
            {
                types.Root.Add(new XElement(ct + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", mime)));
                SaveXmlEntry(entries, "[Content_Types].xml", types);
            }
        }

        private static int CountDocumentImages(byte[] bytes)
        {
            var entries = ReadZipEntries(bytes);
            if (!entries.ContainsKey("word/document.xml") || !entries.ContainsKey("word/_rels/document.xml.rels")) return 0;
            XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            var relationships = ReadXmlEntry(entries, "word/_rels/document.xml.rels");
            var images = relationships.Root.Elements().Where(e => ((string)e.Attribute("Type"))?.EndsWith("/image", StringComparison.Ordinal) == true)
                .Where(e => entries.TryGetValue("word/" + (string)e.Attribute("Target"), out byte[] image) && image.Length > 0)
                .Select(e => (string)e.Attribute("Id")).ToList();
            return ReadXmlEntry(entries, "word/document.xml").Descendants(a + "blip")
                .Count(e => images.Contains((string)e.Attribute(r + "embed")));
        }

        private static async Task<string> InsertImageAsync(JObject args, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken)
        {
            string fileId = Value(args, "file_id");
            string imageFile = Value(args, "image_file");
            string slideText = Value(args, "slide");
            if (string.IsNullOrWhiteSpace(fileId) || string.IsNullOrWhiteSpace(imageFile))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 与 image_file 不能为空" });

            StorageFile docx = await ResolveFileAsync(workingFolder, fileId);
            StorageFile image = await ResolveFileAsync(workingFolder, imageFile);
            if (docx == null || image == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "找不到文档或图片文件" });

            string imageExtension = GetExtension(imageFile);
            string mimeType;
            switch (imageExtension)
            {
                case ".png": mimeType = "image/png"; break;
                case ".jpg":
                case ".jpeg": mimeType = "image/jpeg"; break;
                case ".gif": mimeType = "image/gif"; break;
                case ".bmp": mimeType = "image/bmp"; break;
                default:
                    return Json(new { success = false, error = "UNSUPPORTED_FORMAT", message = "仅支持 png/jpg/jpeg/gif/bmp 图片" });
            }

            try
            {
                // 读取图片尺寸（UWP BitmapDecoder）
                uint pixelWidth;
                uint pixelHeight;
                byte[] imageBytes = await ReadOfficeBytesAsync(image, workingFolder, imageFile, cancellationToken);
                if (imageBytes.Length > MaximumFileSize)
                    return Json(new { success = false, error = "FILE_TOO_LARGE", message = "图片超过 10MB 限制" });
                using (IRandomAccessStream imageStream = new MemoryStream(imageBytes).AsRandomAccessStream())
                {
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(imageStream);
                    pixelWidth = decoder.PixelWidth;
                    pixelHeight = decoder.PixelHeight;
                }
                if (pixelWidth == 0 || pixelHeight == 0)
                    return Json(new { success = false, error = "INVALID_IMAGE", message = "无法读取图片尺寸" });

                string docExtension = GetExtension(fileId);
                if (docExtension != ".docx" && docExtension != ".pptx")
                    return Json(new { success = false, error = "UNSUPPORTED_FORMAT", message = "仅支持 docx / pptx 文档" });

                byte[] docxBytes = await ReadOfficeBytesAsync(docx, workingFolder, fileId, cancellationToken);

                if (docExtension == ".pptx")
                    return await InsertImageIntoPptxAsync(fileId, imageFile, slideText, mimeType, imageBytes, pixelWidth, pixelHeight, docxBytes, docx, workingFolder, cancellationToken);

                var entries = ReadZipEntries(docxBytes);
                if (!entries.ContainsKey("word/document.xml"))
                    return Json(new { success = false, error = "INVALID_DOCX", message = "不是有效的 Word 文档" });

                XDocument document;
                using (var memory = new MemoryStream(entries["word/document.xml"]))
                    document = XDocument.Load(memory);

                XElement root = document.Root;
                if (root == null)
                    return Json(new { success = false, error = "INVALID_DOCX", message = "Word 文档内容为空" });

                // 命名空间（wp/a/pic/r，r 可能已存在则跳过）
                AddXmlns(root, "wp", "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing");
                AddXmlns(root, "a", "http://schemas.openxmlformats.org/drawingml/2006/main");
                AddXmlns(root, "pic", "http://schemas.openxmlformats.org/drawingml/2006/picture");
                AddXmlns(root, "r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");

                // 分配 rId 与 docPr id
                int nextRid = 1;
                if (entries.TryGetValue("word/_rels/document.xml.rels", out byte[] relsBytes))
                {
                    string relsText = Encoding.UTF8.GetString(relsBytes);
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(relsText, "Id=\"rId(\\d+)\""))
                    {
                        if (int.TryParse(match.Groups[1].Value, out int existingRid) && existingRid >= nextRid)
                            nextRid = existingRid + 1;
                    }
                }
                string rid = "rId" + nextRid;
                int docPrId = 1;
                foreach (XElement existing in document.Descendants().Where(e => e.Name.LocalName == "docPr"))
                {
                    string idText = (string)existing.Attribute("id");
                    if (int.TryParse(idText, out int existingId) && existingId >= docPrId)
                        docPrId = existingId + 1;
                }

                // 尺寸：限宽 5.5 英寸、限高 7 英寸（EMU：1 英寸 = 914400）
                long widthEmu = (long)pixelWidth * 9525;
                long heightEmu = (long)pixelHeight * 9525;
                const long maxWidthEmu = 5029200;
                const long maxHeightEmu = 6400800;
                if (widthEmu > maxWidthEmu)
                {
                    heightEmu = heightEmu * maxWidthEmu / widthEmu;
                    widthEmu = maxWidthEmu;
                }
                if (heightEmu > maxHeightEmu)
                {
                    widthEmu = widthEmu * maxHeightEmu / heightEmu;
                    heightEmu = maxHeightEmu;
                }

                // 构造 drawing 段落
                XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
                XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
                XNamespace pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
                XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

                var drawing = new XElement(w + "drawing",
                    new XElement(wp + "inline",
                        new XAttribute("distT", "0"),
                        new XAttribute("distB", "0"),
                        new XAttribute("distL", "0"),
                        new XAttribute("distR", "0"),
                        new XElement(wp + "extent", new XAttribute("cx", widthEmu), new XAttribute("cy", heightEmu)),
                        new XElement(wp + "effectExtent", new XAttribute("l", "0"), new XAttribute("t", "0"), new XAttribute("r", "0"), new XAttribute("b", "0")),
                        new XElement(wp + "docPr", new XAttribute("id", docPrId), new XAttribute("name", "Picture " + docPrId)),
                        new XElement(wp + "cNvGraphicFramePr", new XElement(a + "graphicFrameLocks", new XAttribute("noChangeAspect", "1"))),
                        new XElement(a + "graphic",
                            new XElement(a + "graphicData",
                                new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture"),
                                new XElement(pic + "pic",
                                    new XElement(pic + "nvPicPr",
                                        new XElement(pic + "cNvPr", new XAttribute("id", docPrId), new XAttribute("name", "Picture " + docPrId)),
                                        new XElement(pic + "cNvPicPr")),
                                    new XElement(pic + "blipFill",
                                        new XElement(a + "blip", new XAttribute(r + "embed", rid)),
                                        new XElement(a + "stretch", new XElement(a + "fillRect"))),
                                    new XElement(pic + "spPr",
                                        new XElement(a + "xfrm",
                                            new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                                            new XElement(a + "ext", new XAttribute("cx", widthEmu), new XAttribute("cy", heightEmu))),
                                        new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))))))));

                var paragraph = new XElement(w + "p",
                    new XElement(w + "r", drawing));

                // 插入到 body 末尾（sectPr 之前）
                XElement body = root.Element(w + "body");
                if (body == null)
                    return Json(new { success = false, error = "INVALID_DOCX", message = "Word 文档缺少正文" });
                XElement sectPr = body.Elements().LastOrDefault(e => e.Name == w + "sectPr");
                if (sectPr != null)
                    sectPr.AddBeforeSelf(paragraph);
                else
                    body.Add(paragraph);

                using (var memory = new MemoryStream())
                {
                    document.Save(memory);
                    entries["word/document.xml"] = memory.ToArray();
                }

                // media 文件
                string mediaName = "image" + NextPartIndex(entries, "word/media/image") + "." + imageExtension.TrimStart('.');
                entries["word/media/" + mediaName] = imageBytes;

                AddImageRelationship(entries, "word/_rels/document.xml.rels", rid, "media/" + mediaName, imageExtension.TrimStart('.'), mimeType);

                byte[] resultBytes = RebuildZip(entries);
                await SaveOfficeBytesAsync(docx, resultBytes, workingFolder, fileId, cancellationToken);

                return Json(new { success = true, file_id = fileId, embedded_image_count = CountDocumentImages(resultBytes), output = "已向 " + fileId + " 插入图片 " + imageFile });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[OfficialTools] insert_image 执行异常: " + ex);
                return Json(new { success = false, error = "INSERT_FAILED", message = ex.Message });
            }
        }

        /// <summary>向 PPT 指定页（默认最后一页）插入图片：p:pic + 页 rels + media + content types。</summary>
        private static async Task<string> InsertImageIntoPptxAsync(string fileId, string imageFile, string slideText, string mimeType, byte[] imageBytes, uint pixelWidth, uint pixelHeight, byte[] pptxBytes, StorageFile pptxFile, StorageFolder workingFolder, System.Threading.CancellationToken cancellationToken)
        {
            try
            {
                var entries = ReadZipEntries(pptxBytes);

                var slideParts = entries.Keys
                    .Where(key => key.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                        && key.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                        && !key.Contains("_rels/"))
                    .OrderBy(part => SlideNumber(part))
                    .ToList();
                if (slideParts.Count == 0)
                    return Json(new { success = false, error = "INVALID_PPTX", message = "不是有效的 PPT 演示文稿" });

                int slideIndex;
                if (int.TryParse(slideText, out int slideNumber) && slideNumber >= 1)
                    slideIndex = slideNumber;
                else
                    slideIndex = slideParts.Count;
                if (slideIndex > slideParts.Count)
                    return Json(new { success = false, error = "INVALID_SLIDE", message = "页码超出范围：共 " + slideParts.Count + " 页" });

                string slidePart = slideParts[slideIndex - 1];

                XDocument document;
                using (var memory = new MemoryStream(entries[slidePart]))
                    document = XDocument.Load(memory);

                // 形状 id 递增
                int shapeId = 1;
                foreach (XElement existing in document.Descendants().Where(e => e.Name.LocalName == "cNvPr"))
                {
                    string idText = (string)existing.Attribute("id");
                    if (int.TryParse(idText, out int existingId) && existingId >= shapeId)
                        shapeId = existingId + 1;
                }

                // 关系 id 递增（基于该页 rels）
                string relsPart = "ppt/slides/_rels/" + Path.GetFileName(slidePart) + ".rels";
                int nextRid = 1;
                if (entries.TryGetValue(relsPart, out byte[] relsBytes))
                {
                    string relsText = Encoding.UTF8.GetString(relsBytes);
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(relsText, "Id=\"rId(\\d+)\""))
                    {
                        if (int.TryParse(match.Groups[1].Value, out int existingRid) && existingRid >= nextRid)
                            nextRid = existingRid + 1;
                    }
                }
                string rid = "rId" + nextRid;

                // media 文件名避免冲突
                string mediaExtension = GetExtension(imageFile) == ".jpeg" ? "jpeg" : GetExtension(imageFile).TrimStart('.');
                string mediaName = "image" + nextRid + "." + mediaExtension;
                int suffix = 1;
                while (entries.ContainsKey("ppt/media/" + mediaName))
                    mediaName = "image" + nextRid + "_" + (suffix++) + "." + mediaExtension;

                // 尺寸：页面 12192000 x 6858000，限宽 75%、限高 80%，底部居中
                long widthEmu = (long)pixelWidth * 9525;
                long heightEmu = (long)pixelHeight * 9525;
                const long maxWidthEmu = 9144000;
                const long maxHeightEmu = 5486400;
                if (widthEmu > maxWidthEmu)
                {
                    heightEmu = heightEmu * maxWidthEmu / widthEmu;
                    widthEmu = maxWidthEmu;
                }
                if (heightEmu > maxHeightEmu)
                {
                    widthEmu = widthEmu * maxHeightEmu / heightEmu;
                    heightEmu = maxHeightEmu;
                }
                long offX = (12192000 - widthEmu) / 2;
                long offY = 6858000 - heightEmu - 400000;

                XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main";
                XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
                XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

                var pic = new XElement(p + "pic",
                    new XElement(p + "nvPicPr",
                        new XElement(p + "cNvPr", new XAttribute("id", shapeId), new XAttribute("name", "Picture " + shapeId)),
                        new XElement(p + "cNvPicPr", new XElement(a + "picLocks", new XAttribute("noChangeAspect", "1"))),
                        new XElement(p + "nvPr")),
                    new XElement(p + "blipFill",
                        new XElement(a + "blip", new XAttribute(r + "embed", rid)),
                        new XElement(a + "stretch", new XElement(a + "fillRect"))),
                    new XElement(p + "spPr",
                        new XElement(a + "xfrm",
                            new XElement(a + "off", new XAttribute("x", offX), new XAttribute("y", offY)),
                            new XElement(a + "ext", new XAttribute("cx", widthEmu), new XAttribute("cy", heightEmu))),
                        new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));

                XElement spTree = document.Root?.Element(p + "cSld")?.Element(p + "spTree");
                if (spTree == null)
                    return Json(new { success = false, error = "INVALID_PPTX", message = "幻灯片缺少图形树" });
                spTree.Add(pic);

                using (var memory = new MemoryStream())
                {
                    document.Save(memory);
                    entries[slidePart] = memory.ToArray();
                }

                entries["ppt/media/" + mediaName] = imageBytes;

                AddImageRelationship(entries, relsPart, rid, "../media/" + mediaName, mediaExtension, mimeType);

                byte[] resultBytes = RebuildZip(entries);
                await SaveOfficeBytesAsync(pptxFile, resultBytes, workingFolder, fileId, cancellationToken);

                return Json(new { success = true, file_id = fileId, slide = slideIndex, output = "已向 " + fileId + " 第 " + slideIndex + " 页插入图片 " + imageFile });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[OfficialTools] insert_image(pptx) 执行异常: " + ex);
                return Json(new { success = false, error = "INSERT_FAILED", message = ex.Message });
            }
        }

        private static int SlideNumber(string part)
        {
            string fileName = Path.GetFileName(part);
            string number = fileName.Replace("slide", "").Replace(".xml", "");
            return int.TryParse(number, out int value) ? value : 0;
        }

        private static void AddXmlns(XElement root, string prefix, string namespaceUri)
        {
            if (root.Attribute(XNamespace.Xmlns + prefix) == null)
                root.Add(new XAttribute(XNamespace.Xmlns + prefix, namespaceUri));
        }

        // ── update_sheet：定向更新 Excel —— 写值/公式到指定单元格 + 附加图表 ──

        private static async Task<string> UpdateSheetAsync(JObject args, StorageFolder workingFolder)
        {
            string fileId = Value(args, "file_id");
            if (string.IsNullOrWhiteSpace(fileId))
                return Json(new { success = false, error = "INVALID_ARGS", message = "file_id 不能为空" });
            if (!(args?["cells"] is JObject cells) || cells.Count == 0)
                return Json(new { success = false, error = "INVALID_ARGS", message = "cells 不能为空（至少一个单元格，如 {\"B11\":\"=SUM(B2:B10)\"}）" });

            StorageFile file = await ResolveFileAsync(workingFolder, fileId);
            if (file == null)
                return Json(new { success = false, error = "NOT_FOUND", message = "工作目录中找不到文件：" + fileId });
            if (GetExtension(file.Name) != ".xlsx")
                return Json(new { success = false, error = "UNSUPPORTED_FORMAT", message = "update_sheet 仅支持 xlsx" });

            try
            {
                var sizeProperties = await file.GetBasicPropertiesAsync();
                if (sizeProperties.Size > MaximumFileSize)
                    return Json(new { success = false, error = "FILE_TOO_LARGE", message = "文件超过 10MB 限制" });

                byte[] bytes;
                using (Stream stream = await file.OpenStreamForReadAsync())
                using (var memory = new MemoryStream())
                {
                    await stream.CopyToAsync(memory);
                    bytes = memory.ToArray();
                }

                var entries = ReadZipEntries(bytes);
                string sheetParam = Value(args, "sheet");
                Tuple<string, string> worksheet = ResolveWorksheet(entries, sheetParam);
                if (worksheet == null)
                {
                    string available = ListSheetNames(entries);
                    return Json(new { success = false, error = "SHEET_NOT_FOUND", message = "找不到工作表：" + (sheetParam.Length == 0 ? "（默认第一个）" : sheetParam) + (string.IsNullOrWhiteSpace(available) ? "" : "。可用工作表：" + available) });
                }

                string sheetPart = worksheet.Item1;
                string sheetName = worksheet.Item2;

                XDocument document;
                using (var memory = new MemoryStream(entries[sheetPart]))
                    document = XDocument.Load(memory);
                XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

                int cellsWritten = 0;
                foreach (JProperty pair in cells.Properties().OrderBy(p => CellRow(p.Name)).ThenBy(p => ColumnIndex(p.Name)))
                {
                    string reference = pair.Name.Trim().ToUpperInvariant();
                    string value = pair.Value?.Value<string>() ?? string.Empty;
                    if (WriteCell(document, x, reference, value))
                        cellsWritten++;
                }

                // 图表（可选）：bar / line / pie，anchored 到指定单元格
                int chartsAdded = 0;
                if (args?["charts"] is JArray charts && charts.Count > 0)
                {
                    bool hasDrawing = document.Root?.Elements().Any(e => e.Name == x + "drawing") == true;
                    if (hasDrawing)
                        return Json(new { success = false, error = "CHART_CONFLICT", message = "该工作表已有图形对象，无法再追加图表" });

                    int drawingIndex = NextPartIndex(entries, "xl/drawings/drawing");
                    string drawingPart = "xl/drawings/drawing" + drawingIndex + ".xml";
                    string sheetRelsPart = "xl/worksheets/_rels/" + Path.GetFileName(sheetPart) + ".rels";
                    string drawingRelsPart = "xl/drawings/_rels/drawing" + drawingIndex + ".xml.rels";

                    string sheetRef = QuoteSheetName(sheetName);
                    int nextChart = NextPartIndex(entries, "xl/charts/chart");
                    var chartParts = new List<string>();
                    var anchors = new StringBuilder();
                    int shapeId = 2;
                    int chartSlot = 0;

                    // 收集工作表已有非空单元格（避让数据区，绝不允许图表覆盖数据）
                    var usedCells = new List<Tuple<int, int>>();
                    XElement sheetDataEl = document.Root?.Element(x + "sheetData");
                    if (sheetDataEl != null)
                    {
                        foreach (XElement rowEl in sheetDataEl.Elements(x + "row"))
                        {
                            foreach (XElement cellEl in rowEl.Elements(x + "c"))
                            {
                                Tuple<int, int> cellRef = ParseCellRef((string)cellEl.Attribute("r") ?? string.Empty);
                                if (cellRef.Item1 >= 0 && cellRef.Item2 >= 0)
                                    usedCells.Add(cellRef);
                            }
                        }
                    }
                    int dataMaxRow = usedCells.Count == 0 ? 0 : usedCells.Max(c => c.Item2);
                    var placedRects = new List<Tuple<int, int, int, int>>();

                    foreach (JToken token in charts)
                    {
                        if (!(token is JObject chartArgs))
                            continue;
                        string type = (chartArgs.Value<string>("type") ?? "bar").ToLowerInvariant();
                        string range = chartArgs.Value<string>("range") ?? string.Empty;
                        string title = chartArgs.Value<string>("title") ?? string.Empty;
                        string position = chartArgs.Value<string>("position");
                        if (type != "bar" && type != "line" && type != "pie")
                            type = "bar";
                        if (range.Length == 0 || !ParseRange(range, out int colStart, out int rowStart, out int colEnd, out int rowEnd))
                            return Json(new { success = false, error = "INVALID_ARGS", message = "图表 range 格式无效：" + range });
                        if (rowEnd < rowStart) { int temp = rowEnd; rowEnd = rowStart; rowStart = temp; }
                        if (colEnd < colStart) { int temp = colEnd; colEnd = colStart; colStart = temp; }

                        string valRange = "$" + GetColumnName(colStart - 1) + "$" + rowStart + ":$" + GetColumnName(colEnd - 1) + "$" + rowEnd;
                        string catRange = colStart > 1
                            ? "$" + GetColumnName(colStart - 2) + "$" + rowStart + ":$" + GetColumnName(colEnd - 2) + "$" + rowEnd
                            : null;

                        // 轴标题与系列名：取 range 上方表头（类别列名 / 数值列名含单位），
                        // range 首行若在表头行则取该行
                        string catTitle = null;
                        string valTitle = null;
                        string seriesName = null;
                        string valHeaderRef = null;
                        if (type != "pie")
                        {
                            if (colStart > 1)
                                catTitle = GetHeaderText(document, x, colStart - 2, rowStart);
                            valTitle = GetHeaderText(document, x, colStart - 1, rowStart);
                            if (!string.IsNullOrWhiteSpace(valTitle))
                            {
                                valHeaderRef = "$" + GetColumnName(colStart - 1) + "$" + GetHeaderRow(document, x, colStart - 1, rowStart);
                                seriesName = StripUnitSuffix(valTitle);
                                if (string.IsNullOrWhiteSpace(seriesName))
                                    seriesName = title;
                            }
                        }

                        // 尺寸随数据点数量自适应
                        int pointCount = rowEnd - rowStart + 1;
                        int widthCols = Math.Min(9, Math.Max(5, 5 + pointCount / 8));
                        int heightRows = Math.Min(16, Math.Max(9, 9 + pointCount / 4));

                        // 锚定：显式 position 优先；否则默认放数据区下方空白处。
                        // 无论哪种情况，都与已有数据/已放图表避让（绝不允许覆盖数据单元格）。
                        int anchorCol, anchorRow;
                        if (!string.IsNullOrWhiteSpace(position))
                        {
                            Tuple<int, int> pos = ParseCellRef(position);
                            anchorCol = Math.Max(pos.Item1, 0);
                            anchorRow = Math.Max(pos.Item2, 0);
                        }
                        else
                        {
                            anchorCol = 0;
                            anchorRow = dataMaxRow + 2;
                        }
                        for (int attempt = 0; attempt < 80 && OverlapsData(usedCells, placedRects, anchorCol, anchorRow, widthCols, heightRows); attempt++)
                        {
                            anchorCol += widthCols;
                            if (anchorCol > 32)
                            {
                                anchorCol = 0;
                                anchorRow += heightRows;
                            }
                        }
                        placedRects.Add(Tuple.Create(anchorCol, anchorRow, widthCols, heightRows));

                        // 数值区域：文本形式的数字单元格就地转为数值单元格（图表 numRef 才能读到数据）
                        NormalizeNumericCells(document, x, colStart - 1, rowStart, rowEnd);

                        // 缓存图表数据（读取单元格实际值）：即使单元格是文本形式保存的数字，
                        // 图表也能从缓存正常显示；数值单元格则与缓存一致
                        var valCache = new List<string>();
                        var catCache = new List<string>();
                        for (int rowIndex = rowStart; rowIndex <= rowEnd; rowIndex++)
                        {
                            if (colStart > 1)
                                catCache.Add(GetCellText(document, x, colStart - 2, rowIndex - 1) ?? string.Empty);
                            valCache.Add(GetCellText(document, x, colStart - 1, rowIndex - 1) ?? string.Empty);
                        }

                        string chartPart = "xl/charts/chart" + nextChart + ".xml";
                        entries[chartPart] = Encoding.UTF8.GetBytes(BuildChartXml(type, sheetRef, valRange, catRange, title, catTitle, valTitle, seriesName, valHeaderRef, valCache, catCache));
                        chartParts.Add(chartPart);
                        anchors.Append(BuildChartAnchor(anchorCol, anchorRow, widthCols, heightRows, shapeId++, "rId" + (chartSlot + 1)));

                        nextChart++;
                        chartSlot++;
                    }

                    // worksheet rels：drawing
                    string sheetRelsXml;
                    if (entries.TryGetValue(sheetRelsPart, out byte[] sheetRelsBytes))
                        sheetRelsXml = Encoding.UTF8.GetString(sheetRelsBytes);
                    else
                        sheetRelsXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"></Relationships>";
                    if (sheetRelsXml.IndexOf("Target=\"../drawings/drawing" + drawingIndex + ".xml\"", StringComparison.Ordinal) < 0)
                    {
                        sheetRelsXml = sheetRelsXml.Replace("</Relationships>",
                            "<Relationship Id=\"rIdDrw\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing" + drawingIndex + ".xml\"/></Relationships>");
                        entries[sheetRelsPart] = Encoding.UTF8.GetBytes(sheetRelsXml);
                    }

                    // drawing rels：chart
                    var drawingRelsBuilder = new StringBuilder();
                    drawingRelsBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    drawingRelsBuilder.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                    for (int i = 0; i < chartParts.Count; i++)
                    {
                        string chartFileName = Path.GetFileName(chartParts[i]);
                        drawingRelsBuilder.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"../charts/" + chartFileName + "\"/>");
                    }
                    drawingRelsBuilder.Append("</Relationships>");
                    entries[drawingRelsPart] = Encoding.UTF8.GetBytes(drawingRelsBuilder.ToString());

                    entries[drawingPart] = Encoding.UTF8.GetBytes(
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
                        anchors +
                        "</xdr:wsDr>");

                    // worksheet 挂 drawing 元素（按 schema 顺序：必须排在 phoneticPr/pageMargins 等之后、
                    // legacyDrawing/extLst 等之前；Excel 生成的表有这些元素，直接加在 sheetData 后会损坏文件）
                    if (document.Root != null)
                        AddDrawingElement(document.Root, x, r, "rIdDrw");

                    // content types
                    if (entries.TryGetValue("[Content_Types].xml", out byte[] ctBytes))
                    {
                        string ctXml = Encoding.UTF8.GetString(ctBytes);
                        foreach (string chartPart in chartParts)
                        {
                            string overrideDecl = "<Override PartName=\"/" + chartPart + "\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/>";
                            if (ctXml.IndexOf("PartName=\"/" + chartPart + "\"", StringComparison.OrdinalIgnoreCase) < 0)
                                ctXml = ctXml.Replace("</Types>", overrideDecl + "</Types>");
                        }
                        string drawingOverride = "<Override PartName=\"/" + drawingPart + "\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>";
                        if (ctXml.IndexOf("PartName=\"/" + drawingPart + "\"", StringComparison.OrdinalIgnoreCase) < 0)
                            ctXml = ctXml.Replace("</Types>", drawingOverride + "</Types>");
                        entries["[Content_Types].xml"] = Encoding.UTF8.GetBytes(ctXml);
                    }

                    chartsAdded = chartParts.Count;
                }

                using (var memory = new MemoryStream())
                {
                    document.Save(memory);
                    entries[sheetPart] = memory.ToArray();
                }

                byte[] resultBytes = RebuildZip(entries);
                using (Stream outputStream = await file.OpenStreamForWriteAsync())
                {
                    outputStream.SetLength(0);
                    await outputStream.WriteAsync(resultBytes, 0, resultBytes.Length);
                    await outputStream.FlushAsync();
                }

                string output = "已更新工作表 " + sheetName + "：" + cellsWritten + " 个单元格" + (chartsAdded > 0 ? "，" + chartsAdded + " 个图表" : string.Empty);
                return Json(new { success = true, file_id = fileId, sheet = sheetName, cells_written = cellsWritten, charts_added = chartsAdded, output });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[OfficialTools] update_sheet 执行异常: " + ex);
                return Json(new { success = false, error = "UPDATE_FAILED", message = ex.Message });
            }
        }

        /// <summary>写一个单元格（覆盖已有）：= 开头为公式，数字写数值，其余写文本。</summary>
        private static bool WriteCell(XDocument document, XNamespace x, string reference, string value)
        {
            int rowNumber = CellRow(reference);
            int column = ColumnIndex(reference);
            if (rowNumber < 1 || column < 0)
                return false;
            XElement sheetData = document.Root?.Element(x + "sheetData");
            if (sheetData == null)
                return false;

            XElement rowElement = sheetData.Elements(x + "row").FirstOrDefault(el => (int?)el.Attribute("r") == rowNumber);
            if (rowElement == null)
            {
                rowElement = new XElement(x + "row", new XAttribute("r", rowNumber));
                XElement beforeRow = sheetData.Elements(x + "row").FirstOrDefault(el => (int?)el.Attribute("r") > rowNumber);
                if (beforeRow == null)
                    sheetData.Add(rowElement);
                else
                    beforeRow.AddBeforeSelf(rowElement);
            }

            XElement cellElement = rowElement.Elements(x + "c").FirstOrDefault(el => string.Equals((string)el.Attribute("r"), reference, StringComparison.OrdinalIgnoreCase));
            if (cellElement == null)
            {
                cellElement = new XElement(x + "c", new XAttribute("r", reference));
                XElement beforeCell = rowElement.Elements(x + "c").FirstOrDefault(el => ColumnIndex((string)el.Attribute("r") ?? string.Empty) > column);
                if (beforeCell == null)
                    rowElement.Add(cellElement);
                else
                    beforeCell.AddBeforeSelf(cellElement);
            }

            cellElement.RemoveNodes();
            if (value.StartsWith("=", StringComparison.Ordinal) && !value.StartsWith("==", StringComparison.Ordinal))
            {
                cellElement.SetAttributeValue("t", "str");
                cellElement.Add(new XElement(x + "f", value.Substring(1)));
            }
            else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                cellElement.SetAttributeValue("t", null);
                cellElement.Add(new XElement(x + "v", number.ToString("R", CultureInfo.InvariantCulture)));
            }
            else
            {
                cellElement.SetAttributeValue("t", "inlineStr");
                cellElement.Add(new XElement(x + "is", new XElement(x + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
            }
            return true;
        }

        /// <summary>解析工作表：sheet 名（大小写不敏感）或 1-based 序号，默认第一个。返回 (部件路径, 表名)。</summary>
        private static Tuple<string, string> ResolveWorksheet(Dictionary<string, byte[]> entries, string sheetParam)
        {
            if (!entries.TryGetValue("xl/workbook.xml", out byte[] workbookBytes))
                return null;
            XDocument workbook;
            try
            {
                using (var memory = new MemoryStream(workbookBytes))
                    workbook = XDocument.Load(memory);
            }
            catch
            {
                return null;
            }
            XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            var sheets = workbook.Root?.Element(x + "sheets")?.Elements(x + "sheet").ToList();
            if (sheets == null || sheets.Count == 0)
                return null;
            XElement target = null;
            if (!string.IsNullOrWhiteSpace(sheetParam))
            {
                target = sheets.FirstOrDefault(s => string.Equals((string)s.Attribute("name"), sheetParam, StringComparison.OrdinalIgnoreCase));
                if (target == null && int.TryParse(sheetParam, out int index) && index >= 1 && index <= sheets.Count)
                    target = sheets[index - 1];
                if (target == null)
                    return null;
            }
            else
            {
                target = sheets[0];
            }

            string rid = (string)target.Attribute(r + "id");
            string sheetName = (string)target.Attribute("name") ?? "Sheet1";

            string targetPath = null;
            if (entries.TryGetValue("xl/_rels/workbook.xml.rels", out byte[] relsBytes))
            {
                try
                {
                    XDocument rels;
                    using (var memory = new MemoryStream(relsBytes))
                        rels = XDocument.Load(memory);
                    XNamespace relNs = "http://schemas.openxmlformats.org/package/2006/relationships";
                    XElement rel = rels.Root?.Elements(relNs + "Relationship").FirstOrDefault(e => (string)e.Attribute("Id") == rid);
                    targetPath = (string)rel?.Attribute("Target");
                }
                catch
                {
                    return null;
                }
            }
            if (string.IsNullOrWhiteSpace(targetPath))
                return null;
            targetPath = targetPath.Replace('\\', '/').TrimStart('/');
            if (!targetPath.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                targetPath = "xl/" + targetPath;
            if (!entries.ContainsKey(targetPath))
                return null;
            return Tuple.Create(targetPath, sheetName);
        }

        private static string ListSheetNames(Dictionary<string, byte[]> entries)
        {
            if (!entries.TryGetValue("xl/workbook.xml", out byte[] workbookBytes))
                return string.Empty;
            try
            {
                using (var memory = new MemoryStream(workbookBytes))
                {
                    XDocument workbook = XDocument.Load(memory);
                    XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var names = workbook.Root?.Element(x + "sheets")?.Elements(x + "sheet")
                        .Select(s => (string)s.Attribute("name"))
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .ToList();
                    return names == null ? string.Empty : string.Join("、", names);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string BuildChartXml(string type, string sheetRef, string valRange, string catRange, string title, string catTitle, string valTitle, string seriesName, string valHeaderRef, List<string> valCache, List<string> catCache)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            builder.Append("<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            builder.Append("<c:chart><c:autoTitleDeleted val=\"0\"/>");
            if (!string.IsNullOrWhiteSpace(title))
            {
                builder.Append("<c:title><c:tx><c:rich><a:bodyPr rot=\"0\" spcFirstLastPara=\"1\"/><a:lstStyle/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"zh-CN\"/><a:t>" + EscapeXml(title) + "</a:t></a:r></a:p></c:rich></c:tx><c:layout/><c:overlay val=\"0\"/></c:title>");
            }
            builder.Append("<c:plotArea><c:layout/>");

            string ser = "<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/>";
            if (!string.IsNullOrWhiteSpace(seriesName) && !string.IsNullOrWhiteSpace(valHeaderRef))
                ser += "<c:tx><c:strRef><c:f>" + sheetRef + "!" + valHeaderRef + "</c:f><c:strCache><c:ptCount val=\"1\"/><c:pt idx=\"0\"><c:v>" + EscapeXml(seriesName) + "</c:v></c:pt></c:strCache></c:strRef></c:tx>";
            if (catRange != null)
                ser += "<c:cat><c:strRef><c:f>" + sheetRef + "!" + catRange + "</c:f><c:strCache>" + (catCache == null ? "<c:ptCount val=\"0\"/>" : BuildStrCache(catCache)) + "</c:strCache></c:strRef></c:cat>";
            ser += "<c:val><c:numRef><c:f>" + sheetRef + "!" + valRange + "</c:f><c:numCache>" + (valCache == null ? "<c:ptCount val=\"0\"/>" : BuildNumCache(valCache)) + "</c:numCache></c:numRef></c:val>";
            ser += "</c:ser>";

            if (type == "pie")
            {
                builder.Append("<c:pieChart><c:varyColors val=\"1\"/>" + ser + "</c:pieChart>");
            }
            else if (type == "line")
            {
                builder.Append("<c:lineChart><c:grouping val=\"standard\"/><c:varyColors val=\"0\"/>" + ser + "<c:marker val=\"1\"/><c:smooth val=\"0\"/><c:axId val=\"111111111\"/><c:axId val=\"222222222\"/></c:lineChart>");
                builder.Append("<c:catAx><c:axId val=\"111111111\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/>");
                if (!string.IsNullOrWhiteSpace(catTitle))
                    builder.Append(AxisTitleXml(catTitle));
                builder.Append("<c:crossAx val=\"222222222\"/></c:catAx>");
                builder.Append("<c:valAx><c:axId val=\"222222222\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/>");
                if (!string.IsNullOrWhiteSpace(valTitle))
                    builder.Append(AxisTitleXml(valTitle));
                builder.Append("<c:crossAx val=\"111111111\"/></c:valAx>");
            }
            else
            {
                builder.Append("<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>" + ser + "<c:axId val=\"111111111\"/><c:axId val=\"222222222\"/></c:barChart>");
                builder.Append("<c:catAx><c:axId val=\"111111111\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/>");
                if (!string.IsNullOrWhiteSpace(catTitle))
                    builder.Append(AxisTitleXml(catTitle));
                builder.Append("<c:crossAx val=\"222222222\"/></c:catAx>");
                builder.Append("<c:valAx><c:axId val=\"222222222\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/>");
                if (!string.IsNullOrWhiteSpace(valTitle))
                    builder.Append(AxisTitleXml(valTitle));
                builder.Append("<c:crossAx val=\"111111111\"/></c:valAx>");
            }

            builder.Append("</c:plotArea>");
            builder.Append("<c:legend><c:legendPos val=\"b\"/><c:overlay val=\"0\"/></c:legend>");
            builder.Append("<c:plotVisOnly val=\"1\"/><c:dispBlanksAs val=\"gap\"/></c:chart></c:chartSpace>");
            return builder.ToString();
        }

        private static string AxisTitleXml(string text)
        {
            return "<c:title><c:tx><c:rich><a:bodyPr rot=\"0\" spcFirstLastPara=\"1\"/><a:lstStyle/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"zh-CN\"/><a:t>" + EscapeXml(text) + "</a:t></a:r></a:p></c:rich></c:tx><c:layout/><c:overlay val=\"0\"/></c:title>";
        }

        /// <summary>数值缓存：只收可解析为数字的值，保证图表有数据可画（兼容文本形式保存的数字单元格）。</summary>
        private static string BuildNumCache(List<string> values)
        {
            var builder = new StringBuilder();
            int count = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                {
                    builder.Append("<c:pt idx=\"" + i + "\"><c:v>" + parsed.ToString("R", CultureInfo.InvariantCulture) + "</c:v></c:pt>");
                    count++;
                }
            }
            return "<c:ptCount val=\"" + count + "\"/>" + builder;
        }

        private static string BuildStrCache(List<string> values)
        {
            var builder = new StringBuilder();
            int count = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (!string.IsNullOrEmpty(values[i]))
                {
                    builder.Append("<c:pt idx=\"" + i + "\"><c:v>" + EscapeXml(values[i]) + "</c:v></c:pt>");
                    count++;
                }
            }
            return "<c:ptCount val=\"" + count + "\"/>" + builder;
        }

        private static string BuildChartAnchor(int col, int row, int width, int height, int shapeId, string rid)
        {
            return "<xdr:twoCellAnchor editAs=\"oneCell\">" +
                "<xdr:from><xdr:col>" + col + "</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>" + row + "</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>" +
                "<xdr:to><xdr:col>" + (col + width) + "</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>" + (row + height) + "</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>" +
                "<xdr:graphicFrame macro=\"\">" +
                "<xdr:nvGraphicFramePr><xdr:cNvPr id=\"" + shapeId + "\" name=\"Chart " + shapeId + "\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>" +
                "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">" +
                "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:id=\"" + rid + "\"/>" +
                "</a:graphicData></a:graphic>" +
                "</xdr:graphicFrame>" +
                "<xdr:clientData/>" +
                "</xdr:twoCellAnchor>";
        }

        private static string GetCellText(XDocument document, XNamespace x, int col0, int row0)
        {
            XElement sheetData = document.Root?.Element(x + "sheetData");
            if (sheetData == null)
                return null;
            XElement rowEl = sheetData.Elements(x + "row").FirstOrDefault(el => ((int?)el.Attribute("r") ?? 0) - 1 == row0);
            if (rowEl == null)
                return null;
            string cellRef = GetColumnName(col0) + (row0 + 1);
            XElement cellEl = rowEl.Elements(x + "c").FirstOrDefault(el => string.Equals((string)el.Attribute("r"), cellRef, StringComparison.OrdinalIgnoreCase));
            if (cellEl == null)
                return null;
            XElement text = cellEl.Element(x + "t");
            if (text != null)
                return text.Value;
            XElement isEl = cellEl.Element(x + "is");
            XElement inlineText = isEl?.Element(x + "t");
            if (inlineText != null)
                return inlineText.Value;
            return cellEl.Element(x + "v")?.Value;
        }

        private static readonly string[] DrawingSuccessorElements = { "legacyDrawing", "legacyDrawingHF", "picture", "oleObjects", "controls", "webPublishItems", "tableParts", "extLst" };

        /// <summary>按 worksheet schema 顺序插入 drawing 元素（drawing 前：phoneticPr/pageMargins/pageSetup 等；后：legacyDrawing/extLst 等）。</summary>
        private static void AddDrawingElement(XElement worksheetRoot, XNamespace x, XNamespace r, string rid)
        {
            if (worksheetRoot.GetNamespaceOfPrefix("r") == null)
                worksheetRoot.Add(new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName));
            var drawing = new XElement(x + "drawing", new XAttribute(r + "id", rid));
            XElement before = worksheetRoot.Elements().FirstOrDefault(e => DrawingSuccessorElements.Contains(e.Name.LocalName));
            if (before == null)
                worksheetRoot.Add(drawing);
            else
                before.AddBeforeSelf(drawing);
        }

        /// <summary>把指定列/行范围内的「文本形式数字」单元格转为数值单元格（图表 numRef 才能读取数据）。</summary>
        private static void NormalizeNumericCells(XDocument document, XNamespace x, int col0, int rowStart1Based, int rowEnd1Based)
        {
            XElement sheetData = document.Root?.Element(x + "sheetData");
            if (sheetData == null)
                return;
            for (int rowIndex = rowStart1Based; rowIndex <= rowEnd1Based; rowIndex++)
            {
                XElement rowEl = sheetData.Elements(x + "row").FirstOrDefault(el => (int?)el.Attribute("r") == rowIndex);
                if (rowEl == null)
                    continue;
                string cellRef = GetColumnName(col0) + rowIndex;
                XElement cellEl = rowEl.Elements(x + "c").FirstOrDefault(el => string.Equals((string)el.Attribute("r"), cellRef, StringComparison.OrdinalIgnoreCase));
                if (cellEl == null)
                    continue;
                if (!string.Equals((string)cellEl.Attribute("t"), "inlineStr", StringComparison.OrdinalIgnoreCase))
                    continue;
                XElement isEl = cellEl.Element(x + "is");
                XElement inlineText = isEl?.Element(x + "t");
                if (inlineText == null)
                    continue;
                string value = inlineText.Value;
                if (value.Length > 1 && value[0] == '0' && char.IsDigit(value[1]))
                    continue;
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                    continue;
                cellEl.SetAttributeValue("t", null);
                isEl.Remove();
                cellEl.Add(new XElement(x + "v", number.ToString("R", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>取列表头：优先 range 上一行的同列单元格（典型：第 1 行表头、第 2 行起数据），否则取 range 首行。</summary>
        private static string GetHeaderText(XDocument document, XNamespace x, int col0, int rowStart1Based)        {
            string above = GetCellText(document, x, col0, rowStart1Based - 2);
            if (!string.IsNullOrWhiteSpace(above))
                return above;
            return GetCellText(document, x, col0, rowStart1Based - 1);
        }

        /// <summary>表头所在行（1-based）：与 GetHeaderText 一致，用于 strRef 指向表头单元格。</summary>
        private static int GetHeaderRow(XDocument document, XNamespace x, int col0, int rowStart1Based)
        {
            string above = GetCellText(document, x, col0, rowStart1Based - 2);
            return string.IsNullOrWhiteSpace(above) ? rowStart1Based : rowStart1Based - 1;
        }

        private static string StripUnitSuffix(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;
            foreach (char close in new[] { '）', ')' })
            {
                int closeIndex = text.LastIndexOf(close);
                if (closeIndex <= 0)
                    continue;
                int openIndex = close == '）' ? text.LastIndexOf('（') : text.LastIndexOf('(');
                if (openIndex > 0 && openIndex < closeIndex)
                    return text.Substring(0, openIndex).Trim();
            }
            return text;
        }

        private static bool OverlapsData(List<Tuple<int, int>> cells, List<Tuple<int, int, int, int>> rects, int col, int row, int width, int height)
        {
            foreach (Tuple<int, int> cell in cells)
            {
                if (cell.Item1 >= col && cell.Item1 < col + width && cell.Item2 >= row && cell.Item2 < row + height)
                    return true;
            }
            foreach (Tuple<int, int, int, int> rect in rects)
            {
                if (rect.Item1 < col + width && rect.Item1 + rect.Item3 > col && rect.Item2 < row + height && rect.Item2 + rect.Item4 > row)
                    return true;
            }
            return false;
        }

        private static bool ParseRange(string range, out int colStart, out int rowStart, out int colEnd, out int rowEnd)
        {
            colStart = rowStart = colEnd = rowEnd = 0;
            string[] parts = range.Split(':');
            if (parts.Length != 2)
                return false;
            Tuple<int, int> start = ParseCellRef(parts[0].Trim());
            Tuple<int, int> end = ParseCellRef(parts[1].Trim());
            if (start.Item1 < 0 || start.Item2 < 0 || end.Item1 < 0 || end.Item2 < 0)
                return false;
            colStart = start.Item1 + 1;
            rowStart = start.Item2 + 1;
            colEnd = end.Item1 + 1;
            rowEnd = end.Item2 + 1;
            return true;
        }

        private static Tuple<int, int> ParseCellRef(string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return Tuple.Create(-1, -1);
            int index = 0;
            int col = 0;
            while (index < reference.Length && char.IsLetter(reference[index]))
            {
                col = col * 26 + (char.ToUpperInvariant(reference[index]) - 'A' + 1);
                index++;
            }
            if (col == 0)
                return Tuple.Create(-1, -1);
            int row = int.TryParse(reference.Substring(index), out int parsedRow) ? parsedRow - 1 : -1;
            return Tuple.Create(col - 1, row);
        }

        private static int CellRow(string reference) { return ParseCellRef(reference).Item2 + 1; }

        private static int ColumnIndex(string reference) { return ParseCellRef(reference).Item1; }

        private static string GetColumnName(int index)
        {
            var builder = new StringBuilder();
            index++;
            while (index > 0)
            {
                index--;
                builder.Insert(0, (char)('A' + index % 26));
                index /= 26;
            }
            return builder.ToString();
        }

        private static string QuoteSheetName(string sheetName)
        {
            if (sheetName.Length > 0 && sheetName.All(c => char.IsLetterOrDigit(c) || c == '_'))
                return sheetName;
            return "'" + sheetName.Replace("'", "''") + "'";
        }

        private static int NextPartIndex(Dictionary<string, byte[]> entries, string prefix)
        {
            int max = 0;
            foreach (string key in entries.Keys)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                string number = key.Substring(prefix.Length);
                int dot = number.IndexOf('.');
                if (dot >= 0)
                    number = number.Substring(0, dot);
                if (int.TryParse(number, out int value) && value > max)
                    max = value;
            }
            return max + 1;
        }

        private static string EscapeXml(string value)
        {
            if (value == null)
                return string.Empty;
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // ── 通用 ────────────────────────────────────────────────────────────

        private static async Task<StorageFile> ResolveFileAsync(StorageFolder root, string fileId)
        {
            if (string.IsNullOrWhiteSpace(fileId))
                return null;
            var segments = LocalComputerService.SafeRelativeSegments(fileId);
            if (segments == null)
                return null;
            try
            {
                StorageFolder parent = await LocalComputerService.WalkFoldersAsync(root, segments, segments.Count - 1, false);
                return await parent.GetFileAsync(segments[segments.Count - 1]);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>解析（或按需创建父目录后）返回目标文件，用于写操作。</summary>
        private static async Task<StorageFile> ResolveOrCreateFileAsync(StorageFolder root, string fileId)
        {
            var segments = LocalComputerService.SafeRelativeSegments(fileId);
            if (segments == null)
                throw new ArgumentException("路径无效（不允许绝对路径、盘符或 .. 穿越）");
            StorageFolder parent = await LocalComputerService.WalkFoldersAsync(root, segments, segments.Count - 1, true);
            return await parent.CreateFileAsync(segments[segments.Count - 1], CreationCollisionOption.ReplaceExisting);
        }

        /// <summary>解析目标路径的父目录（按需创建），并返回新文件名。</summary>
        private static async Task<Tuple<StorageFolder, string>> ResolveOrCreateFolderAsync(StorageFolder root, string path)
        {
            var segments = LocalComputerService.SafeRelativeSegments(path);
            if (segments == null)
                throw new ArgumentException("路径无效（不允许绝对路径、盘符或 .. 穿越）");
            StorageFolder parent = await LocalComputerService.WalkFoldersAsync(root, segments, segments.Count - 1, true);
            return new Tuple<StorageFolder, string>(parent, segments[segments.Count - 1]);
        }

        private static string GetExtension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            int dot = fileName.LastIndexOf('.');
            return dot < 0 ? string.Empty : fileName.Substring(dot).ToLowerInvariant();
        }

        private static string Value(JObject args, string key)
        {
            return args?[key]?.Value<string>() ?? string.Empty;
        }

        private static string Json(object value)
        {
            return JsonConvert.SerializeObject(value);
        }
    }
}
