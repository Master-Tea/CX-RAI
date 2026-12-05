using System;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;
using CX_RAI.Views;

namespace CX_RAI.Services
{
    /// <summary>
    /// 桌面宠物的 UWP 侧服务：
    ///   • 轮询 CommandBridge\PetClick\ 目录中的 petclick.req.json（辅助进程点击宠物时写入）
    ///   • 按配置执行点击行为（显示主界面 / 新建新对话 / 新建保存型临时对话 /
    ///     新建普通临时对话 / 新建小窗口对话），并删除请求文件
    ///   • 把宠物设置（大小/始终置顶/点击行为）下发给辅助进程
    /// 管道健壮性：点击文件逐个串行处理，单个文件卡住（如挂起瞬间的存储停滞）最多等
    /// PerFileProcessingTimeoutMs 即跳过，避免一个坏文件永久阻塞整个点击管道；
    /// 所有文件操作纯异步，不在锁内做同步等待（此前锁 + GetAwaiter().GetResult()
    /// 在挂起边界卡死一次后，后续点击全部失效、文件堆积）。
    /// 移动端（Windows.Mobile）不支持，调用方应先检查 IsSupported。
    /// </summary>
    public sealed class PetBridgeService
    {
        private const string PetClickFolderName = "PetClick";
        private const int PollIntervalMs = 200;
        private const int PerFileProcessingTimeoutMs = 3000;
        private const int PollIterationTimeoutMs = 15000;
        private const int ShutdownPollIntervalMs = 500;
        private static readonly TimeSpan ClickFreshWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan StaleTempAge = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan OrphanResponseAge = TimeSpan.FromSeconds(10);

        private static readonly Lazy<PetBridgeService> _instance =
            new Lazy<PetBridgeService>(() => new PetBridgeService());

        public static PetBridgeService Instance => _instance.Value;

        /// <summary>
        /// 宠物显示状态被用户右键菜单改变后触发（参数为是否可见），
        /// 后台线程回调；设置页据此实时同步"启用桌面宠物"开关。
        /// </summary>
        public static event EventHandler<bool> PetVisibilityChanged;

        private int _started;
        private DateTimeOffset _shutdownWatchStartedUtc;
        private int _maintenanceCounter;

        private PetBridgeService()
        {
        }

        public static bool IsSupported => CommandBridgeService.IsSupported;

        /// <summary>应用启动时调用：开始轮询宠物点击请求（桌面端）。</summary>
        public void Start()
        {
            if (!IsSupported || System.Threading.Interlocked.Exchange(ref _started, 1) != 0)
                return;
            _shutdownWatchStartedUtc = DateTimeOffset.UtcNow;
            // 点击管道与退出请求监视各自独立成环：任一循环在挂起边界卡住，
            // 另一个仍正常工作（退出请求永远能送达，点击也不会被坏文件拖死）
            _ = Task.Run(() => RunForeverAsync(PollLoopAsync));
            _ = Task.Run(() => RunForeverAsync(ShutdownWatchLoopAsync));
        }

        /// <summary>让循环永不退出：任何异常或循环体意外退出都在 3 秒后重建循环。</summary>
        private static async Task RunForeverAsync(Func<Task> loop)
        {
            while (true)
            {
                try
                {
                    await loop();
                }
                catch
                {
                }
                try
                {
                    await Task.Delay(3000);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 托盘"退出"请求的独立监视循环：辅助进程写入 shutdown.req.json 后，
        /// 应用退出应用。与点击管道相互独立，点击循环卡住也不影响退出。
        /// </summary>
        private async Task ShutdownWatchLoopAsync()
        {
            while (true)
            {
                try
                {
                    StorageFolder bridgeFolder = await GetBridgeFolderAsync();
                    if (bridgeFolder != null)
                    {
                        StorageFile request = await TryGetFileAsync(bridgeFolder, "shutdown.req.json");
                        if (request != null)
                        {
                            bool isCurrentRequest = false;
                            try
                            {
                                string json = await FileIO.ReadTextAsync(request);
                                string timestamp = JObject.Parse(json).Value<string>("time");
                                if (DateTimeOffset.TryParse(timestamp, out DateTimeOffset requestedAt))
                                    isCurrentRequest = requestedAt >= _shutdownWatchStartedUtc;
                            }
                            catch
                            {
                            }
                            try
                            {
                                await request.DeleteAsync(StorageDeleteOption.PermanentDelete);
                            }
                            catch
                            {
                            }
                            if (!isCurrentRequest)
                                continue;
                            _ = LogAsync("收到辅助进程退出请求，退出应用");
                            try
                            {
                                CoreApplication.Exit();
                            }
                            catch
                            {
                            }
                            return; // 应用即将退出，监视循环结束
                        }
                    }
                }
                catch
                {
                }
                try
                {
                    await Task.Delay(ShutdownPollIntervalMs);
                }
                catch
                {
                }
            }
        }

        /// <summary>把当前宠物设置下发给辅助进程（应用启动及设置变更时调用）。</summary>
        public async Task PushConfigAsync()
        {
            if (!IsSupported)
                return;
            await CommandBridgeService.Instance.NotifyPetConfigAsync(
                ServerConfig.GetPetEnabled(),
                ServerConfig.GetPetSize(),
                ServerConfig.GetPetAlwaysOnTop(),
                ServerConfig.GetPetClickAction(),
                ServerConfig.GetPetBubbleCorner(),
                ServerConfig.GetPetAnimEnabled(), ServerConfig.GetPetAppearance());
        }

        private async Task PollLoopAsync()
        {
            while (true)
            {
                try
                {
                    // 整轮迭代加超时保护：存储操作在挂起/恢复边界偶发停滞时，
                    // 最多等 15 秒即跳过本轮重新开始，点击管道永不卡死
                    Task iteration = PollOnceAsync();
                    await Task.WhenAny(iteration, Task.Delay(PollIterationTimeoutMs));
                }
                catch
                {
                }
                try
                {
                    await Task.Delay(PollIntervalMs);
                }
                catch
                {
                }
            }
        }

        private async Task PollOnceAsync()
        {
            StorageFolder bridgeFolder = await GetBridgeFolderAsync();
            if (bridgeFolder == null)
                return;

            StorageFolder folder = await bridgeFolder.GetFolderAsync(PetClickFolderName);
            if (folder == null)
                return;

            var files = await folder.GetFilesAsync();
            foreach (StorageFile file in files)
            {
                try
                {
                    if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        await DeleteIfStaleAsync(file, StaleTempAge);
                        continue;
                    }
                    if (!file.Name.EndsWith(".req.json", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // 逐个串行处理：某个文件处理卡住时最多等 3 秒即跳过，
                    // 防止坏文件永久阻塞整个点击管道
                    Task processing = ProcessRequestAsync(folder, file);
                    await Task.WhenAny(processing, Task.Delay(PerFileProcessingTimeoutMs));
                }
                catch
                {
                }
            }

            // 周期性维护：清理通知类请求（pet:set 等 waitForResponse:false）在挂起
            // 瞬间未能按时删除的残留响应文件，防止桥接目录无限增长
            if (++_maintenanceCounter % 25 == 0)
                await CleanupOrphanResponsesAsync(bridgeFolder);
        }

        /// <summary>删除超过指定年龄的临时/残留文件（原子写入中断的 .tmp 等）。</summary>
        private static async Task DeleteIfStaleAsync(StorageFile file, TimeSpan maxAge)
        {
            try
            {
                var properties = await file.GetBasicPropertiesAsync();
                if (DateTimeOffset.UtcNow - properties.DateModified > maxAge)
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        /// <summary>清理桥接根目录中无人等待的孤立响应文件（超过 10 秒未被取走即视为残留）。</summary>
        private static async Task CleanupOrphanResponsesAsync(StorageFolder bridgeFolder)
        {
            try
            {
                var files = await bridgeFolder.GetFilesAsync();
                foreach (StorageFile file in files)
                {
                    if (!file.Name.EndsWith(".resp.json", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var properties = await file.GetBasicPropertiesAsync();
                        if (DateTimeOffset.UtcNow - properties.DateModified > OrphanResponseAge)
                            await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 处理单个点击/可见性请求。全程异步、不占用锁；读取失败时保留文件交给下轮重试。
        /// </summary>
        private async Task ProcessRequestAsync(StorageFolder folder, StorageFile requestFile)
        {
            bool keepForRetry = false;
            try
            {
                string json = await ReadWithRetryAsync(requestFile);
                if (json == null)
                {
                    // 辅助进程可能仍在写入（共享冲突）：本次不处理也不删除，下轮轮询再读
                    keepForRetry = true;
                    _ = LogAsync("宠物请求读取失败，保留文件下轮重试：" + requestFile.Name);
                    return;
                }
                var payload = JObject.Parse(json);

                // 右键菜单隐藏/显示宠物：与"启用桌面宠物"设置双向同步
                if (payload["visible"]?.Type == JTokenType.Boolean)
                {
                    bool visible = payload.Value<bool>("visible");
                    ServerConfig.SetPetEnabled(visible);
                    PetVisibilityChanged?.Invoke(this, visible);
                    _ = LogAsync("宠物可见性同步：visible=" + visible);
                    return;
                }

                string action = payload.Value<string>("action") ?? "main";
                string timeText = payload.Value<string>("time");
                // 过期点击（宠物隐藏期间产生的残留请求）忽略
                if (!string.IsNullOrWhiteSpace(timeText) &&
                    DateTimeOffset.TryParse(timeText, out DateTimeOffset time) &&
                    DateTimeOffset.UtcNow - time > ClickFreshWindow)
                {
                    _ = LogAsync("宠物点击过期忽略：action=" + action);
                    return;
                }

                string capturedAction = action;
                // The helper has already requested foreground activation. Keep the
                // click until that view exists instead of dispatching into a closed view.
                if (!App.IsWindowVisible) { keepForRetry = true; return; }
                _ = LogAsync("宠物点击动作开始执行：action=" + capturedAction);
                var dispatcher = App.MainWindowDispatcher;
                if (dispatcher == null) { keepForRetry = true; return; }
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        await ExecuteActionAsync(capturedAction);
                        _ = LogAsync("宠物点击动作执行完成：action=" + capturedAction);
                    }
                    catch (Exception ex)
                    {
                        _ = LogAsync("宠物点击动作执行异常：action=" + capturedAction + "，" + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                _ = LogAsync("宠物请求解析异常：" + ex.Message);
            }
            finally
            {
                if (!keepForRetry)
                {
                    try
                    {
                        await requestFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    }
                    catch
                    {
                    }
                }
            }
        }

        /// <summary>
        /// 带重试读取请求文件：辅助进程改名进行中或文件被瞬时占用时，
        /// FileIO.ReadTextAsync 会抛共享冲突（FileLoadException"文件正在使用"），
        /// 短暂重试后仍失败返回 null（保留文件，下轮再读）。
        /// </summary>
        private static async Task<string> ReadWithRetryAsync(StorageFile file)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    return await FileIO.ReadTextAsync(file);
                }
                catch (System.IO.FileLoadException)
                {
                    await Task.Delay(120);
                }
                catch (System.IO.IOException)
                {
                    await Task.Delay(120);
                }
                catch (System.UnauthorizedAccessException)
                {
                    await Task.Delay(120);
                }
            }
            return null;
        }

        /// <summary>宠物桥接诊断日志（LocalCache\CommandBridge\pet.log）。</summary>
        private static async Task LogAsync(string message)
        {
            try
            {
                StorageFolder bridge = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(
                    "CommandBridge", CreationCollisionOption.OpenIfExists);
                StorageFile file = await bridge.CreateFileAsync("pet.log", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + "\n");
            }
            catch
            {
            }
        }

        private static async Task ExecuteActionAsync(string action)
        {
            switch ((action ?? string.Empty).ToLowerInvariant())
            {
                case "new_window":
                    // 小窗口对话：不打扰主窗口，确保小窗口自身位于前台
                    await OpenNewSmallWindowChatAsync();
                    return;
                case "main":
                    await ActivateOrLaunchAsync();
                    return;
            }

            // 其余动作依赖主界面：先把主窗口带到所有应用之上（即使被其他窗口遮挡），再执行动作
            await BringMainWindowToFrontAsync();

            // 冷启动/登录恢复需要时间：等待 MainPage 就绪（最长 30 秒）。
            // 此前在页面未就绪时直接放弃，导致"只打开软件不执行预设动作"。
            MainPage mainPage = await WaitForMainPageAsync(30);
            if (mainPage == null)
            {
                _ = LogAsync("宠物点击动作中止：30 秒内主界面未就绪（action=" + action + "）");
                return;
            }

            switch ((action ?? string.Empty).ToLowerInvariant())
            {
                case "new":
                    mainPage.OpenNewChat();
                    break;
                case "temporary":
                    mainPage.OpenNewTemporaryChat();
                    break;
                case "temporary_saved":
                    await mainPage.OpenNewSavedTemporaryChatAsync();
                    break;
            }
        }

        /// <summary>等待主界面（MainPage）就绪；冷启动需经过登录恢复，超时返回 null。</summary>
        private static async Task<MainPage> WaitForMainPageAsync(int timeoutSeconds)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var frame = Window.Current?.Content as Frame;
                    if (frame?.Content is MainPage mainPage)
                        return mainPage;
                }
                catch
                {
                }
                await Task.Delay(500);
            }
            return null;
        }

        /// <summary>
        /// 把主窗口强制带到前台：宠物点击时辅助进程已用 Win32 把主窗口置顶，
        /// 窗口可见时直接激活即可，无需再走协议激活往返（省去数秒延迟）；
        /// 仅当窗口不可见（应用未运行/被系统隐藏）时才用 cxrai:open 协议唤起。
        /// </summary>
        private static async Task<bool> BringMainWindowToFrontAsync()
        {
            try
            {
                if (!CX_RAI.App.IsWindowVisible)
                {
                    await Launcher.LaunchUriAsync(new Uri("cxrai:open"));
                    // 等待协议激活送达、MainPage 就绪
                    for (int i = 0; i < 10; i++)
                    {
                        var frame = Window.Current?.Content as Frame;
                        if (frame?.Content is MainPage)
                            return true;
                        await Task.Delay(100);
                    }
                }
                var rootFrame = Window.Current?.Content as Frame;
                if (rootFrame != null)
                {
                    Window.Current.Activate();
                    return rootFrame.Content is MainPage;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>显示主界面：应用已运行时直接激活窗口（辅助进程已置顶），未运行时协议启动。</summary>
        private static async Task ActivateOrLaunchAsync()
        {
            var rootFrame = Window.Current?.Content as Frame;
            if (rootFrame != null)
            {
                Window.Current.Activate();
                return;
            }
            try
            {
                await Launcher.LaunchUriAsync(new Uri("cxrai:open"));
            }
            catch
            {
            }
        }

        /// <summary>新建小窗口对话：创建新会话并在独立小窗口中打开（小窗口保证显示在前台）。</summary>
        private static async Task OpenNewSmallWindowChatAsync()
        {
            try
            {
                string sessionId = await ChatService.Instance.CreateSessionAsync(UiText.T("新对话"), "auto");
                if (string.IsNullOrEmpty(sessionId))
                    return;
                await ChatWindowService.OpenAsync(new SessionInfo
                {
                    Id = sessionId,
                    Title = UiText.T("新对话"),
                    Model = "auto",
                    SessionKind = "chat"
                });
            }
            catch
            {
            }
        }

        private static async Task<StorageFolder> GetBridgeFolderAsync()
        {
            try
            {
                return await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("CommandBridge");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>尝试获取文件（不存在时返回 null，不做异常处理）。</summary>
        private static async Task<StorageFile> TryGetFileAsync(StorageFolder folder, string fileName)
        {
            try
            {
                return await folder.GetFileAsync(fileName);
            }
            catch
            {
                return null;
            }
        }
    }
}
