using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CXRAIHelper
{
    /// <summary>
    /// 命令执行引擎（CXRAIHelper.exe 常驻进程与 CXRAIHelperAdmin.exe 提权进程共用）。
    /// 负责：桥接目录探测、命令执行（Job Object 整树管理）、请求/响应 JSON 编解码。
    /// 文件交换协议：
    ///   请求：  &lt;id&gt;.req.json   { "id": "...", "command": "...", "cwd": "...", "timeoutMs": 30000, "elevated": true }
    ///   响应：  &lt;id&gt;.resp.json  { "exitCode": 0, "stdout": "...", "stderr": "...", "error": "...", "enabled": true }
    /// </summary>
    internal static class CommandEngine
    {
        public const string AdminSubfolder = "admin";
        public const string BridgeRelativePath = @"LocalCache\CommandBridge";
        public const string PackageNamePrefix = "cx-work-cx-rai-rick";
        public const int MaxProbeSeconds = 60;
        public const int MaxOutputLength = 200000;

        private static readonly Encoding ConsoleEncoding = Encoding.GetEncoding(GetConsoleCodePage());
        private static readonly object _commandLock = new object();
        private static readonly Dictionary<string, Tuple<IntPtr, int>> _runningJobs = new Dictionary<string, Tuple<IntPtr, int>>();
        // Cancellation can reach the bridge before the corresponding request is delivered.
        private static readonly Dictionary<string, DateTime> _cancelledJobs = new Dictionary<string, DateTime>();
        private static void PruneCancelledJobs()
        {
            var expired = new List<string>();
            foreach (var item in _cancelledJobs)
                if (DateTime.UtcNow - item.Value > TimeSpan.FromMinutes(11)) expired.Add(item.Key);
            foreach (string id in expired) _cancelledJobs.Remove(id);
        }

        /// <summary>主桥接目录（%LOCALAPPDATA%\Packages\&lt;包&gt;\LocalCache\CommandBridge），由入口进程探测后赋值。</summary>
        public static string BridgeDirectory { get; set; }

        /// <summary>提权子桥接目录：常驻进程把提权请求移动到此，提权进程监听此目录。</summary>
        public static string AdminDirectory => Path.Combine(BridgeDirectory, AdminSubfolder);

        /// <summary>指定请求 id 是否正在本进程内运行命令。</summary>
        public static bool IsRunning(string id)
        {
            lock (_commandLock)
                return !string.IsNullOrEmpty(id) && _runningJobs.ContainsKey(id);
        }

        /// <summary>取出并终止指定请求的运行中命令（取消用）。返回是否命中。</summary>
        public static bool TryCancelRunning(string id)
        {
            IntPtr job = IntPtr.Zero;
            int processId = 0;
            lock (_commandLock)
            {
                if (string.IsNullOrEmpty(id)) return false;
                PruneCancelledJobs();
                // At capacity, execution fails closed until old cancellation records expire.
                if (_cancelledJobs.Count < 4096 || _cancelledJobs.ContainsKey(id)) _cancelledJobs[id] = DateTime.UtcNow;
                if (!_runningJobs.TryGetValue(id, out Tuple<IntPtr, int> found)) return false;
                job = found.Item1;
                processId = found.Item2;
                _runningJobs.Remove(id);
            }
            if (job != IntPtr.Zero)
            {
                try { TerminateJobObject(job, 1); } catch { }
            }
            if (processId > 0)
                KillProcessTreeWithTaskKill(processId);
            return true;
        }

        // ── Job Object（整棵进程树管理，防止超时/取消后 PowerShell 子进程残留占用 CPU）──

        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        private const int JobObjectExtendedLimitInformation = 9;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        /// <summary>创建带 KILL_ON_JOB_CLOSE 的 Job Object：句柄关闭时自动终止作业内全部进程。</summary>
        private static IntPtr CreateKillOnCloseJob()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
                return IntPtr.Zero;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, buffer, (uint)size))
                {
                    CloseHandle(job);
                    return IntPtr.Zero;
                }
            }
            catch
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return job;
        }

        /// <summary>终止命令整棵进程树（Job 优先，兜底 taskkill /T）。</summary>
        private static void KillCommandTree(string requestId, IntPtr job, int fallbackProcessId)
        {
            if (job != IntPtr.Zero)
            {
                try
                {
                    TerminateJobObject(job, 1);
                    return;
                }
                catch
                {
                }
            }
            KillProcessTreeWithTaskKill(fallbackProcessId);
        }

        private static void KillProcessTreeWithTaskKill(int processId)
        {
            try
            {
                var startInfo = new ProcessStartInfo("taskkill.exe", "/PID " + processId.ToString(CultureInfo.InvariantCulture) + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process killer = Process.Start(startInfo))
                    killer.WaitForExit(5000);
            }
            catch
            {
            }
        }

        // ── 命令执行 ──

        /// <summary>执行命令请求，返回序列化后的响应 JSON（调用方负责写文件与删除请求）。</summary>
        public static string Execute(CommandRequest request)
        {
            var result = new CommandResponse { Id = request.Id };
            IntPtr job = IntPtr.Zero;
            try
            {
                string workingDirectory = null;
                if (!string.IsNullOrWhiteSpace(request.Cwd))
                {
                    // An explicit root never silently falls back to a process/temp directory.
                    string cwd = request.Cwd.Replace('/', '\\');
                    bool absolute = (cwd.Length >= 3 && char.IsLetter(cwd[0]) && cwd[1] == ':' && cwd[2] == '\\') || cwd.StartsWith(@"\\");
                    if (!absolute || cwd.StartsWith(@"\\?\") || cwd.StartsWith(@"\\.\"))
                        throw new IOException("cx_remote_working_directory_unavailable");
                    try { workingDirectory = Path.GetFullPath(request.Cwd); }
                    catch { throw new IOException("cx_remote_working_directory_unavailable"); }
                    if (!Directory.Exists(workingDirectory)) throw new IOException("cx_remote_working_directory_unavailable");
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                    Arguments = "/d /s /c \"" + (request.Command ?? string.Empty) + "\"",
                    WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = ConsoleEncoding,
                    StandardErrorEncoding = ConsoleEncoding
                };

                int timeoutMs = Math.Max(1000, Math.Min(request.TimeoutMs > 0 ? request.TimeoutMs : 30000, 600000));

                job = CreateKillOnCloseJob();

                using (var process = new Process { StartInfo = startInfo })
                {
                    var stdout = new StringBuilder();
                    var stderr = new StringBuilder();
                    process.OutputDataReceived += (sender, args) =>
                    {
                        if (args.Data != null)
                            AppendCapped(stdout, args.Data);
                    };
                    process.ErrorDataReceived += (sender, args) =>
                    {
                        if (args.Data != null)
                            AppendCapped(stderr, args.Data);
                    };

                    // Serialize launch/Job assignment with cancellation: a queued cancel cannot
                    // kill an empty Job and then lose the subsequently launched command.
                    lock (_commandLock)
                    {
                        PruneCancelledJobs();
                        if (_cancelledJobs.Count >= 4096 || _cancelledJobs.ContainsKey(request.Id) ||
                            (!string.IsNullOrEmpty(BridgeDirectory) &&
                                (File.Exists(Path.Combine(BridgeDirectory, request.Id + ".cancel.json")) ||
                                 File.Exists(Path.Combine(AdminDirectory, request.Id + ".cancel.json")))))
                            throw new OperationCanceledException("cx_remote_command_cancelled");
                        if (!process.Start())
                        {
                            result.Error = HelperUiText.T("无法启动命令进程。");
                            return result.Serialize();
                        }
                        if (job != IntPtr.Zero && !AssignProcessToJobObject(job, process.Handle))
                        {
                            CloseHandle(job);
                            job = IntPtr.Zero; // Cancellation must use the process-tree fallback.
                        }
                        _runningJobs[request.Id] = Tuple.Create(job, process.Id);
                    }

                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    if (!process.WaitForExit(timeoutMs))
                    {
                        // 超时：终止整棵进程树（Job 优先，taskkill 兜底）
                        lock (_commandLock)
                        {
                            if (_runningJobs.TryGetValue(request.Id, out Tuple<IntPtr, int> running))
                            {
                                job = running.Item1;
                                _runningJobs.Remove(request.Id);
                            }
                        }
                        KillCommandTree(request.Id, job, process.Id);
                        process.WaitForExit(3000); // 等待树终止、排空输出管道
                        result.Error = HelperUiText.T("命令执行超时（") + timeoutMs / 1000 + HelperUiText.T(" 秒），进程及子进程已被终止。");
                        return result.Serialize();
                    }

                    process.WaitForExit();
                    result.ExitCode = process.ExitCode;
                    result.Stdout = stdout.ToString();
                    result.Stderr = stderr.ToString();
                    result.ElevationRequired = IsPermissionDenied(result);
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            finally
            {
                lock (_commandLock)
                    _runningJobs.Remove(request.Id);
                // 关闭 Job 句柄：KILL_ON_JOB_CLOSE 会清除命令残留的任何子进程
                if (job != IntPtr.Zero)
                {
                    try
                    {
                        CloseHandle(job);
                    }
                    catch
                    {
                    }
                }
            }
            return result.Serialize();
        }

        private static void AppendCapped(StringBuilder builder, string line)
        {
            if (builder.Length >= MaxOutputLength)
                return;
            if (builder.Length + line.Length + 2 > MaxOutputLength)
            {
                builder.AppendLine(line.Substring(0, Math.Max(0, MaxOutputLength - builder.Length)));
                return;
            }
            builder.AppendLine(line);
        }

        /// <summary>
        /// 启发式判断命令失败是否由权限不足引起（退出码 5 或输出含"拒绝访问"等）。
        /// UWP 侧据此自动以管理员权限重试一次（弹 UAC），无需 AI 显式传 elevated。
        /// </summary>
        private static bool IsPermissionDenied(CommandResponse result)
        {
            if (result.ExitCode == 0 && string.IsNullOrEmpty(result.Error))
                return false;
            if (result.ExitCode == 5)
                return true;

            string text = (result.Stdout ?? string.Empty) + "\n" +
                          (result.Stderr ?? string.Empty) + "\n" +
                          (result.Error ?? string.Empty);
            return text.IndexOf("拒绝访问", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("access is denied", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("access denied", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("permission denied", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("权限不足", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("权限被拒绝", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("requires elevation", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("需要提升", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int GetConsoleCodePage()
        {
            try
            {
                return CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            }
            catch
            {
                return 936;
            }
        }

        // ── 桥接目录探测 ──

        /// <summary>
        /// 探测包身份桥接目录。
        /// 优先使用打包进程环境变量 PACKAGE_FAMILY_NAME 精确命中当前包
        /// （full-trust 进程及 runas 继承的提权实例都携带该变量），
        /// 避免多包/历史残留目录（如 xxx-test）导致桥接错位。
        /// 兜底：遍历 %LOCALAPPDATA%\Packages，标准 PFN 形如 Name_hash（必含 '_'）优先。
        /// </summary>
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFamilyName(ref uint length, StringBuilder familyName);

        internal static bool ValidPackageFamily(string family)
        {
            string prefix = PackageNamePrefix + "_";
            if (family == null || !family.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || family.Length != prefix.Length + 13) return false;
            for (int i = prefix.Length; i < family.Length; i++)
                if (!(family[i] >= 'a' && family[i] <= 'z') && !(family[i] >= '0' && family[i] <= '9')) return false;
            return true;
        }
        // Packaged identity wins. Standalone autostart may discover exactly one matching PFN;
        // ambiguous/historical directories never select a different protected remote snapshot.
        internal static string ResolveBridgeDirectory(string packagesRoot, string familyName)
        {
            if (!string.IsNullOrWhiteSpace(familyName))
            {
                if (!ValidPackageFamily(familyName)) return null;
            }
            else
            {
                familyName = null;
                if (!Directory.Exists(packagesRoot)) return null;
                foreach (string candidate in Directory.GetDirectories(packagesRoot))
                {
                    string name = Path.GetFileName(candidate);
                    if (!ValidPackageFamily(name)) continue;
                    if (familyName != null) return null;
                    familyName = name;
                }
                if (familyName == null) return null;
            }
            string package = Path.Combine(packagesRoot, familyName);
            string cache = Path.Combine(package, "LocalCache");
            string bridge = Path.Combine(cache, "CommandBridge");
            foreach (string path in new[] { packagesRoot, package, cache, bridge })
                if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            Directory.CreateDirectory(bridge);
            return bridge;
        }
        public static string ProbeBridgeDirectory()
        {
            string packagesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            string familyName = Environment.GetEnvironmentVariable("PACKAGE_FAMILY_NAME");
            try
            {
                uint length = 0;
                int status = GetCurrentPackageFamilyName(ref length, null);
                if (status == 122 && length > 0 && length < 256)
                {
                    var identity = new StringBuilder((int)length);
                    if (GetCurrentPackageFamilyName(ref length, identity) != 0) return null;
                    if (!string.IsNullOrWhiteSpace(familyName) && !string.Equals(familyName, identity.ToString(), StringComparison.OrdinalIgnoreCase)) return null;
                    familyName = identity.ToString();
                }
                else if (status != 15700) return null; // APPMODEL_ERROR_NO_PACKAGE allows standalone discovery.
                return ResolveBridgeDirectory(packagesRoot, familyName);
            }
            catch { return null; }
        }

        // ── 文件与 JSON 工具 ──

        public static string ReadFileWithRetry(string path, int attempts)
        {
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                        return null;
                    return File.ReadAllText(path, Encoding.UTF8);
                }
                catch (IOException)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
            }
            return null;
        }

        public static void WriteFileWithRetry(string path, string content, int attempts)
        {
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    File.WriteAllText(path, content, Encoding.UTF8);
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
            }
        }

        /// <summary>JSON 字符串转义（供构造请求/响应文本时使用）。</summary>
        internal static string EscapeJson(string value)
        {
            if (value == null)
                return string.Empty;
            var builder = new StringBuilder(value.Length + 16);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }

        public static CommandRequest ParseRequest(string json)
        {
            var request = new CommandRequest();
            if (json == null)
                return request;
            request.Id = ReadJsonField(json, "id");
            request.Command = ReadJsonField(json, "command");
            request.Cwd = ReadJsonField(json, "cwd");
            request.TimeoutMs = ReadJsonInt(json, "timeoutMs");
            request.Action = ReadJsonField(json, "action");
            request.Enabled = ReadJsonBool(json, "enabled");
            request.Elevated = ReadJsonBool(json, "elevated");
            request.Explain = ReadJsonBool(json, "explain");
            request.Translate = ReadJsonBool(json, "translate");
            request.State = ReadJsonField(json, "state");
            request.Size = ReadJsonInt(json, "size");
            request.AlwaysOnTop = ReadJsonBool(json, "alwaysOnTop");
            request.ClickAction = ReadJsonField(json, "clickAction");
            request.BubbleCorner = ReadJsonField(json, "bubbleCorner");
            request.AnimEnabled = ReadJsonBool(json, "animEnabled");
            request.Appearance = ReadJsonField(json, "appearance");
            request.Text = ReadJsonField(json, "text");
            return request;
        }

        internal static string ReadJsonField(string json, string field)
        {
            string needle = "\"" + field + "\"";
            int keyIndex = json.IndexOf(needle, StringComparison.Ordinal);
            if (keyIndex < 0)
                return string.Empty;
            int colonIndex = json.IndexOf(':', keyIndex + needle.Length);
            if (colonIndex < 0)
                return string.Empty;
            int valueStart = colonIndex + 1;
            while (valueStart < json.Length && char.IsWhiteSpace(json[valueStart]))
                valueStart++;
            if (valueStart >= json.Length || json[valueStart] != '"')
                return string.Empty;
            valueStart++;
            var builder = new StringBuilder();
            while (valueStart < json.Length)
            {
                char c = json[valueStart++];
                if (c == '"')
                    break;
                if (c == '\\' && valueStart < json.Length)
                {
                    char escaped = json[valueStart++];
                    switch (escaped)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u':
                            if (valueStart + 3 < json.Length && int.TryParse(json.Substring(valueStart, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            {
                                builder.Append((char)code);
                                valueStart += 4;
                            }
                            break;
                        default: builder.Append(escaped); break;
                    }
                }
                else
                {
                    builder.Append(c);
                }
            }
            return builder.ToString();
        }

        internal static int ReadJsonInt(string json, string field)
        {
            long value = ReadJsonLong(json, field);
            return value <= int.MaxValue ? (int)value : 0;
        }

        internal static long ReadJsonLong(string json, string field)
        {
            if (string.IsNullOrEmpty(json)) return 0;
            string needle = "\"" + field + "\"";
            int keyIndex = json.IndexOf(needle, StringComparison.Ordinal);
            if (keyIndex < 0)
                return 0;
            int colonIndex = json.IndexOf(':', keyIndex + needle.Length);
            if (colonIndex < 0)
                return 0;
            int valueStart = colonIndex + 1;
            while (valueStart < json.Length && char.IsWhiteSpace(json[valueStart]))
                valueStart++;
            int valueEnd = valueStart;
            while (valueEnd < json.Length && char.IsDigit(json[valueEnd]))
                valueEnd++;
            if (valueEnd <= valueStart)
                return 0;
            return long.TryParse(json.Substring(valueStart, valueEnd - valueStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
                ? parsed
                : 0;
        }

        internal static bool ReadJsonBool(string json, string field)
        {
            string needle = "\"" + field + "\"";
            int keyIndex = json.IndexOf(needle, StringComparison.Ordinal);
            if (keyIndex < 0)
                return false;
            int colonIndex = json.IndexOf(':', keyIndex + needle.Length);
            if (colonIndex < 0)
                return false;
            int valueStart = colonIndex + 1;
            while (valueStart < json.Length && char.IsWhiteSpace(json[valueStart]))
                valueStart++;
            if (valueStart + 4 < json.Length &&
                string.Equals(json.Substring(valueStart, 4), "true", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }
    }

    internal sealed class CommandRequest
    {
        public string Id;
        public string Command;
        public string Cwd;
        public int TimeoutMs;
        public string Action;
        public bool Enabled;
        public bool Elevated;
        public bool Explain;
        public bool Translate;

        /// <summary>桌面宠物状态（pet:set 动作：hello/chat/desktop/idle/hide）。</summary>
        public string State;

        /// <summary>桌面宠物像素尺寸（pet:config 动作）。</summary>
        public int Size;

        /// <summary>桌面宠物是否始终置顶（pet:config 动作）。</summary>
        public bool AlwaysOnTop;

        /// <summary>点击桌面宠物的行为（pet:config 动作：main/new/temporary_saved/temporary/new_window）。</summary>
        public string ClickAction;

        /// <summary>气泡样式（pet:config 动作：rounded 圆角 / square 方角）。</summary>
        public string BubbleCorner;

        public bool AnimEnabled;
        public string Appearance;

        /// <summary>闲话气泡文本（pet:bubble 动作）。</summary>
        public string Text;
    }

    internal sealed class CommandResponse
    {
        public string Id;
        public int ExitCode;
        public string Stdout;
        public string Stderr;
        public string Error;
        public bool Enabled = false;
        public bool Explain = false;
        public bool Translate = false;
        public bool Running = false;
        public bool ElevationRequired = false;

        public string Serialize()
        {
            var builder = new StringBuilder();
            builder.Append("{\"id\":\"").Append(EscapeJson(Id)).Append("\",");
            builder.Append("\"exitCode\":").Append(ExitCode.ToString(CultureInfo.InvariantCulture)).Append(",");
            builder.Append("\"stdout\":\"").Append(EscapeJson(Stdout)).Append("\",");
            builder.Append("\"stderr\":\"").Append(EscapeJson(Stderr)).Append("\",");
            builder.Append("\"enabled\":").Append(Enabled ? "true" : "false").Append(",");
            builder.Append("\"explain\":").Append(Explain ? "true" : "false").Append(",");
            builder.Append("\"translate\":").Append(Translate ? "true" : "false").Append(",");
            builder.Append("\"running\":").Append(Running ? "true" : "false").Append(",");
            builder.Append("\"elevationRequired\":").Append(ElevationRequired ? "true" : "false").Append(",");
            builder.Append("\"error\":\"").Append(EscapeJson(Error)).Append("\"}");
            return builder.ToString();
        }

        private static string EscapeJson(string value)
        {
            if (value == null)
                return string.Empty;
            var builder = new StringBuilder(value.Length + 16);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }
    }
}
