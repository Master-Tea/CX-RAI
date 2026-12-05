using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;

namespace CXRAIHelper
{
    /// <summary>
    /// 划词弹窗配色：跟随系统深/浅色设置（设置 → 个性化 → 颜色 → 选择默认应用模式）。
    /// 每次显示窗体前读取，切换系统主题后下一次划词立即生效，无需监听变更消息。
    /// </summary>
    internal static class SelectionTheme
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>系统当前是否为深色模式（读取失败时按浅色处理）。</summary>
        public static bool IsDarkMode()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    if (key?.GetValue("AppsUseLightTheme") is int value)
                        return value == 0;
                }
            }
            catch
            {
            }
            return false;
        }

        public static Color WindowBack(bool dark)
        {
            return dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(252, 252, 252);
        }

        public static Color PanelBack(bool dark)
        {
            return dark ? Color.FromArgb(43, 43, 43) : Color.White;
        }

        public static Color ContentBack(bool dark)
        {
            return dark ? Color.FromArgb(24, 24, 24) : SystemColors.Window;
        }

        public static Color TextColor(bool dark)
        {
            return dark ? Color.FromArgb(232, 232, 232) : Color.FromArgb(28, 28, 28);
        }

        public static Color BorderColor(bool dark)
        {
            return dark ? Color.FromArgb(74, 74, 74) : Color.FromArgb(200, 210, 220);
        }

        public static Color AccentColor(bool dark)
        {
            return dark ? Color.FromArgb(96, 170, 240) : Color.FromArgb(0, 120, 215);
        }

        public static Color HoverBack(bool dark)
        {
            return dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(232, 243, 253);
        }

        public static Color SubtleBack(bool dark)
        {
            return dark ? Color.FromArgb(52, 52, 52) : Color.FromArgb(235, 235, 235);
        }
    }

    /// <summary>
    /// 划词弹窗的高 DPI 适配辅助。
    ///
    /// 进程按 app.manifest 声明保持「系统级 DPI 感知」（不使用 PerMonitorV2：Win11 上
    /// PerMonitorV2 与桌宠的 UpdateLayeredWindow 图层窗口存在已知合成器问题）。系统级
    /// 感知下 Windows 统一按系统 DPI 虚拟化窗口坐标系，因此这里同样以系统 DPI 为基准
    /// 换算尺寸，与系统渲染保持一致。
    ///
    /// 关键：这些划词窗体全部由代码创建（没有设计器生成的 InitializeComponent），
    /// ContainerControl.AutoScaleDimensions 保持默认的空值，WinForms 的自动缩放因此
    /// 实际不会生效（缩放系数退化为 1.0）。在 200% 缩放的屏幕上，字体按 192 DPI 渲染
    /// （9pt ≈ 24px 高），而按钮/窗体的硬编码像素尺寸仍是 96 DPI 的值（28px 高的按钮装
    /// 不下 24px 的文字），表现为「按钮显示不全 / 文字被裁掉」；定位代码里的像素常量
    /// 同样偏小，会把窗口推到屏幕外。所有这类尺寸统一经本类换算。
    /// </summary>
    internal static class SelectionDpi
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private static readonly Lazy<int> _systemDpi = new Lazy<int>(ProbeSystemDpi);

        /// <summary>系统 DPI（96 = 100%，192 = 200%）。</summary>
        public static int SystemDpi => _systemDpi.Value;

        /// <summary>系统缩放系数（1.0 = 100%）。</summary>
        public static float Factor => SystemDpi / 96f;

        /// <summary>按系统缩放系数换算像素长度（用于尺寸、定位常量）。</summary>
        public static int Scale(int value)
        {
            return (int)Math.Round(value * Factor, MidpointRounding.AwayFromZero);
        }

        /// <summary>按系统缩放系数换算尺寸。</summary>
        public static Size Scale(Size size)
        {
            return new Size(Scale(size.Width), Scale(size.Height));
        }

        /// <summary>按系统缩放系数换算内边距 / 外边距。</summary>
        public static Padding Scale(Padding padding)
        {
            return new Padding(
                Scale(padding.Left), Scale(padding.Top), Scale(padding.Right), Scale(padding.Bottom));
        }

        private static int ProbeSystemDpi()
        {
            try
            {
                uint dpi = GetDpiForSystem(); // Win10 1607+
                if (dpi >= 96 && dpi <= 768)
                    return (int)dpi;
            }
            catch
            {
                // 低于 Win10 1607 的系统没有该导出：回退到设备上下文的 DPI
            }
            try
            {
                using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (graphics != null && graphics.DpiX >= 96)
                        return (int)Math.Round(graphics.DpiX);
                }
            }
            catch
            {
            }
            return 96;
        }
    }

    /// <summary>
    /// 系统全局划词解释 / 划词翻译：
    ///   • WH_MOUSE_LL 低级鼠标钩子检测文本选区（拖选松开 / 双击）
    ///   • 首选 UI Automation 读取选区文本（只读，不干扰目标应用）；
    ///     不可用时只读取用户主动复制的新文本，不模拟按键，不覆盖剪贴板
    ///   • 在光标附近显示浮动操作条（解释 / 翻译）
    ///   • 通过 CommandBridge\Selection\ 文件通道请求 UWP 主应用生成结果，
    ///     轮询响应后在浮动结果窗口中展示
    /// 钩子线程是唯一的 UI 线程：钩子回调、操作条与结果窗口全部运行于其上。
    /// </summary>
    internal static class SelectionHookService
    {
        public static string BridgeDirectory;

        private const int WhMouseLowLevel = 14;
        private const int WmLeftButtonDown = 0x0201;
        private const int WmLeftButtonUp = 0x0202;
        private const int WmLeftButtonDoubleClick = 0x0203;
        private const int WmRightButtonDown = 0x0204;
        private const int WmMiddleButtonDown = 0x0207;
        private const int WmXButtonDown = 0x020B;

        private static IntPtr _hook = IntPtr.Zero;
        private static LowLevelMouseProc _proc;
        private static Thread _hookThread;
        private static Thread _uiThread;
        /// <summary>安装进行中标志（仅在 _lock 内读写）：防止并发触发重复安装。</summary>
        private static bool _installInProgress;
        private static readonly object _lock = new object();

        /// <summary>只串行用户点击复制按钮的写入；自动划词仅只读。</summary>
        private static readonly object ClipboardGate = new object();

        /// <summary>供划词窗体（复制按钮等）复用的同一把剪贴板锁。</summary>
        internal static object ClipboardGateForUi => ClipboardGate;

        private static readonly SelectionClipboardPolicy ClipboardSelection = new SelectionClipboardPolicy();
        private static int _clipboardReadInProgress;
        private static long _activeCaptureGeneration;

        private static bool _buttonDown;
        private static DateTime _downTime;
        private static Point _downPos;
        private static int _captureArmed;      // 1 = 待执行的选区捕获（任何按键按下即取消）
        private static int _captureInProgress; // 1 = 已有捕获正在执行（UIA 跨进程可能较慢，防并发堆积）
        private static DateTime _captureStartUtc = DateTime.MinValue;
        private static int _uiaHangCount;
        private static DateTime _uiaPausedUntilUtc = DateTime.MinValue;
        private static long _hookEventCount;
        private static string _lastCapturedText;
        private static DateTime _lastHookSlowLogUtc = DateTime.MinValue;

        /// <summary>
        /// 单次捕获的总预算（毫秒）。超过即强制释放捕获权：
        /// UIA / COM 任一步卡住时，没有这层保护会把 _captureInProgress
        /// 永远留在 1，之后每次划词都被判为「已有捕获在跑」而静默丢弃，
        /// 用户看到的就是「划词突然没反应了」（且卡住的线程持续堆积）。
        /// </summary>
        private const int CaptureTotalBudgetMs = 8000;

        // 弹窗 UI 独立于钩子线程（Win11 上钩子与窗体共线程时，窗体操作/消息泵阻塞
        // 会同时拖垮系统鼠标响应与弹窗显示）
        private static SelectionPopupForm _popup;
        private static readonly List<SelectionResultForm> _results = new List<SelectionResultForm>();
        private static Form _pump;   // 钩子线程调度窗体（仅作消息泵，不承载任何 UI）
        private static Form _uiPump; // 弹窗 UI 线程调度窗体（操作条/结果窗/语言窗都在这条线程）

        // 看门狗：钩子线程/UI 线程心跳 + 自动重启（防划词静默失效后需重启应用才能恢复）
        private static DateTime _hookHeartbeatUtc = DateTime.UtcNow;
        private static DateTime _uiHeartbeatUtc = DateTime.UtcNow;
        private static DateTime _lastAutoRestartUtc = DateTime.MinValue;
        private static bool _watchdogStarted;
        private static System.Windows.Forms.Timer _hookHeartbeatTimer;
        private static System.Windows.Forms.Timer _uiHeartbeatTimer;

        public static bool IsRunning
        {
            get { lock (_lock) return _hook != IntPtr.Zero; }
        }

        public static string SelectionDirectory => Path.Combine(BridgeDirectory, "Selection");

        /// <summary>常用语言选项（划词翻译的输入/输出语言）。</summary>
        public static KeyValuePair<string, string>[] Languages => new[]
        {
            new KeyValuePair<string, string>("zh", HelperUiText.T("简体中文")),
            new KeyValuePair<string, string>("zh_tw", HelperUiText.T("繁体中文")),
            new KeyValuePair<string, string>("en", HelperUiText.T("英语")),
            new KeyValuePair<string, string>("ja", HelperUiText.T("日语")),
            new KeyValuePair<string, string>("ko", HelperUiText.T("韩语")),
            new KeyValuePair<string, string>("fr", HelperUiText.T("法语")),
            new KeyValuePair<string, string>("de", HelperUiText.T("德语")),
            new KeyValuePair<string, string>("es", HelperUiText.T("西班牙语")),
            new KeyValuePair<string, string>("ru", HelperUiText.T("俄语")),
            new KeyValuePair<string, string>("pt", HelperUiText.T("葡萄牙语")),
            new KeyValuePair<string, string>("it", HelperUiText.T("意大利语")),
            new KeyValuePair<string, string>("ar", HelperUiText.T("阿拉伯语")),
            new KeyValuePair<string, string>("th", HelperUiText.T("泰语")),
            new KeyValuePair<string, string>("vi", HelperUiText.T("越南语"))
        };

        /// <summary>语言代码 → 显示名（auto 表示自动检测）。</summary>
        public static string LanguageName(string code)
        {
            if (string.Equals(code, "auto", StringComparison.OrdinalIgnoreCase))
                return HelperUiText.T("自动检测");
            foreach (KeyValuePair<string, string> pair in Languages)
                if (string.Equals(pair.Key, code, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            return string.IsNullOrWhiteSpace(code) ? HelperUiText.T("英语") : code;
        }

        /// <summary>读取上次使用的翻译语言：[输入, 输出]。</summary>
        public static string[] LoadLastLanguages()
        {
            try
            {
                string path = Path.Combine(SelectionDirectory, "lang.json");
                if (!File.Exists(path))
                    return new[] { "auto", "en" };
                string json = CommandEngine.ReadFileWithRetry(path, 2);
                if (json == null)
                    return new[] { "auto", "en" };
                string input = CommandEngine.ReadJsonField(json, "input");
                string output = CommandEngine.ReadJsonField(json, "output");
                return new[]
                {
                    string.IsNullOrEmpty(input) ? "auto" : input,
                    string.IsNullOrEmpty(output) ? "en" : output
                };
            }
            catch
            {
                return new[] { "auto", "en" };
            }
        }

        /// <summary>保存上次使用的翻译语言。</summary>
        public static void SaveLastLanguages(string input, string output)
        {
            try
            {
                Directory.CreateDirectory(SelectionDirectory);
                string path = Path.Combine(SelectionDirectory, "lang.json");
                CommandEngine.WriteFileWithRetry(path,
                    "{\"input\":\"" + (input ?? "auto") + "\",\"output\":\"" + (output ?? "en") + "\"}", 3);
            }
            catch
            {
            }
        }

        private static bool _explainEnabled;
        private static bool _translateEnabled;

        public static bool ExplainEnabled => _explainEnabled;
        public static bool TranslateEnabled => _translateEnabled;

        /// <summary>辅助进程启动时调用：读取持久化状态，任一功能开启则安装钩子。</summary>
        public static void StartFromState()
        {
            LoadState();
            if (_explainEnabled || _translateEnabled)
                ThreadPool.QueueUserWorkItem(_ => StartHookBlocking());
            StartWatchdog();
        }

        /// <summary>从状态文件读取两个功能的启用状态（不改变钩子）。</summary>
        public static void LoadState()
        {
            _explainEnabled = ReadStateBool("explain_enabled.json");
            _translateEnabled = ReadStateBool("translate_enabled.json");
        }

        /// <summary>应用划词解释/翻译的启用状态：持久化 + 任一开启则安装钩子，全部关闭则卸载。</summary>
        public static void ApplyState(bool explain, bool translate)
        {
            _explainEnabled = explain;
            _translateEnabled = translate;
            try
            {
                Directory.CreateDirectory(SelectionDirectory);
            }
            catch
            {
            }
            try
            {
                CommandEngine.WriteFileWithRetry(Path.Combine(SelectionDirectory, "explain_enabled.json"),
                    explain ? "{\"enabled\":true}" : "{\"enabled\":false}", 3);
                CommandEngine.WriteFileWithRetry(Path.Combine(SelectionDirectory, "translate_enabled.json"),
                    translate ? "{\"enabled\":true}" : "{\"enabled\":false}", 3);
            }
            catch
            {
            }

            // 钩子安装/卸载在后台线程执行，动作通道立即响应（避免长耗时导致 UWP 侧超时）
            if (explain || translate)
                ThreadPool.QueueUserWorkItem(_ => StartHookBlocking());
            else
                ThreadPool.QueueUserWorkItem(_ => StopHookBlocking());

            Log("状态更新：解释=" + explain + "，翻译=" + translate);
        }

        private static bool ReadStateBool(string name)
        {
            try
            {
                string path = Path.Combine(SelectionDirectory, name);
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

        /// <summary>写诊断日志（Selection\selection.log，超过 256KB 时重置）。</summary>
        internal static void Log(string message)
        {
            try
            {
                string directory = SelectionDirectory;
                if (string.IsNullOrEmpty(directory))
                    return;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "selection.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                    File.Delete(path);
                File.AppendAllText(path,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch
            {
            }
        }

        /// <summary>当前程序文件的版本标识（版本号 + 文件修改时间 + 完整路径），用于确认日志来自哪个构建。</summary>
        private static string BuildStamp()
        {
            try
            {
                string location = System.Reflection.Assembly.GetExecutingAssembly().Location;
                FileInfo file = new FileInfo(location);
                Version version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return (version?.ToString() ?? HelperUiText.T("未知")) + HelperUiText.T("，修改时间 ") +
                    (file.Exists ? file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") : HelperUiText.T("未知")) + HelperUiText.T("，路径 ") + location;
            }
            catch
            {
                return HelperUiText.T("未知");
            }
        }

        // ── 钩子线程 ──

        private static void StartHookBlocking()
        {
            bool initiated = false;
            lock (_lock)
            {
                if (_hook != IntPtr.Zero && _uiPump != null)
                    return;

                // 防重入：设置下发 / 看门狗 / 状态查询自愈都可能同时触发安装。
                // 并发进入会让两条钩子线程先后 SetWindowsHookEx 成功，后者覆盖 _hook
                // 字段，前者句柄泄漏并留下第二条消息泵。
                if (_installInProgress)
                {
                    // 已有安装在进行：只等待其结果，不重复启动线程
                }
                else
                {
                    _installInProgress = true;
                    initiated = true;
                    Log("开始安装划词钩子");
                    // 先启动弹窗 UI 线程（独立消息泵），再启动钩子线程
                    if (_uiThread == null || !_uiThread.IsAlive)
                    {
                        _uiThread = new Thread(UiThreadMain)
                        {
                            IsBackground = true,
                            Name = "CXRAIHelper-SelectionUi"
                        };
                        _uiThread.SetApartmentState(ApartmentState.STA);
                        _uiThread.Start();
                    }
                    if (_hookThread == null || !_hookThread.IsAlive)
                    {
                        _hookThread = new Thread(HookThreadMain)
                        {
                            IsBackground = true,
                            Name = "CXRAIHelper-SelectionHook"
                        };
                        _hookThread.SetApartmentState(ApartmentState.STA);
                        _hookThread.Start();
                    }
                }
            }

            // 等待钩子安装与 UI 线程就绪（钩子线程可能在入口后立即退出）
            bool ready = false;
            for (int i = 0; i < 100 && !ready; i++)
            {
                Thread.Sleep(50);
                lock (_lock)
                    ready = _hook != IntPtr.Zero && _uiPump != null;
            }

            lock (_lock)
            {
                if (initiated)
                    _installInProgress = false;
                if (ready)
                    return;

                // 原实现在此处静默返回，日志里既无「划词钩子已安装」也无「钩子安装失败」，
                // 无法判断卡在哪一步
                Log("划词钩子安装等待超时（5 秒）：hook=" + _hook.ToInt64()
                    + "，uiPump=" + (_uiPump != null ? "已就绪" : "null")
                    + "，hookThread存活=" + (_hookThread != null && _hookThread.IsAlive)
                    + "，uiThread存活=" + (_uiThread != null && _uiThread.IsAlive));
            }
        }

        /// <summary>
        /// 确保钩子已就绪（供权限状态查询 / 设置下发同步使用）：
        /// 任一划词功能已开启而钩子未运行时触发安装，等待最多 waitMs 毫秒后返回最终状态。
        ///
        /// 修的是「设置页提示『划词钩子未在运行』」的直接原因：ApplyState 把安装丢给
        /// 线程池后立即返回，selection:set / selection:get 若马上读 IsRunning，几乎必然在
        /// 钩子装好之前拿到 false，把「正在安装」误报成「未运行」（用户据此被引导去重启应用）。
        /// 顺带覆盖看门狗摘钩后的窗口期、安装失败残留等场景：下一次查询即自愈。
        /// </summary>
        public static bool EnsureHookReady(int waitMs)
        {
            if (!_explainEnabled && !_translateEnabled)
                return false;
            if (IsRunning)
                return true;

            Log("功能已启用但钩子未运行，触发安装并等待（最多 " + waitMs + " 毫秒）");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    StartHookBlocking();
                }
                catch (Exception ex)
                {
                    Log("钩子自愈安装失败：" + ex.Message);
                }
            });

            int waited = 0;
            while (waited < waitMs)
            {
                Thread.Sleep(50);
                waited += 50;
                if (IsRunning)
                {
                    Log("钩子自愈完成（等待 " + waited + " 毫秒）");
                    return true;
                }
            }
            return IsRunning;
        }

        /// <summary>弹窗 UI 线程：所有划词窗体（操作条/语言窗/结果窗）都在此线程创建与运行。</summary>
        private static void UiThreadMain()
        {
            try
            {
                using (var pump = new ClipboardObserverForm { ShowInTaskbar = false })
                {
                    pump.ClipboardChanged += ObserveUserCopy;
                    // 强制创建窗口句柄：隐藏窗体不会自动创建句柄，
                    // 后台捕获线程的 BeginInvoke 依赖它把操作条调度到本线程
                    _ = pump.Handle;
                    lock (_lock)
                        _uiPump = pump;
                    // 心跳：看门狗据此判断 UI 消息泵是否停摆
                    _uiHeartbeatUtc = DateTime.UtcNow;
                    _uiHeartbeatTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                    _uiHeartbeatTimer.Tick += (s, e) => _uiHeartbeatUtc = DateTime.UtcNow;
                    _uiHeartbeatTimer.Start();
                    Application.Run();
                    ClipboardSelection.Cancel();
                }
            }
            catch
            {
            }
            finally
            {
                lock (_lock)
                {
                    _uiPump = null;
                    if (_popup != null)
                    {
                        try
                        {
                            _popup.Dispose();
                        }
                        catch
                        {
                        }
                        _popup = null;
                    }
                    foreach (SelectionResultForm resultForm in _results)
                    {
                        try
                        {
                            resultForm.Dispose();
                        }
                        catch
                        {
                        }
                    }
                    _results.Clear();
                }
                try
                {
                    if (_uiHeartbeatTimer != null)
                    {
                        _uiHeartbeatTimer.Stop();
                        _uiHeartbeatTimer.Dispose();
                        _uiHeartbeatTimer = null;
                    }
                }
                catch
                {
                }
                Log("划词界面线程已退出");
            }
        }

        // ── 钩子看门狗：检测钩子/UI 线程失效并自动重启（防划词静默失效）──

        /// <summary>
        /// 启动看门狗：每 5 秒检查钩子线程与弹窗 UI 线程的心跳。
        /// 钩子被卸载或消息泵停摆（心跳超过 25 秒未更新）时自动整体重启，
        /// 避免划词功能在 Win11 各种异常后静默失效、只能靠重启应用恢复。
        /// </summary>
        private static void StartWatchdog()
        {
            if (_watchdogStarted)
                return;
            _watchdogStarted = true;
            ThreadPool.QueueUserWorkItem(_ => WatchdogLoop());
        }

        private static void WatchdogLoop()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(5000);
                    if (!(_explainEnabled || _translateEnabled))
                        continue;

                    DateTime now = DateTime.UtcNow;
                    bool hookDead;
                    bool uiDead;
                    lock (_lock)
                    {
                        hookDead = _hook == IntPtr.Zero;
                        uiDead = _uiPump == null;
                    }
                    if (!hookDead && now - _hookHeartbeatUtc > TimeSpan.FromSeconds(25))
                        hookDead = true; // 钩子消息泵停摆，等同失效
                    if (!uiDead && now - _uiHeartbeatUtc > TimeSpan.FromSeconds(25))
                        uiDead = true;   // UI 消息泵停摆

                    if (!hookDead && !uiDead)
                        continue;

                    // 节流：10 秒内最多重启一轮，避免反复失败的场景空转
                    if (now - _lastAutoRestartUtc < TimeSpan.FromSeconds(10))
                        continue;
                    _lastAutoRestartUtc = DateTime.UtcNow;

                    string reason = (hookDead ? HelperUiText.T("钩子") : "") +
                        (hookDead && uiDead ? "+" : "") +
                        (uiDead ? HelperUiText.T("界面线程") : "") + HelperUiText.T("失效");
                    Log("划词看门狗：检测到" + reason + "，自动重启");
                    ThreadPool.QueueUserWorkItem(_ => RestartHookPipeline());
                }
                catch
                {
                }
            }
        }

        /// <summary>整体重启划词管道（钩子线程 + UI 线程 + UIA 工作进程）。</summary>
        private static void RestartHookPipeline()
        {
            try
            {
                // 消息泵停摆时线程无法自行清理：直接摘除钩子，随后走标准重启流程
                IntPtr oldHook;
                lock (_lock)
                {
                    oldHook = _hook;
                    _hook = IntPtr.Zero;
                }
                if (oldHook != IntPtr.Zero)
                {
                    try
                    {
                        UnhookWindowsHookEx(oldHook);
                    }
                    catch
                    {
                    }
                }
                StopHookBlocking();
                Thread.Sleep(500);
                StartHookBlocking();
                Log("划词看门狗：管道已重启");
            }
            catch (Exception ex)
            {
                Log("划词看门狗重启失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 安装低级鼠标钩子（带重试）。部分安全软件或系统瞬时状态会让首次安装失败，
        /// 重试几次避免"划词无法启动"。
        /// </summary>
        private static IntPtr InstallHookWithRetry()
        {
            IntPtr module = GetHookModuleHandle();
            int lastError = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                    Thread.Sleep(500);
                IntPtr hook = SetWindowsHookEx(WhMouseLowLevel, _proc, module, 0);
                if (hook != IntPtr.Zero)
                    return hook;
                lastError = Marshal.GetLastWin32Error();
                Log("钩子安装尝试 " + (attempt + 1) + "/3 失败，错误码 " + lastError +
                    "，模块句柄 " + module);
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// 钩子回调所在模块句柄：优先按主模块名取句柄（GetModuleHandle("CXRAIHelper.exe")）。
        /// Windows 11 上部分激活路径（如 UWP full-trust 启动）下 GetModuleHandle(null)
        /// 可能返回空句柄，导致 SetWindowsHookEx 报 1428（ERROR_HOOK_NEEDS_HMOD）
        /// 而无法安装钩子——这正是 Win11 划词无法启动的典型原因。
        /// </summary>
        private static IntPtr GetHookModuleHandle()
        {
            try
            {
                string moduleName = Process.GetCurrentProcess().MainModule.ModuleName;
                if (!string.IsNullOrWhiteSpace(moduleName))
                {
                    IntPtr module = GetModuleHandle(moduleName);
                    if (module != IntPtr.Zero)
                        return module;
                }
            }
            catch
            {
            }
            try
            {
                return GetModuleHandle(null);
            }
            catch
            {
            }
            return IntPtr.Zero;
        }

        public static void Shutdown()
        {
            StopHookBlocking();
        }

        private static void StopHookBlocking()
        {
            ClipboardSelection.Cancel();
            Thread hookThread;
            Thread uiThread;
            lock (_lock)
            {
                hookThread = _hookThread;
                uiThread = _uiThread;
                _hookThread = null;
                _uiThread = null;
            }
            // 关闭划词功能时一并结束 UIA 工作进程
            Process worker = _uiaWorkerProcess;
            _uiaWorkerProcess = null;
            if (worker != null)
            {
                try
                {
                    worker.Kill();
                }
                catch
                {
                }
                try
                {
                    worker.Dispose();
                }
                catch
                {
                }
            }
            try
            {
                _pump?.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        Application.ExitThread();
                    }
                    catch
                    {
                    }
                }));
            }
            catch
            {
            }
            try
            {
                _uiPump?.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        Application.ExitThread();
                    }
                    catch
                    {
                    }
                }));
            }
            catch
            {
            }
            hookThread?.Join(2000);
            uiThread?.Join(2000);
        }

        private static void HookThreadMain()
        {
            Log("划词钩子线程已启动，开始安装钩子");
            lock (_lock)
            {
                _proc = HookCallback;
                _hook = InstallHookWithRetry();
                if (_hook == IntPtr.Zero)
                    Log("钩子安装失败（已重试 3 次），最后错误码 " + Marshal.GetLastWin32Error());
            }
            if (_hook == IntPtr.Zero)
            {
                lock (_lock)
                    _proc = null;
                return;
            }
            Interlocked.Exchange(ref _hookEventCount, 0);
            try
            {
                _pump = new Form { ShowInTaskbar = false };
                _ = _pump.Handle;
                Log("划词钩子已安装（程序版本 " + BuildStamp() + "）");
                // 钩子线程只做回调与消息泵；所有窗体操作都在 UI 线程上，
                // 钩子线程永远保持轻量，避免拖慢全系统鼠标响应
                // 心跳：看门狗据此判断消息泵是否停摆
                _hookHeartbeatUtc = DateTime.UtcNow;
                _hookHeartbeatTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                _hookHeartbeatTimer.Tick += (s, e) => _hookHeartbeatUtc = DateTime.UtcNow;
                _hookHeartbeatTimer.Start();
                Application.Run();
            }
            catch
            {
            }
            finally
            {
                lock (_lock)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                    _proc = null;
                    _pump = null;
                }
                try
                {
                    if (_hookHeartbeatTimer != null)
                    {
                        _hookHeartbeatTimer.Stop();
                        _hookHeartbeatTimer.Dispose();
                        _hookHeartbeatTimer = null;
                    }
                }
                catch
                {
                }
                Log("划词钩子线程已退出");
            }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            int started = Environment.TickCount;
            try
            {
                // 钩子活性诊断：首条事件到达时记录，据此判断 Win11 上回调是否真的在分发
                if (Interlocked.Increment(ref _hookEventCount) == 1)
                    Log("钩子开始接收鼠标事件");
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    var cursor = new Point(info.pt.x, info.pt.y);

                    if (msg == WmLeftButtonDown)
                    {
                        Interlocked.Exchange(ref _captureArmed, 0);
                        ClipboardSelection.Cancel();
                        ClosePopupIfOutside(cursor);
                        _downTime = DateTime.Now;
                        _downPos = cursor;
                        _buttonDown = true;
                    }
                    else if (msg == WmLeftButtonUp)
                    {
                        bool dragSelection = _buttonDown &&
                            (DateTime.Now - _downTime).TotalMilliseconds >= 180 &&
                            Math.Abs(cursor.X - _downPos.X) + Math.Abs(cursor.Y - _downPos.Y) >= 4;
                        _buttonDown = false;
                        if (dragSelection)
                            ScheduleCapture(cursor);
                    }
                    else if (msg == WmLeftButtonDoubleClick)
                    {
                        _buttonDown = false;
                        ScheduleCapture(cursor);
                    }
                    else if (msg == WmRightButtonDown || msg == WmMiddleButtonDown || msg == WmXButtonDown)
                    {
                        Interlocked.Exchange(ref _captureArmed, 0);
                        ClipboardSelection.Cancel();
                        ClosePopupIfOutside(cursor);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("钩子回调异常：" + ex.Message);
            }
            IntPtr result = CallNextHookEx(_hook, nCode, wParam, lParam);
            // 低级别钩子串行分发：回调耗时过久会拖慢全系统鼠标响应，超时记录以便排查
            int elapsed = Environment.TickCount - started;
            // 限流记录：日志是文件 IO，而本回调位于系统级鼠标钩子链上（串行分发），
            // 每个鼠标事件都写日志会拖慢全系统鼠标响应；30 秒最多记录一条。
            if (elapsed > 50 && DateTime.UtcNow - _lastHookSlowLogUtc > TimeSpan.FromSeconds(30))
            {
                _lastHookSlowLogUtc = DateTime.UtcNow;
                Log("钩子回调耗时 " + elapsed + " ms");
            }
            return result;
        }

        /// <summary>点击操作条外部时收起操作条（弹窗在 UI 线程上，跨线程调度）。</summary>
        private static void ClosePopupIfOutside(Point cursor)
        {
            Form uiPump = _uiPump;
            if (uiPump == null || !uiPump.IsHandleCreated)
                return;
            try
            {
                uiPump.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (_popup != null && _popup.Visible && !_popup.Bounds.Contains(cursor))
                            _popup.SafeClose();
                    }
                    catch
                    {
                    }
                }));
            }
            catch
            {
            }
        }

        /// <summary>在后台线程执行选区捕获（不阻塞钩子回调；UIA 跨进程可能较慢，严格串行）。</summary>
        private static void ScheduleCapture(Point cursor)
        {
            if (Interlocked.Exchange(ref _captureArmed, 1) == 1)
                return;
            IntPtr foreground = GetForegroundWindow();
            uint pid;
            GetWindowThreadProcessId(foreground, out pid);
            if (pid == 0 || pid == (uint)Process.GetCurrentProcess().Id)
            {
                // 前台窗口消失或属于本进程（操作条/结果窗自身）
                Interlocked.Exchange(ref _captureArmed, 0);
                ClipboardSelection.Cancel();
                return;
            }

            var ticket = ClipboardSelection.Begin(foreground, pid, GetClipboardSequenceNumber(), cursor.X, cursor.Y, DateTime.UtcNow);
            if (!TryBeginCapture())
                return; // Passive user-copy fallback remains available while UIA is busy.
            Interlocked.Exchange(ref _activeCaptureGeneration, ticket.Generation);
            ThreadPool.QueueUserWorkItem(_ => CaptureWorker(cursor, ticket));
        }

        /// <summary>
        /// 抢占捕获权：已有捕获在运行且超过 CaptureHangSeconds（UIA 跨进程调用未返回）
        /// 视为卡死，本次直接接管；连续两次卡死则暂停 UIA 路径 短时间，只读取用户主动复制的文本，
        /// 避免挂起的 UIA 查询持续堆积。
        /// </summary>
        /// <summary>
        /// 判定"上次捕获卡死"的阈值（秒）。捕获通常 1~3 秒结束，但 UIA 首次初始化、
        /// Office 繁忙时偶发更久；阈值过小（原为 5 秒）会让随后的划词被误判为
        /// 「上次捕获卡死」而直接放弃，表现为划词时灵时不灵。
        /// </summary>
        private const int CaptureHangSeconds = 15;

        private static bool TryBeginCapture()
        {
            if (Interlocked.Exchange(ref _captureInProgress, 1) == 0)
            {
                _captureStartUtc = DateTime.UtcNow;
                return true;
            }

            if (_captureStartUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _captureStartUtc).TotalSeconds > CaptureHangSeconds)
            {
                Log("上次捕获疑似卡死（UIA 未返回），释放捕获权并放弃本次划词");
                _uiaHangCount++;
                if (_uiaHangCount >= 2)
                {
                    _uiaPausedUntilUtc = DateTime.UtcNow.AddMinutes(10);
                    Log("UIA 路径疑似不可用，暂时只读取用户主动复制的新文本");
                }
                // 只释放、不再并发接管：卡死的线程无法在进程内终止，接管会在每次划词时
                // 再堆一个卡住的线程，最终把线程池占满（线程数涨到 44、看门狗与桥接命令
                // 全部排队，进程表现为"无响应"）。放弃本次、让用户再划一次，代价小得多。
                EndCapture();
                return false;
            }
            return false;
        }

        private static void EndCapture(long generation = 0)
        {
            if (generation != 0 && Interlocked.CompareExchange(ref _activeCaptureGeneration, 0, generation) != generation)
                return;
            _captureStartUtc = DateTime.MinValue;
            Interlocked.Exchange(ref _captureInProgress, 0);
        }

        private static void CaptureWorker(Point cursor, SelectionClipboardPolicy.Ticket ticket)
        {
            // 总预算看门狗：UIA / 剪贴板 / COM 任一步卡住时，超预算后强制释放捕获权，
            // 保证后续划词不被永久挡住（见 CaptureTotalBudgetMs 注释）。
            //
            // 用专用线程而不是 System.Threading.Timer：捕获本身就跑在线程池上，
            // 一旦多个捕获把池线程占满（实测线程数涨到 44），定时器回调会一起排队，
            // 看门狗随之失效——那正是"卡住后再也没有任何日志"的成因。
            int abandoned = 0;
            int finished = 0;
            var watchdog = new Thread(() =>
            {
                for (int slept = 0; slept < CaptureTotalBudgetMs / 100; slept++)
                {
                    Thread.Sleep(100);
                    if (Volatile.Read(ref finished) != 0)
                        return;
                }
                if (Volatile.Read(ref finished) != 0)
                    return;
                Interlocked.Exchange(ref abandoned, 1);
                Log("捕获超过总预算（" + CaptureTotalBudgetMs + " ms），强制释放捕获权（后台线程仍可能滞留）");
                EndCapture(ticket.Generation);
            })
            {
                IsBackground = true,
                Name = "CXRAIHelper-CaptureWatchdog"
            };
            watchdog.Start();

            try
            {
                var stopwatch = Stopwatch.StartNew();
                Log("开始捕获选区");

                string text = null;
                if (DateTime.UtcNow >= _uiaPausedUntilUtc)
                {
                    // UIA 路径：带响应性预检与总预算（防止卡死目标应用/自身线程堆积）
                    text = CaptureWithUiaBudget(ticket.Window);
                    if (!string.IsNullOrWhiteSpace(text))
                        Log("UIA 捕获选区（" + text.Length + " 字，耗时 " + stopwatch.ElapsedMilliseconds + " ms）");
                }

                if (string.IsNullOrWhiteSpace(text) && Volatile.Read(ref abandoned) != 0)
                {
                    // 已被看门狗判定超预算：不再继续，避免继续占用线程
                    Log("捕获已被看门狗中止（耗时 " + stopwatch.ElapsedMilliseconds + " ms）");
                }

                if (string.IsNullOrWhiteSpace(text) && Volatile.Read(ref abandoned) == 0 &&
                    ClipboardSelection.IsCurrent(ticket, GetForegroundWindow(), DateTime.UtcNow))
                {
                    Log("选区不可读，等待用户主动复制；不写入剪贴板");
                    NotifyCaptureFailure();
                }

                if (string.IsNullOrWhiteSpace(text))
                    return;
                // 已被看门狗判定超预算：结果作废，避免「迟到」的操作条在用户开始新操作后才弹出
                if (Volatile.Read(ref abandoned) != 0)
                    return;
                text = text.Trim();
                if (text.Length > 3000)
                    text = text.Substring(0, 3000);

                // 弹窗 UI 在独立线程上：调度到 UI 线程显示操作条
                Form uiPump = _uiPump;
                if (uiPump == null || !uiPump.IsHandleCreated)
                {
                    Log("UI 调度窗体句柄未就绪，无法显示操作条");
                    return;
                }
                uiPump.BeginInvoke((Action)(() =>
                {
                    if (Volatile.Read(ref abandoned) == 0 && ClipboardSelection.Complete(ticket,
                        GetForegroundWindow(), GetClipboardSequenceNumber(), DateTime.UtcNow))
                        ShowPopup(text, cursor);
                }));
            }
            catch (Exception ex)
            {
                Log("捕获异常：" + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref finished, 1);
                EndCapture(ticket.Generation);
            }
        }

        /// <summary>
        /// 用户提示通道（由托盘的 NotifyIcon 注入）：捕获失败时用气泡告知用户，
        /// 避免「划词毫无反应」被当成功能失效——日志对普通用户不可见。
        /// </summary>
        internal static Action<string> UserNotifier;

        private static DateTime _lastCaptureFailureNoticeUtc = DateTime.MinValue;

        /// <summary>捕获失败提示（限流 30 秒，避免连续划词时反复弹气泡）。</summary>
        private static void NotifyCaptureFailure()
        {
            try
            {
                if (DateTime.UtcNow - _lastCaptureFailureNoticeUtc < TimeSpan.FromSeconds(30))
                    return;
                _lastCaptureFailureNoticeUtc = DateTime.UtcNow;
                Action<string> notifier = UserNotifier;
                if (notifier != null)
                    notifier(HelperUiText.T("此应用未提供可读取的选区。请按 Ctrl+C 复制选中文字后使用划词。"));
            }
            catch
            {
            }
        }

        /// <summary>只读选区查询，一次有界等待；失败后等待用户主动复制。</summary>
        private static string CaptureWithUiaBudget(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero || !IsWindowResponsive(foreground, 100))
                return null;
            bool timedOut;
            // One bounded query: retrying a hung provider made each selection wait seconds.
            string text = RunUiaQueryInWorker(foreground, 1000, out timedOut);
            if (timedOut)
            {
                _uiaHangCount++;
                if (_uiaHangCount >= 2) _uiaPausedUntilUtc = DateTime.UtcNow.AddSeconds(10);
                Log("UIA 查询超时，已释放本次捕获；可主动复制使用划词");
            }
            else if (text != null)
                _uiaHangCount = 0;
            return text;
        }

        private static Process _uiaWorkerProcess;
        private static string _uiaWorkerDirectory;

        /// <summary>确保常驻 UIA 工作进程在运行（崩溃后自动拉起新实例）。</summary>
        private static void EnsureUiaWorkerAlive()
        {
            try
            {
                if (_uiaWorkerProcess != null && !_uiaWorkerProcess.HasExited)
                    return;

                _uiaWorkerDirectory = Path.Combine(SelectionDirectory, "UiaWorker");
                Directory.CreateDirectory(_uiaWorkerDirectory);
                foreach (string staleFile in Directory.GetFiles(_uiaWorkerDirectory))
                {
                    try
                    {
                        File.Delete(staleFile);
                    }
                    catch
                    {
                    }
                }

                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                // 带上自身 PID：主实例被强杀（应用重启/任务管理器结束）时工作进程不随子进程树退出，
                // 会留着继续轮询同一个目录，多次重启就堆积成多个 worker 互相抢文件（IO 压力 + 查询互相覆盖）。
                var startInfo = new ProcessStartInfo(exePath,
                    "--uia-worker \"" + _uiaWorkerDirectory + "\" " + Process.GetCurrentProcess().Id)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                _uiaWorkerProcess = Process.Start(startInfo);
            }
            catch
            {
                _uiaWorkerProcess = null;
            }
        }

        /// <summary>通过工作进程执行 UIA 查询：写请求 → 轮询响应（预算内）。</summary>
        private static string RunUiaQueryInWorker(IntPtr hwnd, int timeoutMs, out bool timedOut)
        {
            timedOut = false;
            EnsureUiaWorkerAlive();
            if (_uiaWorkerProcess == null || _uiaWorkerProcess.HasExited)
            {
                // 工作进程拉不起来：视同一次失败，让 _uiaHangCount 正常累积并尽快暂停 UIA
                //（否则每次划词都会白等一轮预算，把响应时间拖长到数秒）
                timedOut = true;
                return null;
            }

            string id = Guid.NewGuid().ToString("N");
            string requestFile = Path.Combine(_uiaWorkerDirectory, id + ".req.json");
            string responseFile = Path.Combine(_uiaWorkerDirectory, id + ".resp.json");
            try
            {
                using (var wake = new SelectionIpcSignal(_uiaWorkerDirectory, id + ".resp.json"))
                {
                string payload = "{\"id\":\"" + id + "\",\"hwnd\":" + hwnd.ToInt64() + "}";
                CommandEngine.WriteFileWithRetry(requestFile, payload, 3);

                var waitTime = Stopwatch.StartNew();
                while (waitTime.ElapsedMilliseconds < timeoutMs)
                {
                    if (_uiaWorkerProcess.HasExited)
                    {
                        timedOut = true; // 工作进程崩溃：视同超时，交由调用方升级处理
                        return null;
                    }
                    if (File.Exists(responseFile))
                    {
                        string json = CommandEngine.ReadFileWithRetry(responseFile, 3);
                        try
                        {
                            File.Delete(responseFile);
                        }
                        catch
                        {
                        }
                        if (json != null && CommandEngine.ReadJsonBool(json, "ok"))
                        {
                            string text = CommandEngine.ReadJsonField(json, "text");
                            return string.IsNullOrWhiteSpace(text) ? null : text;
                        }
                        return null;
                    }
                    wake.Wait((int)Math.Min(100, Math.Max(1, timeoutMs - waitTime.ElapsedMilliseconds)));
                }

                timedOut = true;
                // 查询卡死：终止工作进程（下次使用自动重建），避免卡死查询阻塞后续请求
                try
                {
                    _uiaWorkerProcess.Kill();
                }
                catch
                {
                }
                try
                {
                    _uiaWorkerProcess.Dispose();
                }
                catch
                {
                }
                _uiaWorkerProcess = null;
                return null;
                }
            }
            catch (Exception ex)
            {
                Log("UIA 工作进程通信失败：" + ex.Message);
                return null;
            }
            finally
            {
                try
                {
                    if (File.Exists(requestFile))
                        File.Delete(requestFile);
                }
                catch
                {
                }
            }
        }

        /// <summary>探测目标窗口 UI 线程是否响应（SendMessageTimeout WM_NULL）。</summary>
        private static bool IsWindowResponsive(IntPtr hwnd, uint timeoutMs)
        {
            try
            {
                UIntPtr result;
                // SMTO_ABORTIFHUNG：目标挂起时立即返回失败，不会让本调用卡住
                return SendMessageTimeout(hwnd, 0 /*WM_NULL*/, UIntPtr.Zero, IntPtr.Zero, 0x0002, timeoutMs, out result) != IntPtr.Zero;
            }
            catch
            {
                return false;
            }
        }

        // ── UI Automation 选区读取（首选：只读、不碰剪贴板、不模拟按键）──

        /// <summary>
        /// 路径 1：读取焦点元素（及祖先）的选区。单次向上遍历同时完成
        /// "属于前台窗口"的归属校验，避免二次遍历。
        /// </summary>
        private static string CaptureSelectionViaFocusPath(IntPtr foreground)
        {
            try
            {
                if (foreground == IntPtr.Zero)
                    return null;
                AutomationElement root = AutomationElement.FromHandle(foreground);
                if (root == null)
                    return null;

                AutomationElement focused = null;
                try
                {
                    focused = AutomationElement.FocusedElement;
                }
                catch
                {
                }
                if (focused == null)
                    return null;
                return ReadSelectionFromSelfAndAncestors(focused, root);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 路径 2：在窗口子树中查找带选区的 TextPattern 元素
        /// （Word 文档窗格、浏览器网页文档等位于窗口根的后代）。
        /// </summary>
        private static string CaptureSelectionViaSubtreePath(IntPtr foreground)
        {
            try
            {
                if (foreground == IntPtr.Zero)
                    return null;
                AutomationElement root = AutomationElement.FromHandle(foreground);
                if (root == null)
                    return null;

                string subtreeText = ReadSelectionFromSubtree(root);
                if (subtreeText != null)
                    return subtreeText;

                // 顶层窗口自身
                object rootPattern;
                if (root.TryGetCurrentPattern(TextPattern.Pattern, out rootPattern))
                    return ReadUiaSelection((TextPattern)rootPattern);
            }
            catch (Exception ex)
            {
                Log("UIA 子树路径异常：" + ex.Message);
            }
            return null;
        }

        /// <summary>对指定窗口执行完整 UIA 选区查询（子进程模式调用入口）。</summary>
        internal static string QuerySelectionFromWindow(IntPtr hwnd)
        {
            try
            {
                string text = CaptureSelectionViaFocusPath(hwnd);
                if (string.IsNullOrWhiteSpace(text))
                {
                    Thread.Sleep(120);
                    text = CaptureSelectionViaSubtreePath(hwnd);
                }
                return text;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>从焦点元素向上遍历：命中窗口根前若找到带选区的 TextPattern 即返回。</summary>
        private static string ReadSelectionFromSelfAndAncestors(AutomationElement start, AutomationElement root)
        {
            var walker = TreeWalker.ControlViewWalker;
            AutomationElement current = start;
            int depth = 0;
            while (current != null && depth < 30)
            {
                object pattern;
                if (current.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                {
                    string text = ReadUiaSelection((TextPattern)pattern);
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
                if (current == root)
                    break; // 已到达窗口根：属于前台窗口，无需继续向上
                try
                {
                    current = walker.GetParent(current);
                }
                catch
                {
                    break;
                }
                depth++;
            }
            return null;
        }

        /// <summary>
        /// 在窗口子树中查找带选区的 TextPattern 元素。
        /// 使用有界深度优先遍历（上限 250 个元素 / 600 毫秒），
        /// 直接 TryGetCurrentPattern 探测（省去 IsTextPatternAvailableProperty 的额外
        /// 跨进程调用），避免在浏览器大型 DOM 等场景下全量枚举导致长时间无响应。
        /// </summary>
        private static string ReadSelectionFromSubtree(AutomationElement root)
        {
            var walker = TreeWalker.ControlViewWalker;
            var pending = new Stack<AutomationElement>();
            try
            {
                foreach (AutomationElement child in root.FindAll(TreeScope.Children, Condition.TrueCondition))
                    pending.Push(child);
            }
            catch
            {
                return null;
            }

            var stopwatch = Stopwatch.StartNew();
            int visited = 0;
            while (pending.Count > 0 && visited < 250 && stopwatch.ElapsedMilliseconds < 600)
            {
                AutomationElement current = pending.Pop();
                visited++;
                try
                {
                    object pattern;
                    if (current.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                    {
                        string text = ReadUiaSelection((TextPattern)pattern);
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                    foreach (AutomationElement child in GetDescendants(walker, current))
                        pending.Push(child);
                }
                catch
                {
                }
            }
            return null;
        }

        /// <summary>枚举元素的全部子级（ControlView 遍历器，逐个兄弟遍历）。</summary>
        private static IEnumerable<AutomationElement> GetDescendants(TreeWalker walker, AutomationElement element)
        {
            AutomationElement child = walker.GetFirstChild(element);
            while (child != null)
            {
                yield return child;
                child = walker.GetNextSibling(child);
            }
        }

        private static string ReadUiaSelection(TextPattern pattern)
        {
            try
            {
                TextPatternRange[] ranges = pattern.GetSelection();
                if (ranges == null || ranges.Length == 0)
                    return null;
                string text = ranges[0].GetText(3001);
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch
            {
                return null;
            }
        }

        // ── 剪贴板捕获 ──

        private sealed class ClipboardObserverForm : Form
        {
            internal event Action ClipboardChanged;
            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                AddClipboardFormatListener(Handle);
            }
            protected override void OnHandleDestroyed(EventArgs e)
            {
                RemoveClipboardFormatListener(Handle);
                base.OnHandleDestroyed(e);
            }
            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                if (message.Msg == 0x031D) ClipboardChanged?.Invoke();
            }
        }

        private static void ObserveUserCopy()
        {
            if ((!_explainEnabled && !_translateEnabled) ||
                Interlocked.CompareExchange(ref _clipboardReadInProgress, 1, 0) != 0)
                return;
            uint ownerPid;
            GetWindowThreadProcessId(GetClipboardOwner(), out ownerPid);
            var ticket = ClipboardSelection.TryRead(GetForegroundWindow(), ownerPid,
                GetClipboardSequenceNumber(), DateTime.UtcNow);
            if (ticket == null)
            {
                Interlocked.Exchange(ref _clipboardReadInProgress, 0);
                return;
            }
            // Delayed rendering in another application can block Clipboard.GetText.
            // Keep it off the hook/UI threads and allow at most one outstanding read.
            var thread = new Thread(() =>
            {
                try
                {
                    string text = null;
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (!ClipboardSelection.CanPublish(ticket, GetForegroundWindow(),
                            GetClipboardSequenceNumber(), DateTime.UtcNow)) return;
                        try { text = Clipboard.GetText(TextDataFormat.UnicodeText); break; }
                        catch (ExternalException) { Thread.Sleep(30); }
                    }
                    if (string.IsNullOrWhiteSpace(text)) return;
                    text = text.Trim();
                    if (text.Length > 3000) text = text.Substring(0, 3000);
                    Form pump = _uiPump;
                    if (pump == null || !pump.IsHandleCreated) return;
                    pump.BeginInvoke((Action)(() =>
                    {
                        if (ClipboardSelection.Complete(ticket, GetForegroundWindow(),
                            GetClipboardSequenceNumber(), DateTime.UtcNow))
                            ShowPopup(text, new Point(ticket.X, ticket.Y));
                    }));
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _clipboardReadInProgress, 0);
                    var pump = _uiPump;
                    if (GetClipboardSequenceNumber() != ticket.CopiedSequence && pump != null && pump.IsHandleCreated)
                    {
                        try { pump.BeginInvoke((Action)ObserveUserCopy); } catch { }
                    }
                }
            }) { IsBackground = true, Name = "CXRAIHelper-ReadUserCopy" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        // ── 操作条与结果窗口 ──

        /// <summary>
        /// 显示划词操作条（结果框内循环划词也走这里——直接使用已知文本，不走钩子/剪贴板）。
        /// 必须在 UI 线程调用。loopMode=true 表示由结果框内二次划词触发：
        /// 保留原结果窗，新结果在独立窗口显示。
        /// </summary>
        internal static void ShowPopup(string text, Point cursor, bool loopMode = false)
        {
            try
            {
                if (!_explainEnabled && !_translateEnabled)
                {
                    Log("操作条被抑制：功能已全部关闭");
                    return;
                }
                if (_popup != null && _popup.Visible && _lastCapturedText == text)
                {
                    Log("操作条被抑制：同一选区重复");
                    return;
                }
                _lastCapturedText = text;

                // 结果窗口同为置顶窗口且可激活，会把不激活的操作条压在下面：
                // 外部划词时先收起全部结果窗；循环划词（loopMode）保留原结果窗
                if (!loopMode)
                    CloseAllResultWindows();

                // 每次显示重建窗体实例，避免复用已 Close 的窗体出现再显示异常
                SelectionPopupForm popup = _popup;
                _popup = null;
                if (popup != null)
                {
                    try
                    {
                        popup.Dispose();
                    }
                    catch
                    {
                    }
                }

                var fresh = new SelectionPopupForm();
                _popup = fresh;
                fresh.ShowFor(text, cursor, _explainEnabled, _translateEnabled, action =>
                {
                    try
                    {
                        fresh.SafeClose();
                    }
                    catch
                    {
                    }
                    if (ReferenceEquals(_popup, fresh))
                        _popup = null;

                    if (action == "quick") { QuickAskEntry.Open(text); return; }
                    if (string.Equals(action, "translate", StringComparison.Ordinal))
                    {
                        // 翻译：先弹出语言选择二级窗口
                        var languageForm = new SelectionLanguageForm();
                        languageForm.ShowForLanguages(cursor, (input, output) =>
                        {
                            SubmitRequest("translate", text, cursor, input, output, loopMode);
                        });
                    }
                    else
                    {
                        SubmitRequest("explain", text, cursor, "auto", "en", loopMode);
                    }
                });
                Log("操作条已显示（选区 " + text.Length + " 字" + (loopMode ? "，循环划词" : "") + "）");
            }
            catch (Exception ex)
            {
                Log("操作条显示失败：" + ex.Message);
            }
        }

        internal static void SubmitRequest(string action, string text, Point cursor,
            string inputLang = "auto", string outputLang = "en", bool separateWindow = false)
        {
            try
            {
                string id = Guid.NewGuid().ToString("N");
                Log("提交划词请求 id=" + id + " action=" + action + " 选区 " + text.Length + " 字");

                // 循环划词（separateWindow）：保留原结果窗，新结果在独立窗口显示；
                // 外部划词：收起全部结果窗后显示新结果
                if (!separateWindow)
                    CloseAllResultWindows();
                var form = new SelectionResultForm();
                _results.Add(form);
                form.StartRequest(action, text, id, cursor, inputLang, outputLang);
                if (separateWindow)
                    CascadeOffset(form);
            }
            catch (Exception ex)
            {
                Log("提交划词请求失败：" + ex.Message);
                ShowResultError(HelperUiText.T("无法提交划词请求：") + ex.Message, action, text, cursor, inputLang, outputLang);
            }
        }

        /// <summary>循环划词的新结果窗口与上一个窗口级联偏移，避免完全重叠。</summary>
        private static void CascadeOffset(SelectionResultForm form)
        {
            try
            {
                SelectionResultForm previous = null;
                for (int i = _results.Count - 1; i >= 0; i--)
                {
                    if (_results[i] != form && !_results[i].IsDisposed)
                    {
                        previous = _results[i];
                        break;
                    }
                }
                if (previous != null)
                    form.Location = new Point(previous.Left + 26, previous.Top + 26);
            }
            catch
            {
            }
        }

        private static void ShowResultError(string message, string action, string text, Point cursor,
            string inputLang = "auto", string outputLang = "en")
        {
            // 保留其他结果窗，错误在独立窗口显示
            var form = new SelectionResultForm();
            _results.Add(form);
            form.ShowError(action, text, message, cursor);
        }

        private static void CloseAllResultWindows()
        {
            // 快照遍历：SafeClose 触发 FormClosed → RemoveResultWindow 会修改 _results，
            // 直接 foreach 原集合会在下一轮 MoveNext 抛 InvalidOperationException，
            // 中断关闭流程并导致后续结果窗创建异常
            List<SelectionResultForm> snapshot = new List<SelectionResultForm>(_results);
            foreach (SelectionResultForm form in snapshot)
            {
                try
                {
                    form.SafeClose();
                }
                catch
                {
                }
            }
            _results.Clear();
        }

        /// <summary>结果窗口关闭后从列表移除（由结果窗 FormClosed 调用）。</summary>
        internal static void RemoveResultWindow(SelectionResultForm form)
        {
            _results.Remove(form);
        }

        /// <summary>把 AI 回复中的 Markdown 简单还原为纯文本（结果窗以纯文本展示）。</summary>
        public static string PlainText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;
            var builder = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '*' || c == '`')
                    continue;
                bool lineStart = i == 0 || text[i - 1] == '\n';
                if (c == '~' && (lineStart || (i + 1 < text.Length && text[i + 1] == '~')))
                    continue;
                if (c == '#' && lineStart)
                {
                    while (i + 1 < text.Length && text[i + 1] == '#')
                        i++;
                    continue;
                }
                if (c == '>' && lineStart && (i + 1 >= text.Length || text[i + 1] == ' '))
                    continue;
                if (c == '[')
                {
                    int close = text.IndexOf("](", i + 1, StringComparison.Ordinal);
                    if (close > i && close + 1 < text.Length)
                    {
                        int end = text.IndexOf(')', close + 2);
                        if (end > close + 2)
                        {
                            builder.Append(text.Substring(i + 1, close - i - 1));
                            i = end;
                            continue;
                        }
                    }
                }
                builder.Append(c);
            }
            return builder.ToString().Trim();
        }

        public static string TrimForTitle(string text)
        {
            string singleLine = text.Replace("\r", " ").Replace("\n", " ");
            if (singleLine.Length > 42)
                singleLine = singleLine.Substring(0, 42) + "…";
            return singleLine;
        }

        // ── Win32 ──

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Win11 下新创建的置顶窗口可能被其他置顶窗口压制（显示后被盖住/看不到）：
        /// 显示后立即 SetWindowPos 强制跳到置顶 z 序（不抢焦点）。
        /// </summary>
        internal static void AssertTopMost(Form form)
        {
            try
            {
                if (form == null || form.IsDisposed)
                    return;
                SetWindowPos(form.Handle, -1 /*HWND_TOPMOST*/, 0, 0, 0, 0,
                    0x0002 /*SWP_NOMOVE*/ | 0x0001 /*SWP_NOSIZE*/ | 0x0010 /*SWP_NOACTIVATE*/ | 0x0040 /*SWP_SHOWWINDOW*/);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 切换置顶状态但不激活窗口。Form.TopMost setter 与 Form.BringToFront() 内部
        /// 都使用不带 SWP_NOACTIVATE 的 SetWindowPos，会激活窗口；在 Word 里划词时，
        /// 激活我们的窗口会让 Word 立即关闭它的浮动工具栏（mini toolbar）。
        /// </summary>
        internal static void SetTopMostNoActivate(Form form, bool topMost)
        {
            try
            {
                if (form == null || form.IsDisposed)
                    return;
                SetWindowPos(form.Handle, topMost ? -1 /*HWND_TOPMOST*/ : -2 /*HWND_NOTOPMOST*/,
                    0, 0, 0, 0,
                    0x0002 /*SWP_NOMOVE*/ | 0x0001 /*SWP_NOSIZE*/ | 0x0010 /*SWP_NOACTIVATE*/);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 把窗口完整约束进工作区：高缩放屏幕上窗口尺寸放大后，仅靠「光标 +/- 偏移」
        /// 定位很容易把窗口推出屏幕（按钮落在屏幕外时用户看到的就是「显示不全」）。
        /// 窗口比工作区还大时以工作区左上角对齐，保证标题与按钮行可见。
        ///
        /// 工作区优先按窗口句柄向系统查询（MonitorFromWindow + GetMonitorInfo）：
        /// WinForms 的 Screen 信息在部分环境下与系统实际工作区不一致（多显示器、
        /// 远程/缩放变化后的会话），句柄路径最可靠；拿不到句柄时才退回传入矩形。
        /// </summary>
        internal static void ClampToWorkingArea(Form form, Rectangle preferredArea)
        {
            try
            {
                if (form == null || form.IsDisposed)
                    return;

                Rectangle area = Rectangle.Empty;
                if (form.IsHandleCreated)
                {
                    IntPtr monitor = MonitorFromWindow(form.Handle, MonitorDefaultToNearest);
                    if (monitor != IntPtr.Zero)
                    {
                        var info = new MonitorInfoEx();
                        info.cbSize = Marshal.SizeOf(typeof(MonitorInfoEx));
                        if (GetMonitorInfo(monitor, ref info))
                            area = info.rcWork.ToRectangle();
                    }
                }
                if (area.Width <= 0 || area.Height <= 0)
                {
                    area = preferredArea.Width > 0 && preferredArea.Height > 0
                        ? preferredArea
                        : Screen.FromRectangle(form.Bounds).WorkingArea;
                }

                Rectangle bounds = form.Bounds;
                int x = bounds.X;
                int y = bounds.Y;
                if (bounds.Width <= area.Width)
                    x = Math.Min(Math.Max(x, area.Left), area.Right - bounds.Width);
                else
                    x = area.Left;
                if (bounds.Height <= area.Height)
                    y = Math.Min(Math.Max(y, area.Top), area.Bottom - bounds.Height);
                else
                    y = area.Top;

                if (x != bounds.X || y != bounds.Y)
                {
                    form.Location = new Point(x, y);
                    // 越界修正留痕：高缩放/多显示器环境的定位问题只能靠日志回溯
                    Log("划词窗口越出工作区，已修正位置：(" + bounds.X + "," + bounds.Y + ") → (" +
                        x + "," + y + ")，窗口 " + bounds.Width + "x" + bounds.Height +
                        "，工作区 (" + area.Left + "," + area.Top + ") " + area.Width + "x" + area.Height);
                }
            }
            catch
            {
            }
        }

        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public Rectangle ToRectangle()
            {
                return new Rectangle(Left, Top, Right - Left, Bottom - Top);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfoEx
        {
            public int cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, int hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }


    }

    /// <summary>浮动操作条：显示选区文本，提供"解释 / 翻译"两个动作。</summary>
    internal sealed class SelectionPopupForm : Form
    {
        private readonly Label _brandLabel;
        private readonly Label _textLabel;
        private readonly Button _explainButton;
        private readonly Button _translateButton;
        private readonly TableLayoutPanel _root;
        private Action<string> _onAction;

        public SelectionPopupForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Color.FromArgb(252, 252, 252);
            Font = new Font("Microsoft YaHei UI", 9f);

            var root = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                // 内边距/外边距同样按 DPI 换算：代码创建的窗体没有设计器缩放，
                // WinForms 不会自动放大这些像素值
                Padding = SelectionDpi.Scale(new Padding(10)),
                BackColor = BackColor,
                ColumnCount = 1
            };

            var header = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Dock = DockStyle.Top
            };
            _brandLabel = new Label
            {
                Text = HelperUiText.T("CX RAI 划词"),
                Font = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 120, 215),
                AutoSize = true
            };
            var closeButton = new Button
            {
                Text = "✕",
                Width = SelectionDpi.Scale(22),
                Height = SelectionDpi.Scale(20),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = Color.Gray,
                Font = new Font("Microsoft YaHei UI", 8f),
                TabStop = false,
                Margin = SelectionDpi.Scale(new Padding(24, 0, 0, 0)),
                Padding = new Padding(0)
            };
            closeButton.FlatAppearance.BorderSize = 0;
            closeButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(235, 235, 235);
            closeButton.Click += (s, e) => SafeClose();
            header.Controls.Add(_brandLabel, 0, 0);
            header.Controls.Add(closeButton, 1, 0);

            _textLabel = new Label
            {
                AutoSize = true,
                // 选区预览的最大尺寸：不按 DPI 放大会在高缩放屏幕上把预览压成一两行，
                // 文字被省略号截断（WinForms 的自动缩放不会处理 MaximumSize）
                MaximumSize = SelectionDpi.Scale(new Size(320, 44)),
                AutoEllipsis = true,
                BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 9f),
                Margin = SelectionDpi.Scale(new Padding(0, 6, 0, 8))
            };

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight
            };
            _explainButton = CreateActionButton(HelperUiText.T("解释"));
            _translateButton = CreateActionButton(HelperUiText.T("翻译"));
            _explainButton.Click += (s, e) => Choose("explain");
            _translateButton.Click += (s, e) => Choose("translate");
            buttons.Controls.Add(_explainButton);
            buttons.Controls.Add(_translateButton);
            if (QuickAskEntry.Enabled("selection")) { var quick = CreateActionButton("问问RAI？"); quick.Click += (sender, args) => Choose("quick"); buttons.Controls.Add(quick); }

            root.RowCount = 3;
            root.Controls.Add(header, 0, 0);
            root.Controls.Add(_textLabel, 0, 1);
            root.Controls.Add(buttons, 0, 2);
            Controls.Add(root);
            _root = root;

            // 显示后再钳制一次：Show() 之前窗口边框/尺寸尚未最终确定，
            // 此处按句柄查得的真实工作区修正位置，保证「解释 / 翻译」按钮落在屏幕内
            Shown += (s, e) => SelectionHookService.ClampToWorkingArea(this, Rectangle.Empty);
        }

        private static Button CreateActionButton(string text)
        {
            var button = new Button
            {
                Text = text,
                // 200% 缩放下 9pt 文字约 24px 高，28px 的按钮装不下：按 DPI 放大尺寸，
                // 否则按钮文字被上下裁掉（「按钮显示不全」的直接来源）
                Width = SelectionDpi.Scale(96),
                Height = SelectionDpi.Scale(28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(0, 120, 215),
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                Margin = SelectionDpi.Scale(new Padding(0, 0, 8, 0))
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(200, 210, 220);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 243, 253);
            return button;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        /// <summary>按系统深浅色设置刷新配色（每次显示前调用，切换主题后下一次划词即生效）。</summary>
        private void ApplyTheme()
        {
            bool dark = SelectionTheme.IsDarkMode();
            BackColor = SelectionTheme.WindowBack(dark);
            if (_root != null)
                _root.BackColor = BackColor;
            _textLabel.ForeColor = SelectionTheme.TextColor(dark);
            _brandLabel.ForeColor = SelectionTheme.AccentColor(dark);
            foreach (Button button in new[] { _explainButton, _translateButton })
            {
                button.BackColor = SelectionTheme.PanelBack(dark);
                button.ForeColor = SelectionTheme.AccentColor(dark);
                button.FlatAppearance.BorderColor = SelectionTheme.BorderColor(dark);
                button.FlatAppearance.MouseOverBackColor = SelectionTheme.HoverBack(dark);
            }
        }

        public void ShowFor(string text, Point cursor, bool showExplain, bool showTranslate, Action<string> onAction)
        {
            ApplyTheme();
            _onAction = onAction;
            _textLabel.Text = SelectionHookService.TrimForTitle(text);
            _explainButton.Visible = showExplain;
            _translateButton.Visible = showTranslate;
            PositionNear(cursor);
            Show();
            // 不要用 BringToFront()：它的 SetWindowPos 不带 SWP_NOACTIVATE，会激活本窗口。
            // Word 在宿主窗口失去激活时会立即关闭自己的浮动工具栏（mini toolbar），
            // 表现为「CX RAI 的弹窗一出来，Word 的菜单就没了」。
            // AssertTopMost 已经带 SWP_NOACTIVATE，置顶效果相同而不抢焦点。
            SelectionHookService.AssertTopMost(this);
        }

        private void Choose(string action)
        {
            SelectionHookService.Log("操作条动作触发：" + action);
            Action<string> callback = _onAction;
            SafeClose();
            callback?.Invoke(action);
        }

        public void SafeClose()
        {
            try
            {
                Close();
            }
            catch
            {
            }
        }

        private void PositionNear(Point cursor)
        {
            // 定位常量与估算宽度都要按 DPI 换算：窗口实际尺寸已随之放大，
            // 沿用 96 DPI 的常量会把弹窗推出屏幕边缘（按钮被挤到屏幕外）。
            Rectangle area = Screen.GetWorkingArea(cursor);
            int gap = SelectionDpi.Scale(22); // 避让 Word mini toolbar（原先 12px 会压住它）
            int x = cursor.X + gap;
            int y = cursor.Y + gap;
            int width = Math.Min(SelectionDpi.Scale(360),
                Math.Max(SelectionDpi.Scale(240), _textLabel.MaximumSize.Width + SelectionDpi.Scale(34)));
            if (x + width > area.Right)
                x = cursor.X - width - gap;
            if (x < area.Left)
                x = area.Left;
            Location = new Point(x, y);
            if (y + Height > area.Bottom)
                Location = new Point(x, Math.Max(area.Top, cursor.Y - Height - gap));
            // 兜底：任何情况下都不让弹窗越出工作区，保证「解释 / 翻译」按钮始终可点
            SelectionHookService.ClampToWorkingArea(this, area);
        }
    }

    /// <summary>浮动结果窗口：请求生成期间显示进度，完成后展示解释/翻译结果。</summary>
    internal sealed class SelectionResultForm : Form
    {
        private readonly Label _titleLabel;
        private readonly Label _statusLabel;
        private readonly ProgressBar _progress;
        private readonly RichTextBox _contentBox;
        private readonly Button _copyButton;
        private readonly Button _retryButton;
        private readonly Button _pinButton;
        private readonly ToolTip _pinToolTip = new ToolTip();
        private readonly TableLayoutPanel _root;

        private const string RegistrySubKey = @"Software\CXRAIHelper";
        private const string RegistryPinName = "SelectionPinEnabled";

        /// <summary>置顶大头针状态（跨窗口、跨会话记忆；默认置顶开启）。</summary>
        private static bool _pinEnabled = LoadPinState();

        private volatile bool _closed;
        private readonly CancellationTokenSource _requestCancellation = new CancellationTokenSource();
        private string _action;
        private string _text;
        private string _inputLang;
        private string _outputLang;
        private Point _cursor;

        /// <summary>循环划词：结果框内选中文字后延迟弹出操作条（防误触）。</summary>
        private System.Windows.Forms.Timer _loopSelectionTimer;
        private Point _loopSelectionScreenPos = Point.Empty;

        public SelectionResultForm()
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            // 结果窗在 OnHandleCreated 单独加入主应用分组；后台 Helper 保持
            // 独立身份，结果窗销毁后不再维持主应用的任务栏运行标记。
            // 操作条与语言窗是瞬时弹窗，保持 ShowInTaskbar=false。
            ShowInTaskbar = true;
            TopMost = _pinEnabled; // 大头针默认置顶，用户可随时关闭
            StartPosition = FormStartPosition.Manual;
            try
            {
                // 任务栏按钮图标取进程图标（与托盘一致）；取不到时留空由系统兜底
                this.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }
            // 结果窗的尺寸全部按 DPI 换算：代码创建窗体的自动缩放不生效，
            // 200% 缩放下窗口会装不下放大后的文字与按钮
            ClientSize = SelectionDpi.Scale(new Size(430, 360));
            MinimumSize = SelectionDpi.Scale(new Size(360, 260));
            BackColor = SystemColors.Window;
            Font = new Font("Microsoft YaHei UI", 9f);
            Text = HelperUiText.T("CX RAI 划词");

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = SelectionDpi.Scale(new Padding(12)),
                ColumnCount = 1,
                RowCount = 5,
                BackColor = BackColor
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _titleLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                MaximumSize = SelectionDpi.Scale(new Size(400, 0))
            };
            _statusLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.Gray,
                Font = new Font("Microsoft YaHei UI", 9f),
                MaximumSize = SelectionDpi.Scale(new Size(400, 0))
            };
            _progress = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Height = SelectionDpi.Scale(14),
                Dock = DockStyle.Fill
            };
            _contentBox = new RichTextBox
            {
                ReadOnly = true,
                Multiline = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = SystemColors.Window,
                Font = new Font("Microsoft YaHei UI", 10f),
                DetectUrls = false
            };

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                Dock = DockStyle.Fill
            };
            _copyButton = new Button { Text = HelperUiText.T("复制"), Width = SelectionDpi.Scale(80), Height = SelectionDpi.Scale(28) };
            _retryButton = new Button { Text = HelperUiText.T("重试"), Width = SelectionDpi.Scale(80), Height = SelectionDpi.Scale(28), Visible = false };
            var closeButton = new Button { Text = HelperUiText.T("关闭"), Width = SelectionDpi.Scale(80), Height = SelectionDpi.Scale(28) };
            // 置顶大头针（📌）：默认置顶；点击切换窗口置顶状态（状态跨窗口、跨会话记忆）
            _pinButton = new Button
            {
                Width = SelectionDpi.Scale(34),
                Height = SelectionDpi.Scale(28),
                Font = new Font("Segoe MDL2 Assets", 11f),
                Text = _pinEnabled ? "\uE840" : "\uE718", // 已置顶=取消置顶图标，未置顶=置顶图标
                FlatStyle = FlatStyle.Flat
            };
            _pinButton.FlatAppearance.BorderSize = 0;
            _pinButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(235, 235, 235);
            _pinToolTip.SetToolTip(_pinButton, _pinEnabled ? HelperUiText.T("取消窗口置顶") : HelperUiText.T("让窗口始终置顶"));
            _pinButton.Click += (s, e) => TogglePin();
            buttons.Controls.Add(_pinButton);
            buttons.Controls.Add(_copyButton);
            buttons.Controls.Add(_retryButton);
            buttons.Controls.Add(closeButton);

            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            root.Controls.Add(_titleLabel, 0, 0);
            root.Controls.Add(_statusLabel, 0, 1);
            root.Controls.Add(_progress, 0, 2);
            root.Controls.Add(_contentBox, 0, 3);
            root.Controls.Add(buttons, 0, 4);
            Controls.Add(root);
            _root = root;

            // 显示后再钳制一次：Show() 之前窗口边框/尺寸尚未最终确定，
            // 此处按句柄查得的真实工作区修正位置，保证按钮行落屏幕内
            Shown += (s, e) => SelectionHookService.ClampToWorkingArea(this, Rectangle.Empty);

            _copyButton.Click += (s, e) => CopyResult();
            _retryButton.Click += (s, e) =>
            {
                SafeClose();
                SelectionHookService.SubmitRequest(_action, _text, _cursor, _inputLang, _outputLang);
            };
            closeButton.Click += (s, e) => SafeClose();
            FormClosing += (s, e) =>
            {
                _closed = true;
                _requestCancellation.Cancel();
                if (_loopSelectionTimer != null)
                {
                    _loopSelectionTimer.Stop();
                    _loopSelectionTimer.Dispose();
                    _loopSelectionTimer = null;
                }
            };
            FormClosed += (s, e) => SelectionHookService.RemoveResultWindow(this);

            // 循环划词：在结果框内二次选中文字（鼠标拖选或 Shift+方向键），
            // 短暂防抖后弹出操作条，可对子选区继续解释/翻译
            _loopSelectionTimer = new System.Windows.Forms.Timer { Interval = 350 };
            _loopSelectionTimer.Tick += (s, e) =>
            {
                _loopSelectionTimer.Stop();
                TryShowLoopPopup();
            };
            _contentBox.MouseUp += (s, e) =>
            {
                if (_closed || _contentBox.SelectionLength <= 0)
                    return;
                _loopSelectionScreenPos = _contentBox.PointToScreen(e.Location);
                _loopSelectionTimer.Stop();
                _loopSelectionTimer.Start();
            };
            _contentBox.KeyUp += (s, e) =>
            {
                if (_closed || _contentBox.SelectionLength <= 0)
                    return;
                try
                {
                    _loopSelectionScreenPos = _contentBox.PointToScreen(
                        _contentBox.GetPositionFromCharIndex(_contentBox.SelectionStart));
                }
                catch
                {
                    _loopSelectionScreenPos = _contentBox.PointToScreen(new Point(4, 4));
                }
                _loopSelectionTimer.Stop();
                _loopSelectionTimer.Start();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Program.ApplyResultWindowIdentity(Handle);
        }

        /// <summary>循环划词：把结果框内的选中文本交给操作条（解释/翻译），新结果替换当前结果窗。</summary>
        private void TryShowLoopPopup()
        {
            try
            {
                if (_closed || _contentBox.SelectionLength <= 0)
                    return;
                string text = _contentBox.SelectedText;
                if (string.IsNullOrWhiteSpace(text))
                    return;
                text = text.Trim();
                if (text.Length > 3000)
                    text = text.Substring(0, 3000);
                if (_loopSelectionScreenPos == Point.Empty)
                    _loopSelectionScreenPos = _contentBox.PointToScreen(new Point(4, 4));
                // 循环划词：保留当前结果窗，新结果在独立窗口显示
                SelectionHookService.ShowPopup(text, _loopSelectionScreenPos, true);
            }
            catch
            {
            }
        }

        /// <summary>切换置顶大头针：开启时窗口始终悬浮，关闭时恢复普通窗口行为。</summary>
        private void TogglePin()
        {
            _pinEnabled = !_pinEnabled;
            SavePinState(_pinEnabled);
            // 同样不能用 TopMost 属性或 BringToFront()：两者都会激活窗口，
            // 在 Word 里会顺手关掉它的浮动工具栏（见 AssertTopMost 的说明）。
            SelectionHookService.SetTopMostNoActivate(this, _pinEnabled);
            _pinButton.Text = _pinEnabled ? "\uE840" : "\uE718";
            _pinToolTip.SetToolTip(_pinButton, _pinEnabled ? HelperUiText.T("取消窗口置顶") : HelperUiText.T("让窗口始终置顶"));
            SelectionHookService.AssertTopMost(this);
            SelectionHookService.Log("划词结果窗置顶已" + (_pinEnabled ? "开启" : "关闭"));
        }

        private static bool LoadPinState()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistrySubKey))
                {
                    if (key?.GetValue(RegistryPinName) is int value)
                        return value != 0;
                }
            }
            catch
            {
            }
            return true; // 默认置顶开启
        }

        private static void SavePinState(bool enabled)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegistrySubKey))
                {
                    if (key != null)
                        key.SetValue(RegistryPinName, enabled ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch
            {
            }
        }

        /// <summary>提交成功后的加载状态：轮询响应文件直至拿到结果。</summary>
        /// <summary>按系统深浅色设置刷新配色（每次显示前调用）。</summary>
        private void ApplyTheme()
        {
            bool dark = SelectionTheme.IsDarkMode();
            BackColor = SelectionTheme.ContentBack(dark);
            if (_root != null)
                _root.BackColor = BackColor;
            _titleLabel.ForeColor = SelectionTheme.TextColor(dark);
            _statusLabel.ForeColor = dark ? Color.FromArgb(180, 180, 180) : Color.Gray;
            _contentBox.BackColor = SelectionTheme.ContentBack(dark);
            _contentBox.ForeColor = SelectionTheme.TextColor(dark);
            foreach (Button button in new[] { _copyButton, _retryButton, _pinButton })
            {
                button.BackColor = SelectionTheme.PanelBack(dark);
                button.ForeColor = SelectionTheme.TextColor(dark);
                button.FlatAppearance.BorderColor = SelectionTheme.BorderColor(dark);
                button.FlatAppearance.MouseOverBackColor = SelectionTheme.HoverBack(dark);
            }
        }

        public void StartRequest(string action, string text, string id, Point cursor,
            string inputLang = "auto", string outputLang = "en")
        {
            ApplyTheme();
            _action = action;
            _text = text;
            _cursor = cursor;
            _inputLang = inputLang;
            _outputLang = outputLang;
            _titleLabel.Text = BuildTitle(action, text, outputLang);
            _statusLabel.Text = HelperUiText.T("正在生成结果，请稍候…");
            _statusLabel.ForeColor = Color.Gray;
            _statusLabel.Visible = true;
            _progress.Visible = true;
            _contentBox.Visible = false;
            _copyButton.Enabled = false;
            _retryButton.Visible = false;
            PositionNear(cursor);
            Show();
            // Win11：新置顶窗口可能被其他置顶窗口压制，强制跳回置顶
            SelectionHookService.AssertTopMost(this);
            SelectionHookService.Log("结果窗已显示 id=" + id + " 位置=(" + Location.X + "," + Location.Y + ") 可见=" + Visible);
            _ = RunRequestAsync();
        }

        /// <summary>应用未运行或提交失败时的错误状态。</summary>
        public void ShowError(string action, string text, string message, Point cursor,
            string inputLang = "auto", string outputLang = "en")
        {
            ApplyTheme();
            _action = action;
            _text = text;
            _cursor = cursor;
            _inputLang = inputLang;
            _outputLang = outputLang;
            _titleLabel.Text = BuildTitle(action, text, outputLang);
            _statusLabel.Text = message ?? HelperUiText.T("无法获取结果。");
            _statusLabel.ForeColor = Color.Firebrick;
            _statusLabel.Visible = true;
            _progress.Visible = false;
            _contentBox.Visible = false;
            _copyButton.Enabled = false;
            _retryButton.Visible = true;
            PositionNear(cursor);
            Show();
            // Win11：新置顶窗口可能被其他置顶窗口压制，强制跳回置顶
            SelectionHookService.AssertTopMost(this);
            SelectionHookService.Log("结果窗错误状态已显示：" + (message ?? "未知错误"));
        }

        private static string BuildTitle(string action, string text, string outputLang)
        {
            if (string.Equals(action, "translate", StringComparison.OrdinalIgnoreCase))
                return HelperUiText.T("翻译 → ") + SelectionHookService.LanguageName(outputLang) +
                    "  ·  " + SelectionHookService.TrimForTitle(text);
            return HelperUiText.T("解释  ·  ") + SelectionHookService.TrimForTitle(text);
        }

        private async Task RunRequestAsync()
        {
            var result = await DesktopRuntime.SelectAsync(_action, _text, _inputLang, _outputLang, partial =>
            {
                if (!_closed && IsHandleCreated)
                    BeginInvoke((Action)(() => { if (!_closed) ApplyPartialContent(partial); }));
            }, _requestCancellation.Token);
            if (!_closed && IsHandleCreated)
                BeginInvoke((Action)(() => { if (!_closed) ShowOutcome(result.Success, result.Content, result.Error); }));
        }

        /// <summary>
        /// 流式显示：把生成中的内容增量写入结果框（纯追加，避免整框重设造成闪烁），
        /// 并保持滚动到底部。这里直接显示原文，最终结果仍由 ShowOutcome 做 Markdown 清理。
        /// </summary>
        private void ApplyPartialContent(string content)
        {
            if (_closed || string.IsNullOrEmpty(content))
                return;
            try
            {
                _progress.Visible = true;      // 仍在生成
                _statusLabel.Visible = false;  // 有内容后不再显示"正在生成"提示
                if (!_contentBox.Visible)
                {
                    _contentBox.Text = string.Empty;
                    _contentBox.Visible = true;
                }
                if (content.Length >= _contentBox.TextLength &&
                    content.StartsWith(_contentBox.Text, StringComparison.Ordinal))
                {
                    // 累积内容以既有文本为前缀：只追加新增部分（无闪烁）
                    _contentBox.AppendText(content.Substring(_contentBox.TextLength));
                }
                else
                {
                    _contentBox.Text = content; // 回退：内容被重写，整体替换
                }
                _contentBox.SelectionStart = _contentBox.TextLength;
                _contentBox.ScrollToCaret();
                _copyButton.Enabled = true;
            }
            catch
            {
            }
        }

        private void ShowOutcome(bool success, string content, string error)
        {
            if (_closed)
                return;
            _progress.Visible = false;
            _retryButton.Visible = true;
            bool hasContent = !string.IsNullOrWhiteSpace(content);
            if (hasContent) _contentBox.Text = SelectionHookService.PlainText(content);
            _contentBox.Visible = hasContent;
            _copyButton.Enabled = hasContent;
            _statusLabel.Visible = !success || !hasContent;
            if (_statusLabel.Visible)
            {
                _statusLabel.Text = error ?? HelperUiText.T("无法获取结果。");
                _statusLabel.ForeColor = Color.Firebrick;
            }
        }

        private void CopyResult()
        {
            try
            {
                if (!Monitor.TryEnter(SelectionHookService.ClipboardGateForUi, TimeSpan.FromSeconds(3)))
                    return;
                try
                {
                    if (!string.IsNullOrEmpty(_contentBox.Text))
                        Clipboard.SetText(_contentBox.Text);
                }
                finally
                {
                    Monitor.Exit(SelectionHookService.ClipboardGateForUi);
                }
            }
            catch
            {
            }
        }

        public void SafeClose()
        {
            _closed = true;
            try
            {
                Close();
            }
            catch
            {
            }
        }

        private void PositionNear(Point cursor)
        {
            // 定位常量按 DPI 换算（窗口尺寸已随之放大，否则弹窗会被推出屏幕）
            Rectangle area = Screen.GetWorkingArea(cursor);
            int gap = SelectionDpi.Scale(22); // 避让 Word mini toolbar（原先 14px 会压住它）
            int x = cursor.X + gap;
            int y = cursor.Y + gap;
            if (x + Width > area.Right)
                x = cursor.X - Width - gap;
            if (y + Height > area.Bottom)
                y = Math.Max(area.Top, cursor.Y - Height - gap);
            if (x < area.Left)
                x = area.Left;
            if (y < area.Top)
                y = area.Top;
            Location = new Point(x, y);
            // 兜底：窗口整体不越出工作区，保证按钮行始终可见可点
            SelectionHookService.ClampToWorkingArea(this, area);
        }
    }

    /// <summary>划词翻译的二级窗口：选择输入语言（自动检测）与输出语言（默认英语）。</summary>
    internal sealed class SelectionLanguageForm : Form
    {
        private readonly ComboBox _inputCombo;
        private readonly ComboBox _outputCombo;
        private readonly TableLayoutPanel _root;
        private readonly List<Button> _themeButtons = new List<Button>();
        private Action<string, string> _onConfirm;

        public SelectionLanguageForm()
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            // 语言窗的尺寸同样按 DPI 换算：自动缩放对代码创建的窗体不生效，
            // 200% 缩放下 Absolute 行高（按钮行）不够高会把按钮裁掉
            ClientSize = SelectionDpi.Scale(new Size(300, 152));
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = SystemColors.Window;
            Font = new Font("Microsoft YaHei UI", 9f);
            Text = HelperUiText.T("CX RAI 翻译");

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = SelectionDpi.Scale(new Padding(12)),
                ColumnCount = 2,
                RowCount = 3
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SelectionDpi.Scale(76)));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, SelectionDpi.Scale(36)));

            _inputCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = SelectionDpi.Scale(170),
                Anchor = AnchorStyles.Left | AnchorStyles.Right
            };
            _outputCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = SelectionDpi.Scale(170),
                Anchor = AnchorStyles.Left | AnchorStyles.Right
            };
            FillLanguages();

            var translateButton = new Button { Text = HelperUiText.T("翻译"), Width = SelectionDpi.Scale(76), Height = SelectionDpi.Scale(28) };
            var cancelButton = new Button { Text = HelperUiText.T("取消"), Width = SelectionDpi.Scale(76), Height = SelectionDpi.Scale(28) };
            _themeButtons.Add(translateButton);
            _themeButtons.Add(cancelButton);
            translateButton.Click += (s, e) => Confirm();
            cancelButton.Click += (s, e) => SafeClose();

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Fill
            };
            buttons.Controls.Add(translateButton);
            buttons.Controls.Add(cancelButton);

            root.Controls.Add(new Label { Text = HelperUiText.T("输入语言"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = SelectionDpi.Scale(new Padding(0, 8, 0, 0)) }, 0, 0);
            root.Controls.Add(_inputCombo, 1, 0);
            root.Controls.Add(new Label { Text = HelperUiText.T("输出语言"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = SelectionDpi.Scale(new Padding(0, 8, 0, 0)) }, 0, 1);
            root.Controls.Add(_outputCombo, 1, 1);
            root.Controls.Add(buttons, 0, 2);
            root.SetColumnSpan(buttons, 2);
            Controls.Add(root);
            _root = root;

            // 显示后再钳制一次（模态窗同样会在 ShowDialog 内触发 Shown），
            // 按句柄查得的真实工作区修正位置，保证按钮行落屏幕内
            Shown += (s, e) => SelectionHookService.ClampToWorkingArea(this, Rectangle.Empty);

            // 兜底：按内容实测尺寸兜一次底（不同字体的 DPI 度量与像素换算未必完全吻合），
            // 只放大不缩小，确保按钮行不会被客户端区域裁掉
            try
            {
                Size preferred = root.PreferredSize;
                int margin = SelectionDpi.Scale(4);
                if (preferred.Width > 0 && preferred.Height > 0 &&
                    (preferred.Width + margin > ClientSize.Width || preferred.Height + margin > ClientSize.Height))
                {
                    ClientSize = new Size(
                        Math.Max(ClientSize.Width, preferred.Width + margin),
                        Math.Max(ClientSize.Height, preferred.Height + margin));
                }
            }
            catch
            {
            }

            AcceptButton = translateButton;
            CancelButton = cancelButton;
        }

        private sealed class LanguageOption
        {
            public readonly string Code;
            public readonly string Name;

            public LanguageOption(string code, string name)
            {
                Code = code;
                Name = name;
            }

            public override string ToString()
            {
                return Name;
            }
        }

        private void FillLanguages()
        {
            _inputCombo.Items.Clear();
            _outputCombo.Items.Clear();
            _inputCombo.Items.Add(new LanguageOption("auto", HelperUiText.T("自动检测")));
            foreach (KeyValuePair<string, string> pair in SelectionHookService.Languages)
            {
                _inputCombo.Items.Add(new LanguageOption(pair.Key, pair.Value));
                _outputCombo.Items.Add(new LanguageOption(pair.Key, pair.Value));
            }
        }

        /// <summary>显示语言选择窗口（模态，运行于钩子线程）。确认后回调输入/输出语言代码。</summary>
        /// <summary>按系统深浅色设置刷新配色（每次显示前调用）。</summary>
        private void ApplyTheme()
        {
            bool dark = SelectionTheme.IsDarkMode();
            BackColor = SelectionTheme.ContentBack(dark);
            if (_root != null)
                _root.BackColor = BackColor;
            foreach (Button button in _themeButtons)
            {
                button.BackColor = SelectionTheme.PanelBack(dark);
                button.ForeColor = SelectionTheme.TextColor(dark);
                button.FlatAppearance.BorderColor = SelectionTheme.BorderColor(dark);
            }
        }

        public void ShowForLanguages(Point cursor, Action<string, string> onConfirm)
        {
            ApplyTheme();
            FillLanguages();
            _onConfirm = onConfirm;
            string[] last = SelectionHookService.LoadLastLanguages();
            SelectItem(_inputCombo, last[0]);
            SelectItem(_outputCombo, last[1]);
            PositionNear(cursor);
            // Win11：置顶窗口可能被其他置顶窗口压制，显示前先置顶（模态窗另走 z 序）
            SelectionHookService.AssertTopMost(this);
            ShowDialog();
        }

        private static void SelectItem(ComboBox combo, string code)
        {
            foreach (object item in combo.Items)
                if (item is LanguageOption option && string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            combo.SelectedIndex = 0;
        }

        private void Confirm()
        {
            string input = _inputCombo.SelectedItem is LanguageOption inputOption ? inputOption.Code : "auto";
            string output = _outputCombo.SelectedItem is LanguageOption outputOption ? outputOption.Code : "en";
            SelectionHookService.SaveLastLanguages(input, output);
            Action<string, string> callback = _onConfirm;
            SafeClose();
            callback?.Invoke(input, output);
        }

        public void SafeClose()
        {
            try
            {
                Close();
            }
            catch
            {
            }
        }

        private void PositionNear(Point cursor)
        {
            // 定位常量按 DPI 换算（窗口尺寸已随之放大，否则弹窗会被推出屏幕）
            Rectangle area = Screen.GetWorkingArea(cursor);
            int gap = SelectionDpi.Scale(22); // 避让 Word mini toolbar（原先 14px 会压住它）
            int x = cursor.X + gap;
            int y = cursor.Y + gap;
            if (x + Width > area.Right)
                x = cursor.X - Width - gap;
            if (y + Height > area.Bottom)
                y = Math.Max(area.Top, cursor.Y - Height - gap);
            if (x < area.Left)
                x = area.Left;
            if (y < area.Top)
                y = area.Top;
            Location = new Point(x, y);
            // 兜底：窗口整体不越出工作区，保证按钮行始终可见可点
            SelectionHookService.ClampToWorkingArea(this, area);
        }
    }

    /// <summary>
    /// UIA 选区查询子进程模式（--uia-query &lt;hwnd&gt; &lt;输出文件&gt;）：
    /// 在独立进程中执行跨进程 UIA 调用。Win11 上部分应用（Office/Edge）的 UIA
    /// 提供程序可能导致调用进程崩溃——隔离到子进程后，崩溃/卡死只影响查询本身，
    /// 不会拖垮辅助进程（桌面宠物、划词钩子）或阻塞系统。
    /// </summary>
    internal static class SelectionUiaChild
    {
        public static int Run(string[] args)
        {
            long hwndValue;
            if (args.Length < 4 || !long.TryParse(args[2], out hwndValue))
                return 1;
            string outFile = args[3];
            try
            {
                string text = SelectionHookService.QuerySelectionFromWindow((IntPtr)hwndValue);
                string json = string.IsNullOrWhiteSpace(text)
                    ? "{\"ok\":false}"
                    : "{\"ok\":true,\"text\":\"" + CommandEngine.EscapeJson(text) + "\"}";
                CommandEngine.WriteFileWithRetry(outFile, json, 3);
                return 0;
            }
            catch
            {
                try
                {
                    CommandEngine.WriteFileWithRetry(outFile, "{\"ok\":false}", 2);
                }
                catch
                {
                }
                return 1;
            }
        }
    }

    /// <summary>
    /// 常驻 UIA 工作进程（--uia-worker &lt;工作目录&gt;）：
    /// 轮询工作目录中的 &lt;id&gt;.req.json（含目标窗口句柄），执行 UIA 选区查询后
    /// 写回 &lt;id&gt;.resp.json。与主进程隔离，Office/Edge 的 UIA 提供程序即使导致
    /// 本进程崩溃，也不影响辅助进程；Office 类应用的 UIA 提供程序首次初始化很慢，
    /// 常驻进程让初始化成本只付一次，后续查询秒回。
    /// </summary>
    internal static class SelectionUiaWorker
    {
        public static int Run(string[] args)
        {
            if (args.Length < 3)
                return 1;
            string workDir = args[2];
            int parentPid = 0;
            if (args.Length >= 4)
                int.TryParse(args[3], out parentPid);
            try
            {
                Directory.CreateDirectory(workDir);
            }
            catch
            {
                return 1;
            }

            // 单例：同一时刻只允许一个工作进程（主实例被强杀时旧 worker 不会自行退出，
            // 没有这道互斥就会累积多个 worker 竞争同一请求目录）
            using (var single = new Mutex(true, @"Local\CXRAIHelper_UiaWorker", out bool createdNew))
            {
                if (!createdNew)
                    return 0;
                return RunLoop(workDir, parentPid);
            }
        }

        private static int RunLoop(string workDir, int parentPid)
        {
            DateTime lastRequestUtc = DateTime.UtcNow;
            using (var wake = new SelectionIpcSignal(workDir, "*.req.json"))
            {
            while (true)
            {
                try
                {
                    foreach (string requestFile in Directory.GetFiles(workDir, "*.req.json"))
                    {
                        try
                        {
                            lastRequestUtc = DateTime.UtcNow;
                            string json = CommandEngine.ReadFileWithRetry(requestFile, 3);
                            if (json == null)
                                continue;
                            string id = CommandEngine.ReadJsonField(json, "id");
                            long hwndValue;
                            long.TryParse(CommandEngine.ReadJsonField(json, "hwnd"), out hwndValue);
                            string text = hwndValue != 0
                                ? QueryOnSta((IntPtr)hwndValue)
                                : null;
                            string response = string.IsNullOrWhiteSpace(text)
                                ? "{\"ok\":false}"
                                : "{\"ok\":true,\"text\":\"" + CommandEngine.EscapeJson(text) + "\"}";
                            CommandEngine.WriteFileWithRetry(
                                Path.Combine(workDir, id + ".resp.json"), response, 3);
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try
                            {
                                if (File.Exists(requestFile))
                                    File.Delete(requestFile);
                            }
                            catch
                            {
                            }
                        }
                    }
                }
                catch
                {
                }
                // Retire idle workers instead of leaving a second Helper resident.
                // Keep a recently used provider warm without repeatedly scanning while idle.
                if (DateTime.UtcNow - lastRequestUtc > TimeSpan.FromSeconds(30)) return 0;
                // 父进程（主实例）已退出：自行退出，别留下孤儿 worker
                if (parentPid != 0)
                {
                    try
                    {
                        using (Process parent = Process.GetProcessById(parentPid))
                        {
                        }
                    }
                    catch
                    {
                        return 0;
                    }
                }
                wake.Wait(1000);
            }
            }
        }

        /// <summary>
        /// UIA 查询的硬超时（毫秒）。超过即认为提供程序挂起（文件对话框、正在重绘的
        /// 窗口、无响应的应用都会出现）。
        /// </summary>
        private const int QueryTimeoutMs = 4000;

        /// <summary>
        /// 在 STA 线程执行 UIA 查询（UIA 提供程序对 STA 兼容性更好）。
        ///
        /// 原实现用无参 thread.Join() 等待，一旦提供程序挂起，这个线程就永久卡住，
        /// worker 的轮询循环随之停摆——所有后续查询全部超时，且卡住的是 UIA 内部状态，
        /// 无法在进程内恢复（实测日志：开始捕获后再无下文，17 秒后连续三次
        /// "上次捕获疑似卡死"，划词被永久挡在门外）。
        ///
        /// 因此超时后直接退出本进程：主实例会重新拉起一个干净的 worker，
        /// 让"卡死"这件事变成一次可自愈的重启而不是永久失效。
        /// </summary>
        private static string QueryOnSta(IntPtr hwnd)
        {
            string result = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = SelectionHookService.QuerySelectionFromWindow(hwnd);
                }
                catch
                {
                }
            })
            {
                IsBackground = true,
                Name = "UiaWorker-Query"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(QueryTimeoutMs))
                Environment.Exit(3);
            return result;
        }
    }
}
