using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CXRAIHelper
{
    /// <summary>
    /// 桌面宠物（MasterTea）：全透明、置顶的独立小窗，展示 CX RAI 的宠物形象。
    /// 状态由 UWP 侧通过桥接动作 pet:set 下发（hello/chat/desktop/idle/hide）：
    ///   hello   → 应用刚启动时
    ///   chat    → 普通对话生成中
    ///   desktop → 本地电脑模式输出中
    ///   idle    → 空闲：呼吸、眨眼、留意光标或摆弄随身物件
    ///   hide    → 隐藏宠物
    /// 配置由 pet:config 下发（enabled 开关、宠物大小、始终置顶、点击宠物行为），配置保存在 UWP 侧。
    /// 关闭开关后宠物完全隐藏并忽略状态命令；重新开启立即恢复空闲动画。
    /// 非 idle 状态停留一段时间后自动回到 idle（hello 8 秒；chat/desktop 5 分钟兜底，
    /// 防止应用侧漏发结束事件导致宠物卡在某个状态）。
    ///
    /// 渲染采用 UpdateLayeredWindow 逐像素 Alpha（抗锯齿边缘也能正确透明）；
    /// 命中区域按帧 Alpha 形状缓存，避免每帧重复计算。
    /// 置顶采用 TopMost + SetWindowPos(HWND_TOPMOST) 双重保证，并周期性重申置顶与位置钳制，
    /// 防止被其他程序夺走置顶或随分辨率/显示器变化移出屏幕而“莫名消失”。
    /// 交互：左键点击触发点击动作（写入 PetClick 桥接目录供 UWP 执行），左键拖动移动位置
    /// （位置记忆在注册表），右键菜单隐藏/显示。
    /// </summary>
    internal static class DesktopPet
    {
        private const string PetClickFolderName = "PetClick";
        private const string PetVisibilityFileName = "petvis.req.json";
        private const int DefaultDisplaySize = 192;
        private const int MinDisplaySize = 128;
        private const int MaxDisplaySize = 256;
        private const int HelloReturnIdleSeconds = 8;
        private const int StateFailsafeSeconds = 300;
        private const int ClickDragThresholdPixels = 4;
        private const int PetPositionMarginRight = 16;
        private const int PetPositionMarginBottom = 8;
        private const string RegistrySubKey = @"Software\CXRAIHelper";
        private const string RegistryPositionName = "PetPosition";
        private const string RegistryEnabledName = "PetEnabled";
        private const string RegistryHiddenName = "PetHidden";

        private static readonly Random RandomSource = new Random();

        private static readonly object PendingLock = new object();
        private static string _pendingState;
        private static string _pendingBubble;
        private static bool _started;

        private static Form _form;
        private static System.Windows.Forms.Timer _idleTimer;
        private static System.Windows.Forms.Timer _stateTimer;
        private static string _state = "hide";
        private static DateTime _stateChangedUtc = DateTime.UtcNow;
        internal static bool IsBusy => (_state == "chat" || _state == "desktop") && DateTime.UtcNow - _stateChangedUtc < TimeSpan.FromSeconds(StateFailsafeSeconds);
        private static Point _dragOffset = Point.Empty;
        private static Point _mouseDownScreen = Point.Empty;
        private static bool _mouseDownCaptured;
        private static bool _dragging;
        private static double _swingAngle, _swingSpeed;
        private static long _swingTick;
        private static int _swingLastX, _swingX;
        private static bool _hoverArmed;
        private static readonly Stopwatch MotionClock = Stopwatch.StartNew();
        private static readonly Stopwatch IdleClock = new Stopwatch();
        private static long _nextHover, _lastBreak = -1;
        private static Point _aim;
        private static int _idleAction = -1;
        private static int _maintenanceCounter;

        // 配置（UWP 侧下发；窗体就绪前暂存在字段里，创建后立即应用）
        //
        // 开关必须持久化：辅助进程常驻且注册了开机自启，而 UWP 应用未必同时启动。
        // 只存内存时，用户关掉宠物后只要辅助进程自行重启（开机自启/崩溃拉起），
        // _enabled 就回到默认 true —— 表现为「关掉的桌面宠物又自己冒出来」。
        private static bool _enabled = LoadEnabledState();

        /// <summary>用户右键菜单「隐藏宠物」的持久化状态（UWP 未运行、来不及回报开关时仍然生效）。</summary>
        private static bool _hiddenByUser = LoadHiddenState();

        /// <summary>最近一次已写入注册表的开关值（-1 = 未知），用于幂等落盘。</summary>
        private static int _lastPersistedEnabled = -1;
        private static int _displaySize = DefaultDisplaySize;
        private static bool _alwaysOnTop = true;
        private static string _clickAction = "main";
        private static string _bubbleCorner;   // rounded / square；null 时按系统版本取默认
        private static bool _animEnabled = ReadPetState("motion") != "0";
        private static string _appearance = CXPet.TeaAppearance.FromSaved(ReadPetState("appearance"));

        private static System.Windows.Forms.Timer _animTimer;
        private static TeaSprites _sprites;
        private static TeaPose _pose;
        private static int _detail;
        private static bool _between;
        private static byte[] _hitPixels;
        private static TeaBeat[] _clip;
        private static int _beatIndex;
        private static bool _lastTapWasPraise;
        private static bool _systemMotionEnabled = true;
        private static bool MotionEnabled => _animEnabled && _systemMotionEnabled;

        /// <summary>气泡圆角半径（像素）：Win11 默认圆角 12，Win10 默认方角 0。</summary>
        internal static int BubbleCornerRadius
        {
            get
            {
                if (string.Equals(_bubbleCorner, "rounded", StringComparison.OrdinalIgnoreCase))
                    return 12;
                if (string.Equals(_bubbleCorner, "square", StringComparison.OrdinalIgnoreCase))
                    return 0;
                return IsWindows11OrLater() ? 12 : 0;
            }
        }

        private static bool IsWindows11OrLater()
        {
            try
            {
                return Environment.OSVersion.Version.Major >= 10 &&
                    Environment.OSVersion.Version.Build >= 22000;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>启动宠物窗口线程（独立 STA + 消息泵）。</summary>
        public static void Start()
        {
            if (_started)
                return;
            _started = true;
            var thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "CXRAIHelper-Pet"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        /// <summary>由桥接监听线程调用，切换宠物状态（失败静默，不阻塞命令处理）。</summary>
        public static void SetState(string state)
        {
            if (!_started)
                return;
            string normalized = NormalizeState(state);
            try
            {
                if (_form != null && _form.IsHandleCreated)
                {
                    _form.BeginInvoke(new Action(() => ApplyState(normalized)));
                }
                else
                {
                    // 窗体尚未创建（Helper 刚启动，首个状态已到）：暂存，窗体线程创建后立即应用
                    lock (PendingLock)
                        _pendingState = normalized;
                }
            }
            catch
            {
            }
        }

        /// <summary>由桥接监听线程调用，应用宠物配置（开关/大小/始终置顶/点击动作/气泡样式/动态效果）。</summary>
        public static void Configure(bool enabled, int size, bool alwaysOnTop, string clickAction, string bubbleCorner, bool animEnabled, string appearance)
        {
            if (!_started)
                return;

            // 开关落盘必须在调用线程同步完成，不能只依赖宠物线程里的 ApplyConfig：
            // 宠物线程可能正忙（动画/渲染/消息泵停摆），BeginInvoke 排队的配置要数秒后才执行，
            // 这段时间里若辅助进程重启，就会又按默认 true 把宠物显示出来。
            PersistEnabledIfChanged(enabled);

            try
            {
                if (_form != null && _form.IsHandleCreated)
                {
                    _form.BeginInvoke(new Action(() => ApplyConfig(enabled, size, alwaysOnTop, clickAction, bubbleCorner, animEnabled, appearance)));
                }
                else
                {
                    // 窗体尚未创建：配置先暂存到字段（创建后立即应用）。
                    // 开关已在方法开头同步落盘（见 PersistEnabledIfChanged）。
                    if (enabled && !_enabled && _hiddenByUser)
                    {
                        _hiddenByUser = false;
                        SaveHiddenState(false);
                    }
                    lock (PendingLock)
                    {
                        _enabled = enabled;
                        if (size >= MinDisplaySize && size <= MaxDisplaySize)
                            _displaySize = size;
                        _alwaysOnTop = alwaysOnTop;
                        if (!string.IsNullOrWhiteSpace(clickAction))
                            _clickAction = clickAction;
                        if (!string.IsNullOrWhiteSpace(bubbleCorner))
                            _bubbleCorner = bubbleCorner;
                        SaveAppearanceAndMotion(appearance, animEnabled);
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>由桥接监听线程调用，在宠物旁边显示闲话气泡（失败静默）。</summary>
        public static void ShowBubble(string text)
        {
            if (!_started || string.IsNullOrWhiteSpace(text))
                return;
            try
            {
                if (_form != null && _form.IsHandleCreated)
                {
                    _form.BeginInvoke(new Action(() => ShowBubbleOnUiThread(text)));
                }
                else
                {
                    lock (PendingLock)
                        _pendingBubble = text;
                }
            }
            catch
            {
            }
        }

        /// <summary>宠物窗体线程上显示气泡（宠物不可见/开关关闭时忽略）。</summary>
        private static void ShowBubbleOnUiThread(string text)
        {
            if (_form == null || _form.IsDisposed || !_form.Visible || !_enabled)
                return;
            try
            {
                PetBubbleForm.ShowNear(_form, text);
            }
            catch
            {
            }
        }

        private static string NormalizeState(string state)
        {
            switch ((state ?? string.Empty).ToLowerInvariant())
            {
                case "hello": return "hello";
                case "chat": return "chat";
                case "desktop": return "desktop";
                case "hide": return "hide";
                default: return "idle";
            }
        }

        /// <summary>
        /// 宠物线程主体：窗体消息循环退出或异常时自动重建（间隔 3 秒），
        /// 保证宠物在 Win11 各种合成器/窗口异常后都能恢复，而不是永久消失。
        /// 线程为后台线程，进程退出时随之消亡，无需主动退出逻辑。
        /// </summary>
        private static void ThreadMain()
        {
            int attempt = 0;
            while (true)
            {
                attempt++;
                try
                {
                    RunPetOnce();
                    // 消息循环正常结束（窗体被销毁，如窗口句柄失效后的自愈重建）
                    SelectionHookService.Log("宠物消息循环退出（第 " + attempt + " 次），自动重建");
                }
                catch (Exception ex)
                {
                    SelectionHookService.Log("宠物线程异常（第 " + attempt + " 次，将自动重建）：" + ex.Message);
                }
                // 清理本次残留的窗体/定时器，避免重建时重复
                try
                {
                    if (_form != null)
                    {
                        _form.Dispose();
                        _form = null;
                    }
                }
                catch
                {
                    _form = null;
                }
                try
                {
                    if (_idleTimer != null)
                    {
                        _idleTimer.Stop();
                        _idleTimer.Dispose();
                        _idleTimer = null;
                    }
                    if (_stateTimer != null)
                    {
                        _stateTimer.Stop();
                        _stateTimer.Dispose();
                        _stateTimer = null;
                    }
                    if (_animTimer != null)
                    {
                        _animTimer.Stop();
                        _animTimer.Dispose();
                        _animTimer = null;
                    }
                    _sprites?.Dispose();
                    _sprites = null;
                }
                catch
                {
                }
                try
                {
                    Thread.Sleep(3000);
                }
                catch
                {
                }
            }
        }

        private static void RunPetOnce()
        {
            Application.EnableVisualStyles();

            _form = new PetForm
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                TopMost = _alwaysOnTop,
                StartPosition = FormStartPosition.Manual,
                Width = _displaySize,
                Height = _displaySize,
                BackColor = Color.Black,
                Text = "CX RAI · " + HelperUiText.T("桌面宠物")
            };
            AddLayeredWindowStyle();

            _idleTimer = new System.Windows.Forms.Timer();
            _idleTimer.Tick += (sender, args) => AdvanceIdleFrame();
            _stateTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _stateTimer.Tick += (sender, args) => StateTimerTick();
            _animTimer = new System.Windows.Forms.Timer();
            _animTimer.Tick += (sender, args) => AnimTimerTick();

            _form.MouseDown += Form_MouseDown;
            _form.AllowDrop = true;
            _form.DragEnter += (sender, args) => { if (QuickAskEntry.Enabled("pet") && (args.Data.GetDataPresent(DataFormats.FileDrop) || args.Data.GetDataPresent(DataFormats.UnicodeText))) args.Effect = DragDropEffects.Copy; };
            _form.DragDrop += (sender, args) =>
            {
                if (!QuickAskEntry.Enabled("pet")) return;
                if (args.Data.GetData(DataFormats.FileDrop) is string[] paths) QuickAskEntry.Open(null, paths);
                else if (args.Data.GetData(DataFormats.UnicodeText) is string text) QuickAskEntry.Open(text);
            };
            _form.MouseMove += Form_MouseMove;
            _form.MouseUp += Form_MouseUp;
            _form.Disposed += (sender, args) => Application.ExitThread();
            _form.MouseEnter += (sender, args) => _hoverArmed = true;
            _form.MouseLeave += (sender, args) => _hoverArmed = false;
            _form.MouseHover += (sender, args) => ReactToHover();
            _form.MouseCaptureChanged += (sender, args) =>
            {
                if (_mouseDownCaptured && !_form.Capture) EndDrag(false);
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add(HelperUiText.T("隐藏宠物"), null, (sender, args) => ToggleVisible(false));
            menu.Items.Add(HelperUiText.T("显示宠物"), null, (sender, args) => ToggleVisible(true));
            menu.Opening += (sender, args) =>
            {
                menu.Items[0].Text = HelperUiText.T("隐藏宠物");
                menu.Items[1].Text = HelperUiText.T("显示宠物");
            };
            _form.ContextMenuStrip = menu;

            LoadPosition();
            ReadSystemMotion();

                string initialState;
                string pendingBubble;
                lock (PendingLock)
                {
                    initialState = _pendingState ??
                        ((_enabled && !_hiddenByUser) ? "idle" : "hide");
                    _pendingState = null;
                    pendingBubble = _pendingBubble;
                    _pendingBubble = null;
                }
                ApplyState(initialState);
                if (!string.IsNullOrWhiteSpace(pendingBubble))
                    ShowBubbleOnUiThread(pendingBubble);

                RegisterSystemWatch();
                // 消息级自愈回调（WM_DISPLAYCHANGE / WM_POWERBROADCAST 直达窗体）
                PetForm.SystemRecoveryRequested = RequestRecovery;

                Application.Run();
        }

        private static void AddLayeredWindowStyle()
        {
            try
            {
                int exStyle = GetWindowLong(_form.Handle, GWL_EXSTYLE);
                SetWindowLong(_form.Handle, GWL_EXSTYLE, exStyle | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
            }
            catch
            {
            }
        }

        private static void SaveAppearanceAndMotion(string appearance, bool motion)
        {
            if (CXPet.TeaAppearance.IsKnown(appearance) && _appearance != appearance)
            {
                _appearance = appearance;
                WritePetState("appearance", appearance);
            }
            if (_animEnabled != motion)
            {
                _animEnabled = motion;
                WritePetState("motion", motion ? "1" : "0");
            }
        }

        private static void ApplyConfig(bool enabled, int size, bool alwaysOnTop, string clickAction, string bubbleCorner, bool animEnabled, string appearance)
        {
            if (_form == null || _form.IsDisposed)
                return;

            bool enabledChanged = enabled != _enabled;
            _enabled = enabled;
            PersistEnabledIfChanged(enabled);
            // UWP 设置里把开关从关到开 = 用户明确要显示，清掉右键隐藏的残留状态
            if (enabledChanged && enabled && _hiddenByUser)
            {
                _hiddenByUser = false;
                SaveHiddenState(false);
            }

            bool motionChanged = _animEnabled != animEnabled;
            string originalAppearance = _appearance;
            SaveAppearanceAndMotion(appearance, animEnabled);
            bool resized = size >= MinDisplaySize && size <= MaxDisplaySize && size != _displaySize;
            if (resized || originalAppearance != _appearance)
            {
                if (resized)
                {
                    _displaySize = size;
                    _form.Size = new Size(size, size);
                    ClampToWorkArea();
                }
                _sprites?.Dispose();
                _sprites = null;
                if (_state != "hide" && enabled) ShowPose(_pose, _detail, _between);
            }

            if (_form.TopMost != alwaysOnTop)
                _form.TopMost = alwaysOnTop;
            _alwaysOnTop = alwaysOnTop;
            if (_alwaysOnTop)
                AssertTopMost();

            if (!string.IsNullOrWhiteSpace(clickAction))
                _clickAction = clickAction;

            if (!string.IsNullOrWhiteSpace(bubbleCorner))
                _bubbleCorner = bubbleCorner;

            if (enabledChanged)
                ApplyState(enabled ? "idle" : "hide");
            else if (motionChanged && _state != "hide")
                RestAndSchedule();
        }

        private static void ReadSystemMotion()
        {
            bool enabled;
            if (SystemParametersInfo(0x1042, 0, out enabled, 0) && enabled != _systemMotionEnabled)
            {
                _systemMotionEnabled = enabled;
                if (_state != "hide" && _animTimer != null) RestAndSchedule();
            }
        }

        private static void ApplyState(string state)
        {
            if (_form == null || _form.IsDisposed)
                return;

            _stateChangedUtc = DateTime.UtcNow;

            // 开关关闭（或用户右键隐藏）时完全隐藏，并忽略一切非 hide 状态命令
            if (state == "hide" || !_enabled || _hiddenByUser)
            {
                _state = "hide";
                IdleClock.Stop();
                _stateTimer.Stop();
                _idleTimer.Stop();
                _animTimer?.Stop();
                _clip = null;
                _mouseDownCaptured = false;
                _dragging = false;
                _hoverArmed = false;
                _dragOffset = Point.Empty;
                _form.Capture = false;
                _form.Enabled = false;
                (_form as PetForm)?.SetHitTestData(null, 0, 0, 0);
                PetBubbleForm.HideCurrent();
                if (_form.Visible)
                {
                    _form.Visible = false;
                    SelectionHookService.Log("宠物隐藏（state=" + state + "，开关=" + _enabled + "）");
                }
                return;
            }

            if (_state == state && _form.Visible) return;
            _state = state;
            _form.Enabled = true;
            _stateTimer.Start();
            if (MotionEnabled && state == "hello" && !_dragging) PlayClip(TeaMotion.Greet);
            else RestAndSchedule();

            // 先渲染再显示，避免黑色矩形闪现
            if (!_form.Visible)
                _form.Visible = true;
            if (_alwaysOnTop)
                AssertTopMost();
        }

        /// <summary>状态超时：hello 停留数秒后回空闲；chat/desktop 长时间未收到结束事件也回空闲。</summary>
        private static void CheckStateTimeout()
        {
            if (_state == "idle" || _state == "hide")
                return;
            int timeoutSeconds = _state == "hello" ? HelloReturnIdleSeconds : StateFailsafeSeconds;
            if ((DateTime.UtcNow - _stateChangedUtc).TotalSeconds >= timeoutSeconds)
                ApplyState("idle");
        }

        /// <summary>每秒维护：超时检测 + 周期性重申置顶/位置钳制/重渲染（防止被夺置顶或移出屏幕）。</summary>
        private static void StateTimerTick()
        {
            CheckStateTimeout();
            // 每 3 秒一次维护：Win11 合成器异常恢复更快，开销可忽略
            if (++_maintenanceCounter % 3 != 0)
                return;

            // 极端情况：窗口句柄被系统销毁（DWM 崩溃/驱动重置），直接重建整个宠物窗体
            try
            {
                if (_form != null && !_form.IsDisposed && !IsWindow(_form.Handle))
                {
                    SelectionHookService.Log("宠物自愈：窗口句柄已失效，重建宠物窗体");
                    _form.Dispose();
                    _form = null;
                    return;
                }
            }
            catch
            {
            }

            if (_alwaysOnTop && _form.Visible)
                AssertTopMost();
            ClampToWorkArea();
            // Win11 自愈：系统可能在应用不知情时最小化/隐藏顶层窗口，
            // 先恢复显示，再重渲染兜底
            RestoreIfSystemHidden();
            // Win11 DWM 合成差异：图层窗口偶尔出现空白，周期性重渲染当前帧兜底
            ReassertFrame();
        }

        /// <summary>
        /// Win11 自愈：检测宠物被系统最小化/隐藏并恢复。
        /// 常见诱因：Win+D 显示桌面、Aero shake、锁屏/睡眠唤醒、安全桌面（UAC）之后等，
        /// 顶层窗口会被系统直接最小化/隐藏且不通知应用——这是"宠物莫名消失"的主要来源。
        /// </summary>
        private static void RestoreIfSystemHidden()
        {
            try
            {
                if (_form == null || _form.IsDisposed || !_enabled || _hiddenByUser || _state == "hide")
                    return;
                IntPtr hwnd = _form.Handle;
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SW_RESTORE);
                    SelectionHookService.Log("宠物自愈：检测到窗口被最小化，已恢复");
                    return;
                }
                if (!IsWindowVisible(hwnd))
                {
                    _form.Visible = true;
                    ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                    SelectionHookService.Log("宠物自愈：检测到窗口被隐藏，已重新显示");
                }
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物自愈检测异常：" + ex.Message);
            }
        }

        /// <summary>
        /// 系统级事件监听（显示器/分辨率/电源/会话变化）：
        /// 变化后立即钳制位置、恢复可见性并重渲染，避免宠物在 Win11 上
        /// 随显示器插拔、睡眠唤醒、锁屏/解锁、RDP 连接等消失或空白。
        /// 只注册一次（窗体重建时复用）。
        /// </summary>
        private static bool _systemWatchRegistered;

        private static void RegisterSystemWatch()
        {
            if (_systemWatchRegistered)
                return;
            _systemWatchRegistered = true;

            Action requestRecovery = RequestRecovery;

            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (sender, args) => requestRecovery();
            }
            catch
            {
            }
            try
            {
                // 睡眠/唤醒（现代待机、合盖、显示器睡眠）后 DWM 可能丢失图层表面
                Microsoft.Win32.SystemEvents.PowerModeChanged += (sender, args) =>
                {
                    if (args.Mode == Microsoft.Win32.PowerModes.Resume)
                        requestRecovery();
                };
            }
            catch
            {
            }
            try
            {
                // 锁屏/解锁、RDP 连接断开（Win11 远程会话切换后图层窗口常见空白/消失）
                Microsoft.Win32.SystemEvents.SessionSwitch += (sender, args) =>
                {
                    switch (args.Reason)
                    {
                        case Microsoft.Win32.SessionSwitchReason.SessionUnlock:
                        case Microsoft.Win32.SessionSwitchReason.RemoteConnect:
                        case Microsoft.Win32.SessionSwitchReason.RemoteDisconnect:
                        case Microsoft.Win32.SessionSwitchReason.ConsoleConnect:
                        case Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect:
                            requestRecovery();
                            break;
                    }
                };
            }
            catch
            {
            }
        }

        /// <summary>自愈：钳制位置 + 恢复可见性 + 重渲染 + 重申置顶（调度到窗体线程执行）。</summary>
        private static void RequestRecovery()
        {
            try
            {
                if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
                {
                    _form.BeginInvoke(new Action(() =>
                    {
                        if (!_enabled || _hiddenByUser || _state == "hide") return;
                        ClampToWorkArea();
                        RestoreIfSystemHidden();
                        ReassertFrame();
                        if (_alwaysOnTop)
                            AssertTopMost();
                    }));
                }
            }
            catch
            {
            }
        }

        /// <summary>重新渲染当前帧（应对 Win11 下图层窗口被合成器弄丢/空白的场景）。</summary>
        private static void ReassertFrame()
        {
            try
            {
                if (_form == null || _form.IsDisposed || !_form.Visible || !_enabled || _hiddenByUser || _state == "hide")
                    return;
                if (!SetLayeredImage(_sprites.Get(_pose, _detail, _between), false))
                    SelectionHookService.Log("宠物重渲染失败（UpdateLayeredWindow 返回失败）");
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物重渲染异常：" + ex.Message);
            }
        }

        private static void AdvanceIdleFrame()
        {
            _idleTimer.Stop();
            if (!MotionEnabled || _state == "hide" || !_form.Visible || _mouseDownCaptured) return;
            if (_state == "chat") PlayClip(TeaMotion.Write);
            else if (_state == "desktop") PlayClip(TeaMotion.Type);
            else if (_state == "idle") UpdateAttention(IdleClock.ElapsedMilliseconds, Cursor.Position);
        }

        private static void UpdateAttention(long idleMs, Point cursor)
        {
            bool follow = TeaMotion.FollowsPointer(idleMs);
            int eyeHeight = _appearance == "dumpling" ? 53 : _appearance == "dragon" ? 32 : _appearance == "pixel" ? 23 : 16;
            var eyes = new Point(_form.Left + _displaySize * (_appearance == "dragon" ? 50 : 46) / 100, _form.Top + _displaySize * eyeHeight / 100);
            _aim = TeaMotion.Turn(_aim, follow ? TeaMotion.Aim(cursor, eyes, _displaySize) : Point.Empty);
            if (follow || !_aim.IsEmpty)
            {
                int breath = 2 - Math.Abs(2 - (int)(idleMs / 350 % 4));
                int frame = breath * 25 + (_aim.Y + 2) * 5 + _aim.X + 2;
                if (_pose != TeaPose.Gaze || _detail != frame) ShowPose(TeaPose.Gaze, frame);
            }
            else if (_lastBreak != idleMs / TeaMotion.IdleCycleMs)
            {
                _lastBreak = idleMs / TeaMotion.IdleCycleMs;
                _idleAction = (_idleAction + RandomSource.Next(1, 4)) % 4;
                var action = _idleAction == 0 ? TeaMotion.Photo : _idleAction == 1 ? TeaMotion.TeaBreak :
                    _idleAction == 2 ? TeaMotion.Blink : TeaMotion.Breathe;
                if (TeaMotion.IdleCycleMs - idleMs % TeaMotion.IdleCycleMs > 2300)
                {
                    PlayClip(action);
                    IdleClock.Start();
                    return;
                }
            }
            if (!follow && _aim.IsEmpty && _pose != TeaPose.Ready) ShowPose(TeaPose.Ready, 0);
            _idleTimer.Interval = 100;
            _idleTimer.Start();
        }

        /// <summary>用 SetWindowPos 强制置顶（TopMost 之外的第二重保证）。</summary>
        private static void AssertTopMost()
        {
            try
            {
                SetWindowPos(_form.Handle, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch
            {
            }
        }

        // ── 渲染：逐像素 Alpha（UpdateLayeredWindow）──

        private static void RestAndSchedule()
        {
            IdleClock.Stop();
            _animTimer.Stop();
            _idleTimer.Stop();
            _clip = null;
            if (_state == "hide") return;
            if (MotionEnabled && _dragging) { _animTimer.Interval = 24; _animTimer.Start(); return; }
            if (MotionEnabled && !_mouseDownCaptured && _state == "idle")
            {
                IdleClock.Start();
                UpdateAttention(IdleClock.ElapsedMilliseconds, Cursor.Position);
                return;
            }
            ShowPose(_state == "hello" && MotionEnabled ? TeaPose.Ready : TeaMotion.Rest(_state), 0);
            if (!MotionEnabled || _mouseDownCaptured || _state == "hello") return;
            _idleTimer.Interval = RandomSource.Next(900, 2100);
            _idleTimer.Start();
        }

        private static void PlayClip(TeaBeat[] clip)
        {
            if (!MotionEnabled || _state == "hide") return;
            IdleClock.Stop();
            _aim = Point.Empty;
            _idleTimer.Stop();
            _animTimer.Stop();
            _clip = clip;
            _beatIndex = 0;
            ShowBeat();
        }

        private static void ShowBeat()
        {
            TeaBeat beat = _clip[_beatIndex];
            ShowPose(beat.Pose, beat.Detail, beat.Between);
            _animTimer.Interval = beat.Milliseconds;
            _animTimer.Start();
        }

        private static void AnimTimerTick()
        {
            if (_dragging && MotionEnabled && _clip == null)
            {
                long now = MotionClock.ElapsedMilliseconds;
                TeaMotion.Swing(ref _swingAngle, ref _swingSpeed, 12.0 * (_swingX - _swingLastX) / _displaySize, (now - _swingTick) / 1000.0);
                _swingLastX = _swingX; _swingTick = now;
                ShowPose(TeaPose.Lift, 3);
                return;
            }
            if (_clip == null || !MotionEnabled || ++_beatIndex >= _clip.Length) RestAndSchedule();
            else ShowBeat();
        }

        private static void ShowPose(TeaPose pose, int detail, bool between = false)
        {
            if (_sprites == null) _sprites = new TeaSprites(_displaySize, _appearance);
            _pose = pose;
            _detail = detail;
            _between = between;
            var frame = _sprites.Get(pose, detail, between);
            if (_dragging && MotionEnabled && pose == TeaPose.Lift && Math.Abs(_swingAngle) > .12)
            {
                using (var tilted = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb))
                {
                    using (var graphics = Graphics.FromImage(tilted))
                    {
                        graphics.InterpolationMode = _appearance == "pixel" ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                        graphics.TranslateTransform(_dragOffset.X, _dragOffset.Y);
                        graphics.RotateTransform((float)_swingAngle);
                        graphics.DrawImage(frame, -_dragOffset.X, -_dragOffset.Y, frame.Width, frame.Height);
                    }
                    SetLayeredImage(tilted, false);
                }
            }
            else SetLayeredImage(frame);
        }

        private static bool SetLayeredImage(Bitmap bitmap, bool cacheHitTest = true)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memoryDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            bool ok = false;
            try
            {
                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memoryDc, hBitmap);

                var size = new SIZE { Width = bitmap.Width, Height = bitmap.Height };
                var sourcePoint = new POINT { X = 0, Y = 0 };
                var targetPoint = new POINT { X = _form.Left, Y = _form.Top };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA
                };
                ok = UpdateLayeredWindow(_form.Handle, screenDc, ref targetPoint, ref size, memoryDc,
                    ref sourcePoint, 0, ref blend, ULW_ALPHA);
                if (ok && cacheHitTest)
                    CacheHitTestData(bitmap);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero)
                    SelectObject(memoryDc, oldBitmap);
                if (hBitmap != IntPtr.Zero)
                    DeleteObject(hBitmap);
                DeleteDC(memoryDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
            return ok;
        }

        /// <summary>
        /// 缓存当前帧的逐像素 Alpha 数据，供 WM_NCHITTEST 命中测试使用：
        /// 只有宠物轮廓可点击，透明处点击穿透到桌面。
        /// 不使用 SetWindowRgn（Win11 上区域与图层窗口组合易导致点击失效/渲染显示不全），
        /// 命中测试改为逐消息判断。
        /// </summary>
        private static void CacheHitTestData(Bitmap bitmap)
        {
            try
            {
                var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int length = data.Stride * data.Height;
                    if (_hitPixels == null || _hitPixels.Length != length) _hitPixels = new byte[length];
                    Marshal.Copy(data.Scan0, _hitPixels, 0, length);
                    if (_form is PetForm petForm)
                        petForm.SetHitTestData(_hitPixels, bitmap.Width, bitmap.Height, data.Stride);
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }
            catch
            {
            }
        }

        // ── 交互：左键点击触发点击动作（可拖动），右键菜单隐藏/显示 ──

        private static void ReactToHover()
        {
            if (!_hoverArmed || _mouseDownCaptured || _state != "idle" || !MotionEnabled ||
                !_form.Visible || MotionClock.ElapsedMilliseconds < _nextHover) return;
            _hoverArmed = false;
            _nextHover = MotionClock.ElapsedMilliseconds + 6500;
            TeaPose direction = TeaMotion.Gaze(Cursor.Position.X - (_form.Left + _displaySize / 2), _displaySize);
            PlayClip(TeaMotion.Look(direction));
        }

        private static void Form_MouseDown(object sender, MouseEventArgs e)
        {
            if (!_enabled || _hiddenByUser || _state == "hide" || _form == null || !_form.Visible) return;
            if (e.Button == MouseButtons.Left)
            {
                SelectionHookService.Log("宠物：鼠标按下（左键，位置 " + e.Location.X + "," + e.Location.Y + "）");
                _dragOffset = e.Location;
                _mouseDownScreen = _form.PointToScreen(e.Location);
                _mouseDownCaptured = true;
                _dragging = false;
                _hoverArmed = false;
                _idleTimer.Stop();
                IdleClock.Stop();
                _form.Capture = true;
            }
        }

        private static void Form_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDownCaptured || _form == null)
                return;
            Point screen = _form.PointToScreen(e.Location);
            if (!_dragging)
            {
                if (!TeaMotion.IsDrag(_mouseDownScreen, screen, ClickDragThresholdPixels)) return;
                _dragging = true;
                _swingAngle = _swingSpeed = 0;
                _swingLastX = _mouseDownScreen.X;
                _swingTick = MotionClock.ElapsedMilliseconds;
                PlayClip(TeaMotion.PickUp);
            }
            _swingX = screen.X;
            var location = new Point(screen.X - _dragOffset.X, screen.Y - _dragOffset.Y);
            if (_form.Location != location)
                _form.Location = location;
        }

        private static void Form_MouseUp(object sender, MouseEventArgs e)
        {
            if (!_enabled || _hiddenByUser || _state == "hide" || _form == null || !_form.Visible) return;
            if (e.Button != MouseButtons.Left || !_mouseDownCaptured)
                return;
            Point screen = _form.PointToScreen(e.Location);
            EndDrag(!_dragging && !TeaMotion.IsDrag(_mouseDownScreen, screen, ClickDragThresholdPixels));
        }

        private static void EndDrag(bool clicked)
        {
            bool dragged = _dragging;
            _mouseDownCaptured = false;
            _dragging = false;
            _form.Capture = false;
            if (clicked)
            {
                PlayClip(_lastTapWasPraise ? TeaMotion.Greet : TeaMotion.Praise);
                _lastTapWasPraise = !_lastTapWasPraise;
                if (_clickAction != "pet_only") FireClick();
            }
            else if (dragged)
            {
                ClampToWorkArea();
                SavePosition();
                PlayClip(TeaMotion.Land);
            }
            else RestAndSchedule();
            _nextHover = MotionClock.ElapsedMilliseconds + 3500;
        }

        /// <summary>
        /// 把点击动作写入桥接目录（含时间戳，过期点击会被忽略）。
        /// 先写请求、再做窗口置顶/拉起应用：置顶或启动失败绝不能丢失点击请求
        /// （否则表现为"只打开应用、不执行动作"）。
        /// </summary>
        private static void FireClick()
        {
            // 1) 先写点击请求（最关键：UWP 侧轮询到即执行，独立 try 保证送达）
            try
            {
                string folder = Path.Combine(CommandEngine.BridgeDirectory, PetClickFolderName);
                Directory.CreateDirectory(folder);
                // 文件名带时间戳：快速连点时避免固定文件名互相覆盖导致点击丢失
                string fileName = "petclick_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ".req.json";
                string json = "{\"action\":\"" + CommandEngine.EscapeJson(_clickAction) +
                    "\",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}";
                WriteBridgeFileAtomic(folder, fileName, json);
                SelectionHookService.Log("宠物：点击请求已写入 " + fileName);
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物：点击请求写入失败：" + ex.Message);
            }

            // 2) 把 CX RAI 主窗口强制带到最前（"新建小窗口对话"除外——小窗口由 UWP 侧自行置顶）
            try
            {
                if (!string.Equals(_clickAction, "new_window", StringComparison.OrdinalIgnoreCase))
                    ForegroundMainAppWindow();
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物：主窗口置顶失败：" + ex.Message);
            }

            // 3) 外部协议激活：应用最小化/挂起时可靠地唤醒并带到前台
            //    （与托盘"打开 CX RAI"完全相同的机制——UWP 自激活在挂起时不生效）
            try
            {
                Program.LaunchMainApp();
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物：拉起应用失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 把 CX RAI 主窗口强制带到所有应用之上：
        /// 恢复最小化 → 临时置顶跳层 → 模拟 Alt 键（授予前台权限）→
        /// AttachThreadInput + SetForegroundWindow（绕过前台锁）→ 取消置顶。
        /// 宠物窗口是 WS_EX_TOOLWINDOW，点击不会激活辅助进程，因此不能依赖
        /// "辅助进程是前台进程"的假设，必须使用上述组合手段（后台进程同样有效）。
        /// 仅对需要主窗口的动作生效；"新建小窗口对话"不打扰主窗口。
        /// </summary>
        private static void ForegroundMainAppWindow()
        {
            try
            {
                if (string.Equals(_clickAction, "new_window", StringComparison.OrdinalIgnoreCase))
                    return;
                IntPtr hwnd = FindMainAppWindow();
                if (hwnd == IntPtr.Zero)
                    return;
                ForceForegroundWindow(hwnd);
                SelectionHookService.Log("宠物：已将 CX RAI 主窗口置顶（hwnd=" + hwnd + "）");
            }
            catch (Exception ex)
            {
                SelectionHookService.Log("宠物：主窗口置顶失败：" + ex.Message);
            }
        }

        /// <summary>组合手段强制窗口到前台（恢复 + 跳层 + Alt 模拟 + 线程附加）。</summary>
        private static void ForceForegroundWindow(IntPtr hwnd)
        {
            try
            {
                // 1) 恢复最小化并确保显示
                ShowWindow(hwnd, 9 /*SW_RESTORE*/);
                ShowWindow(hwnd, 5 /*SW_SHOW*/);

                // 2) 临时置顶：即使拿不到焦点，窗口也会跳到所有应用之上
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);

                // 3) 模拟一次 Alt 键按下/抬起：让系统认为发生了用户输入，解除前台锁定
                keybd_event(0x12 /*VK_MENU*/, 0, 0, UIntPtr.Zero);
                keybd_event(0x12, 0, 0x0002 /*KEYEVENTF_KEYUP*/, UIntPtr.Zero);

                // 4) 附加目标窗口线程的输入队列后设置前台（绕过前台锁限制）
                uint targetThread = 0;
                GetWindowThreadProcessId(hwnd, out targetThread);
                uint currentThread = GetCurrentThreadId();
                bool attached = targetThread != 0 && targetThread != currentThread &&
                    AttachThreadInput(currentThread, targetThread, true);
                SetForegroundWindow(hwnd);
                if (attached)
                    AttachThreadInput(currentThread, targetThread, false);

                // 5) 恢复普通 z 序（窗口保持最前但不再是置顶窗口）
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                BringWindowToTop(hwnd);
            }
            catch
            {
            }
        }

        /// <summary>查找 CX RAI 主窗口（标题含"CX RAI"的可见顶层窗口，找不到则取首个可见窗口）。</summary>
        private static IntPtr FindMainAppWindow()
        {
            uint targetPid = 0;
            try
            {
                Process[] processes = Process.GetProcessesByName("CX RAI");
                if (processes.Length == 0)
                    return IntPtr.Zero;
                targetPid = (uint)processes[0].Id;
            }
            catch
            {
                return IntPtr.Zero;
            }

            IntPtr fallback = IntPtr.Zero;
            IntPtr matched = IntPtr.Zero;
            EnumWindows((hwnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != targetPid || !IsWindowVisible(hwnd))
                    return true;
                if (fallback == IntPtr.Zero)
                    fallback = hwnd;
                string title = GetWindowTitle(hwnd);
                if (title.IndexOf("CX RAI", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matched = hwnd;
                    return false; // 命中主窗口，停止枚举
                }
                return true;
            }, IntPtr.Zero);
            return matched != IntPtr.Zero ? matched : fallback;
        }

        private static string GetWindowTitle(IntPtr hwnd)
        {
            try
            {
                int length = GetWindowTextLength(hwnd);
                if (length <= 0)
                    return string.Empty;
                var builder = new System.Text.StringBuilder(length + 1);
                GetWindowText(hwnd, builder, builder.Capacity);
                return builder.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void ToggleVisible(bool visible)
        {
            if (_form == null || _form.IsDisposed)
                return;
            // 开关关闭（设置里停用）时右键菜单不可再显示；隐藏宠物始终允许
            bool effective = visible && _enabled;
            // 持久化用户意图：否则辅助进程重启后又会按默认值把宠物显示出来
            _hiddenByUser = !effective;
            SaveHiddenState(_hiddenByUser);
            SelectionHookService.Log("宠物右键菜单：显示=" + visible + "，生效=" + effective);
            ApplyState(effective ? "idle" : "hide");
            ReportVisibility(effective);
        }

        /// <summary>
        /// 把用户右键隐藏/显示的最终状态回报给 UWP 侧，使"启用桌面宠物"开关与之同步
        /// （隐藏 → 设置开关自动关闭；设置中重新打开 → 宠物再次显示）。
        /// </summary>
        private static void ReportVisibility(bool visible)
        {
            try
            {
                string folder = Path.Combine(CommandEngine.BridgeDirectory, PetClickFolderName);
                Directory.CreateDirectory(folder);
                string json = "{\"visible\":" + (visible ? "true" : "false") +
                    ",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}";
                WriteBridgeFileAtomic(folder, PetVisibilityFileName, json);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 原子写入桥接文件：先写 .tmp 再改名。UWP 轮询侧只读 .req.json 目标文件，
        /// 改名后目标文件内容必然完整，不会在写入中途被读到而触发共享冲突
        /// （FileLoadException“文件正在使用”）。
        /// </summary>
        private static void WriteBridgeFileAtomic(string folder, string fileName, string json)
        {
            try
            {
                Directory.CreateDirectory(folder);
                string tmpPath = Path.Combine(folder, fileName + ".tmp");
                string targetPath = Path.Combine(folder, fileName);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        File.WriteAllText(tmpPath, json, Encoding.UTF8);
                        // 固定文件名（如 petvis.req.json）可能已存在：先删除再改名
                        try
                        {
                            if (File.Exists(targetPath))
                                File.Delete(targetPath);
                        }
                        catch
                        {
                        }
                        File.Move(tmpPath, targetPath);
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
            catch
            {
            }
        }

        // ── 位置记忆（注册表，拖动后保存，启动时恢复）──

        private static void LoadPosition()
        {
            int x = Screen.PrimaryScreen.WorkingArea.Right - _displaySize - PetPositionMarginRight;
            int y = Screen.PrimaryScreen.WorkingArea.Bottom - _displaySize - PetPositionMarginBottom;
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistrySubKey))
                {
                    string saved = key?.GetValue(RegistryPositionName) as string;
                    if (!string.IsNullOrEmpty(saved))
                    {
                        string[] parts = saved.Split(',');
                        if (parts.Length == 2 &&
                            int.TryParse(parts[0], out int savedX) && int.TryParse(parts[1], out int savedY))
                        {
                            x = savedX;
                            y = savedY;
                        }
                    }
                }
                Rectangle workingArea = FindNearestWorkingArea(x, y);
                x = Math.Max(workingArea.Left, Math.Min(x, workingArea.Right - _displaySize));
                y = Math.Max(workingArea.Top, Math.Min(y, workingArea.Bottom - _displaySize));
            }
            catch
            {
            }
            _form.Location = new Point(x, y);
        }

        private static void SavePosition()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegistrySubKey))
                {
                    if (key != null)
                        key.SetValue(RegistryPositionName, _form.Left + "," + _form.Top, Microsoft.Win32.RegistryValueKind.String);
                }
            }
            catch
            {
            }
        }

        // ── 开关持久化（本地文件）──
        //
        // 位置的选择有过两次教训：注册表不行（辅助进程的 HKCU 视图与桌面进程不一致，
        // 实测写入后桌面侧读不到）；%LOCALAPPDATA% 也不行（辅助进程有两条启动路径——
        // UWP 的 fullTrustProcess 会把 LocalAppData 重定向到包私有目录，而开机自启的
        // 计划任务走的是普通桌面目录，同一份状态因此读不到彼此）。
        // 唯一两条路径都用相同逻辑探测出来的位置是桥接目录，故状态存：
        // <桥接目录>\pet-state.json。

        private static readonly object PetStateLock = new object();

        private static string PetStateFile
        {
            get
            {
                string bridge = CommandEngine.BridgeDirectory;
                if (string.IsNullOrEmpty(bridge))
                    bridge = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CXRAIHelper");
                return Path.Combine(bridge, "pet-state.json");
            }
        }

        /// <summary>读取宠物开关；无记录时默认开启（首次运行的体验）。</summary>
        private static bool LoadEnabledState()
        {
            string value = ReadPetState("enabled");
            return string.IsNullOrEmpty(value) || value == "1";
        }

        private static void SaveEnabledState(bool enabled)
        {
            WritePetState("enabled", enabled ? "1" : "0");
        }

        /// <summary>开关变化时同步落盘（幂等，可从任意线程调用）。</summary>
        private static void PersistEnabledIfChanged(bool enabled)
        {
            int target = enabled ? 1 : 0;
            if (System.Threading.Interlocked.Exchange(ref _lastPersistedEnabled, target) != target)
                SaveEnabledState(enabled);
        }

        /// <summary>读取「右键隐藏宠物」状态；无记录表示未被用户隐藏。</summary>
        private static bool LoadHiddenState()
        {
            return ReadPetState("hidden") == "1";
        }

        private static void SaveHiddenState(bool hidden)
        {
            WritePetState("hidden", hidden ? "1" : "0");
        }

        /// <summary>读取状态文件中的字段；文件缺失/损坏时返回 null。</summary>
        private static string ReadPetState(string name)
        {
            try
            {
                string path = PetStateFile;
                if (!File.Exists(path))
                    return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return null;
                int index = json.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
                if (index < 0)
                    return null;
                int colon = json.IndexOf(':', index);
                if (colon < 0)
                    return null;
                int start = json.IndexOf('"', colon + 1);
                if (start < 0)
                    return null;
                int end = json.IndexOf('"', start + 1);
                if (end < 0)
                    return null;
                return json.Substring(start + 1, end - start - 1);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>写入状态字段（读—改—写，字段级合并，互不覆盖）。</summary>
        private static void WritePetState(string name, string value)
        {
            lock (PetStateLock)
            {
                try
                {
                    string path = PetStateFile;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var values = new List<KeyValuePair<string, string>>();
                    foreach (string known in new[] { "enabled", "hidden", "appearance", "motion" })
                    {
                        if (string.Equals(known, name, StringComparison.Ordinal))
                            continue;
                        string existing = ReadPetState(known);
                        if (existing != null)
                            values.Add(new KeyValuePair<string, string>(known, existing));
                    }
                    values.Add(new KeyValuePair<string, string>(name, value));

                    var builder = new StringBuilder();
                    builder.Append("{");
                    for (int i = 0; i < values.Count; i++)
                    {
                        if (i > 0)
                            builder.Append(",");
                        builder.Append("\"").Append(values[i].Key).Append("\":\"").Append(values[i].Value).Append("\"");
                    }
                    builder.Append("}");
                    File.WriteAllText(path, builder.ToString(), Encoding.UTF8);
                    SelectionHookService.Log("宠物状态已保存：" + name + "=" + value);
                }
                catch (Exception ex)
                {
                    // 失败必须可见：落盘失败正是「关掉的宠物又自己出现」的根源所在
                    SelectionHookService.Log("宠物状态保存失败（" + name + "=" + value + "）：" + ex.Message);
                }
            }
        }

        /// <summary>宠物超出工作区时拉回最近屏幕（防显示器/分辨率变化后消失在屏幕外），在界内则不动。</summary>
        private static void ClampToWorkArea()
        {
            try
            {
                Rectangle workingArea = FindNearestWorkingArea(_form.Left, _form.Top);
                int x = Math.Max(workingArea.Left, Math.Min(_form.Left, workingArea.Right - _displaySize));
                int y = Math.Max(workingArea.Top, Math.Min(_form.Top, workingArea.Bottom - _displaySize));
                var location = new Point(x, y);
                if (_form.Location != location)
                    _form.Location = location;
            }
            catch
            {
            }
        }

        private static Rectangle FindNearestWorkingArea(int x, int y)
        {
            return Screen.FromRectangle(new Rectangle(x, y, _displaySize, _displaySize)).WorkingArea;
        }

        // ── Win32 ──

        /// <summary>
        /// 宠物窗体：逐像素命中测试（WM_NCHITTEST）。
        /// 图层窗口不使用 SetWindowRgn（Win11 上区域与图层组合易导致点击失效/渲染不全），
        /// 改在消息级判断光标下的像素是否透明：透明 → HTTRANSPARENT（点击穿透到桌面），
        /// 不透明 → HTCLIENT（可点击/拖动/右键菜单）。
        /// </summary>
        private sealed class PetForm : Form
        {
            protected override bool ShowWithoutActivation => true;

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                // Packaged WinForms can ignore the process AUMID and register the pet as a running app.
                Program.ApplyBackgroundWindowIdentity(Handle);
            }

            private const int WmNcHitTest = 0x0084;
            private const int WmDisplayChange = 0x007E;
            private const int WmPowerBroadcast = 0x0218;
            private const int WmDwmCompositionChanged = 0x031E;
            private const int PbtApmResumeAutomatic = 0x0012;
            private const int PbtApmResumeSuspend = 0x0007;
            private const int HtTransparent = -1;
            private const int HtClient = 1;
            private const int AlphaThreshold = 16;

            /// <summary>系统级事件（显示器变化/电源恢复，消息级直达）后的自愈回调；静态，窗体重建后仍生效。</summary>
            public static Action SystemRecoveryRequested;

            private byte[] _pixels;
            private int _width;
            private int _height;
            private int _stride;

            public void SetHitTestData(byte[] pixels, int width, int height, int stride)
            {
                _pixels = pixels;
                _width = width;
                _height = height;
                _stride = stride;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest && (!_enabled || _hiddenByUser || _state == "hide" || !Visible || !Enabled))
                {
                    m.Result = (IntPtr)HtTransparent;
                    return;
                }
                if (m.Msg == WmNcHitTest && _pixels != null)
                {
                    int screenX = (short)((int)m.LParam & 0xFFFF);
                    int screenY = (short)(((int)m.LParam >> 16) & 0xFFFF);
                    Point client = PointToClient(new Point(screenX, screenY));
                    bool inside = client.X >= 0 && client.Y >= 0 && client.X < _width && client.Y < _height;
                    bool opaque = inside &&
                        _pixels[client.Y * _stride + client.X * 4 + 3] > AlphaThreshold;
                    if (!opaque)
                    {
                        m.Result = (IntPtr)HtTransparent; // 透明处点击穿透
                        return;
                    }
                }
                else if (m.Msg == WmDisplayChange)
                {
                    // 分辨率/显示器拓扑变化：消息直达本窗口（比 SystemEvents 更可靠），
                    // 先走基类（WinForms 会处理），随后自愈
                    base.WndProc(ref m);
                    SystemRecoveryRequested?.Invoke();
                    return;
                }
                else if (m.Msg == WmPowerBroadcast)
                {
                    base.WndProc(ref m);
                    int powerEvent = m.WParam.ToInt32();
                    if (powerEvent == PbtApmResumeAutomatic || powerEvent == PbtApmResumeSuspend)
                        SystemRecoveryRequested?.Invoke();
                    return;
                }
                else if (m.Msg == WmDwmCompositionChanged)
                {
                    // Win11：DWM 合成状态变化（驱动更新/远程会话/显卡切换）后
                    // 图层窗口内容可能丢失/空白，立即重渲染自愈
                    base.WndProc(ref m);
                    SystemRecoveryRequested?.Invoke();
                    return;
                }
                else if (m.Msg == 0x001A) ReadSystemMotion();
                else if (m.Msg == 0x0021)
                {
                    m.Result = (IntPtr)3;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const byte AC_SRC_ALPHA = 1;
        private const uint ULW_ALPHA = 2;
        private const int RGN_OR = 2;
        private const int HWND_TOPMOST = -1;
        private const int HWND_NOTOPMOST = -2;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int SW_RESTORE = 9;
        private const int SW_SHOWNOACTIVATE = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool SystemParametersInfo(uint action, uint parameter, out bool value, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, int hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    }

    /// <summary>
    /// 桌宠闲话气泡：Fluent 风格（圆角卡片 + 细边框），跟随系统深色/浅色主题，
    /// 显示在宠物上方，淡入 → 停留数秒 → 淡出。
    /// 点击穿透（WS_EX_TRANSPARENT | WS_EX_NOACTIVATE），不会遮挡或抢占任何输入。
    /// 渲染采用 UpdateLayeredWindow 逐像素 Alpha，圆角平滑无锯齿。
    /// </summary>
    internal sealed class PetBubbleForm : Form
    {
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Program.ApplyBackgroundWindowIdentity(Handle);
        }

        private const int MaxBubbleWidth = 280;
        private const int BubblePaddingX = 16;
        private const int BubblePaddingY = 12;
        private const int EntranceMs = 220;
        private const int HoldMs = 4000;
        private const int FadeOutMs = 350;
        private const int FrameMs = 16;
        private const int GapToPet = 6;
        private const float BubbleFontSize = 11f;
        private const float EntranceMinScale = 0.55f;

        // 深色主题配色
        private static readonly Color DarkBackground = Color.FromArgb(250, 32, 32, 32);
        private static readonly Color DarkBorder = Color.FromArgb(70, 255, 255, 255);
        private static readonly Color DarkText = Color.FromArgb(255, 248, 248, 248);

        // 浅色主题配色
        private static readonly Color LightBackground = Color.FromArgb(252, 255, 255, 255);
        private static readonly Color LightBorder = Color.FromArgb(70, 26, 26, 26);
        private static readonly Color LightText = Color.FromArgb(255, 26, 26, 26);

        private static PetBubbleForm _current;

        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = FrameMs };
        private readonly int _entranceSteps;
        private readonly int _fadeOutSteps;
        private int _step;
        private int _holdRemainingMs;
        private int _baseLeft;
        private int _baseTop;
        private Form _pet;
        private Bitmap _surface;

        private PetBubbleForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            _entranceSteps = Math.Max(1, EntranceMs / FrameMs);
            _fadeOutSteps = Math.Max(1, FadeOutMs / FrameMs);
        }

        protected override bool ShowWithoutActivation => true;

        /// <summary>在宠物窗口旁边显示气泡；已有气泡时先关闭旧气泡再显示新的。</summary>
        public static void HideCurrent()
        {
            if (_current == null) return;
            _current.SafeClose();
            _current = null;
        }

        public static void ShowNear(Form pet, string text)
        {
            try
            {
                if (_current != null)
                {
                    _current.SafeClose();
                    _current = null;
                }
                var form = new PetBubbleForm();
                _current = form;
                form.ShowBubble(pet, text);
            }
            catch
            {
            }
        }

        private void ShowBubble(Form pet, string text)
        {
            _surface = BuildSurface(text);
            if (_surface == null)
            {
                SafeClose();
                return;
            }
            // 绑定宠物窗体：气泡位置每帧跟随宠物移动
            _pet = pet;
            Width = _surface.Width;
            Height = _surface.Height;
            // 句柄先创建（句柄创建会触发窗口显示样式设置前的窗口创建），
            // 再设置图层/点击穿透样式，最后显示
            _ = Handle;
            AddLayeredStyle();
            Point initial = ComputeTargetPosition(_surface.Width, _surface.Height);
            Location = initial;
            // 锚定显示位置：入场缩放以气泡底边为轴（贴近宠物的一端不动）
            _baseLeft = initial.X;
            _baseTop = initial.Y;
            _holdRemainingMs = HoldMs;
            _timer.Tick += OnTick;
            Show();
            _timer.Start();
            RenderFrame(0, EntranceMinScale);
        }

        private void AddLayeredStyle()
        {
            try
            {
                int exStyle = GetWindowLong(Handle, GWL_EXSTYLE);
                SetWindowLong(Handle, GWL_EXSTYLE,
                    exStyle | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 从宠物当前窗口位置计算气泡目标位置（居中于宠物上方，越界翻转到下方并钳制在屏幕内）。
        /// 每帧调用，使气泡位置与宠物位置绑定、随宠物拖动实时跟随。
        /// </summary>
        private Point ComputeTargetPosition(int width, int height)
        {
            if (_pet == null || _pet.IsDisposed)
                return Location;
            Rectangle area = Screen.GetWorkingArea(_pet.Bounds);
            int x = _pet.Left + (_pet.Width - width) / 2;
            int y = _pet.Top - height - GapToPet;
            if (y < area.Top)
                y = _pet.Bottom + GapToPet;
            x = Math.Max(area.Left + 4, Math.Min(x, area.Right - width - 4));
            y = Math.Max(area.Top + 4, Math.Min(y, area.Bottom - height - 4));
            return new Point(x, y);
        }

        /// <summary>
        /// 跟随系统深色/浅色模式（HKCU AppsUseLightTheme）。
        /// CX RAI 本身跟随系统主题，直接读注册表即可保持与界面一致。
        /// </summary>
        private static bool IsSystemLightTheme()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key?.GetValue("AppsUseLightTheme") is int value)
                        return value != 0;
                }
            }
            catch
            {
            }
            return true; // 键缺失时按 Windows 默认浅色处理
        }

        private static Bitmap BuildSurface(string text)
        {
            try
            {
                bool light = IsSystemLightTheme();
                Color background = light ? LightBackground : DarkBackground;
                Color border = light ? LightBorder : DarkBorder;
                Color textColor = light ? LightText : DarkText;

                var font = new Font("Microsoft YaHei UI", BubbleFontSize);
                SizeF textSize;
                using (var probe = Graphics.FromImage(new Bitmap(1, 1)))
                    textSize = probe.MeasureString(text, font, MaxBubbleWidth - BubblePaddingX * 2);
                int width = (int)Math.Ceiling(textSize.Width) + BubblePaddingX * 2;
                int height = (int)Math.Ceiling(textSize.Height) + BubblePaddingY * 2;

                var surface = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(surface))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.Clear(Color.Transparent);

                    var rect = new RectangleF(0.5f, 0.5f, width - 1, height - 1);
                    using (GraphicsPath path = CreateBubblePath(rect))
                    using (var backgroundBrush = new SolidBrush(background))
                    using (var borderPen = new Pen(border, 1f))
                    {
                        g.FillPath(backgroundBrush, path);
                        g.DrawPath(borderPen, path);
                    }
                    using (var textBrush = new SolidBrush(textColor))
                    using (var format = new StringFormat
                    {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Near,
                        Trimming = StringTrimming.EllipsisCharacter
                    })
                    {
                        g.DrawString(text, font, textBrush,
                            new RectangleF(BubblePaddingX, BubblePaddingY,
                                width - BubblePaddingX * 2, height - BubblePaddingY * 2), format);
                    }
                    font.Dispose();
                }
                return surface;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 气泡外形路径：圆角半径由桌宠设置决定（圆角 12px / 方角 0px），
        /// 跟随系统版本默认（Win11 圆角、Win10 方角）。
        /// </summary>
        private static GraphicsPath CreateBubblePath(RectangleF rect)
        {
            float radius = DesktopPet.BubbleCornerRadius;
            var path = new GraphicsPath();
            if (radius <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            float d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                if (_surface == null || IsDisposed)
                {
                    SafeClose();
                    return;
                }
                // 宠物被隐藏/销毁时气泡随之关闭
                if (_pet != null && (_pet.IsDisposed || !_pet.Visible))
                {
                    SafeClose();
                    return;
                }
                // 气泡与宠物位置绑定：每帧按宠物当前位置重新计算锚点
                Point target = ComputeTargetPosition(_surface.Width, _surface.Height);
                _baseLeft = target.X;
                _baseTop = target.Y;

                // 入场：弹跳放大（0.55 → 1.0，末尾轻微过冲回落）+ 快速淡入
                if (_step < _entranceSteps)
                {
                    _step++;
                    float p = (float)_step / _entranceSteps;
                    float scale = EntranceMinScale + (1f - EntranceMinScale) * EaseOutBack(p);
                    byte alpha = (byte)(255 * Math.Min(1f, p / 0.65f));
                    RenderFrame(alpha, scale);
                    return;
                }
                if (_step == _entranceSteps)
                {
                    _step++;
                    RenderFrame(255, 1f);
                    return;
                }
                if (_holdRemainingMs > 0)
                {
                    _holdRemainingMs -= FrameMs;
                    // 停留阶段无需重合成：仅移动窗口（图层表面随窗口一起移动）
                    if (Location.X != _baseLeft || Location.Y != _baseTop)
                        Location = new Point(_baseLeft, _baseTop);
                    return;
                }
                int fadeOutStep = _step - _entranceSteps - 1;
                if (fadeOutStep < _fadeOutSteps)
                {
                    _step++;
                    RenderFrame((byte)(255 * (_fadeOutSteps - fadeOutStep) / _fadeOutSteps), 1f);
                    return;
                }
                SafeClose();
            }
            catch
            {
                SafeClose();
            }
        }

        /// <summary>easeOutBack：0→1 的缓动，末尾轻微过冲再回落（弹跳感）。</summary>
        private static float EaseOutBack(float p)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float t = p - 1f;
            return 1f + c3 * t * t * t + c1 * t * t;
        }

        private void RenderFrame(byte alpha, float scale)
        {
            if (_surface == null)
                return;
            int width = Math.Max(1, (int)Math.Round(_surface.Width * scale));
            int height = Math.Max(1, (int)Math.Round(_surface.Height * scale));

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memoryDc = CreateCompatibleDC(screenDc);
            try
            {
                using (var scaled = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.Clear(Color.Transparent);
                        g.DrawImage(_surface, 0, 0, width, height);
                    }
                    IntPtr hBitmap = IntPtr.Zero;
                    IntPtr oldBitmap = IntPtr.Zero;
                    try
                    {
                        hBitmap = scaled.GetHbitmap(Color.FromArgb(0));
                        oldBitmap = SelectObject(memoryDc, hBitmap);
                        var size = new SIZE { Width = width, Height = height };
                        var sourcePoint = new POINT { X = 0, Y = 0 };
                        var targetPoint = new POINT
                        {
                            X = _baseLeft + (_surface.Width - width) / 2,
                            Y = _baseTop + (_surface.Height - height)
                        };
                        var blend = new BLENDFUNCTION
                        {
                            BlendOp = 0,
                            BlendFlags = 0,
                            SourceConstantAlpha = alpha,
                            AlphaFormat = AC_SRC_ALPHA
                        };
                        UpdateLayeredWindow(Handle, screenDc, ref targetPoint, ref size, memoryDc,
                            ref sourcePoint, 0, ref blend, ULW_ALPHA);
                    }
                    finally
                    {
                        if (oldBitmap != IntPtr.Zero)
                            SelectObject(memoryDc, oldBitmap);
                        if (hBitmap != IntPtr.Zero)
                            DeleteObject(hBitmap);
                    }
                }
            }
            finally
            {
                DeleteDC(memoryDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public void SafeClose()
        {
            try
            {
                _timer.Stop();
                Close();
            }
            catch
            {
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            try
            {
                _timer.Dispose();
            }
            catch
            {
            }
            if (_surface != null)
            {
                _surface.Dispose();
                _surface = null;
            }
            if (ReferenceEquals(_current, this))
                _current = null;
        }

        // ── Win32（气泡自用，不依赖桌宠窗体的声明）──

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const byte AC_SRC_ALPHA = 1;
        private const uint ULW_ALPHA = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
