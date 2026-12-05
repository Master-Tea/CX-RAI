using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Threading;

namespace CXRAIHelper
{
    /// <summary>
    /// CX RAI 的管理员提权工作进程（requireAdministrator 清单）。
    ///
    /// 不随应用启动、不创建托盘；仅由常驻进程（CXRAIHelper.exe）在收到
    /// elevated 命令请求时通过 runas 拉起（此时弹出一次正常 UAC 同意框）。
    /// 监听 CommandBridge\admin\ 目录中的提权请求，执行后把响应写回主桥接目录。
    ///
    /// 生命周期：常驻执行提权命令；空闲超过 30 分钟后自动退出，
    /// 下次需要提权时再拉起（再次弹一次 UAC）。
    /// </summary>
    internal static class Program
    {
        private const string AdminHeartbeatFileName = "adminheartbeat.json";
        private const string ElevationDeniedFileName = "elevation_denied.json";
        private const int HeartbeatIntervalMs = 5000;
        private const int IdleExitMinutes = 30;
        private const int IdleCheckIntervalMs = 60000;

        private static string _bridgeDirectory;
        private static string _adminDirectory;
        private static FileSystemWatcher _watcher;
        private static FileSystemWatcher _cancelWatcher;
        private static System.Threading.Timer _fallbackTimer;
        private static DateTime _lastActivityUtc = DateTime.UtcNow;

        /// <summary>正在处理的文件（watcher 回调与兜底轮询并发时防止同一文件被处理两次）。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _processingFiles =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private static int Main()
        {
            using (var mutex = new Mutex(true, "Local\\CXRAIHelperAdmin_Singleton", out bool createdNew))
            {
                if (!createdNew)
                    return 0;

                _bridgeDirectory = CommandEngine.ProbeBridgeDirectory();
                if (_bridgeDirectory == null)
                    return 1;
                CommandEngine.BridgeDirectory = _bridgeDirectory;
                _adminDirectory = CommandEngine.AdminDirectory;
                try
                {
                    Directory.CreateDirectory(_adminDirectory);
                }
                catch
                {
                    return 1;
                }

                // 提权自检：runas 在 UAC 被禁用/账户受限时会静默降级为普通令牌，
                // 此时执行提权命令必然报"没权限"。未提权则写标记文件并立即退出，
                // 主 helper 读取标记后返回明确错误，而不是反复拉起或挂起等待。
                if (!IsProcessElevated())
                {
                    WriteElevationDeniedMarker();
                    return 2;
                }

                AppLifetimeMonitor.Start(_bridgeDirectory, () => Environment.Exit(0));
                StartHeartbeat();
                WatchBridgeDirectory();
                ProcessPendingRequests();
                return IdleMonitor();
            }
        }

        /// <summary>当前进程是否真正持有管理员（提权）令牌。</summary>
        private static bool IsProcessElevated()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(identity);
                    // 提权令牌返回 true；UAC 过滤后的普通管理员令牌返回 false
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>写"无法提权"标记（含时间戳），主 helper 据此返回明确错误。</summary>
        private static void WriteElevationDeniedMarker()
        {
            try
            {
                File.WriteAllText(
                    Path.Combine(_adminDirectory, ElevationDeniedFileName),
                    "{\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}",
                    System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        // ── 心跳：供常驻进程判断本实例是否在运行（避免重复弹 UAC）──

        private static void StartHeartbeat()
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    WriteHeartbeat();
                    Thread.Sleep(HeartbeatIntervalMs);
                }
            })
            {
                IsBackground = true,
                Name = "CXRAIHelperAdmin-Heartbeat"
            };
            thread.Start();
        }

        private static void WriteHeartbeat()
        {
            try
            {
                File.WriteAllText(Path.Combine(_adminDirectory, AdminHeartbeatFileName),
                    "{\"pid\":" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) +
                    ",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"" +
                    ",\"elevated\":true}",
                    System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        // ── 监听 ──

        private static void ProcessPendingRequests()
        {
            try
            {
                foreach (string requestFile in Directory.GetFiles(_adminDirectory, "*.req.json"))
                    OnRequestFileCreated(null, new FileSystemEventArgs(WatcherChangeTypes.Created, _adminDirectory, Path.GetFileName(requestFile)));
                foreach (string cancelFile in Directory.GetFiles(_adminDirectory, "*.cancel.json"))
                    OnCancelFileCreated(null, new FileSystemEventArgs(WatcherChangeTypes.Created, _adminDirectory, Path.GetFileName(cancelFile)));
            }
            catch
            {
            }
        }

        private static void WatchBridgeDirectory()
        {
            _watcher = new FileSystemWatcher(_adminDirectory, "*.req.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                // 大缓冲 + 兜底轮询：长命令执行期间回调线程被占用、事件积压溢出时，
                // watcher 会静默失效——这是提权请求"转进目录后无人执行、UAC 不弹、
                // 结果永不回传"（心跳正常但监听已聋）的根本原因
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnRequestFileCreated;
            _watcher.Changed += OnRequestFileCreated;
            _watcher.Error += OnWatcherError;

            _cancelWatcher = new FileSystemWatcher(_adminDirectory, "*.cancel.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true
            };
            _cancelWatcher.Created += OnCancelFileCreated;
            _cancelWatcher.Changed += OnCancelFileCreated;
            _cancelWatcher.Error += OnWatcherError;

            // 兜底轮询：即使 watcher 完全失效，提权请求也会在几秒内被处理
            _fallbackTimer = new System.Threading.Timer(_ => ProcessPendingRequests(), null, 5000, 5000);
        }

        /// <summary>watcher 出错（缓冲溢出等）时重置监听并补扫，防止请求永久滞留。</summary>
        private static void OnWatcherError(object sender, ErrorEventArgs e)
        {
            try
            {
                Thread.Sleep(300);
            }
            catch
            {
            }
            try
            {
                if (sender is FileSystemWatcher watcher)
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.EnableRaisingEvents = true;
                }
            }
            catch
            {
            }
            ProcessPendingRequests();
        }

        private static void OnCancelFileCreated(object sender, FileSystemEventArgs e)
        {
            if (!_processingFiles.TryAdd(e.FullPath, 0))
                return; // 另一扫描线程正在处理该文件
            try
            {
                _lastActivityUtc = DateTime.UtcNow;
                string cancelJson = CommandEngine.ReadFileWithRetry(e.FullPath, 3);
                if (string.IsNullOrWhiteSpace(cancelJson))
                    return;
                string id = ReadJsonId(cancelJson);
                if (string.IsNullOrEmpty(id))
                    return;
                CommandEngine.TryCancelRunning(id);
            }
            catch
            {
            }
            finally
            {
                _processingFiles.TryRemove(e.FullPath, out _);
                try
                {
                    if (File.Exists(e.FullPath))
                        File.Delete(e.FullPath);
                }
                catch
                {
                }
            }
        }

        private static void OnRequestFileCreated(object sender, FileSystemEventArgs e)
        {
            if (!_processingFiles.TryAdd(e.FullPath, 0))
                return; // 另一扫描线程正在处理该文件
            try
            {
                _lastActivityUtc = DateTime.UtcNow;
                string requestJson = CommandEngine.ReadFileWithRetry(e.FullPath, 3);
                if (string.IsNullOrWhiteSpace(requestJson))
                    return;

                var request = CommandEngine.ParseRequest(requestJson);
                if (string.IsNullOrEmpty(request.Id))
                    return;

                // 响应写回主桥接目录，UWP 侧在主目录轮询
                string responsePath = Path.Combine(_bridgeDirectory, request.Id + ".resp.json");
                CommandEngine.WriteFileWithRetry(responsePath, CommandEngine.Execute(request), 5);
            }
            catch
            {
            }
            finally
            {
                _processingFiles.TryRemove(e.FullPath, out _);
                try
                {
                    if (File.Exists(e.FullPath))
                        File.Delete(e.FullPath);
                }
                catch
                {
                }
            }
        }

        private static string ReadJsonId(string json)
        {
            string needle = "\"id\"";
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
            int valueEnd = valueStart;
            while (valueEnd < json.Length && json[valueEnd] != '"')
                valueEnd++;
            return json.Substring(valueStart, Math.Max(0, valueEnd - valueStart));
        }

        /// <summary>空闲监控：长期无提权请求时自动退出，避免管理员进程常驻后台。</summary>
        private static int IdleMonitor()
        {
            while (true)
            {
                Thread.Sleep(IdleCheckIntervalMs);
                if (DateTime.UtcNow - _lastActivityUtc > TimeSpan.FromMinutes(IdleExitMinutes))
                    return 0;
            }
        }
    }
}
