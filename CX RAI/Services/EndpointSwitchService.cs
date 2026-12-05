using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.System.Profile;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// 多线路自动择优（服务端接口已就绪）：
    ///   • 启动/进入设置时 GET {base}/api/network/endpoints 拉取可用线路（失败用缓存或默认直连）
    ///   • 每 interval_ms（移动端 60s）对每条线路 HEAD {health} 测速，连测 3 次取中位数（单次 3s 超时）
    ///   • 独立 HttpClient（不占用对话 SSE 连接）
    ///   • 滞回判断：当前线路中位延迟 &gt; 最优 × 1.25（阈值可来自服务端 switch_threshold）→ 候选
    ///   • 切换前置：对话流/工具挂起/划词生成均空闲，且 5 分钟内未切换过
    ///   • 切换动作：更新 ServerConfig（全局单一 base 配置源），新线路不可达立即回退原线路
    ///   • 最近 10 轮测速结果本地记录（调试用）
    /// base URL 统一经 ServerConfig.GetServerUrl()/SetServerUrl() 存取，切换后所有请求自动走新线路。
    /// </summary>
    public sealed class EndpointSwitchService
    {
        private const string EndpointsPath = "/api/network/endpoints";
        private const string HealthPath = "/api/health";
        private const int DesktopIntervalMs = 30000;
        private const int MobileIntervalMs = 60000;
        private const int ProbeCount = 3;
        private const int ProbeTimeoutMs = 3000;
        private const int FetchTimeoutMs = 8000;
        private const double DefaultSwitchThreshold = 0.8; // 0.8 → 1 / 0.8 = 1.25
        private static readonly TimeSpan MinSwitchInterval = TimeSpan.FromMinutes(5);

        private static readonly Lazy<EndpointSwitchService> _instance =
            new Lazy<EndpointSwitchService>(() => new EndpointSwitchService());
        public static EndpointSwitchService Instance => _instance.Value;

        private readonly HttpClient _httpClient;
        private readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);
        private readonly object _stateLock = new object();
        private readonly object _roundsLock = new object();

        private CancellationTokenSource _cts;
        private Task _loopTask;
        private DateTimeOffset _lastSwitchUtc = DateTimeOffset.MinValue;
        private string _lastFetchedBase;
        private int _intervalMs = DesktopIntervalMs;
        private double _switchThreshold = DefaultSwitchThreshold;
        private List<EndpointInfo> _currentEndpoints = new List<EndpointInfo>();
        private readonly List<EndpointRoundRecord> _recentRounds = new List<EndpointRoundRecord>();

        /// <summary>切换完成后触发（旧 base，新 base），用于 UI 轻提示。</summary>
        public event Action<string, string> Switched;

        private EndpointSwitchService()
        {
            // 独立测速 HttpClient：3 秒超时，与对话 SSE 连接完全隔离
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(ProbeTimeoutMs);
        }

        public bool IsRunning
        {
            get { lock (_stateLock) return _loopTask != null && !_loopTask.IsCompleted; }
        }

        /// <summary>最近 10 轮测速记录（调试用）。</summary>
        public IReadOnlyList<EndpointRoundRecord> GetRecentRounds()
        {
            lock (_roundsLock)
                return _recentRounds.ToList();
        }

        /// <summary>当前可用线路列表（含最近一轮实测延迟，调试/手动选择用）。</summary>
        public IReadOnlyList<EndpointCandidate> GetCurrentEndpoints()
        {
            List<EndpointInfo> snapshot;
            lock (_stateLock)
                snapshot = _currentEndpoints.ToList();
            if (snapshot.Count == 0)
                return new List<EndpointCandidate>();

            var lastMedians = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<EndpointRoundRecord> rounds = GetRecentRounds();
            if (rounds.Count > 0)
            {
                foreach (EndpointLatency latency in rounds[rounds.Count - 1].Latencies)
                    lastMedians[latency.Base] = latency.MedianMs;
            }

            return snapshot.Select(e => new EndpointCandidate
            {
                Name = e.Name,
                Base = e.Base,
                MedianMs = lastMedians.ContainsKey(e.Base) ? lastMedians[e.Base] : null
            }).ToList();
        }

        /// <summary>动态拉取服务端最新线路后返回（进入手动选择时使用）；失败自动回退缓存或默认直连。</summary>
        public async Task<IReadOnlyList<EndpointCandidate>> GetCurrentEndpointsAsync()
        {
            await RefreshEndpointsAsync();
            return GetCurrentEndpoints();
        }

        /// <summary>手动切换到指定线路（开发者选项）；新线路不可达立即回退原线路。</summary>
        public async Task<bool> ManualSwitchAsync(string baseUrl)
        {
            string normalized = baseUrl?.Trim()?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(normalized))
                return false;

            string oldBase = ServerConfig.GetServerUrl();
            if (string.Equals(oldBase, normalized, StringComparison.OrdinalIgnoreCase))
                return true;

            ServerConfig.SetServerUrl(normalized);
            if (!await IsEndpointHealthyAsync(normalized))
            {
                ServerConfig.SetServerUrl(oldBase);
                Log("手动切换失败，已回退原线路：" + oldBase);
                return false;
            }

            _lastSwitchUtc = DateTimeOffset.UtcNow;
            _lastFetchedBase = normalized;
            Log("手动切换线路：" + oldBase + " → " + normalized);
            ReplyNotificationService.NotifyEndpointSwitched(normalized);
            Switched?.Invoke(oldBase, normalized);
            return true;
        }

        /// <summary>
        /// 恢复自动择优：确保测速循环在运行，清除切换节流，并立即执行一轮测速与择优
        /// （把线路选择交还给系统）。返回切换完成后的当前 base，失败返回 null。
        /// </summary>
        public async Task<string> ResumeAutomaticAsync()
        {
            Start();
            _lastSwitchUtc = DateTimeOffset.MinValue; // 用户明确要求恢复自动，允许立即择优
            try
            {
                await RefreshEndpointsGuardedAsync();
                await MeasureAndMaybeSwitchAsync();
                return ServerConfig.GetServerUrl();
            }
            catch (Exception ex)
            {
                Log("恢复自动择优失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>启动测速与择优循环（应用启动时调用，幂等）。</summary>
        public void Start()
        {
            lock (_stateLock)
            {
                if (_loopTask != null && !_loopTask.IsCompleted)
                    return;
                _cts = new CancellationTokenSource();
                _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
            }
        }

        public void Stop()
        {
            CancellationTokenSource cts;
            lock (_stateLock)
            {
                cts = _cts;
                _cts = null;
                _loopTask = null;
            }
            try
            {
                cts?.Cancel();
            }
            catch
            {
            }
        }

        /// <summary>立即刷新线路列表（进入设置页时调用）。</summary>
        public async Task RefreshEndpointsAsync()
        {
            await RefreshEndpointsGuardedAsync();
        }

        private async Task RunLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await RefreshEndpointsGuardedAsync();
                    await MeasureAndMaybeSwitchAsync();
                }
                catch (Exception ex)
                {
                    Log("测速循环异常：" + ex.Message);
                }
                try
                {
                    await Task.Delay(_intervalMs, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>带互斥的线路刷新（信号量，防止设置页触发与后台循环并发拉取）。</summary>
        private async Task RefreshEndpointsGuardedAsync()
        {
            try
            {
                await _refreshGate.WaitAsync();
            }
            catch
            {
                return;
            }
            try
            {
                await RefreshEndpointsCoreAsync();
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        private async Task RefreshEndpointsCoreAsync()
        {
            string currentBase = ServerConfig.GetServerUrl();
            List<EndpointInfo> fetched = null;
            try
            {
                string url = currentBase.TrimEnd('/') + EndpointsPath;
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(FetchTimeoutMs)))
                using (var request = CreateRequest(HttpMethod.Get, url))
                using (HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        string body = await response.Content.ReadAsStringAsync();
                        fetched = ParseEndpoints(body, out int? intervalMs, out double? threshold);
                        if (fetched != null && fetched.Count > 0)
                        {
                            if (intervalMs.HasValue && intervalMs.Value >= 5000)
                                _intervalMs = IsMobileDevice() ? Math.Max(intervalMs.Value, MobileIntervalMs) : intervalMs.Value;
                            if (threshold.HasValue && threshold.Value > 0 && threshold.Value <= 1)
                                _switchThreshold = threshold.Value;
                            _lastFetchedBase = currentBase;
                            _currentEndpoints = fetched;
                            SaveEndpointsToCache(fetched);
                            Log("线路列表已更新（来自 " + currentBase + "）：" +
                                string.Join(", ", fetched.Select(e => e.Name + "=" + e.Base)) +
                                "，interval=" + _intervalMs + "ms，threshold=" + _switchThreshold);
                            return;
                        }
                    }
                }
            }
            catch
            {
            }

            // 失败：优先用与当前 base 匹配的缓存；否则退回默认直连单线路
            List<EndpointInfo> cached = await LoadEndpointsFromCacheAsync();
            if (cached != null && cached.Count > 0 &&
                string.Equals(_lastFetchedBase, ServerConfig.GetServerUrl(), StringComparison.OrdinalIgnoreCase))
            {
                _currentEndpoints = cached;
                Log("线路拉取失败，使用缓存线路：" + string.Join(", ", cached.Select(e => e.Name + "=" + e.Base)));
            }
            else
            {
                _currentEndpoints = new List<EndpointInfo>
                {
                    new EndpointInfo { Name = "direct", Base = ServerConfig.GetServerUrl(), HealthPath = HealthPath }
                };
                _lastFetchedBase = ServerConfig.GetServerUrl();
                Log("线路拉取失败，使用默认直连线路：" + ServerConfig.GetServerUrl());
            }
        }

        private async Task MeasureAndMaybeSwitchAsync()
        {
            string currentBase = ServerConfig.GetServerUrl();
            List<EndpointInfo> endpoints = GetEndpointsForMeasurement(currentBase);
            if (endpoints.Count == 0)
                return;

            var round = new EndpointRoundRecord { Timestamp = DateTime.UtcNow };
            var medians = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
            var nameByBase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (EndpointInfo endpoint in endpoints)
            {
                double? median = await MeasureMedianAsync(endpoint);
                medians[endpoint.Base] = median;
                nameByBase[endpoint.Base] = endpoint.Name;
                round.Latencies.Add(new EndpointLatency
                {
                    Name = endpoint.Name,
                    Base = endpoint.Base,
                    MedianMs = median
                });
            }

            double? currentMedian = medians.ContainsKey(currentBase) ? medians[currentBase] : null;
            EndpointInfo best = PickBest(endpoints, medians);
            double? bestMedian = best != null && medians.ContainsKey(best.Base) ? medians[best.Base] : null;

            string decision = UiText.T("保持当前线路");
            bool shouldSwitch = false;
            if (best == null)
            {
                decision = UiText.T("所有线路均不可达，保持当前线路");
            }
            else if (currentMedian == null && bestMedian != null)
            {
                shouldSwitch = true;
                decision = UiText.T("当前线路不可达，候选 ") + best.Name + "（" + best.Base + "）";
            }
            else if (currentMedian != null && bestMedian != null &&
                     currentMedian.Value > bestMedian.Value / _switchThreshold)
            {
                shouldSwitch = true;
                decision = UiText.T("当前线路劣化（") + Math.Round(currentMedian.Value) + UiText.T("ms vs 最优 ") + best.Name + " " +
                           Math.Round(bestMedian.Value) + UiText.T("ms），候选切换");
            }

            round.Decision = decision;
            Log("测速完成 当前=" + (nameByBase.ContainsKey(currentBase) ? nameByBase[currentBase] : "?") +
                "(" + (currentMedian.HasValue ? Math.Round(currentMedian.Value) + "ms" : "不可达") + ")" +
                " 最优=" + (best != null ? best.Name + "(" + (bestMedian.HasValue ? Math.Round(bestMedian.Value) + "ms" : "不可达") + ")" : "无") +
                " 决策=" + decision);

            if (shouldSwitch && CanSwitchNow())
            {
                if (await TrySwitchToAsync(best))
                    round.SwitchedTo = best.Base;
                else
                    round.SwitchFailed = true;
            }

            AddRoundAndPersist(round);
        }

        private List<EndpointInfo> GetEndpointsForMeasurement(string currentBase)
        {
            List<EndpointInfo> list = _currentEndpoints.ToList();
            if (!list.Any(e => string.Equals(e.Base, currentBase, StringComparison.OrdinalIgnoreCase)))
            {
                // 用户手动改过 base：补一个当前线路项，保证可测速、可切回
                list.Add(new EndpointInfo { Name = "direct", Base = currentBase, HealthPath = HealthPath });
            }
            return list;
        }

        private static EndpointInfo PickBest(List<EndpointInfo> endpoints, Dictionary<string, double?> medians)
        {
            EndpointInfo best = null;
            double bestValue = double.MaxValue;
            foreach (EndpointInfo endpoint in endpoints)
            {
                if (!medians.TryGetValue(endpoint.Base, out double? median) || !median.HasValue)
                    continue;
                if (median.Value < bestValue)
                {
                    bestValue = median.Value;
                    best = endpoint;
                }
            }
            return best;
        }

        private bool CanSwitchNow()
        {
            if (ChatService.Instance.HasActiveStreams())
            {
                Log("跳过切换：存在进行中的对话流/工具处理");
                return false;
            }
            if (SelectionBridgeService.Instance.IsProcessing)
            {
                Log("跳过切换：划词生成进行中");
                return false;
            }
            if (DateTimeOffset.UtcNow - _lastSwitchUtc < MinSwitchInterval)
            {
                Log("跳过切换：5 分钟内已切换过线路");
                return false;
            }
            return true;
        }

        private async Task<bool> TrySwitchToAsync(EndpointInfo target)
        {
            string oldBase = ServerConfig.GetServerUrl();
            if (string.Equals(oldBase, target.Base, StringComparison.OrdinalIgnoreCase))
                return true;

            ServerConfig.SetServerUrl(target.Base);
            // 新线路不可达 → 立即回退原线路
            if (!await IsEndpointHealthyAsync(target.Base))
            {
                ServerConfig.SetServerUrl(oldBase);
                Log("新线路连接失败，已回退原线路：" + oldBase);
                return false;
            }

            _lastSwitchUtc = DateTimeOffset.UtcNow;
            _lastFetchedBase = target.Base;
            Log("已切换线路：" + oldBase + " → " + target.Base);
            ReplyNotificationService.NotifyEndpointSwitched(target.Base);
            Switched?.Invoke(oldBase, target.Base);
            return true;
        }

        private async Task<bool> IsEndpointHealthyAsync(string baseUrl)
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ProbeTimeoutMs)))
                using (var request = CreateRequest(HttpMethod.Head, baseUrl.TrimEnd('/') + HealthPath))
                using (HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                    return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>连测 3 次 HEAD 健康检查，取中位数；全部失败返回 null。</summary>
        private async Task<double?> MeasureMedianAsync(EndpointInfo endpoint)
        {
            var samples = new List<double>();
            for (int i = 0; i < ProbeCount; i++)
            {
                try
                {
                    var stopwatch = Stopwatch.StartNew();
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ProbeTimeoutMs)))
                    using (var request = CreateRequest(HttpMethod.Head, endpoint.Base.TrimEnd('/') + endpoint.HealthPath))
                    using (HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                    {
                        if (response.IsSuccessStatusCode)
                            samples.Add(stopwatch.Elapsed.TotalMilliseconds);
                    }
                }
                catch
                {
                }
                if (i < ProbeCount - 1)
                    await Task.Delay(100);
            }
            if (samples.Count == 0)
                return null;
            samples.Sort();
            return samples[samples.Count / 2];
        }

        private static List<EndpointInfo> ParseEndpoints(string json, out int? intervalMs, out double? threshold)
        {
            intervalMs = null;
            threshold = null;
            var result = new List<EndpointInfo>();
            try
            {
                var root = JObject.Parse(json);
                intervalMs = root.Value<int?>("interval_ms");
                threshold = root.Value<double?>("switch_threshold");
                var endpoints = root["endpoints"] as JArray;
                if (endpoints == null)
                    return result;
                foreach (JToken token in endpoints)
                {
                    var item = token as JObject;
                    if (item == null)
                        continue;
                    string name = item.Value<string>("name") ?? "endpoint";
                    string baseUrl = item.Value<string>("base");
                    string health = item.Value<string>("health");
                    if (string.IsNullOrWhiteSpace(baseUrl))
                        continue;
                    result.Add(new EndpointInfo
                    {
                        Name = name,
                        Base = baseUrl.TrimEnd('/'),
                        HealthPath = string.IsNullOrWhiteSpace(health) ? HealthPath : health
                    });
                }
            }
            catch
            {
            }
            return result;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            string token = ServerConfig.GetToken();
            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            ClientIdentity.AddHeaders(request);
            return request;
        }

        // ── 持久化 ──

        private async void SaveEndpointsToCache(List<EndpointInfo> endpoints)
        {
            try
            {
                var cache = new JObject
                {
                    ["base"] = ServerConfig.GetServerUrl(),
                    ["endpoints"] = new JArray(endpoints.Select(e => new JObject
                    {
                        ["name"] = e.Name,
                        ["base"] = e.Base,
                        ["health"] = e.HealthPath
                    }))
                };
                StorageFolder folder = await GetFolderAsync();
                StorageFile file = await folder.CreateFileAsync("endpoints.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, cache.ToString(Formatting.None));
            }
            catch
            {
            }
        }

        private static async Task<List<EndpointInfo>> LoadEndpointsFromCacheAsync()
        {
            try
            {
                StorageFolder folder = await GetFolderAsync();
                StorageFile file = await folder.GetFileAsync("endpoints.json");
                string json = await FileIO.ReadTextAsync(file);
                var root = JObject.Parse(json);
                string cachedBase = root.Value<string>("base");
                if (!string.Equals(cachedBase, ServerConfig.GetServerUrl(), StringComparison.OrdinalIgnoreCase))
                    return null; // 用户手动改过 base，缓存作废
                var result = new List<EndpointInfo>();
                var endpoints = root["endpoints"] as JArray;
                if (endpoints == null)
                    return null;
                foreach (JToken token in endpoints)
                {
                    var item = token as JObject;
                    if (item == null)
                        continue;
                    result.Add(new EndpointInfo
                    {
                        Name = item.Value<string>("name") ?? "endpoint",
                        Base = (item.Value<string>("base") ?? string.Empty).TrimEnd('/'),
                        HealthPath = item.Value<string>("health") ?? HealthPath
                    });
                }
                return result.Count > 0 ? result : null;
            }
            catch
            {
                return null;
            }
        }

        private void AddRoundAndPersist(EndpointRoundRecord round)
        {
            lock (_roundsLock)
            {
                _recentRounds.Add(round);
                while (_recentRounds.Count > 10)
                    _recentRounds.RemoveAt(0);
            }
            _ = PersistRoundsAsync();
        }

        private async Task PersistRoundsAsync()
        {
            try
            {
                StorageFolder folder = await GetFolderAsync();
                StorageFile file = await folder.CreateFileAsync("rounds.json", CreationCollisionOption.ReplaceExisting);
                string json = JsonConvert.SerializeObject(GetRecentRounds(), Formatting.None);
                await FileIO.WriteTextAsync(file, json);
            }
            catch
            {
            }
        }

        private static async void Log(string message)
        {
            try
            {
                StorageFolder folder = await GetFolderAsync();
                StorageFile file = await folder.CreateFileAsync("switch.log", CreationCollisionOption.OpenIfExists);
                if ((await file.GetBasicPropertiesAsync()).Size > 512 * 1024)
                    await FileIO.WriteTextAsync(file, string.Empty);
                await FileIO.AppendTextAsync(file,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

        private static async Task<StorageFolder> GetFolderAsync()
        {
            return await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(
                "EndpointSwitch", CreationCollisionOption.OpenIfExists);
        }

        private static bool IsMobileDevice()
        {
            return DeviceCompatibilityService.IsWindowsMobile;
        }

        private sealed class EndpointInfo
        {
            public string Name;
            public string Base;
            public string HealthPath;
        }
    }

    public sealed class EndpointRoundRecord
    {
        public DateTime Timestamp { get; set; }
        public List<EndpointLatency> Latencies { get; set; } = new List<EndpointLatency>();
        public string Decision { get; set; }
        public string SwitchedTo { get; set; }
        public bool SwitchFailed { get; set; }
    }

    public sealed class EndpointLatency
    {
        public string Name { get; set; }
        public string Base { get; set; }
        public double? MedianMs { get; set; }
    }

    public sealed class EndpointCandidate
    {
        public string Name { get; set; }
        public string Base { get; set; }
        public double? MedianMs { get; set; }
    }
}
