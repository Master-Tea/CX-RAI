// OpenCode-style bounded read/search and revision-checked edits for the UWP authorized workspace.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class AgentFileTools
    {
        public const string Guidance = "Agent 模式：用户已授权工作目录。先读仓库说明与相关代码，再用 find_files/search_code 定位，read_code 按行读取；edit_code 使用读取结果的 revision 精确修改，不覆盖未读内容。完成修改后运行与任务相关的构建或检查，依据实际结果报告。耗时任务开始前简述下一步；执行中在关键进展、发现问题或约一分钟未汇报时，用简短可见文字说明已完成什么、正在做什么，不逐条播报工具、不编造进度。明确的任务应持续执行到完成；遇到权限拒绝或需要用户决定时停下。保持已有结构，保留用户未提交修改。当前为 Windows/UWP：命令使用 PowerShell 或 cmd.exe，不假设 Bash、/mnt 或 Linux 沙箱存在。只使用已提供的工具和授权范围。用户命令显示可读名称，不向用户展示内部技能命令名。" + PromptPolicy.FinalAnswerGuidance;
        private const int MaxFileBytes = 2 * 1024 * 1024;

        public static bool IsTool(string name) => name == "read_code" || name == "edit_code" || name == "find_files" || name == "search_code";

        public static IEnumerable<JObject> Definitions()
        {
            yield return Definition("read_code", "Read UTF-8 source within the authorized workspace, with line numbers, revision and next_line. Use next_line for subsequent pages.",
                new JObject { ["path"] = Prop("string", "Relative file path"), ["offset"] = Prop("integer", "First line, default 1"), ["limit"] = Prop("integer", "Maximum lines, default 200, up to 1000") }, "path");
            yield return Definition("edit_code", "Edit source using exact old_text. Read first, pass its revision. Ambiguous matches fail unless replace_all is explicitly true. Preserves line endings and detects concurrent edits.",
                new JObject { ["path"] = Prop("string", "Relative file path"), ["revision"] = Prop("string", "revision returned by read_code"), ["old_text"] = Prop("string", "Exact existing text with enough context"), ["new_text"] = Prop("string", "Replacement text"), ["replace_all"] = Prop("boolean", "Replace every matching occurrence, default false") }, "path", "revision", "old_text", "new_text");
            yield return Definition("find_files", "Find source files recursively by glob, excluding generated/dependency folders. Returns relative paths, bounded results and a truncation flag.",
                new JObject { ["pattern"] = Prop("string", "Glob, e.g. **/*.cs or *.json"), ["limit"] = Prop("integer", "Result limit, default 100, up to 200") }, "pattern");
            yield return Definition("search_code", "Search UTF-8 source by regex. Returns matching relative paths and line numbers. Use include to narrow a large repository.",
                new JObject { ["pattern"] = Prop("string", "Regex to find"), ["include"] = Prop("string", "Optional file glob, e.g. **/*.cs"), ["limit"] = Prop("integer", "Result limit, default 100, up to 200") }, "pattern");
        }

        private static JObject Prop(string type, string description) => new JObject { ["type"] = type, ["description"] = description };
        private static JObject Definition(string name, string description, JObject properties, params string[] required) => new JObject
        {
            ["type"] = "function", ["function"] = new JObject { ["name"] = name, ["description"] = description,
                ["parameters"] = new JObject { ["type"] = "object", ["properties"] = properties, ["required"] = new JArray(required) } }
        };

        private static async Task<StorageFile> FileAsync(StorageFolder root, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 2048)
                throw new ArgumentException("Use a relative path inside the authorized workspace.");
            var parts = path.Replace('\\', '/').Split('/');
            if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part == "." || part == ".."
                || part.TrimEnd(' ', '.') != part || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || part.Any(char.IsControl)))
                throw new ArgumentException("Use an exact relative path inside the authorized workspace.");
            var parent = root;
            for (int index = 0; index < parts.Length - 1; index++)
            {
                parent = await parent.GetFolderAsync(parts[index]);
                if ((File.GetAttributes(parent.Path) & System.IO.FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Paths through links require a separately selected workspace.");
            }
            var file = await parent.GetFileAsync(parts[parts.Length - 1]);
            if ((File.GetAttributes(file.Path) & System.IO.FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Linked files require a separately selected workspace.");
            return file;
        }

        private static async Task<byte[]> BytesAsync(StorageFile file, CancellationToken ct)
        {
            if ((await file.GetBasicPropertiesAsync()).Size > MaxFileBytes) throw new InvalidOperationException("Source exceeds the 2 MiB limit. Narrow the file or use run_command.");
            using (var input = await file.OpenStreamForReadAsync())
            using (var output = new MemoryStream())
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    if (output.Length + count > MaxFileBytes) throw new InvalidOperationException("Source exceeds the 2 MiB limit.");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private static string Revision(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        private static string Text(byte[] bytes)
        {
            if (bytes.Contains((byte)0)) throw new InvalidOperationException("Binary or non-UTF-8 file; use the document tools instead.");
            int offset = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }

        public static async Task<string> ExecuteAsync(string name, JObject args, StorageFolder root, CancellationToken ct)
        {
            if (root == null) throw new InvalidOperationException("Enable Agent mode and choose a workspace first.");
            if (name == "read_code" || name == "edit_code")
            {
                var file = await FileAsync(root, args.Value<string>("path"));
                byte[] bytes = await BytesAsync(file, ct);
                string revision = Revision(bytes), text = Text(bytes);
                if (name == "edit_code")
                {
                    if (revision != args.Value<string>("revision")) throw new InvalidOperationException("File changed since the last read. Read it again before editing.");
                    string next = OpenCodeEdit.Replace(text, args.Value<string>("old_text"), args.Value<string>("new_text"), args.Value<bool?>("replace_all") == true);
                    ct.ThrowIfCancellationRequested();
                    byte[] content = new UTF8Encoding(bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf).GetPreamble()
                        .Concat(Encoding.UTF8.GetBytes(next)).ToArray();
                    using (var transaction = await file.OpenTransactedWriteAsync())
                    {
                        using (var target = transaction.Stream.AsStream())
                        using (var current = new MemoryStream())
                        {
                            await target.CopyToAsync(current, 81920, ct);
                            if (revision != Revision(current.ToArray())) throw new InvalidOperationException("File changed while preparing the edit. Read it again.");
                            target.Position = 0;
                            await target.WriteAsync(content, 0, content.Length, ct);
                            target.SetLength(content.Length);
                            await target.FlushAsync(ct);
                            ct.ThrowIfCancellationRequested();
                            await transaction.CommitAsync();
                        }
                    }
                    return Json(new { success = true, path = args.Value<string>("path"), revision = Revision(content) });
                }
                string[] lines = text.Replace("\r\n", "\n").Split('\n');
                int first = Math.Max(1, args.Value<int?>("offset") ?? 1), limit = Math.Max(1, Math.Min(1000, args.Value<int?>("limit") ?? 200));
                var output = new StringBuilder();
                int index = first - 1;
                for (; index < lines.Length && index < first - 1 + limit; index++)
                {
                    string line = (index + 1) + ": " + lines[index] + "\n";
                    if (output.Length + line.Length > 12000) break;
                    output.Append(line);
                }
                if (index == first - 1 && index < lines.Length) throw new InvalidOperationException("This line exceeds the read budget; use run_command to inspect a smaller region.");
                return Json(new { success = true, path = args.Value<string>("path"), revision, total_lines = lines.Length,
                    next_line = index < lines.Length ? (int?)(index + 1) : null, content = output.ToString() });
            }
            int maximum = Math.Max(1, Math.Min(200, args.Value<int?>("limit") ?? 100));
            string pattern = (name == "find_files" ? args.Value<string>("pattern") : args.Value<string>("include") ?? "**/*")?.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("pattern must not be empty.");
            var glob = new Regex("^" + Regex.Escape(pattern.Replace('\\', '/')).Replace("\\*\\*/", "(?:.*/)?").Replace("\\*\\*", ".*").Replace("\\*", "[^/]*").Replace("\\?", "[^/]") + "$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            var search = name == "search_code" ? new Regex(args.Value<string>("pattern") ?? throw new ArgumentException("pattern is required"), RegexOptions.None, TimeSpan.FromSeconds(1)) : null;
            var results = new JArray();
            var pending = new Queue<Tuple<StorageFolder, string>>();
            pending.Enqueue(Tuple.Create(root, string.Empty));
            int scanned = 0, skipped = 0, resultChars = 0;
            while (pending.Count > 0 && scanned < 10000 && results.Count < maximum && resultChars < 12000)
            {
                ct.ThrowIfCancellationRequested();
                var entry = pending.Dequeue();
                foreach (var file in (await entry.Item1.GetFilesAsync()).OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++scanned > 10000 || results.Count >= maximum || resultChars >= 12000) break;
                    string path = entry.Item2 + file.Name;
                    if (!glob.IsMatch(pattern.Contains("/") ? path : file.Name)) continue;
                    try { if ((File.GetAttributes(file.Path) & System.IO.FileAttributes.ReparsePoint) != 0) { skipped++; continue; } }
                    catch { skipped++; continue; }
                    if (search == null) { results.Add(path); resultChars += path.Length + 4; }
                    else
                    {
                        string text;
                        try { text = Text(await BytesAsync(file, ct)); }
                        catch (OperationCanceledException) { throw; }
                        catch { skipped++; continue; }
                        string[] lines = text.Replace("\r\n", "\n").Split('\n');
                        for (int line = 0; line < lines.Length && results.Count < maximum && resultChars < 12000; line++)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (search.IsMatch(lines[line]))
                            {
                                var match = new JObject { ["path"] = path, ["line"] = line + 1, ["text"] = lines[line].Substring(0, Math.Min(400, lines[line].Length)) };
                                results.Add(match);
                                resultChars += match.ToString(Formatting.None).Length;
                            }
                        }
                    }
                }
                foreach (var folder in (await entry.Item1.GetFoldersAsync()).OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    if (new[] { ".git", ".svn", ".hg", ".vs", "node_modules", "bin", "obj" }.Contains(folder.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    try { if ((File.GetAttributes(folder.Path) & System.IO.FileAttributes.ReparsePoint) != 0) continue; }
                    catch { skipped++; continue; }
                    pending.Enqueue(Tuple.Create(folder, entry.Item2 + folder.Name + "/"));
                }
            }
            return Json(new { success = true, results, scanned_files = scanned, skipped_files = skipped,
                truncated = pending.Count > 0 || results.Count >= maximum || scanned >= 10000 || resultChars >= 12000 });
        }

        private static string Json(object value) => JsonConvert.SerializeObject(value);
    }
}
