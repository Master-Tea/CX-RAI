using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CXRAIHelper
{
    /// <summary>
    /// CX RAI 的 full-trust 常驻辅助进程（随 UWP 包部署，由 fullTrustProcess 扩展启动）。
    /// 以普通用户权限（asInvoker）常驻系统托盘，负责：
    ///   • 文件交换桥监听（%LOCALAPPDATA%\Packages\&lt;包&gt;\LocalCache\CommandBridge）
    ///   • 普通命令直接执行；elevated 请求移动到 CommandBridge\admin\ 并交给提权实例执行
    ///     （CXRAIHelperAdmin.exe 以 runas 启动，UAC 仅在真正需要提权时弹出一次）
    ///   • 开机自启计划任务管理（普通 ONLOGON 任务，无需提权，登录时不弹窗）
    ///   • heartbeat.json 心跳，供 UWP 侧判断进程是否在运行
    /// </summary>
    internal static class Program
    {
        private const string AutoStartTaskName = "CXRAIHelper_AutoStart";
        private const string HeartbeatFileName = "heartbeat.json";
        private const string AdminHeartbeatFileName = "adminheartbeat.json";
        private const string AdminModeStateFileName = "adminmode.json";
        private const string ElevatedArgument = "--elevated";
        private static readonly TimeSpan AdminHeartbeatFreshWindow = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan AdminLaunchThrottle = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan AdminLaunchDeniedWindow = TimeSpan.FromSeconds(30);

        private static string _bridgeDirectory;
        private static FileSystemWatcher _watcher;
        private static FileSystemWatcher _cancelWatcher;
        private static System.Threading.Timer _fallbackTimer;
        private static readonly ManualResetEvent _exitEvent = new ManualResetEvent(false);
        private static NotifyIcon _notifyIcon;
        private static DateTimeOffset _lastAdminLaunchAttemptUtc;
        private static DateTimeOffset _adminLaunchDeniedUtc = DateTimeOffset.MinValue;
        private static string _crashLogDirectory;

        /// <summary>正在处理的文件（watcher 回调与兜底轮询并发时防止同一文件被处理两次）。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _processingFiles =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        private static int Main()
        {
            // The update runner has no UI lifetime. Dispatch it before WinForms
            // initialization so it cannot create tray/window infrastructure.
            string[] commandArgs = Environment.GetCommandLineArgs();
            if (commandArgs.Length == 3 && string.Equals(commandArgs[1], "--apply-update", StringComparison.OrdinalIgnoreCase))
                return AutomaticUpdateAgent.Apply(commandArgs[2]);

            // Windows 11 视觉样式（现代圆角控件主题）；必须在任何窗体/控件创建前调用
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 崩溃日志：Win11 上 Office/Edge 的 UIA 提供程序可能导致进程崩溃，
            // 记录异常以便定位（无法阻止 AccessViolation，但可诊断）
            AppDomain.CurrentDomain.UnhandledException += LogCrash;
            Application.ThreadException += (s, e) => LogCrash(s, new UnhandledExceptionEventArgs(e.Exception, false));

            if (commandArgs.Length >= 2 && string.Equals(commandArgs[1], "--uia-query", StringComparison.OrdinalIgnoreCase))
            {
                // UIA 查询子进程模式：与主进程完全隔离，崩溃/卡死不影响辅助进程
                _crashLogDirectory = commandArgs.Length >= 4
                    ? Path.GetDirectoryName(commandArgs[3])
                    : Path.GetTempPath();
                return SelectionUiaChild.Run(commandArgs);
            }
            if (commandArgs.Length >= 2 && string.Equals(commandArgs[1], "--uia-worker", StringComparison.OrdinalIgnoreCase))
            {
                // 常驻 UIA 工作进程：Office 等应用的 UIA 提供程序首次初始化很慢，
                // 常驻进程可让初始化成本只付一次；崩溃后由主进程自动拉起新实例
                _crashLogDirectory = commandArgs.Length >= 3
                    ? Path.GetDirectoryName(commandArgs[2])
                    : Path.GetTempPath();
                return SelectionUiaWorker.Run(commandArgs);
            }

            _bridgeDirectory = CommandEngine.ProbeBridgeDirectory();
            if (_bridgeDirectory == null)
                return 1;
            CommandEngine.BridgeDirectory = _bridgeDirectory;
            _crashLogDirectory = _bridgeDirectory;

            // 后台进程使用独立任务栏身份。只有真正的划词结果窗按窗口设置
            // 主应用身份；托盘、桌宠和消息泵不应维持主窗口的运行分组。
            ApplyAppUserModelId(GetPackageFamilyName());

            // 互斥名与桥接目录绑定：旧版本/其他包身份的残留常驻实例
            // 只会在各自的桥接目录上互斥，不会阻塞新实例（当前包）启动
            // 主 Helper 始终只有一个实例；提权执行由独立的按需进程负责。
            string mutexName = "Local\\CXRAIHelper_Singleton_" + BridgeDirectoryHash(_bridgeDirectory)
                + "_user";
            using (var mutex = new Mutex(true, mutexName, out bool createdNew))
            {
                if (!createdNew)
                    return 0;

                bool selfElevated = IsSelfElevated();
                RetireLegacyElevatedHelper();
                try { _helperBuildTicks = File.GetLastWriteTimeUtc(Process.GetCurrentProcess().MainModule.FileName).Ticks; } catch { }
                WriteHeartbeat();
                StartHeartbeat();
                if (!selfElevated)
                {
                    // schtasks 查询/写入可能等待数秒，不能阻塞托盘和桌面功能首屏启动。
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { EnsureAutoStartTask(); }
                        catch { }
                    });
                }
                WatchBridgeDirectory();
                ProcessPendingRequests();
                SelectionHookService.BridgeDirectory = _bridgeDirectory;
                if (!selfElevated)
                {
                    StartTrayIcon();
                    DesktopPet.Start();
                    DesktopRuntime.Start(_bridgeDirectory);
                    SelectionHookService.StartFromState();
                }

                // 划词捕获失败的可见化提示（托盘气泡）：日志对普通用户不可见，
                // 「划词毫无反应」需要能直接反馈给用户。托盘图标可能尚未创建，
                // 取不到时静默跳过，不影响主流程。
                SelectionHookService.UserNotifier = message =>
                {
                    try
                    {
                        NotifyIcon icon = _notifyIcon;
                        if (icon != null && IsHelperErrorNotificationEnabled())
                            icon.ShowBalloonTip(5000, HelperUiText.T("CX RAI 划词"), message, ToolTipIcon.Warning);
                    }
                    catch
                    {
                    }
                };
                if (!selfElevated) RemoteDeviceMonitor.Start(_bridgeDirectory, LaunchRemoteMainApp, RequestRemoteRefreshAsync);
                AppLifetimeMonitor.Start(_bridgeDirectory, CleanExit, SetMainWindowResident, () => !selfElevated && (RemoteDeviceMonitor.KeepAlive || DesktopRuntime.KeepAlive), LaunchRemoteMainApp);
                if (Array.Exists(commandArgs, arg => arg == "--autostart"))
                    LaunchMainApp();
                StartExeStampWatch();
                try
                {
                    // 记录自身 exe 构建时间，写入心跳供 UWP 侧比对版本
                    _helperBuildTicks = File.GetLastWriteTimeUtc(Process.GetCurrentProcess().MainModule.FileName).Ticks;
                }
                catch
                {
                }
                try
                {
                    SelectionHookService.Log("辅助进程启动（exe 构建时间 " +
                        File.GetLastWriteTime(Process.GetCurrentProcess().MainModule.FileName)
                        .ToString("yyyy-MM-dd HH:mm:ss") + "）");
                }
                catch
                {
                }
                // 常驻等待；由托盘"退出"或系统/包移除时回收
                _exitEvent.WaitOne();
                SelectionHookService.Shutdown();
                _watcher?.Dispose();
                _cancelWatcher?.Dispose();
                _fallbackTimer?.Dispose();
                _exeStampTimer?.Dispose();
            }
            return 0;
        }

        // Before v1.6.7.14 the main executable also ran as an elevated copy.
        // Ask that existing copy to retire itself, bounded to its recorded PID,
        // executable timestamp and this package's WindowsApps directory.
        private static void RetireLegacyElevatedHelper()
        {
            try
            {
                string json = CommandEngine.ReadFileWithRetry(Path.Combine(_bridgeDirectory, AdminHeartbeatFileName), 1);
                int legacyPid = CommandEngine.ReadJsonInt(json, "pid");
                long build = CommandEngine.ReadJsonLong(json, "build");
                if (legacyPid <= 0 || legacyPid == Process.GetCurrentProcess().Id || build <= 0) return;
                using (var legacy = Process.GetProcessById(legacyPid))
                    if (legacy.ProcessName != "CXRAIHelper") return;
                var package = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                if (package.Parent == null || !package.Parent.Name.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)) return;
                string identity = package.Name.Split('_')[0];
                string prefix = Path.Combine(package.Parent.FullName, identity + "_").Replace("'", "''");
                string script = "$p=Get-Process -Id " + legacyPid.ToString(CultureInfo.InvariantCulture) + " -ErrorAction SilentlyContinue; " +
                    "if($p -and $p.ProcessName -eq 'CXRAIHelper') { $f=$p.MainModule.FileName; " +
                    "if($f.StartsWith('" + prefix + "',[StringComparison]::OrdinalIgnoreCase) -and " +
                    "[IO.File]::GetLastWriteTimeUtc($f).Ticks -eq " + build.ToString(CultureInfo.InvariantCulture) + ") { Stop-Process -Id $p.Id -Force } }";
                string command = "powershell.exe -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                string id = "legacy-retire-" + legacyPid.ToString(CultureInfo.InvariantCulture);
                string path = Path.Combine(_bridgeDirectory, id + ".req.json");
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, "{\"id\":\"" + id + "\",\"command\":\"" + CommandEngine.EscapeJson(command) + "\",\"elevated\":true,\"timeoutMs\":10000}", System.Text.Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch { }
        }

        /// <summary>桥接目录的稳定散列（FNV-1a 64），用于生成互斥名。</summary>
        private static string BridgeDirectoryHash(string path)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                foreach (char c in path)
                {
                    hash ^= c;
                    hash *= 1099511628211UL;
                }
                return hash.ToString("X16");
            }
        }

        /// <summary>未处理异常/崩溃记录（写入 crash.log，位于桥接目录或子进程输出目录旁）。</summary>
        private static void LogCrash(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                string directory = _crashLogDirectory ?? Path.GetTempPath();
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                string message = (e?.ExceptionObject as Exception)?.ToString() ?? HelperUiText.T("未知崩溃");
                File.AppendAllText(
                    Path.Combine(directory, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine,
                    System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        /// <summary>
        /// UWP 设置通过 app-lifetime.json 同步此偏好；缺失（旧客户端/首次启动）时默认关闭，
        /// 避免常驻辅助进程绕过“辅助程序报错通知”复选框直接弹托盘气泡。
        /// </summary>
        private static bool IsHelperErrorNotificationEnabled()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_bridgeDirectory))
                    return false;
                string json = CommandEngine.ReadFileWithRetry(Path.Combine(_bridgeDirectory, "app-lifetime.json"), 2);
                return CommandEngine.ReadJsonBool(json, "helperErrorNotifications");
            }
            catch
            {
                return false;
            }
        }

        // ── 心跳：周期性写入 heartbeat.json，供 UWP 侧判断进程是否已在运行 ──

        private static void StartHeartbeat()
        {
            var thread = new Thread(() =>
            {
                while (!_exitEvent.WaitOne(5000))
                    WriteHeartbeat();
            })
            {
                IsBackground = true,
                Name = "CXRAIHelper-Heartbeat"
            };
            thread.Start();
        }

        private static long _helperBuildTicks;
        private static readonly object HeartbeatLock = new object();
        private static int _exiting;

        private static void WriteHeartbeat()
        {
            lock (HeartbeatLock)
            {
            if (Volatile.Read(ref _exiting) != 0) return;
            try
            {
                // 提权实例写独立的心跳文件：否则两个实例的 WriteAllText 会互相覆盖，
                // 且 UWP 侧无法区分"常驻辅助进程"与"提权副本"的存活状态。
                File.WriteAllText(Path.Combine(_bridgeDirectory,
                        IsSelfElevated() ? AdminHeartbeatFileName : HeartbeatFileName),
                    "{\"pid\":" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) +
                    ",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) +
                    "\",\"build\":" + _helperBuildTicks.ToString(CultureInfo.InvariantCulture) + "}",
                    System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        }

        // ── 系统托盘：常驻图标 + 打开/退出菜单（独立 STA 线程 + 消息泵）──

        private static bool _trayThreadStarted;

        private static void StartTrayIcon()
        {
            if (_trayThreadStarted)
                return;
            _trayThreadStarted = true;
            var thread = new Thread(TrayIconThreadMain)
            {
                IsBackground = true,
                Name = "CXRAIHelper-Tray"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private static NotifyIcon CreateNotifyIcon(ContextMenuStrip menu)
        {
            var icon = new NotifyIcon
            {
                Text = "CX RAI",
                Icon = LoadTrayIcon(),
                ContextMenuStrip = menu,
                Visible = true
            };
            // 单击托盘图标即打开 CX RAI（右键菜单由 ContextMenuStrip 提供）
            icon.MouseClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left)
                    LaunchMainApp();
            };
            return icon;
        }

        private static void TrayIconThreadMain()
        {
            try
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add(HelperUiText.T("打开 CX RAI"), null, (sender, args) => LaunchMainApp());
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(HelperUiText.T("退出"), null, async (sender, args) =>
                {
                    // 通知 UWP 应用一同退出（写入 shutdown 请求，UWP 轮询到后调用 Application.Current.Exit）
                    await RemoteDeviceMonitor.DisableAsync();
                    NotifyAppExitRequest();
                    // Give UWP a chance to publish its closed lease and exit gracefully.
                    // A package-scoped fallback covers an already suspended/crashed dispatcher.
                    ThreadPool.QueueUserWorkItem(_ => { EnsureMainAppExited(); AutomaticUpdateAgent.TryStart(_bridgeDirectory, true); CleanExit(); });
                });
                menu.Opening += (sender, args) =>
                {
                    // The bridge can change while this long-lived tray process stays running.
                    menu.Items[0].Text = HelperUiText.T("打开 CX RAI");
                    menu.Items[2].Text = HelperUiText.T("退出");
                };

                var quick = menu.Items.Add("问问RAI？", null, (sender, args) => QuickAskEntry.Open());
                var clipboard = menu.Items.Add("问剪贴板文字…", null, (sender, args) => { try { QuickAskEntry.Open(Clipboard.GetText()); } catch (Exception error) { MessageBox.Show(error.Message, "CX RAI"); } });
                menu.Opening += (sender, args) => quick.Visible = clipboard.Visible = QuickAskEntry.Enabled("tray");
                var keyMenu = new ToolStripMenuItem("快问快捷键");
                foreach (Keys key in new[] { Keys.None, Keys.Space, Keys.Q, Keys.R })
                {
                    var item = keyMenu.DropDownItems.Add(key == Keys.None ? "关闭" : "Ctrl+Alt+" + key);
                    item.Click += (sender, args) => ((TaskbarMessageWindow)_trayMessageWindow).SetQuickKey(key);
                }
                menu.Items.Add(keyMenu);

                _notifyIcon = CreateNotifyIcon(menu);
                // Explorer 重启（Win11 崩溃/重启 Explorer 并不少见）后托盘图标会消失：
                // 通过 TaskbarCreated 广播消息（消息窗口 + 消息泵）重建图标。
                // 重建而非 Visible 翻转：部分 Win11 构建对翻转响应异常，可能残留重复图标。
                _trayMessageWindow = new TaskbarMessageWindow(() =>
                {
                    try
                    {
                        NotifyIcon old = _notifyIcon;
                        _notifyIcon = null;
                        if (old != null)
                        {
                            try
                            {
                                old.Visible = false;
                                old.Dispose();
                            }
                            catch
                            {
                            }
                        }
                        _notifyIcon = CreateNotifyIcon(menu);
                        SelectionHookService.Log("检测到 Explorer 重启，托盘图标已重建");
                    }
                    catch
                    {
                    }
                });
                _ = _trayMessageWindow.Handle;
                StartResidentWindowEvents();
                Application.Run();
            }
            catch
            {
            }
            finally
            {
                try
                {
                    if (_notifyIcon != null)
                    {
                        _notifyIcon.Visible = false;
                        _notifyIcon.Dispose();
                    }
                }
                catch
                {
                }
                _notifyIcon = null;
                try { _exitEvent.Set(); } catch { }
            }
        }

        /// <summary>
        /// 干净退出：先经托盘线程移除图标（避免 Win11 通知区残留幽灵图标，
        /// 表现为"出现多个托盘图标"），再结束进程。供 helper:exit / exe 更新自检等
        /// 非托盘触发的退出路径使用。
        /// </summary>
        private static void CleanExit()
        {
            if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
            AutomaticUpdateAgent.TryStart(_bridgeDirectory, false);
            lock (HeartbeatLock)
            {
                try
                {
                    string heartbeat = Path.Combine(_bridgeDirectory, IsSelfElevated() ? AdminHeartbeatFileName : HeartbeatFileName);
                    string json = CommandEngine.ReadFileWithRetry(heartbeat, 1);
                    if (CommandEngine.ReadJsonInt(json, "pid") == Process.GetCurrentProcess().Id) File.Delete(heartbeat);
                }
                catch { }
            }
            AppLifetimeMonitor.Stop();
            DesktopRuntime.Stop();
            ResidentWorkerConnection.Stop();
            StopResidentWindowEvents();
            SelectionHookService.Shutdown();
            try
            {
                if (_trayMessageWindow != null && _trayMessageWindow.IsHandleCreated)
                {
                    _trayMessageWindow.BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            if (_notifyIcon != null)
                            {
                                _notifyIcon.Visible = false;
                                _notifyIcon.Dispose();
                                _notifyIcon = null;
                            }
                        }
                        catch
                        {
                        }
                        try
                        {
                            Application.ExitThread();
                        }
                        catch
                        {
                        }
                    }));
                    // 给托盘线程短暂时间完成清理
                    Thread.Sleep(300);
                }
            }
            catch
            {
            }
            try { _exitEvent.Set(); } catch { }
        }

        private static Form _trayMessageWindow;

        /// <summary>
        /// 接收系统广播消息的隐藏窗口（运行于托盘线程消息泵）：
        /// 监听 TaskbarCreated，Explorer 重启后重新注册托盘图标。
        /// </summary>
        private sealed class TaskbarMessageWindow : Form
        {
            private readonly Action _onTaskbarCreated;
            [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
            [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
            protected override void OnHandleCreated(EventArgs args)
            {
                base.OnHandleCreated(args);
                var saved = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\CXRAIHelper", "QuickAskKey", 0);
                if (saved is int key && key != 0) RegisterHotKey(Handle, 87, 0x4003, (uint)key);
            }
            internal void SetQuickKey(Keys key)
            {
                UnregisterHotKey(Handle, 87);
                if (key != Keys.None && !RegisterHotKey(Handle, 87, 0x4003, (uint)key)) { key = Keys.None; MessageBox.Show("快捷键被占用，请选择其他组合。", "CX RAI"); }
                Microsoft.Win32.Registry.SetValue(@"HKEY_CURRENT_USER\Software\CXRAIHelper", "QuickAskKey", (int)key);
            }
            protected override void OnHandleDestroyed(EventArgs args) { UnregisterHotKey(Handle, 87); base.OnHandleDestroyed(args); }

            public TaskbarMessageWindow(Action onTaskbarCreated)
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Width = 0;
                Height = 0;
                _onTaskbarCreated = onTaskbarCreated;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x312 && m.WParam.ToInt32() == 87) { QuickAskEntry.Open(); return; }
                if (m.Msg == TaskbarCreatedMessage)
                    _onTaskbarCreated();
                base.WndProc(ref m);
            }
        }

        /// <summary>TaskbarCreated 系统消息（Explorer 重启时向所有顶层窗口广播）。</summary>
        private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        private static Icon LoadTrayIcon()
        {
            try
            {
                // 优先使用嵌入的 CX RAI 软件图标（多尺寸 ICO）
                using (var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("CXRAIHelper.CXRAIHelper.ico"))
                {
                    if (stream != null)
                        return new Icon(stream);
                }
            }
            catch
            {
            }
            try
            {
                // 兜底：包内 Assets 目录的 StoreLogo（实际文件为 StoreLogo.scale-*.png）
                string assetsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");
                if (Directory.Exists(assetsDir))
                {
                    foreach (string png in Directory.GetFiles(assetsDir, "StoreLogo*.png"))
                    {
                        using (var bitmap = new Bitmap(png))
                            return Icon.FromHandle(bitmap.GetHicon());
                    }
                }
            }
            catch
            {
            }
            return SystemIcons.Application;
        }

        private static readonly object ResidentWindowLock = new object();
        private static IntPtr _residentWindow, _residentCoreWindow;
        private static uint _residentOwnerPid, _residentHostPid;
        private static readonly System.Collections.Generic.Dictionary<IntPtr, Tuple<uint, long, IntPtr>> ResidentShellStyles =
            new System.Collections.Generic.Dictionary<IntPtr, Tuple<uint, long, IntPtr>>();
        private static readonly string ResidentStyleMarker = "CXRAI.ResidentShell." + Guid.NewGuid().ToString("N");
        private static int _residentStyleSerial;
        private static IntPtr _residentEventHook;
        private static int _residentEventQueued;
        private delegate void ResidentWinEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);
        private static readonly ResidentWinEvent ResidentEventCallback = (hook, eventType, window, objectId, childId, thread, time) =>
        {
            try { ScheduleResidentWindowEvent(window, eventType, objectId, childId); }
            catch { } // No managed exception may escape a native event callback.
        };
        private static System.Threading.Timer _residentShellRetry;
        private static int _residentShellGeneration;
        private static int _trayExitRequested;
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);
        private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong32(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string name);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, ResidentWinEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);

        private static void StartResidentWindowEvents()
        {
            // Install on the tray's message-pump thread. Out-of-context hooks
            // need that pump; Helper's main thread waits on an exit event.
            // SKIPOWNPROCESS leaves every Helper/tray/pet window untouched.
            _residentEventHook = SetWinEventHook(0x8002, 0x8018, IntPtr.Zero, ResidentEventCallback, 0, 0, 2);
        }

        private static void StopResidentWindowEvents()
        {
            IntPtr hook = _residentEventHook;
            _residentEventHook = IntPtr.Zero;
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        }

        private static void ScheduleResidentWindowEvent(IntPtr window, uint eventType, int objectId, int childId)
        {
            // SHOW, PARENTCHANGE and UNCLOAKED can all expose a previously
            // hidden CoreWindow. Ignore child controls and our own HIDE events.
            if ((eventType != 0x8002 && eventType != 0x800F && eventType != 0x8018) || objectId != 0 || childId != 0) return;
            lock (ResidentWindowLock)
            {
                if (_residentCoreWindow == IntPtr.Zero || (window != _residentCoreWindow && window != _residentWindow) ||
                    Volatile.Read(ref _trayExitRequested) != 0 || Interlocked.Exchange(ref _residentEventQueued, 1) != 0) return;
                int generation = _residentShellGeneration;
                IntPtr core = _residentCoreWindow;
                uint owner = _residentOwnerPid;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        lock (ResidentWindowLock)
                        {
                            // An event queued before a tray reopen cannot hide
                            // that reopened window or act on a later close.
                            if (generation == _residentShellGeneration && core == _residentCoreWindow &&
                                Volatile.Read(ref _trayExitRequested) == 0)
                                SetMainWindowResident(true, core.ToInt64(), (int)owner);
                        }
                    }
                    finally { Volatile.Write(ref _residentEventQueued, 0); }
                });
            }
        }

        private static IntPtr ResidentTopWindow(IntPtr coreWindow)
        {
            IntPtr root = GetAncestor(coreWindow, 2); // GA_ROOT
            IntPtr owner = GetAncestor(coreWindow, 3); // GA_ROOTOWNER
            if ((root == IntPtr.Zero || root == coreWindow) && owner != IntPtr.Zero && owner != coreWindow)
            {
                var name = new System.Text.StringBuilder(64);
                GetClassName(owner, name, name.Capacity);
                if (name.ToString() == "ApplicationFrameWindow") return owner;
            }
            if (root == IntPtr.Zero || root == coreWindow)
            {
                // A hosted CoreWindow can temporarily be unparented during a shell transition.
                // Match its exact HWND rather than another window owned by the same process.
                IntPtr hosted = IntPtr.Zero;
                EnumWindows((candidate, parameter) =>
                {
                    var name = new System.Text.StringBuilder(64);
                    GetClassName(candidate, name, name.Capacity);
                    if (name.ToString() != "ApplicationFrameWindow" || !IsChild(candidate, coreWindow)) return true;
                    hosted = candidate;
                    return false;
                }, IntPtr.Zero);
                if (hosted != IntPtr.Zero) return hosted;
                uint contentOwner;
                GetWindowThreadProcessId(coreWindow, out contentOwner);
                IntPtr shellHost = ResidentShellViewController.GetHostWindow(coreWindow, contentOwner, GetPackageFamilyName() + "!App");
                if (shellHost != IntPtr.Zero) return shellHost;
            }
            return root == IntPtr.Zero ? coreWindow : root;
        }

        private static void SetResidentShellStyle(IntPtr window, bool resident)
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            if (!IsWindow(window) || pid == 0) return;
            long style = IntPtr.Size == 8 ? GetWindowLongPtr64(window, -20).ToInt64() : GetWindowLong32(window, -20);
            Tuple<uint, long, IntPtr> saved;
            bool tracked = ResidentShellStyles.TryGetValue(window, out saved) && saved.Item1 == pid &&
                GetProp(window, ResidentStyleMarker) == saved.Item3;
            if (resident)
            {
                if (!tracked)
                {
                    IntPtr identity = new IntPtr(Interlocked.Increment(ref _residentStyleSerial));
                    // HWNDs can be recycled inside the same ApplicationFrameHost PID.
                    // A window property dies with the HWND and fences that reuse too.
                    if (!SetProp(window, ResidentStyleMarker, identity)) return;
                    ResidentShellStyles[window] = Tuple.Create(pid, style & 0x40080L, identity);
                }
                style = (style | 0x80) & ~0x40000L; // WS_EX_TOOLWINDOW, without WS_EX_APPWINDOW.
                if (IntPtr.Size == 8) SetWindowLongPtr64(window, -20, new IntPtr(style));
                else SetWindowLong32(window, -20, (int)style);
            }
            else
            {
                ResidentShellStyles.Remove(window);
                if (!tracked) return;
                // Preserve other style changes made by Windows while it reparents
                // the CoreWindow. Only undo the two taskbar bits that we own.
                style = (style & ~0x40080L) | saved.Item2;
                if (IntPtr.Size == 8) SetWindowLongPtr64(window, -20, new IntPtr(style));
                else SetWindowLong32(window, -20, (int)style);
                RemoveProp(window, ResidentStyleMarker);
            }
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x37);
        }

        private static bool IsTrackedResidentWindow(IntPtr window, uint ownerPid)
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            Tuple<uint, long, IntPtr> saved;
            return IsWindow(window) && pid == ownerPid && ResidentShellStyles.TryGetValue(window, out saved) &&
                saved.Item1 == pid && GetProp(window, ResidentStyleMarker) == saved.Item3;
        }

        private static IntPtr ResidentHostWindow(IntPtr coreWindow)
        {
            IntPtr root = ResidentTopWindow(coreWindow);
            // Windows detaches and re-shows the cloaked CoreWindow after the
            // hosted frame is hidden. Keep the already authenticated frame;
            // do not mistake this transition for a new/unrelated host.
            if (root == coreWindow && coreWindow == _residentCoreWindow && _residentWindow != coreWindow &&
                IsTrackedResidentWindow(_residentWindow, _residentHostPid))
            {
                var name = new System.Text.StringBuilder(64);
                GetClassName(_residentWindow, name, name.Capacity);
                if (name.ToString() == "ApplicationFrameWindow") return _residentWindow;
            }
            return root;
        }

        private static void HideResidentWindowPair(IntPtr coreWindow, IntPtr host)
        {
            SetResidentShellStyle(host, true);
            if (coreWindow != host) SetResidentShellStyle(coreWindow, true);
            ShowWindowAsync(host, 0);
            // Hiding only the frame leaves WS_VISIBLE on its child. Once the
            // shell detaches it, that child becomes a top-level taskbar window.
            if (coreWindow != host) ShowWindowAsync(coreWindow, 0);
            SetResidentTaskbarVisible(host, false);
        }

        private static void SelectResidentHost(IntPtr host)
        {
            uint hostPid;
            GetWindowThreadProcessId(host, out hostPid);
            if (_residentWindow == host && _residentHostPid == hostPid) return;
            uint previousPid;
            GetWindowThreadProcessId(_residentWindow, out previousPid);
            if (_residentWindow != host && _residentWindow != _residentCoreWindow &&
                IsWindow(_residentWindow) && previousPid == _residentHostPid)
                SetResidentShellStyle(_residentWindow, false);
            _residentWindow = host;
            _residentHostPid = hostPid;
        }

        private static void ScheduleResidentShellCleanup(IntPtr coreWindow, IntPtr host, uint ownerPid)
        {
            _residentShellRetry?.Dispose();
            int generation = ++_residentShellGeneration;
            int attempts = 0;
            _residentShellRetry = new System.Threading.Timer(state =>
            {
                lock (ResidentWindowLock)
                {
                    if (generation != _residentShellGeneration) return;
                    uint pid;
                    GetWindowThreadProcessId(coreWindow, out pid);
                    if (_residentCoreWindow != coreWindow || _residentWindow != host || pid != ownerPid ||
                        !IsWindow(coreWindow) || Volatile.Read(ref _trayExitRequested) != 0)
                    { _residentShellRetry?.Dispose(); return; }
                    IntPtr currentHost = ResidentHostWindow(coreWindow);
                    if (currentHost != host)
                    {
                        var name = new System.Text.StringBuilder(64);
                        GetClassName(currentHost, name, name.Capacity);
                        if (currentHost != coreWindow && (name.ToString() != "ApplicationFrameWindow" || !IsChild(currentHost, coreWindow)))
                        { _residentShellRetry?.Dispose(); return; }
                        SelectResidentHost(currentHost);
                        host = currentHost;
                    }
                    uint hostPid;
                    GetWindowThreadProcessId(host, out hostPid);
                    if (!IsWindow(host) || hostPid != _residentHostPid) { _residentShellRetry?.Dispose(); return; }
                    HideResidentWindowPair(coreWindow, host);
                    if (++attempts >= 5) _residentShellRetry?.Dispose();
                }
            }, null, 120, 180);
        }

        [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        private class ShellTaskbarList { }

        [ComImport, Guid("56FDF342-FD6D-11D0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr window);
            void DeleteTab(IntPtr window);
            void ActivateTab(IntPtr window);
            void SetActiveAlt(IntPtr window);
        }

        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            // COM interfaces require the complete inherited vtable in order.
            void HrInit();
            void AddTab(IntPtr window);
            void DeleteTab(IntPtr window);
            void ActivateTab(IntPtr window);
            void SetActiveAlt(IntPtr window);
            void MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            void SetProgressValue(IntPtr window, ulong completed, ulong total);
            void SetProgressState(IntPtr window, uint state);
            void RegisterTab(IntPtr tab, IntPtr owner);
            void UnregisterTab(IntPtr tab);
        }

        private static void SetResidentTaskbarVisible(IntPtr window, bool visible)
        {
            // The immersive view can remain registered even after both native
            // windows are hidden and their taskbar tabs have been deleted.
            // Keep this independent from ITaskbarList failures during Explorer restart.
            ResidentShellViewController.SetVisible(_residentCoreWindow, _residentOwnerPid,
                window, _residentHostPid, GetPackageFamilyName() + "!App", visible);
            ITaskbarList taskbar = null;
            try
            {
                taskbar = (ITaskbarList)new ShellTaskbarList();
                taskbar.HrInit();
                // Hiding a hosted CoreWindow alone can leave its shell tab/thumbnail alive.
                if (visible) taskbar.AddTab(window);
                else
                {
                    // Registered UWP thumbnail tabs can survive DeleteTab even
                    // after the frame is hidden. Remove that registration too.
                    // Keep each operation independent while Explorer restarts.
                    var previews = taskbar as ITaskbarList3;
                    try { previews?.UnregisterTab(window); } catch { }
                    // A missing frame tab can throw on some Explorer versions. Still
                    // remove the core tab rather than skipping it with the outer catch.
                    try { taskbar.DeleteTab(window); } catch { }
                    // Shell versions differ: the tab can belong to the hosted core
                    // HWND or its ApplicationFrameWindow. Remove both exact handles.
                    uint corePid;
                    GetWindowThreadProcessId(_residentCoreWindow, out corePid);
                    if (_residentCoreWindow != window && IsWindow(_residentCoreWindow) && corePid == _residentOwnerPid)
                    {
                        try { previews?.UnregisterTab(_residentCoreWindow); } catch { }
                        taskbar.DeleteTab(_residentCoreWindow);
                    }
                }
            }
            catch { } // Explorer may be restarting; the native hide/restore still applies.
            finally
            {
                try { if (taskbar != null) Marshal.FinalReleaseComObject(taskbar); } catch { }
            }
        }

        private static void SetMainWindowResident(bool resident, long handle, int ownerPid)
        {
            if (Volatile.Read(ref _trayExitRequested) != 0) return;
            lock (ResidentWindowLock)
            {
                if (resident)
                {
                    IntPtr coreWindow = new IntPtr(handle);
                    uint windowPid;
                    GetWindowThreadProcessId(coreWindow, out windowPid);
                    // Never allow an arbitrary bridge handle to hide another application's window.
                    if (handle == 0 || windowPid != (uint)ownerPid || !IsWindow(coreWindow)) return;
                    IntPtr currentHost = ResidentHostWindow(coreWindow);
                    if (_residentCoreWindow == coreWindow && _residentWindow != IntPtr.Zero && currentHost != _residentWindow)
                    {
                        var name = new System.Text.StringBuilder(64);
                        GetClassName(currentHost, name, name.Capacity);
                        if (currentHost != coreWindow && (name.ToString() != "ApplicationFrameWindow" || !IsChild(currentHost, coreWindow))) return;
                    }
                    SelectResidentHost(currentHost);
                    _residentCoreWindow = coreWindow;
                    _residentOwnerPid = windowPid;
                    HideResidentWindowPair(coreWindow, _residentWindow);
                    ScheduleResidentShellCleanup(coreWindow, _residentWindow, windowPid);
                }
                else RestoreResidentWindow();
            }
        }

        private static void RestoreResidentWindow()
        {
            lock (ResidentWindowLock)
            {
                _residentShellRetry?.Dispose();
                _residentShellGeneration++;
                uint currentPid;
                GetWindowThreadProcessId(_residentCoreWindow, out currentPid);
                uint hostPid;
                GetWindowThreadProcessId(_residentWindow, out hostPid);
                IntPtr root = ResidentHostWindow(_residentCoreWindow);
                bool coreValid = IsWindow(_residentCoreWindow) && currentPid == _residentOwnerPid;
                if (coreValid) SetResidentShellStyle(_residentCoreWindow, false);
                if (_residentWindow != IntPtr.Zero && IsWindow(_residentWindow) &&
                    coreValid &&
                    root == _residentWindow && hostPid == _residentHostPid &&
                    (IsTrackedResidentWindow(_residentWindow, _residentHostPid) ||
                    _residentWindow == _residentCoreWindow || IsChild(_residentWindow, _residentCoreWindow) ||
                    GetAncestor(_residentCoreWindow, 2) == _residentWindow ||
                    GetAncestor(_residentCoreWindow, 3) == _residentWindow))
                {
                    if (_residentCoreWindow != _residentWindow)
                    {
                        ShowWindowAsync(_residentCoreWindow, 5); // SW_SHOW; protocol activation restores the hosted view.
                    }
                    SetResidentShellStyle(_residentWindow, false);
                    ShowWindowAsync(_residentWindow, 9); // SW_RESTORE before normal protocol activation.
                    SetResidentTaskbarVisible(_residentWindow, true);
                }
                _residentWindow = _residentCoreWindow = IntPtr.Zero;
                _residentOwnerPid = _residentHostPid = 0;
                ResidentShellStyles.Clear();
            }
        }

        private static async Task RequestRemoteRefreshAsync()
        {
            // AppService activates UWP without opening/restoring a window. No protocol fallback.
            if (Volatile.Read(ref _trayExitRequested) != 0 || !RemoteDeviceMonitor.KeepAlive) return;
            try
            {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                using (var connection = new Windows.ApplicationModel.AppService.AppServiceConnection())
                {
                    connection.AppServiceName = CXRemote.RemoteRefreshRequestPolicy.ServiceName;
                    connection.PackageFamilyName = GetPackageFamilyName();
                    if (await connection.OpenAsync().AsTask(deadline.Token) != Windows.ApplicationModel.AppService.AppServiceConnectionStatus.Success) return;
                    if (Volatile.Read(ref _trayExitRequested) != 0 || !RemoteDeviceMonitor.KeepAlive) return;
                    // No refresh cookie, bearer, path, account or tool parameters cross this channel.
                    await connection.SendMessageAsync(new Windows.Foundation.Collections.ValueSet { ["operation"] = "refresh" }).AsTask(deadline.Token);
                }
            }
            catch { } // No new credential revision -> yellow; genuine authentication failure -> red/stop.
        }

        private static async void LaunchRemoteMainApp()
        {
            // A remote wake is valid only while this helper still holds an unrevoked opt-in.
            // Pin the package: the machine-wide cxrai handler may belong to another installation.
            if (Volatile.Read(ref _trayExitRequested) != 0 || !RemoteDeviceMonitor.KeepAlive) return;
            string pfn = GetPackageFamilyName();
            if (string.IsNullOrEmpty(pfn)) return;
            try
            {
                RestoreResidentWindow();
                if (Volatile.Read(ref _trayExitRequested) != 0 || !RemoteDeviceMonitor.KeepAlive) return;
                await Windows.System.Launcher.LaunchUriAsync(new Uri("cxrai:open"),
                    new Windows.System.LauncherOptions { TargetApplicationPackageFamilyName = pfn });
            }
            catch { } // No generic protocol fallback that could open a different package.
        }

        internal static void LaunchMainApp()
        {
            if (Volatile.Read(ref _trayExitRequested) != 0) return;
            RestoreResidentWindow();
            try
            {
                Process.Start(new ProcessStartInfo("cxrai:open") { UseShellExecute = true });
                return;
            }
            catch
            {
            }
            try
            {
                string pfn = GetPackageFamilyName();
                if (!string.IsNullOrEmpty(pfn))
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + pfn + "!App") { UseShellExecute = false });
            }
            catch
            {
            }
        }

        /// <summary>
        /// 自身 exe 文件更新自检：周期比较进程启动时记录的文件修改时间与当前值，
        /// 被新构建覆盖（"编译后没变化"的典型原因——旧常驻进程一直占着）时自动退出，
        /// 应用下次启动即拉起新版本。普通构建 30 秒内自愈；提权实例无法被覆盖的场景
        /// 也由本检查兜底（文件一旦可写即退出）。
        /// </summary>
        private static DateTime _exeStampAtStartUtc;
        private static System.Threading.Timer _exeStampTimer;

        private static void StartExeStampWatch()
        {
            try
            {
                _exeStampAtStartUtc = File.GetLastWriteTimeUtc(Process.GetCurrentProcess().MainModule.FileName);
                _exeStampTimer = new System.Threading.Timer(
                    state => CheckExeStamp(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            }
            catch
            {
            }
        }

        /// <summary>
        /// 连续多少次读不到自身 exe 才判定为「已被删除」。
        /// 由 30 秒周期的 System.Threading.Timer 回调读改写，因此用
        /// Interlocked/Volatile 访问（见 CheckExeStamp）。
        /// </summary>
        private static int _exeMissingChecks;

        private static void CheckExeStamp()
        {
            try
            {
                string path = Process.GetCurrentProcess().MainModule.FileName;

                // 升级自愈：包升级/卸载后 WindowsApps 下的旧版本目录
                // （<包名>_<版本>_<架构>__<发布者>）会被整体删除，本进程仍在运行但
                // 自身 exe 已不存在。此时继续常驻会一直占用桥接目录与单例互斥
                // （互斥名由桥接目录派生，升级前后不变），新版本拉起的辅助进程会被
                // 判定为「已有实例」而直接退出——表现为升级后划词钩子不再运行，
                // 只能手动结束进程才恢复。这里检测到 exe 消失即干净退出，让位给新实例。
                // 必须容忍「暂时读不到」：以管理员身份运行时，WindowsApps 目录的 ACL
                // （TrustedInstaller 所有权与特殊权限）会让 File.Exists 间歇性返回 false。
                // 若据此立即退出，提权辅助进程就会每 30 秒自杀一次——现象是「一开管理员
                // 模式 helper 就不断消失」，而事件日志里没有任何崩溃记录。
                if (!File.Exists(path))
                {
                    int missing = Interlocked.Increment(ref _exeMissingChecks);
                    if (missing < 3)
                    {
                        SelectionHookService.Log("辅助程序文件暂不可读（第 " + missing + " 次），本次不退出");
                        return;
                    }
                    SelectionHookService.Log("辅助程序文件已不存在（包已升级或卸载），退出旧实例");
                    CleanExit();
                    Environment.Exit(0);
                    return;
                }
                Interlocked.Exchange(ref _exeMissingChecks, 0);

                // 启动时若读不到时间戳（_exeStampAtStartUtc 为默认值），任何真实时间都会
                // 大于它，判定会恒真——提权实例随即自杀。启动时间戳无效时不做「被替换」判定。
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (_exeStampAtStartUtc != DateTime.MinValue && stamp > _exeStampAtStartUtc.AddSeconds(10))
                {
                    SelectionHookService.Log("检测到辅助程序文件已被新构建替换，退出旧实例");
                    CleanExit();
                    Environment.Exit(0);
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 后台进程使用独立 AppUserModelID；只有真正显示的划词结果窗口
        /// 单独设置主应用身份，避免托盘和消息泵维持主窗口的任务栏分组。
        /// </summary>
        private static void ApplyAppUserModelId(string packageFamilyName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(packageFamilyName))
                    return;
                HelperTaskbarIdentity.Initialize(packageFamilyName);
            }
            catch
            {
            }
        }

        internal static bool ApplyResultWindowIdentity(IntPtr window)
        {
            return HelperTaskbarIdentity.SetResultWindow(window, GetPackageFamilyName());
        }

        internal static bool ApplyBackgroundWindowIdentity(IntPtr window)
        {
            return HelperTaskbarIdentity.SetBackgroundWindow(window, GetPackageFamilyName());
        }

        /// <summary>从桥接目录推导包系列名（%LOCALAPPDATA%\Packages\&lt;PFN&gt;\LocalCache\CommandBridge）。</summary>
        private static string GetPackageFamilyName()
        {
            try
            {
                var localCache = new DirectoryInfo(_bridgeDirectory).Parent;
                return localCache?.Parent?.Name ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// 托盘"退出"时通知 UWP 应用一同退出：
        /// 原子写入 shutdown.req.json（先写 .tmp 再改名），UWP 侧轮询到后调用
        /// Application.Current.Exit()。应用挂起时请求保留，恢复/下次启动即生效。
        /// </summary>
        private static void NotifyAppExitRequest()
        {
            Interlocked.Exchange(ref _trayExitRequested, 1);
            DesktopRuntime.Revoke();
            try
            {
                string path = Path.Combine(_bridgeDirectory, "shutdown.req.json");
                string tmpPath = path + ".tmp";
                string lease = CommandEngine.ReadFileWithRetry(Path.Combine(_bridgeDirectory, "app-lifetime.json"), 2);
                int pid = CommandEngine.ReadJsonInt(lease, "pid");
                string json = "{\"pid\":" + pid + ",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}";
                File.WriteAllText(tmpPath, json, System.Text.Encoding.UTF8);
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch
                {
                }
                File.Move(tmpPath, path);
            }
            catch
            {
            }
        }

        private static void EnsureMainAppExited()
        {
            // UWP may be suspended and unable to consume the bridge request. Limit the
            // fallback to the executable in this helper's own installed package.
            try
            {
                string packageDirectory = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar);
                Thread.Sleep(1500);
                foreach (Process process in Process.GetProcessesByName("CX RAI"))
                {
                    try
                    {
                        string executable = process.MainModule?.FileName;
                        if (string.Equals(Path.GetDirectoryName(executable)?.TrimEnd(Path.DirectorySeparatorChar),
                            packageDirectory, StringComparison.OrdinalIgnoreCase))
                            process.Kill();
                    }
                    catch
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch
            {
            }
        }

        // ── 开机自启：普通模式用 HKCU Run 注册表键（无 UAC）；管理员模式用计划任务 /RL HIGHEST ──

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "CXRAIHelper";

        /// <summary>启动时自愈：清理旧版残留，并确保已开启的自启用当前路径重建。</summary>
        private static void EnsureAutoStartTask()
        {
            try
            {
                {
                    // 普通模式：清理可能残留的计划任务
                    var cleanup = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + AutoStartTaskName + "\" /F")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (Process process = Process.Start(cleanup))
                        process.WaitForExit(10000);
                }
            }
            catch
            {
            }
            try
            {
                if (IsAutoStartEnabled())
                    SetAutoStartEnabled(true);
            }
            catch
            {
            }
        }

        /// <summary>开启/关闭普通权限开机自启。</summary>
        private static string SetAutoStartEnabled(bool enabled)
        {

            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                        return HelperUiText.T("无法访问开机自启注册表项。");
                    if (enabled)
                    {
                        string exePath = Process.GetCurrentProcess().MainModule.FileName;
                        key.SetValue(RunValueName, "\"" + exePath + "\" --autostart", Microsoft.Win32.RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                return HelperUiText.T("操作开机自启失败：") + ex.Message;
            }
            // 普通模式/关闭：清除计划任务（避免管理员模式的最高权限任务残留）
            RemoveAutoStartTaskOnly();
            return null;
        }

        /// <summary>创建 ONLOGON 计划任务（最高权限），返回 null 表示成功。</summary>
        private static string SetAutoStartTask()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                var startInfo = new ProcessStartInfo("schtasks.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    Arguments = string.Format(CultureInfo.InvariantCulture,
                        "/Create /TN \"{0}\" /TR \"\\\"{1}\\\" --autostart\" /SC ONLOGON /RL HIGHEST /F",
                        AutoStartTaskName, exePath)
                };
                using (Process process = Process.Start(startInfo))
                {
                    process.WaitForExit(15000);
                    if (process.ExitCode != 0)
                        return HelperUiText.T("创建开机自启任务失败（错误码 ") + process.ExitCode + "）。";
                }
                return null;
            }
            catch (Exception ex)
            {
                return HelperUiText.T("创建开机自启任务失败：") + ex.Message;
            }
        }

        /// <summary>清除两种自启入口（注册表 Run 与计划任务）。</summary>
        private static void RemoveAutoStartTask()
        {
            RemoveRegistryAutoStart();
            RemoveAutoStartTaskOnly();
        }

        /// <summary>仅清除计划任务入口（保留注册表 Run）。</summary>
        private static void RemoveAutoStartTaskOnly()
        {
            try
            {
                var startInfo = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + AutoStartTaskName + "\" /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process process = Process.Start(startInfo))
                    process.WaitForExit(10000);
            }
            catch
            {
            }
        }

        private static void RemoveRegistryAutoStart()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    key?.DeleteValue(RunValueName, false);
            }
            catch
            {
            }
        }

        /// <summary>开机自启是否开启（注册表 Run 或计划任务任一存在）。</summary>
        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    if (key?.GetValue(RunValueName) != null)
                        return true;
            }
            catch
            {
            }
            try
            {
                var startInfo = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + AutoStartTaskName + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process process = Process.Start(startInfo))
                {
                    process.WaitForExit(10000);
                    return process.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        // ── 桥接监听 ──

        /// <summary>
        /// 处理监听器建立前就已写入的请求（UWP 侧可能在进程启动瞬间写入请求，
        /// FileSystemWatcher 不会为已存在文件触发事件）。
        /// </summary>
        private static void ProcessPendingRequests()
        {
            try
            {
                foreach (string requestFile in Directory.GetFiles(_bridgeDirectory, "*.req.json"))
                    OnRequestFileCreated(null, new FileSystemEventArgs(WatcherChangeTypes.Created, _bridgeDirectory, Path.GetFileName(requestFile)));
            }
            catch
            {
            }
        }

        private static void WatchBridgeDirectory()
        {
            _watcher = new FileSystemWatcher(_bridgeDirectory, "*.req.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                // 大缓冲 + 兜底轮询：长命令（PowerShell 等）执行期间回调线程被占用，
                // 事件积压溢出会导致 watcher 静默失效、所有桥接请求无人处理（UWP 侧表现为超时）
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnRequestFileCreated;
            _watcher.Changed += OnRequestFileCreated;
            _watcher.Error += OnWatcherError;

            _cancelWatcher = new FileSystemWatcher(_bridgeDirectory, "*.cancel.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true
            };
            _cancelWatcher.Created += OnCancelFileCreated;
            _cancelWatcher.Changed += OnCancelFileCreated;
            _cancelWatcher.Error += OnWatcherError;

            // 兜底轮询：即使 watcher 完全失效，请求也会在几秒内被处理
            _fallbackTimer = new System.Threading.Timer(_ => FallbackScan(), null, 5000, 5000);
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
            FallbackScan();
        }

        /// <summary>周期兜底：直接扫描桥接目录处理遗留的请求/取消文件。</summary>
        private static void FallbackScan()
        {
            ProcessPendingRequests();
            try
            {
                foreach (string cancelFile in Directory.GetFiles(_bridgeDirectory, "*.cancel.json"))
                    OnCancelFileCreated(null, new FileSystemEventArgs(
                        WatcherChangeTypes.Created, _bridgeDirectory, Path.GetFileName(cancelFile)));
            }
            catch
            {
            }
        }

        /// <summary>
        /// 收到取消请求：若是本进程正在执行的命令则终止；否则是提权命令，转发给提权实例。
        /// </summary>
        private static void OnCancelFileCreated(object sender, FileSystemEventArgs e)
        {
            if (!_processingFiles.TryAdd(e.FullPath, 0))
                return; // 另一扫描线程正在处理该文件
            try
            {
                string cancelJson = CommandEngine.ReadFileWithRetry(e.FullPath, 3);
                if (string.IsNullOrWhiteSpace(cancelJson))
                    return;
                string id = ReadJsonId(cancelJson);
                if (string.IsNullOrEmpty(id))
                    return;

                // Always remember the cancellation locally, even before a request arrives.
                // A command not running here may be queued locally or in the admin worker.
                if (!CommandEngine.TryCancelRunning(id)) ForwardToAdmin(e.FullPath);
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
            // Lifecycle requests belong to the UWP shutdown watcher. The command
            // watcher must leave them intact, including its finally cleanup path.
            if (string.Equals(Path.GetFileName(e.FullPath), "shutdown.req.json", StringComparison.OrdinalIgnoreCase)) return;
            // 专属迁移请求由旧版提权副本执行；新版不得抢走或删除它。
            if (Path.GetFileName(e.FullPath).StartsWith("legacy-retire-", StringComparison.Ordinal)) return;
            if (!_processingFiles.TryAdd(e.FullPath, 0))
                return; // 另一扫描线程正在处理该文件
            try
            {
                // 等待文件写完（UWP 侧 FileIO.WriteTextAsync 完成后才出现，但加一道保险）
                string requestJson = CommandEngine.ReadFileWithRetry(e.FullPath, 3);
                if (string.IsNullOrWhiteSpace(requestJson))
                    return;

                var request = CommandEngine.ParseRequest(requestJson);
                if (string.IsNullOrEmpty(request.Id))
                    return;

                // S1：两个实例的桥接目录相同（runas 会继承 PACKAGE_FAMILY_NAME），
                // 若都处理普通请求，同一条命令会被执行两次——_processingFiles 是
                // 进程内的，挡不住另一个进程。这里让职责互斥：提权实例只处理
                // elevated，其余一律交给非提权实例（它持有划词钩子等长期状态）。
                if (IsSelfElevated() && !request.Elevated)
                    return;

                if (request.Elevated)
                {
                    // 辅助进程本身已持有管理员令牌（UAC 已禁用/以管理员身份启动）：
                    // 系统已授予完整权限，直接以管理员权限执行，无需拉起提权实例或弹 UAC
                    if (IsSelfElevated())
                    {
                        WriteResponse(request.Id, CommandEngine.Execute(request));
                        return;
                    }
                    // 否则：确保提权实例在运行（首次弹 UAC），再移动请求交给它；
                    // 拉起失败（用户拒绝等）时立即返回明确错误，避免挂起等待
                    // CXRAIHelperAdmin 监听 admin 子目录，就绪后原子移动请求。
                    string launchError = EnsureAdminWorkerStartedWithError();
                    if (launchError != null)
                    {
                        WriteResponse(request.Id, new CommandResponse
                        {
                            Id = request.Id,
                            Error = launchError
                        }.Serialize());
                    }
                    if (launchError == null)
                        ForwardToAdmin(e.FullPath);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(request.Action))
                {
                    // 控制类动作（开机自启等）由常驻进程直接处理，无需提权
                    WriteResponse(request.Id, ExecuteAction(request));
                    return;
                }

                WriteResponse(request.Id, CommandEngine.Execute(request));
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

        /// <summary>执行控制类动作（autostart 等），不启动命令进程。</summary>
        private static string ExecuteAction(CommandRequest request)
        {
            var response = new CommandResponse { Id = request.Id };
            switch ((request.Action ?? string.Empty).ToLowerInvariant())
            {
                case "backdrop:enable":
                    response.Error = NativeBackdropController.Enable(request.State, GetPackageFamilyName());
                    break;
                case "resident:prepare":
                    if (!ResidentWorkerConnection.PrepareAsync(GetPackageFamilyName(), _bridgeDirectory).GetAwaiter().GetResult())
                        response.Error = HelperUiText.T("后台服务未能启动，请重新打开 CX RAI 后重试。");
                    break;
                case "remote:directory-identity":
                    try { response.Stdout = CXRemote.RemoteJson.Encode(RemoteDirectoryInspector.Read(request.Cwd)); }
                    catch { response.Error = "Stable local directory identity unavailable"; }
                    break;
                case "autostart:set":
                    response.Error = SetAutoStartEnabled(request.Enabled);
                    response.Enabled = request.Enabled;
                    break;
                case "autostart:get":
                    response.Enabled = IsAutoStartEnabled();
                    break;
                case "selection:set":
                    try
                    {
                        SelectionHookService.ApplyState(request.Explain, request.Translate);
                    }
                    catch (Exception ex)
                    {
                        response.Error = HelperUiText.T("划词功能设置失败：") + ex.Message;
                    }
                    response.Explain = SelectionHookService.ExplainEnabled;
                    response.Translate = SelectionHookService.TranslateEnabled;
                    // 同步等待钩子就绪后再上报状态：ApplyState 把安装丢到线程池后立即返回，
                    // 此处若直接读 IsRunning，几乎必然在钩子装好之前拿到 false，
                    // UWP 设置页据此误报「划词钩子未在运行」并把用户引向重启应用。
                    // 等待上限 1.5 秒：钩子安装通常在 100ms 内完成，超时即按当前状态上报，
                    // 避免长时间占用动作通道（其他命令会排在后面）
                    response.Running = SelectionHookService.EnsureHookReady(1500);
                    break;
                case "selection:get":
                    try
                    {
                        SelectionHookService.LoadState();
                    }
                    catch
                    {
                    }
                    response.Explain = SelectionHookService.ExplainEnabled;
                    response.Translate = SelectionHookService.TranslateEnabled;
                    // 查询即自愈：功能已开启但钩子未运行（旧实例残留、看门狗摘钩后的
                    // 窗口期、安装失败残留等）时重新安装，避免「未运行」状态长期固化。
                    response.Running = SelectionHookService.EnsureHookReady(1500);
                    break;
                case "admin:warm":
                    // 预热提权实例：权限确认阶段提前弹 UAC，命令真正执行时提权实例已就绪
                    EnsureAdminWorkerStartedWithError();
                    break;
                case "adminmode:set":
                    SetAdminModeEnabled(request.Enabled);
                    response.Enabled = IsAdminModeEnabled();
                    break;
                case "adminmode:get":
                    response.Enabled = IsAdminModeEnabled();
                    break;
                case "pet:set":
                    // 桌面宠物状态（hello/chat/desktop/idle/hide），失败静默不影响命令流程
                    DesktopPet.SetState(request.State);
                    break;
                case "pet:config":
                    // 桌面宠物配置（开关/大小/始终置顶/点击行为/气泡样式/动态效果）
                    DesktopPet.Configure(request.Enabled, request.Size, request.AlwaysOnTop,
                        request.ClickAction, request.BubbleCorner, request.AnimEnabled, request.Appearance);
                    break;
                case "pet:bubble":
                    // 桌宠闲话气泡：在宠物旁边显示，数秒后淡出
                    DesktopPet.ShowBubble(request.Text);
                    break;
                case "helper:exit":
                    // 版本退役：应用检测到本进程是旧包残留时请求退出；
                    // 请求文件由调用方 finally 删除，进程随即干净退出（含托盘图标清理）
                    SelectionHookService.Log("收到版本退役请求，退出辅助进程");
                    CleanExit();
                    break;
                case "update:verify":
                    response.Error = AutomaticUpdateAgent.VerifyPending(_bridgeDirectory);
                    break;
                case "update:open-setup":
                    try { response.Stdout = UpdatePackageVerifier.OpenManualSetup(_bridgeDirectory, request); }
                    catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { response.Stdout = "cancelled"; }
                    catch (InvalidDataException) { response.Error = "invalid-setup"; }
                    catch (Exception) { response.Error = "setup-unavailable"; }
                    break;
                case "update:arm":
                    if (!AutomaticUpdateAgent.TryStart(_bridgeDirectory, false, true, request.State)) response.Error = "Update is not ready or the app is busy";
                    break;
                default:
                    response.Error = HelperUiText.T("未知操作：") + request.Action;
                    break;
            }
            return response.Serialize();
        }

        private static void WriteResponse(string id, string responseJson)
        {
            string responsePath = Path.Combine(_bridgeDirectory, id + ".resp.json");
            CommandEngine.WriteFileWithRetry(responsePath, responseJson, 5);
        }

        /// <summary>把请求/取消文件移动到提权实例的监听目录（同卷 File.Move 为原子操作）。</summary>
        private static void ForwardToAdmin(string filePath)
        {
            try
            {
                Directory.CreateDirectory(CommandEngine.AdminDirectory);
                string target = Path.Combine(CommandEngine.AdminDirectory, Path.GetFileName(filePath));
                if (File.Exists(target))
                    File.Delete(target);
                File.Move(filePath, target);
            }
            catch
            {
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

        // ── 提权实例（CXRAIHelperAdmin.exe）拉起 ──

        /// <summary>
        /// 确保提权实例在运行；返回 null 表示就绪（可转发请求），
        /// 否则返回给 UWP 侧的明确错误（用户拒绝/提权实例缺失等）——
        /// 避免请求转进 admin 目录后无人执行导致挂起 48 秒。
        /// </summary>
        private static string EnsureAdminWorkerStartedWithError()
        {
            try
            {
                if (IsAdminWorkerRunning())
                    return null;

                // 用户最近拒绝了 UAC：静默窗口内直接返回拒绝错误，不再重复弹窗
                if (DateTimeOffset.UtcNow - _adminLaunchDeniedUtc < AdminLaunchDeniedWindow)
                    return HelperUiText.T("用户拒绝了系统授权，无法以管理员权限执行。");

                // 上次拉起未获得提权（UAC 被禁用/账户受限）：标记有效期内返回明确错误
                string denialMarker = Path.Combine(CommandEngine.AdminDirectory, "elevation_denied.json");
                if (File.Exists(denialMarker))
                {
                    string markerJson = CommandEngine.ReadFileWithRetry(denialMarker, 2);
                    string markerTimeText = markerJson != null ? ReadHeartbeatTime(markerJson) : string.Empty;
                    if (DateTimeOffset.TryParse(markerTimeText, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out DateTimeOffset markerTime))
                    {
                        if (DateTimeOffset.UtcNow - markerTime < AdminLaunchDeniedWindow)
                            return HelperUiText.T("系统 UAC 已被禁用或当前账户无法提权，无法以管理员权限执行。");
                    }
                    // 标记过期：清除后重试拉起（用户可能已重新启用 UAC）
                    try
                    {
                        File.Delete(denialMarker);
                    }
                    catch
                    {
                    }
                }

                // 拉起正在进行（用户正在 UAC 上确认）：转发等待提权实例就绪
                if (DateTimeOffset.UtcNow - _lastAdminLaunchAttemptUtc < AdminLaunchThrottle)
                    return null;

                _lastAdminLaunchAttemptUtc = DateTimeOffset.UtcNow;
                string adminExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CXRAIHelperAdmin.exe");
                if (!File.Exists(adminExePath))
                    return HelperUiText.T("提权辅助进程不可用（CXRAIHelperAdmin.exe 缺失）。");

                var startInfo = new ProcessStartInfo(adminExePath)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = ElevatedArgument
                };
                try
                {
                    // UAC 弹出：用户确认后提权实例常驻；已提权时直接启动不弹窗
                    using (Process process = Process.Start(startInfo))
                    {
                    }
                    LogAdmin("提权实例已拉起（runas）");
                    return null;
                }
                catch (Exception ex)
                {
                    // 典型为 Win32Exception 1223（用户拒绝 UAC）
                    _adminLaunchDeniedUtc = DateTimeOffset.UtcNow;
                    LogAdmin("提权实例拉起失败：" + ex.GetType().Name + "：" + ex.Message);
                    return HelperUiText.T("用户拒绝了系统授权，无法以管理员权限执行。");
                }
            }
            catch (Exception ex)
            {
                LogAdmin("提权检查异常：" + ex.Message);
                return HelperUiText.T("提权实例启动失败：") + ex.Message;
            }
        }

        /// <summary>当前辅助进程是否本身持有管理员（提权）令牌。</summary>
        private static bool IsSelfElevated()
        {
            try
            {
                using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    var principal = new System.Security.Principal.WindowsPrincipal(identity);
                    return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        // ── 管理员模式（始终以管理员权限运行辅助程序）──

        /// <summary>读取管理员模式状态（adminmode.json）。</summary>
        private static bool IsAdminModeEnabled()
        {
            try
            {
                string path = Path.Combine(_bridgeDirectory, AdminModeStateFileName);
                if (!File.Exists(path))
                    return false;
                string json = CommandEngine.ReadFileWithRetry(path, 2);
                return json != null && CommandEngine.ReadJsonBool(json, "enabled");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>持久化管理员模式；管理员执行进程仅在获准执行命令时启动。</summary>
        private static void SetAdminModeEnabled(bool enabled)
        {
            try
            {
                string statePath = Path.Combine(_bridgeDirectory, AdminModeStateFileName);
                if (enabled)
                    CommandEngine.WriteFileWithRetry(statePath, "{\"enabled\":true}", 3);
                else if (File.Exists(statePath))
                    File.Delete(statePath);
            }
            catch
            {
            }

            // 更新开机自启路径，始终使用普通用户启动。
            try
            {
                SyncAutoStartPrivilege();
            }
            catch
            {
            }

        }

        /// <summary>更新已启用的开机自启路径。</summary>
        private static void SyncAutoStartPrivilege()
        {
            if (!IsAutoStartEnabled())
                return;
            SetAutoStartEnabled(true);
        }

        /// <summary>提权链路诊断日志（桥接目录 admin.log）。</summary>
        private static void LogAdmin(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(_bridgeDirectory, "admin.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine,
                    System.Text.Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static bool IsAdminWorkerRunning()
        {
            try
            {
                string path = Path.Combine(CommandEngine.AdminDirectory, AdminHeartbeatFileName);
                if (!File.Exists(path))
                    return false;
                string json = CommandEngine.ReadFileWithRetry(path, 2);
                if (string.IsNullOrEmpty(json))
                    return false;
                string timeText = ReadHeartbeatTime(json);
                // 心跳必须新鲜且 elevated=true 才算就绪：
                // runas 在 UAC 禁用/账户受限时会静默降级为普通令牌，
                // 非提权实例不能执行提权命令（会报"没权限"）
                if (DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time) &&
                    DateTimeOffset.UtcNow - time < AdminHeartbeatFreshWindow &&
                    CommandEngine.ReadJsonBool(json, "elevated") &&
                    CommandEngine.ReadJsonInt(json, "pid") > 0)
                {
                    using (var worker = Process.GetProcessById(CommandEngine.ReadJsonInt(json, "pid")))
                        return !worker.HasExited && worker.ProcessName == "CXRAIHelperAdmin";
                }
            }
            catch
            {
            }
            return false;
        }

        private static string ReadHeartbeatTime(string json)
        {
            string needle = "\"time\"";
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
    }
}
