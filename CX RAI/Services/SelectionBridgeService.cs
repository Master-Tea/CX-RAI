using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// 系统划词解释 / 翻译的 UWP 侧服务：
    ///   • 轮询 CommandBridge\Selection\ 目录中的 .req.json（辅助进程写入）
    ///   • 调用 ChatService 生成解释 / 翻译，结果以 .resp.json 回写，辅助进程轮询后弹窗展示
    ///   • 通过命令桥动作通道开关辅助进程的划词钩子
    /// 移动端（Windows.Mobile）不支持，调用方应先检查 IsSupported。
    /// </summary>
    public sealed class SelectionBridgeService
    {
        private const string SelectionFolderName = "Selection";
        private const int PollIntervalMs = 400;
        private const int PollIterationTimeoutMs = 15000;

        private static readonly Lazy<SelectionBridgeService> _instance =
            new Lazy<SelectionBridgeService>(() => new SelectionBridgeService());

        public static SelectionBridgeService Instance => _instance.Value;

        /// <summary>
        /// 划词翻译已保存到保存型临时对话后触发（在轮询线程上），
        /// 侧边栏据此刷新以显示/更新置顶的划词翻译对话。
        /// </summary>
        public static event EventHandler TranslationSaved;

        private readonly SemaphoreSlim _processLock = new SemaphoreSlim(1, 1);

        /// <summary>生成中的划词内容（id → 累积全文）：由 SSE 回调写、轮询线程读走并落盘。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _partialContents =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>有新内容待落盘的 id：避免每个 delta 都触发一次文件写。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _partialDirty =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _processingFiles =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private int _started;

        private SelectionBridgeService()
        {
        }

        /// <summary>是否有划词请求正在处理（生成中）。</summary>
        public bool IsProcessing
        {
            get { return !_processingFiles.IsEmpty || _processLock.CurrentCount == 0; }
        }

        public static bool IsSupported => CommandBridgeService.IsSupported;

        /// <summary>应用启动时调用：开始轮询划词请求（桌面端）。</summary>
        public void Start()
        {
            if (!IsSupported || Interlocked.Exchange(ref _started, 1) != 0)
                return;
            _ = Task.Run(PollLoopAsync);
            _ = Task.Run(RestoreStoredStateAsync);
        }

        /// <summary>
        /// 应用重启后恢复划词开关状态：把本地记忆的开关重新下发给辅助进程
        /// （辅助进程可能已重启/状态文件丢失，UWP 侧设置是权威来源）。
        /// </summary>
        private async Task RestoreStoredStateAsync()
        {
            bool explain = ServerConfig.GetSelectionExplainEnabled();
            bool translate = ServerConfig.GetSelectionTranslateEnabled();
            if (!explain && !translate)
                return;
            try
            {
                CommandBridgeService.SelectionFeatureStateResult result =
                    await CommandBridgeService.Instance.SetSelectionStateAsync(explain, translate, CancellationToken.None);
                if (result.Success)
                {
                    ServerConfig.SetSelectionExplainEnabled(result.Explain);
                    ServerConfig.SetSelectionTranslateEnabled(result.Translate);
                }
            }
            catch
            {
            }
        }

        /// <summary>设置划词解释/翻译的启用状态（辅助进程据此决定操作条按钮与钩子安装）。</summary>
        public async Task<CommandBridgeService.SelectionFeatureStateResult> SetStateAsync(bool explain, bool translate)
        {
            if (!IsSupported)
                return new CommandBridgeService.SelectionFeatureStateResult { Success = false, Error = UiText.T("移动端不支持划词功能。") };
            return await CommandBridgeService.Instance.SetSelectionStateAsync(explain, translate, CancellationToken.None);
        }

        /// <summary>查询划词解释/翻译当前是否开启。</summary>
        public async Task<CommandBridgeService.SelectionFeatureStateResult> GetStateAsync()
        {
            if (!IsSupported)
                return new CommandBridgeService.SelectionFeatureStateResult { Success = false, Error = UiText.T("移动端不支持划词功能。") };
            return await CommandBridgeService.Instance.GetSelectionStateAsync(CancellationToken.None);
        }

        private async Task PollLoopAsync()
        {
            while (true)
            {
                try
                {
                    // 整轮迭代加超时保护：存储操作在挂起/恢复边界偶发停滞时，
                    // 最多等 15 秒即跳过本轮重新开始，划词轮询永不卡死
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

        private static DateTimeOffset _lastHelperRelaunchUtc = DateTimeOffset.MinValue;
        private static int _helperMissCount;

        /// <summary>心跳连续失效次数达到该值才重新拉起（避免与慢启动/繁忙的正常进程形成重启循环）。</summary>
        private const int HelperMissThreshold = 6;

        /// <summary>
        /// 辅助进程崩溃后自动重新拉起。
        ///
        /// 辅助进程承载划词钩子与桌面宠物，一旦崩溃（Win11 上 UIA 提供程序引发的
        /// 访问冲突无法在进程内捕获）就只剩心跳文件静默失效：表现为划词悬浮窗不再出现、
        /// 桌宠消失。这里借既有的 400ms 轮询做探活，心跳过期即重新拉起（10 秒节流）。
        /// </summary>
        private static async Task EnsureHelperAliveAsync()
        {
            try
            {
                if (await CommandBridgeService.Instance.IsHelperRunningAsync())
                {
                    _helperMissCount = 0;
                    return;
                }

                // 心跳失效累计到阈值才动手：辅助进程在忙着划词/生成时可能短暂不写心跳，
                // 而重新拉起会结束旧实例——反应过度就会变成"杀进程-重启"的循环。
                _helperMissCount++;
                if (_helperMissCount < HelperMissThreshold)
                    return;
                if (DateTimeOffset.UtcNow - _lastHelperRelaunchUtc < TimeSpan.FromSeconds(90))
                    return;
                _lastHelperRelaunchUtc = DateTimeOffset.UtcNow;
                _helperMissCount = 0;
                LogSelection("辅助进程心跳连续失效，尝试重新拉起");
                await CommandBridgeService.Instance.EnsureBridgeStartedAsync(CancellationToken.None);
            }
            catch
            {
            }
        }

        private async Task PollOnceAsync()
        {
            StorageFolder bridgeFolder = await GetBridgeFolderAsync();
            if (bridgeFolder == null)
                return;

            await EnsureHelperAliveAsync();

            StorageFolder folder = await bridgeFolder.GetFolderAsync(SelectionFolderName);
            if (folder == null)
                return;

            // 流式发布：把生成中的内容节流写盘（本循环 400ms 一轮，天然就是节流），
            // 辅助进程据此边生成边显示；写入沿用 .tmp→改名，保证只读到完整文件。
            await PublishPendingPartialsAsync(folder);

            var files = await folder.GetFilesAsync();
            foreach (StorageFile file in files)
            {
                if (file.Name.EndsWith(".req.json", StringComparison.OrdinalIgnoreCase))
                {
                    // 去重：翻译可能耗时数秒，轮询期间同一文件会被重复列出，
                    // 重复处理会导致第二次读取时文件已被删除 → 误报"系统找不到指定的文件"
                    if (_processingFiles.TryAdd(file.Name, 0))
                        _ = ProcessRequestAsync(folder, file);
                }
                else if (file.Name.EndsWith(".req.tmp", StringComparison.OrdinalIgnoreCase))
                    _ = CleanupStaleTempAsync(file);
            }
        }

        /// <summary>把生成中的划词内容写盘（&lt;id&gt;.partial.json），供结果窗流式显示。</summary>
        private static async Task PublishPendingPartialsAsync(StorageFolder folder)
        {
            foreach (string id in _partialDirty.Keys)
            {
                if (!_partialDirty.TryRemove(id, out _))
                    continue;
                if (!_partialContents.TryGetValue(id, out string content) || string.IsNullOrEmpty(content))
                    continue;
                try
                {
                    StorageFile tempFile = await folder.CreateFileAsync(id + ".partial.tmp", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(tempFile, new JObject { ["content"] = content }.ToString(Formatting.None));
                    await tempFile.RenameAsync(id + ".partial.json", NameCollisionOption.ReplaceExisting);
                }
                catch
                {
                    // 写失败不致命：下一次内容更新会重新置脏，重试即可
                }
            }
        }

        /// <summary>生成结束：清掉流式中间文件与内存状态（结果窗最终以 .resp.json 为准）。</summary>
        private static async Task ClearPartialAsync(StorageFolder folder, string id)
        {
            _partialContents.TryRemove(id, out _);
            _partialDirty.TryRemove(id, out _);
            try
            {
                StorageFile stale = await folder.GetFileAsync(id + ".partial.json");
                await stale.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private static async Task CleanupStaleTempAsync(StorageFile file)
        {
            try
            {
                var properties = await file.GetBasicPropertiesAsync();
                if (DateTimeOffset.UtcNow - properties.DateModified > TimeSpan.FromMinutes(2))
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private async Task ProcessRequestAsync(StorageFolder folder, StorageFile requestFile)
        {
            string id = requestFile.Name.Substring(0, requestFile.Name.Length - ".req.json".Length);
            if (id.Length == 0)
            {
                try
                {
                    await requestFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                catch
                {
                }
                return;
            }

            // 处理锁等待加超时：单个请求卡住（如服务端流不结束）时不能无限排队，
            // 否则后续划词请求全部阻塞、从未发出（表现为"正在生成结果"卡死）。
            // 拿不到锁就放弃本轮并保留文件，交给下一轮轮询重试。
            if (!await _processLock.WaitAsync(TimeSpan.FromSeconds(30)))
            {
                _processingFiles.TryRemove(requestFile.Name, out _);
                LogSelection("划词请求排队超时（30 秒），已放弃本轮，下轮重试：" + requestFile.Name);
                return;
            }

            bool deleteRequestFile = true;
            try
            {
                string json;
                try
                {
                    json = await FileIO.ReadTextAsync(requestFile);
                }
                catch (System.IO.FileNotFoundException)
                {
                    return; // 文件已被删除：直接跳过，不产生错误响应
                }
                catch (System.IO.IOException)
                {
                    // 文件正被写入/短暂占用：保留文件（不删除），释放去重，下一轮轮询重新拾取
                    deleteRequestFile = false;
                    LogSelection("划词请求文件尚在写入，保留重试：" + requestFile.Name);
                    return;
                }

                var payload = JObject.Parse(json);
                string action = payload.Value<string>("action") ?? "explain";
                string text = payload.Value<string>("text") ?? string.Empty;
                string inputLang = payload.Value<string>("inputLang") ?? "auto";
                string outputLang = payload.Value<string>("outputLang") ?? "en";

                bool isTranslate = string.Equals(action, "translate", StringComparison.OrdinalIgnoreCase);
                // 解释支持流式：SSE 每来一段增量就更新内存并置脏，由轮询循环节流写盘，
                // 结果窗即可边生成边显示（翻译仍是拿到完整结果后一次性回写）。
                Action<string> onPartial = null;
                if (!isTranslate)
                {
                    onPartial = partial =>
                    {
                        _partialContents[id] = partial;
                        _partialDirty[id] = 0;
                    };
                }

                SelectionExplanationResult result = isTranslate
                    ? await ChatService.Instance.TranslateTextAsync(text, inputLang, outputLang)
                    : await ChatService.Instance.GetSelectionExplanationAsync(text, null, null, onPartial);

                if (result.Success && string.Equals(action, "translate", StringComparison.OrdinalIgnoreCase))
                    TranslationSaved?.Invoke(this, EventArgs.Empty);

                LogSelection("划词请求 id=" + id + " action=" + action + " 文本 " + text.Length + " 字 结果=" +
                    (result.Success ? "成功" : "失败：" + (result.Message ?? "未知错误")));

                var response = new JObject
                {
                    ["id"] = id,
                    ["success"] = result.Success,
                    ["content"] = result.Content ?? string.Empty,
                    ["error"] = result.Success ? string.Empty : (result.Message ?? UiText.T("无法获取结果。"))
                };
                await WriteResponseAsync(folder, id, response);
            }
            catch (Exception ex)
            {
                LogSelection("划词请求处理异常 id=" + id + "：" + ex.Message);
                try
                {
                    await WriteResponseAsync(folder, id, new JObject
                    {
                        ["id"] = id,
                        ["success"] = false,
                        ["content"] = string.Empty,
                        ["error"] = UiText.T("处理划词请求失败：") + ex.Message
                    });
                }
                catch
                {
                }
            }
            finally
            {
                _processingFiles.TryRemove(requestFile.Name, out _);
                await ClearPartialAsync(folder, id);
                if (deleteRequestFile)
                {
                    try
                    {
                        await requestFile.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    }
                    catch
                    {
                    }
                }
                _processLock.Release();
            }
        }

        /// <summary>先写 .tmp 再改名，保证辅助进程只会读到完整响应文件。</summary>
        private static async Task WriteResponseAsync(StorageFolder folder, string id, JObject response)
        {
            StorageFile tempFile = await folder.CreateFileAsync(id + ".resp.tmp", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tempFile, response.ToString(Formatting.None));
            await tempFile.RenameAsync(id + ".resp.json", NameCollisionOption.ReplaceExisting);
        }

        /// <summary>
        /// UWP 侧划词诊断日志（Selection\selection_uwp.log）。
        /// 与辅助进程的 selection.log 分开，避免跨进程争用同一文件。
        /// </summary>
        private static async void LogSelection(string message)
        {
            try
            {
                StorageFolder bridge = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(
                    "CommandBridge", CreationCollisionOption.OpenIfExists);
                StorageFolder selection = await bridge.CreateFolderAsync(SelectionFolderName, CreationCollisionOption.OpenIfExists);
                StorageFile file = await selection.CreateFileAsync("selection_uwp.log", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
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
    }
}
