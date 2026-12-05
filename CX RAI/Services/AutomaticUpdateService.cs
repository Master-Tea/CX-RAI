using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using CXUpdate;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.Storage;

namespace CX_RAI.Services
{
    public sealed class AutomaticUpdateService
    {
        public static readonly AutomaticUpdateService Instance = new AutomaticUpdateService();
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _applyGate = new SemaphoreSlim(1, 1);
        private readonly UpdateCheckService _updates = new UpdateCheckService();
        private readonly object _cancellationLock = new object();
        private CancellationTokenSource _checking;
        private Timer _timer;
        private DateTimeOffset _nextCheck;
        private volatile bool _ready;
        private UpdatePlan _preparedPlan;
        private int _preparingRequests;
        public string Status { get; private set; } = UiText.T("将在后台检查 RAI 更新服务器、GitHub 和 OneDrive，自动选择最新版本。");

        private AutomaticUpdateService() { }

        public bool IsBusy => Volatile.Read(ref _preparingRequests) > 0 || ChatService.Instance.HasActiveStreams();
        public string ReadyPlanId => _ready ? _preparedPlan?.Id : null;

        public void RequestPreparing(bool preparing)
        {
            if (preparing) Interlocked.Increment(ref _preparingRequests);
            else Interlocked.Decrement(ref _preparingRequests);
        }

        public void Start()
        {
            if (_timer != null) return;
            _timer = new Timer(async _ => await TickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(5));
        }

        private async Task TickAsync()
        {
            try
            {
                if (!ServerConfig.GetAutomaticUpdatesEnabled()) return;
                if (DateTimeOffset.UtcNow >= _nextCheck) await PrepareAsync();
                if (_ready && App.IsClosedToTray) await TryApplyOnCloseAsync();
            }
            catch (Exception error) { DiagnosticLog.Write("update", "background-failed", status: error.HResult); }
        }

        public async Task SetEnabledAsync(bool enabled)
        {
            ServerConfig.SetAutomaticUpdatesEnabled(enabled);
            _nextCheck = DateTimeOffset.MinValue;
            if (!enabled)
            {
                lock (_cancellationLock) _checking?.Cancel();
                _ready = false;
                _preparedPlan = null;
                Status = UiText.T("自动更新已关闭；仍可手动检查更新。");
                try
                {
                    var folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("AutomaticUpdates");
                    var verified = await folder.TryGetItemAsync("verified.json") as StorageFile;
                    if (verified != null) await verified.DeleteAsync();
                }
                catch { }
            }
            await CommandBridgeService.SetAppLifetimeAsync(false);
            if (enabled) { Start(); _ = TickAsync(); }
        }

        public async Task<bool> PrepareAsync(IProgress<double> progress = null)
        {
            if (!ServerConfig.GetAutomaticUpdatesEnabled()) return false;
            if (!await _gate.WaitAsync(0)) return _ready;
            var cancellation = new CancellationTokenSource();
            lock (_cancellationLock) _checking = cancellation;
            try
            {
                _ready = false;
                _preparedPlan = null;
                await CommandBridgeService.SetAppLifetimeAsync(false);
                _nextCheck = DateTimeOffset.UtcNow.AddMinutes(30);
                Status = UiText.T("正在比较 RAI 更新服务器、GitHub 与 OneDrive 的最新版本…");
                var latest = await _updates.CheckLatestAsync(cancellation.Token).ConfigureAwait(false);
                if (!latest.HasUpdate)
                {
                    _ready = false;
                    Status = UiText.T("当前已是最新版本；已比较可用更新源。");
                    _nextCheck = DateTimeOffset.UtcNow.AddHours(4);
                    return false;
                }
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("AutomaticUpdates", CreationCollisionOption.OpenIfExists);
                UpdatePlan plan = null;
                var pending = await folder.TryGetItemAsync("pending.json") as StorageFile;
                if (pending != null)
                {
                    try { plan = JsonConvert.DeserializeObject<UpdatePlan>(await FileIO.ReadTextAsync(pending)); }
                    catch { }
                }
                if (plan == null || string.IsNullOrWhiteSpace(plan.FileName) || Path.GetFileName(plan.FileName) != plan.FileName ||
                    UpdatePolicy.ParseVersion(plan.Version) != latest.LatestVersion ||
                    plan.PackageFamilyName != Package.Current.Id.FamilyName || !(await folder.TryGetItemAsync(plan.FileName) is StorageFile))
                {
                    Status = UiText.T("正在后台下载最新版本 ") + latest.LatestVersion + "…";
                    var download = await _updates.DownloadLatestAsync(latest, folder, progress, cancellation.Token).ConfigureAwait(false);
                    string hash;
                    using (var input = await download.File.OpenStreamForReadAsync())
                    using (var sha = SHA256.Create())
                        hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", string.Empty);
                    plan = new UpdatePlan
                    {
                        Id = Guid.NewGuid().ToString("N"), Version = latest.LatestVersion.ToString(),
                        FileName = download.File.Name, Length = download.BytesDownloaded, Sha256 = hash,
                        PackageFamilyName = Package.Current.Id.FamilyName, Source = download.Source.ToString()
                    };
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!ServerConfig.GetAutomaticUpdatesEnabled()) return false;
                    var temporary = await folder.CreateFileAsync("pending-" + plan.Id + ".tmp", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(temporary, JsonConvert.SerializeObject(plan));
                    await temporary.RenameAsync("pending.json", NameCollisionOption.ReplaceExisting);
                }
                if (!CommandBridgeService.IsSupported)
                {
                    _nextCheck = DateTimeOffset.UtcNow.AddHours(4);
                    Status = UiText.T("最新 ARM 包已下载；手机需由系统安装程序确认安装。");
                    return false;
                }
                await CommandBridgeService.SetAppLifetimeAsync(false);
                var verification = await CommandBridgeService.Instance.VerifyAutomaticUpdateAsync(cancellation.Token);
                if (!verification.Success) throw new InvalidOperationException(verification.Error);
                cancellation.Token.ThrowIfCancellationRequested();
                if (!ServerConfig.GetAutomaticUpdatesEnabled()) return false;
                _preparedPlan = plan;
                _ready = true;
                await CommandBridgeService.SetAppLifetimeAsync(false);
                foreach (var oldFile in await folder.GetFilesAsync())
                {
                    if (oldFile.Name != plan.FileName && oldFile.FileType.Equals(".appxbundle", StringComparison.OrdinalIgnoreCase))
                    {
                        try { await oldFile.DeleteAsync(); } catch { }
                    }
                }
                _nextCheck = DateTimeOffset.UtcNow.AddHours(4);
                Status = UiText.T("版本 ") + plan.Version + UiText.T(" 已校验（") + plan.Source + UiText.T("）；关闭窗口或托盘退出时自动更新。");
                DiagnosticLog.Write("update", "prepared");
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error)
            {
                Status = UiText.T("更新未准备完成；保留当前版本，稍后自动重试。");
                DiagnosticLog.Write("update", "prepare-failed", status: error.HResult);
                return false;
            }
            finally
            {
                lock (_cancellationLock) { if (ReferenceEquals(_checking, cancellation)) _checking = null; }
                cancellation.Dispose();
                _gate.Release();
            }
        }

        public async Task<bool> TryApplyOnCloseAsync()
        {
            if (!CommandBridgeService.IsSupported || !await _applyGate.WaitAsync(0)) return false;
            bool residentClose = App.IsClosedToTray;
            string planId = ReadyPlanId;
            try
            {
                if (!CanApply() || planId == null) return false;
                await CommandBridgeService.SetAppLifetimeAsync(false);
                var armed = await CommandBridgeService.Instance.ArmAutomaticUpdateAsync(planId, CancellationToken.None);
                if (!armed.Success) return false;
                var completed = new TaskCompletionSource<bool>();
                // CoreDispatcher's async-void delegate is not itself an awaitable exit operation.
                await Windows.ApplicationModel.Core.CoreApplication.MainView.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal,
                    async () =>
                    {
                        try
                        {
                            if (!CanApply() || ReadyPlanId != planId || (residentClose && !App.IsClosedToTray))
                            {
                                completed.TrySetResult(false);
                                return;
                            }
                            await ((App)Windows.UI.Xaml.Application.Current).ExitForAutomaticUpdateAsync();
                            completed.TrySetResult(true);
                        }
                        catch (Exception error) { completed.TrySetException(error); }
                    });
                return await completed.Task;
            }
            finally { _applyGate.Release(); }
        }

        private bool CanApply() => UpdatePolicy.CanApply(ServerConfig.GetAutomaticUpdatesEnabled(), _ready,
            IsBusy, ChatWindowService.HasOpenWindows, CxRemoteControlService.Instance.IsEnabled);

        public async Task<string> ReadStatusAsync()
        {
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("AutomaticUpdates");
                var file = await folder.TryGetItemAsync("status.json") as StorageFile;
                if (file != null)
                {
                    string state = JObject.Parse(await FileIO.ReadTextAsync(file)).Value<string>("state");
                    if (state == "install-failed") return UiText.T("上次自动安装未完成；当前版本保留，准备后会重试。");
                    if (state == "deferred-app-running") return UiText.T("检测到仍有窗口或辅助程序运行；更新已延后。");
                }
                var planFile = await folder.TryGetItemAsync("pending.json") as StorageFile;
                if (planFile != null)
                {
                    var plan = JsonConvert.DeserializeObject<UpdatePlan>(await FileIO.ReadTextAsync(planFile));
                    if (plan != null && UpdatePolicy.ParseVersion(plan.Version) > UpdatePolicy.ParseVersion(Package.Current.Id.Version.Major + "." + Package.Current.Id.Version.Minor + "." + Package.Current.Id.Version.Build + "." + Package.Current.Id.Version.Revision))
                        return UiText.T("版本 ") + plan.Version + UiText.T(" 已下载；后台签名校验后将在退出时更新。");
                }
            }
            catch { }
            return Status;
        }
    }
}
