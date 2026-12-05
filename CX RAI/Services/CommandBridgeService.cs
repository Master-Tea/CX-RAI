using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.System.Profile;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// full-trust 命令执行桥：通过包内 fullTrustProcess 辅助进程（CXRAIHelper.exe）
    /// 在客户端本机执行 shell 命令。UWP 沙箱无法直接创建进程，本服务以
    /// 文件交换（LocalCache\CommandBridge 下 .req.json / .resp.json）与辅助进程通信。
    /// 辅助进程以管理员权限常驻（托盘 + 开机自启），本服务通过心跳文件判断其是否
    /// 已在运行，避免每次调用都触发 UAC。
    /// 移动端（Windows.Mobile）不支持，调用方应先检查 IsSupported。
    /// </summary>
    public sealed class CommandBridgeService
    {
        private const string BridgeFolderName = "CommandBridge";
        private const string HeartbeatFileName = "heartbeat.json";
        private const int PollIntervalMs = 200;
        private const int HelperProbeIntervalMs = 100;
        private const int HelperStartupWaitMs = 3000;
        private const int LaunchGraceMs = 3000;
        private const int ExtraWaitMs = 15000;
        private static readonly TimeSpan HeartbeatFreshWindow = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LaunchThrottleWindow = TimeSpan.FromSeconds(3);

        private static readonly Lazy<CommandBridgeService> _instance =
            new Lazy<CommandBridgeService>(() => new CommandBridgeService());

        public static CommandBridgeService Instance => _instance.Value;

        private static volatile bool _appClosing;
        private static string _manualUpdateRequest;
        private static readonly SemaphoreSlim _lifetimeLock = new SemaphoreSlim(1, 1);

        private static volatile bool _appResident;
        private static long _mainWindowHandle;
        private static Timer _lifetimeTimer;
        private static int _publishingLifetime;
        private static readonly DateTimeOffset _lifetimeStartedUtc = DateTimeOffset.UtcNow;

        public static void StartAppLifetimeHeartbeat()
        {
            if (!IsSupported || _appClosing || _lifetimeTimer != null) return;
            // A fresh resident lease proves that the UWP selection worker is still serviced.
            _lifetimeTimer = new Timer(async _ =>
            {
                if (Interlocked.Exchange(ref _publishingLifetime, 1) != 0) return;
                try { await SetAppLifetimeAsync(false); }
                finally { Volatile.Write(ref _publishingLifetime, 0); }
            }, null, 0, 5000);
        }

        public static async Task SetAppResidentAsync(bool resident, long windowHandle = 0)
        {
            if (_appClosing) return; // An explicit exit cannot be resurrected by activation.
            _appResident = resident;
            if (windowHandle != 0) Interlocked.Exchange(ref _mainWindowHandle, windowHandle);
            await SetAppLifetimeAsync(false);
        }

        public static async Task SetAppLifetimeAsync(bool closed)
        {
            if (!IsSupported) return;
            if (closed)
            {
                DesktopRuntimePublisher.Revoke();
                _appClosing = true;
                _appResident = false;
                _lifetimeTimer?.Dispose();
                _lifetimeTimer = null;
            }
            else if (_appClosing) return;
            await _lifetimeLock.WaitAsync();
            try
            {
                if (!closed && _appClosing) return;
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(BridgeFolderName, CreationCollisionOption.OpenIfExists);
                uint pid = Windows.System.Diagnostics.ProcessDiagnosticInfo.GetForCurrentProcess().ProcessId;
                // Tray exit wins over a queued heartbeat or a simultaneous reopen.
                var shutdown = await folder.TryGetItemAsync("shutdown.req.json") as StorageFile;
                if (!closed && shutdown != null)
                {
                    try
                    {
                        var request = JObject.Parse(await FileIO.ReadTextAsync(shutdown));
                        DateTimeOffset requested;
                        if (request.Value<long?>("pid") == pid && DateTimeOffset.TryParse(request.Value<string>("time"), out requested) && requested >= _lifetimeStartedUtc)
                        {
                            _appClosing = closed = true;
                            _appResident = false;
                            _lifetimeTimer?.Dispose();
                            _lifetimeTimer = null;
                            await CxRemoteControlService.Instance.DisableAsync();
                            KeepAliveService.Stop();
                            Windows.ApplicationModel.Core.CoreApplication.Exit();
                        }
                    }
                    catch { }
                }
                var state = new JObject
                {
                    ["pid"] = pid,
                    ["closed"] = closed,
                    ["resident"] = !closed && _appResident,
                    ["remoteAttention"] = !closed && !App.IsWindowVisible && CxRemoteControlService.Instance.NeedsAttention,
                    ["helperErrorNotifications"] = ServerConfig.GetHelperErrorNotificationEnabled(),
                    ["automaticUpdates"] = ServerConfig.GetAutomaticUpdatesEnabled(),
                    ["updatePlan"] = AutomaticUpdateService.Instance.ReadyPlanId,
                    ["manualUpdate"] = closed || _appResident ? null : Volatile.Read(ref _manualUpdateRequest),
                    ["updateBusy"] = AutomaticUpdateService.Instance.IsBusy || ChatWindowService.HasOpenWindows || CxRemoteControlService.Instance.IsEnabled,
                    ["window"] = Interlocked.Read(ref _mainWindowHandle),
                    ["time"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                };
                var file = await folder.CreateFileAsync("app-lifetime-" + Guid.NewGuid().ToString("N") + ".tmp", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, state.ToString(Formatting.None));
                await file.RenameAsync("app-lifetime.json", NameCollisionOption.ReplaceExisting);
            }
            catch { }
            finally { _lifetimeLock.Release(); }
        }

        private bool _launcherChecked;
        private bool _launcherAvailable;
        private DateTimeOffset _lastLaunchAttemptUtc;
        private readonly SemaphoreSlim _startupLock = new SemaphoreSlim(1, 1);

        private CommandBridgeService()
        {
        }

        public Task<CommandResult> VerifyAutomaticUpdateAsync(CancellationToken cancellationToken)
        {
            return ExecuteRequestAsync(new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["action"] = "update:verify", ["timeoutMs"] = 90000 }, cancellationToken);
        }

        internal async Task<CommandResult> OpenManualSetupAsync(Version version, string officialUrl, CancellationToken token)
        {
            if (!IsSupported || _appClosing || _appResident || !CXUpdate.UpdatePolicy.IsOfficialSetup(officialUrl, version))
                throw new InvalidOperationException("Manual desktop update unavailable");
            string id = Guid.NewGuid().ToString("N");
            if (Interlocked.CompareExchange(ref _manualUpdateRequest, id, null) != null) throw new InvalidOperationException("Another update is opening");
            try
            {
                await SetAppLifetimeAsync(false);
                token.ThrowIfCancellationRequested();
                return await ExecuteRequestAsync(new JObject { ["id"] = id, ["action"] = "update:open-setup", ["state"] = version.ToString(),
                    ["text"] = officialUrl, ["timeoutMs"] = 120000 }, token);
            }
            finally
            {
                Interlocked.CompareExchange(ref _manualUpdateRequest, null, id);
                await SetAppLifetimeAsync(false);
            }
        }

        internal Task<CommandResult> PrepareResidentWorkerAsync()
        {
            return ExecuteRequestAsync(new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["action"] = "resident:prepare", ["timeoutMs"] = 7000 }, CancellationToken.None);
        }

        internal Task<CommandResult> EnableNativeBackdropAsync(string window, CancellationToken cancellationToken)
        {
            return ExecuteRequestAsync(new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["action"] = "backdrop:enable", ["state"] = window, ["timeoutMs"] = 3000 }, cancellationToken);
        }

        public Task<CommandResult> ArmAutomaticUpdateAsync(string planId, CancellationToken cancellationToken)
        {
            return ExecuteRequestAsync(new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["action"] = "update:arm", ["state"] = planId, ["timeoutMs"] = 30000 }, cancellationToken);
        }

        public static bool IsSupported => DeviceCompatibilityService.SupportsFullTrustProcess;

        public sealed class CommandResult
        {
            public bool Success { get; set; }
            public int ExitCode { get; set; }
            public string Stdout { get; set; }
            public string Stderr { get; set; }
            public string Error { get; set; }
            public bool? Enabled { get; set; }
            public bool? Explain { get; set; }
            public bool? Translate { get; set; }
            public bool? Running { get; set; }
            public bool ElevationRequired { get; set; }
            public bool RetriedElevated { get; set; }
        }

        public sealed class AutoStartResult
        {
            public bool Success { get; set; }
            public bool Enabled { get; set; }
            public string Error { get; set; }
        }

        public sealed class SelectionFeatureStateResult
        {
            public bool Success { get; set; }
            public bool Explain { get; set; }
            public bool Translate { get; set; }

            /// <summary>辅助进程中的划词钩子当前是否在运行（任一功能开启时应为 true）。</summary>
            public bool Running { get; set; }
            public string Error { get; set; }
        }

        private bool IsFullTrustLauncherAvailable()
        {
            if (!_launcherChecked)
            {
                _launcherAvailable = ApiInformation.IsTypePresent("Windows.ApplicationModel.FullTrustProcessLauncher");
                _launcherChecked = true;
            }
            return _launcherAvailable;
        }

        /// <summary>读取辅助进程心跳：最近 15 秒内有心跳说明其已在运行。</summary>
        public async Task<bool> IsHelperRunningAsync()
        {
            try
            {
                StorageFolder bridgeFolder = await GetBridgeFolderAsync(false);
                if (bridgeFolder == null)
                    return false;
                StorageFile heartbeat = await bridgeFolder.GetFileAsync(HeartbeatFileName);
                string json = await FileIO.ReadTextAsync(heartbeat);
                var payload = JObject.Parse(json);
                string timeText = payload.Value<string>("time");
                if (DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time))
                    return DateTimeOffset.UtcNow - time < HeartbeatFreshWindow;
            }
            catch
            {
            }
            return false;
        }

        /// <summary>读取心跳并解析运行中辅助进程的构建标记（exe 文件 UTC Ticks）。</summary>
        private sealed class HelperHeartbeat
        {
            public bool Fresh;
            public long BuildTicks;
        }

        private static async Task<HelperHeartbeat> ReadHelperHeartbeatAsync()
        {
            var result = new HelperHeartbeat();
            try
            {
                StorageFolder bridgeFolder = await GetBridgeFolderAsync(false);
                if (bridgeFolder == null)
                    return result;
                StorageFile heartbeat = await bridgeFolder.GetFileAsync(HeartbeatFileName);
                string json = await FileIO.ReadTextAsync(heartbeat);
                var payload = JObject.Parse(json);
                string timeText = payload.Value<string>("time");
                if (DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time))
                    result.Fresh = DateTimeOffset.UtcNow - time < HeartbeatFreshWindow;
                string buildText = payload.Value<string>("build");
                if (long.TryParse(buildText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                    result.BuildTicks = ticks;
            }
            catch
            {
            }
            return result;
        }

        /// <summary>当前安装包内辅助进程 exe 的构建标记（不存在/不可读返回 0）。</summary>
        private static async Task<long> GetInstalledHelperBuildTicksAsync()
        {
            try
            {
                StorageFile file = await Windows.ApplicationModel.Package.Current.InstalledLocation.GetFileAsync("CXRAIHelper.exe");
                var properties = await file.GetBasicPropertiesAsync();
                return properties.DateModified.UtcTicks;
            }
            catch
            {
                return 0;
            }
        }

        private static bool _retiringStaleHelper;

        /// <summary>运行中的辅助进程是否为旧包残留（心跳构建标记与包内 exe 不一致）。</summary>
        private static async Task<bool> IsStaleHelperAsync()
        {
            try
            {
                long installedBuild = await GetInstalledHelperBuildTicksAsync();
                if (installedBuild <= 0)
                    return false;
                HelperHeartbeat heartbeat = await ReadHelperHeartbeatAsync();
                return heartbeat.Fresh && heartbeat.BuildTicks > 0 && heartbeat.BuildTicks != installedBuild;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>退役旧版本辅助进程。调用方持有启动锁，此处只写控制文件，不能递归进入启动流程。</summary>
        private async Task RetireStaleHelperAsync()
        {
            if (_retiringStaleHelper) return;
            _retiringStaleHelper = true;
            try
            {
                StorageFolder folder = await GetBridgeFolderAsync(true);
                string id = Guid.NewGuid().ToString("N");
                var request = new JObject { ["id"] = id, ["action"] = "helper:exit" };
                var file = await folder.CreateFileAsync(id + ".tmp", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, request.ToString(Formatting.None));
                await file.RenameAsync(id + ".req.json", NameCollisionOption.ReplaceExisting);
                // Older helpers do not delete their heartbeat on exit. Allow its
                // freshness window to expire before starting the installed copy.
                for (int i = 0; i < 34 && !_appClosing; i++)
                {
                    if (!await IsHelperRunningAsync()) return;
                    await Task.Delay(500);
                }
            }
            catch { }
            finally { _retiringStaleHelper = false; }
        }

        /// <summary>
        /// 在客户端执行命令。cwd 为绝对路径（可留空，使用系统临时目录）。
        /// elevated 为 true 时由管理员提权实例执行（首次会弹出 UAC 同意框），
        /// 用于需要管理员权限的操作（如写入系统盘/受保护目录、安装服务等）。
        /// 普通执行因权限不足失败时自动以管理员权限重试一次（无需调用方处理）。
        /// </summary>
        public async Task<CommandResult> RunCommandAsync(
            string command,
            string cwd,
            int timeoutMs,
            CancellationToken cancellationToken,
            bool elevated = false)
        {
            if (!IsSupported)
                return new CommandResult { Success = false, Error = UiText.T("移动端不支持执行命令。") };
            if (string.IsNullOrWhiteSpace(command))
                return new CommandResult { Success = false, Error = UiText.T("命令不能为空。") };

            int effectiveTimeoutMs = Math.Max(1000, Math.Min(timeoutMs > 0 ? timeoutMs : 30000, 600000));
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["command"] = command,
                ["cwd"] = cwd ?? string.Empty,
                ["timeoutMs"] = effectiveTimeoutMs,
                ["elevated"] = elevated
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);

            // 统一自动提权：普通执行因权限不足失败（拒绝访问/退出码 5 等）时，
            // 自动以管理员权限重试一次（此时弹出 UAC 同意框），所有工具调用方都受益
            if (!elevated && result.ElevationRequired && !cancellationToken.IsCancellationRequested)
            {
                string retryId = Guid.NewGuid().ToString("N");
                var elevatedRequest = new JObject
                {
                    ["id"] = retryId,
                    ["command"] = command,
                    ["cwd"] = cwd ?? string.Empty,
                    ["timeoutMs"] = effectiveTimeoutMs,
                    ["elevated"] = true
                };
                CommandResult retryResult = await ExecuteRequestAsync(elevatedRequest, cancellationToken);
                if (retryResult.Success)
                {
                    retryResult.RetriedElevated = true;
                    return retryResult;
                }
                return retryResult;
            }
            return result;
        }

        /// <summary>只读查询本机 StorageFolder 的实际目标身份；不接受 Web 路径。</summary>
        public async Task<CXRemote.RemoteDirectoryIdentity> GetRemoteDirectoryIdentityAsync(StorageFolder localFolder, CancellationToken ct)
        {
            if (localFolder == null) throw new InvalidOperationException("Local directory required");
            var result = await ExecuteRequestAsync(new JObject { ["id"] = Guid.NewGuid().ToString("N"),
                ["action"] = "remote:directory-identity", ["cwd"] = localFolder.Path }, ct);
            if (!result.Success) throw new InvalidOperationException("Stable local directory identity unavailable");
            var identity = CXRemote.RemoteJson.Decode<CXRemote.RemoteDirectoryIdentity>(result.Stdout);
            if (identity == null || !identity.IsValid()) throw new InvalidOperationException("Invalid local directory identity");
            return identity;
        }

        /// <summary>开启或关闭开机自启（辅助进程以管理员注册计划任务，登录时静默提升）。</summary>
        public async Task<AutoStartResult> SetAutoStartEnabledAsync(bool enabled, CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "autostart:set",
                ["enabled"] = enabled
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new AutoStartResult
            {
                Success = result.Success,
                Enabled = result.Enabled ?? enabled,
                Error = result.Error
            };
        }

        /// <summary>查询当前开机自启状态。</summary>
        public async Task<AutoStartResult> GetAutoStartEnabledAsync(CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "autostart:get"
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new AutoStartResult
            {
                Success = result.Success,
                Enabled = result.Enabled ?? false,
                Error = result.Error
            };
        }

        /// <summary>
        /// 预热提权实例（fire-and-forget 用）：常驻进程收到后立即以 runas 拉起提权实例，
        /// UAC 与工具权限确认并行弹出，命令真正执行时提权实例已就绪，
        /// 避免首次提权时 UAC 等待计入服务端工具结果等待（导致流超时中断）。
        /// </summary>
        public async Task WarmAdminWorkerAsync()
        {
            try
            {
                string id = Guid.NewGuid().ToString("N");
                var request = new JObject
                {
                    ["id"] = id,
                    ["action"] = "admin:warm"
                };
                await ExecuteRequestAsync(request, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 下发桌宠闲话气泡文本，由辅助进程在宠物旁边显示（数秒后淡出）。
        /// 纯展示用途：失败静默；桌宠开关关闭时跳过。
        /// </summary>
        public async Task<bool> NotifyPetBubbleAsync(string text)
        {
            try
            {
                if (!IsSupported || !ServerConfig.GetPetEnabled() || string.IsNullOrWhiteSpace(text))
                    return false;
                string id = Guid.NewGuid().ToString("N");
                var request = new JObject
                {
                    ["id"] = id,
                    ["action"] = "pet:bubble",
                    ["text"] = text
                };
                CommandResult result = await ExecuteRequestAsync(request, CancellationToken.None, waitForResponse: false).ConfigureAwait(false);
                return result.Success;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 下发桌面宠物状态（hello/chat/desktop/idle/hide），由辅助进程的宠物窗口呈现。
        /// 宠物开关关闭时不发送（避免无意义桥接流量）。纯展示用途：失败静默。
        /// </summary>
        public async Task NotifyPetStateAsync(string state)
        {
            try
            {
                if (!IsSupported || !ServerConfig.GetPetEnabled())
                    return;
                string id = Guid.NewGuid().ToString("N");
                var request = new JObject
                {
                    ["id"] = id,
                    ["action"] = "pet:set",
                    ["state"] = string.IsNullOrWhiteSpace(state) ? "idle" : state
                };
                await ExecuteRequestAsync(request, CancellationToken.None, waitForResponse: false).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 下发桌面宠物配置（启用/大小/始终置顶/点击行为/气泡样式/动态效果），辅助进程据此调整宠物窗口。
        /// 失败静默，不打扰用户。
        /// </summary>
        public async Task NotifyPetConfigAsync(bool enabled, int size, bool alwaysOnTop, string clickAction, string bubbleCorner, bool animEnabled, string appearance)
        {
            try
            {
                if (!IsSupported)
                    return;
                string id = Guid.NewGuid().ToString("N");
                var request = new JObject
                {
                    ["id"] = id,
                    ["action"] = "pet:config",
                    ["enabled"] = enabled,
                    ["size"] = size,
                    ["alwaysOnTop"] = alwaysOnTop,
                    ["clickAction"] = string.IsNullOrWhiteSpace(clickAction) ? "main" : clickAction,
                    ["bubbleCorner"] = string.IsNullOrWhiteSpace(bubbleCorner) ? "rounded" : bubbleCorner,
                    ["animEnabled"] = animEnabled,
                    ["appearance"] = appearance
                };
                await ExecuteRequestAsync(request, CancellationToken.None, waitForResponse: false).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>设置划词解释/翻译的启用状态（辅助进程据此决定操作条按钮与钩子安装）。</summary>
        public async Task<SelectionFeatureStateResult> SetSelectionStateAsync(bool explain, bool translate, CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "selection:set",
                ["explain"] = explain,
                ["translate"] = translate
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new SelectionFeatureStateResult
            {
                Success = result.Success,
                Explain = result.Explain ?? explain,
                Translate = result.Translate ?? translate,
                Running = result.Running ?? false,
                Error = result.Error
            };
        }

        /// <summary>查询划词解释/翻译当前是否开启。</summary>
        public async Task<SelectionFeatureStateResult> GetSelectionStateAsync(CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "selection:get"
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new SelectionFeatureStateResult
            {
                Success = result.Success,
                Explain = result.Explain ?? false,
                Translate = result.Translate ?? false,
                Running = result.Running ?? false,
                Error = result.Error
            };
        }

        /// <summary>设置辅助程序管理员模式（开启后提权命令直接执行，首次弹一次 UAC 并提权重启）。</summary>
        public async Task<AutoStartResult> SetAdminModeAsync(bool enabled, CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "adminmode:set",
                ["enabled"] = enabled
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new AutoStartResult
            {
                Success = result.Success,
                Enabled = result.Enabled ?? enabled,
                Error = result.Error
            };
        }

        /// <summary>查询辅助程序管理员模式当前是否开启。</summary>
        public async Task<AutoStartResult> GetAdminModeAsync(CancellationToken cancellationToken)
        {
            string id = Guid.NewGuid().ToString("N");
            var request = new JObject
            {
                ["id"] = id,
                ["action"] = "adminmode:get"
            };
            CommandResult result = await ExecuteRequestAsync(request, cancellationToken);
            return new AutoStartResult
            {
                Success = result.Success,
                Enabled = result.Enabled ?? false,
                Error = result.Error
            };
        }

        /// <summary>确保辅助进程已启动（桌面端启动应用时调用，让托盘图标与后台能力立即可用）。</summary>
        public async Task EnsureBridgeStartedAsync(CancellationToken cancellationToken)
        {
            if (_appClosing || !IsFullTrustLauncherAvailable() || !IsSupported)
                return;
            await SetAppLifetimeAsync(false);
            await _startupLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            if (_appClosing) return;
            // 已在运行（心跳新鲜）则跳过，避免反复弹出 UAC 确认框
            if (await IsHelperRunningAsync())
            {
                // 运行中的是旧包残留（版本不一致）：先退役，再走下方流程拉起新版本。
                // 这是"更新后功能没变化"的根本修复——旧常驻进程不退出，新代码永远不会生效。
                if (!_retiringStaleHelper && await IsStaleHelperAsync())
                {
                    await RetireStaleHelperAsync();
                    // 退役成功后强制本次启动（绕过节流，避免刚发起过启动导致跳过）
                    _lastLaunchAttemptUtc = DateTimeOffset.MinValue;
                }
                if (await IsHelperRunningAsync())
                    return;
            }
            // 节流：10 秒内刚发起过启动，说明正在等待 UAC 结果，不再重复触发
            if (DateTimeOffset.UtcNow - _lastLaunchAttemptUtc < LaunchThrottleWindow)
                return;

            _lastLaunchAttemptUtc = DateTimeOffset.UtcNow;
            try
            {
                await Windows.ApplicationModel.FullTrustProcessLauncher.LaunchFullTrustProcessForAppAsync("Helper").AsTask(cancellationToken);
                // 等待心跳出现，使后续调用能直接命中已运行的实例
                for (int i = 0; i < HelperStartupWaitMs / HelperProbeIntervalMs && !cancellationToken.IsCancellationRequested; i++)
                {
                    if (await IsHelperRunningAsync().ConfigureAwait(false))
                        return;
                    await Task.Delay(HelperProbeIntervalMs, cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // 辅助进程已在运行或启动被拒（如 UAC 未确认）：文件交换会给出明确结果
            }
        }

            finally
            {
                _startupLock.Release();
            }
        }

        private async Task<CommandResult> ExecuteRequestAsync(JObject request, CancellationToken cancellationToken, bool waitForResponse = true)
        {
            await EnsureBridgeStartedAsync(cancellationToken);

            // 辅助进程未就绪（启动失败/被旧实例占用/被终止）时给出明确错误，
            // 而不是静默等待直至超时
            if (!await IsHelperRunningAsync())
            {
                for (int i = 0; i < 30 && !cancellationToken.IsCancellationRequested; i++)
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    if (await IsHelperRunningAsync().ConfigureAwait(false))
                        break;
                }
            }
            if (!await IsHelperRunningAsync())
                return HelperFailure(UiText.T("辅助进程未能启动，请重新打开 CX RAI 后重试。"));

            StorageFolder bridgeFolder = await GetBridgeFolderAsync(true);
            if (bridgeFolder == null)
                return HelperFailure(UiText.T("无法访问命令执行通道。"));

            string id = request.Value<string>("id");
            string requestName = id + ".req.json";
            string requestTmpName = id + ".req.tmp";
            string responseName = id + ".resp.json";

            int timeoutMs = request.Value<int>("timeoutMs");
            int effectiveTimeoutMs = Math.Max(1000, Math.Min(timeoutMs > 0 ? timeoutMs : 30000, 600000));
            var deadline = DateTimeOffset.UtcNow.AddMilliseconds(effectiveTimeoutMs + LaunchGraceMs + ExtraWaitMs);

            try
            {
                // 原子写入：先写 .tmp 再改名，避免辅助进程 watcher 在文件创建瞬间
                // 读到未写完的内容并提前删除，导致本处 WriteTextAsync 报"找不到文件"
                StorageFile requestTmp = await bridgeFolder.CreateFileAsync(requestTmpName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(requestTmp, request.ToString(Formatting.None));
                await requestTmp.RenameAsync(requestName, NameCollisionOption.ReplaceExisting);

                // 纯通知（桌宠状态/气泡等装饰性动作）：不轮询等待响应。
                // 原来的做法会按默认 30 秒超时每 200ms 轮询响应文件（辅助进程
                // 异常时每个通知挂起最长 ~48 秒），对话流每次收发消息都会触发
                // 两次此类通知，是无谓的 IO/CPU 开销。改为写入后立即返回，
                // 稍后统一清理请求与响应文件（辅助进程通常毫秒级处理完毕）。
                if (!waitForResponse)
                {
                    _ = CleanupNotifyFilesAsync(bridgeFolder, requestName, requestTmpName, responseName);
                    return new CommandResult { Success = true };
                }

                while (DateTimeOffset.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        StorageFile responseFile = await bridgeFolder.GetFileAsync(responseName);
                        string responseJson = await FileIO.ReadTextAsync(responseFile);
                        await responseFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                        CommandResult parsed = ParseResponse(responseJson);
                        // ElevationRequired is an expected first response before the UAC retry;
                        // do not notify unless the final helper response is an actual failure.
                        if (!parsed.Success && !parsed.ElevationRequired && !IsExpectedUacCancellation(parsed.Error))
                            ReplyNotificationService.NotifyHelperError();
                        return parsed;
                    }
                    catch (System.IO.FileNotFoundException)
                    {
                        await Task.Delay(PollIntervalMs, cancellationToken);
                    }
                    catch (System.IO.IOException)
                    {
                        await Task.Delay(PollIntervalMs, cancellationToken);
                    }
                }

                // 超时：通知辅助进程终止整棵进程树（防 PowerShell 残留占用 CPU），再清理文件
                await SendCancelAsync(bridgeFolder, id);
                await DeleteSilentlyAsync(bridgeFolder, requestName);
                await DeleteSilentlyAsync(bridgeFolder, requestTmpName);
                await DeleteSilentlyAsync(bridgeFolder, responseName);
                await DeleteSilentlyFromAdminAsync(bridgeFolder, id);
                return HelperFailure(UiText.T("操作超时（") + effectiveTimeoutMs / 1000 + UiText.T(" 秒）。"));
            }
            catch (OperationCanceledException)
            {
                await SendCancelAsync(bridgeFolder, id);
                await DeleteSilentlyAsync(bridgeFolder, requestName);
                await DeleteSilentlyAsync(bridgeFolder, requestTmpName);
                await DeleteSilentlyAsync(bridgeFolder, responseName);
                await DeleteSilentlyFromAdminAsync(bridgeFolder, id);
                throw;
            }
            catch (Exception ex)
            {
                return HelperFailure(UiText.T("操作失败: ") + ex.Message);
            }
        }

        private static CommandResult HelperFailure(string error)
        {
            ReplyNotificationService.NotifyHelperError();
            return new CommandResult { Success = false, Error = error };
        }

        private static bool IsExpectedUacCancellation(string error)
        {
            return !string.IsNullOrEmpty(error) &&
                error.IndexOf("用户拒绝了系统授权", StringComparison.Ordinal) >= 0;
        }

        /// <summary>写入取消文件，辅助进程收到后立即终止对应命令的整棵进程树。</summary>
        private static async Task SendCancelAsync(StorageFolder bridgeFolder, string id)
        {
            try
            {
                StorageFile cancelFile = await bridgeFolder.CreateFileAsync(id + ".cancel.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(cancelFile, new JObject { ["id"] = id }.ToString(Formatting.None));
                // 给辅助进程短暂时间处理（异步终止），随后删除文件
                await Task.Delay(500);
                await cancelFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 纯通知请求的延迟清理：不轮询响应，稍等辅助进程处理完毕后删除请求/响应残留文件，
        /// 防止桥接目录无限增长（辅助进程通常毫秒级完成，5 秒余量充足；重复删除无害）。
        /// </summary>
        private static async Task CleanupNotifyFilesAsync(StorageFolder bridgeFolder, string requestName, string requestTmpName, string responseName)
        {
            try
            {
                await Task.Delay(5000);
                await DeleteSilentlyAsync(bridgeFolder, requestName);
                await DeleteSilentlyAsync(bridgeFolder, requestTmpName);
                await DeleteSilentlyAsync(bridgeFolder, responseName);
            }
            catch
            {
            }
        }

        private static CommandResult ParseResponse(string responseJson)
        {
            try
            {
                var payload = JObject.Parse(responseJson);
                string error = payload.Value<string>("error");
                if (!string.IsNullOrEmpty(error))
                    return new CommandResult { Success = false, Error = error };
                return new CommandResult
                {
                    Success = true,
                    ExitCode = payload.Value<int>("exitCode"),
                    Stdout = payload.Value<string>("stdout") ?? string.Empty,
                    Stderr = payload.Value<string>("stderr") ?? string.Empty,
                    Enabled = payload["enabled"]?.Type == JTokenType.Boolean ? payload.Value<bool>("enabled") : (bool?)null,
                    Explain = payload["explain"]?.Type == JTokenType.Boolean ? payload.Value<bool>("explain") : (bool?)null,
                    Translate = payload["translate"]?.Type == JTokenType.Boolean ? payload.Value<bool>("translate") : (bool?)null,
                    Running = payload["running"]?.Type == JTokenType.Boolean ? payload.Value<bool>("running") : (bool?)null,
                    ElevationRequired = payload["elevationRequired"]?.Type == JTokenType.Boolean && payload.Value<bool>("elevationRequired")
                };
            }
            catch (JsonException)
            {
                return new CommandResult { Success = false, Error = UiText.T("命令执行通道返回了无法解析的结果。") };
            }
        }

        private static async Task<StorageFolder> GetBridgeFolderAsync(bool create)
        {
            try
            {
                return create
                    ? await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(BridgeFolderName, CreationCollisionOption.OpenIfExists)
                    : await ApplicationData.Current.LocalCacheFolder.GetFolderAsync(BridgeFolderName);
            }
            catch
            {
                return null;
            }
        }

        private static async Task DeleteSilentlyAsync(StorageFolder folder, string fileName)
        {
            try
            {
                StorageFile file = await folder.GetFileAsync(fileName);
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        /// <summary>清理提权子目录中的残留请求/取消文件（UWP 超时或取消后，避免陈旧请求在提权实例下次启动时被误执行）。</summary>
        private static async Task DeleteSilentlyFromAdminAsync(StorageFolder bridgeFolder, string id)
        {
            try
            {
                StorageFolder adminFolder = await bridgeFolder.GetFolderAsync("admin");
                if (adminFolder == null)
                    return;
                await DeleteSilentlyAsync(adminFolder, id + ".req.json");
                await DeleteSilentlyAsync(adminFolder, id + ".cancel.json");
            }
            catch
            {
            }
        }

        // ── 提权文件操作（供本地/官方文件工具在 UWP 沙箱拒绝时降级使用，弹一次 UAC）──

        /// <summary>以管理员权限写入文本文件（UTF-8，父目录自动创建）。返回 null 表示成功，否则返回错误信息。</summary>
        public static async Task<string> WriteTextElevatedAsync(string absolutePath, string content, CancellationToken cancellationToken)
        {
            try
            {
                string contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(content ?? string.Empty));
                string script =
                    "try { $p = '" + absolutePath.Replace("'", "''") + "'; " +
                    "$d = [IO.Path]::GetDirectoryName($p); " +
                    "if ($d -and -not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }; " +
                    "[IO.File]::WriteAllBytes($p, [Convert]::FromBase64String('" + contentBase64 + "')); " +
                    "Write-Output 'OK' } catch { Write-Error $_.Exception.Message; exit 1 }";
                return await RunElevatedPowerShellAsync(script, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return UiText.T("写入已被取消。");
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>以管理员权限把文件复制到目标路径（父目录自动创建）。返回 null 表示成功，否则返回错误信息。</summary>
        public static Task<string> CopyFileElevatedAsync(string sourcePath, string targetAbsolutePath, CancellationToken cancellationToken)
        {
            return CopyFileAsync(sourcePath, targetAbsolutePath, cancellationToken, true);
        }

        internal static async Task<string> CopyFileAsync(string sourcePath, string targetAbsolutePath, CancellationToken cancellationToken, bool elevated = false)
        {
            try
            {
                string script =
                    "try { $s = '" + sourcePath.Replace("'", "''") + "'; " +
                    "$t = '" + targetAbsolutePath.Replace("'", "''") + "'; " +
                    (!elevated ? "foreach ($candidate in @($s, $t)) { $current = $candidate; while ($current) { " +
                        "if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked paths are not allowed' }; " +
                        "$current = [IO.Path]::GetDirectoryName($current) } }; " : string.Empty) +
                    "$d = [IO.Path]::GetDirectoryName($t); " +
                    "if ($d -and -not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }; " +
                    "[IO.File]::Copy($s, $t, $true); Write-Output 'OK' } catch { Write-Error $_.Exception.Message; exit 1 }";
                return await RunPowerShellAsync(script, cancellationToken, elevated);
            }
            catch (OperationCanceledException)
            {
                return UiText.T("写入已被取消。");
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>通过提权实例执行 PowerShell 脚本（EncodedCommand，UTF-16LE base64 避免转义）。返回 null 表示成功，否则返回错误信息。</summary>
        private static Task<string> RunElevatedPowerShellAsync(string script, CancellationToken cancellationToken)
        {
            return RunPowerShellAsync(script, cancellationToken, true);
        }

        private static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken, bool elevated)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string command = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;

            cancellationToken.ThrowIfCancellationRequested();
            CommandResult result = await Instance.RunCommandAsync(command, null, 60000, cancellationToken, elevated);
            if (result.Success && result.ExitCode == 0)
                return null;
            if (!string.IsNullOrWhiteSpace(result.Error))
                return result.Error;
            if (!string.IsNullOrWhiteSpace(result.Stderr))
                return result.Stderr.Trim();
            return UiText.T("管理员权限写入失败（退出码 ") + result.ExitCode + "）。";
        }
    }
}
