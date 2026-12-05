using System;
using System.Net.Http;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Models;
using CXRemote;

namespace CX_RAI.Services
{
    // Explicit DEVICE opt-in; legacy local confirmations or Web decisions bound to a verified local root.
    public sealed class CxRemoteControlService
    {
        public static readonly CxRemoteControlService Instance = new CxRemoteControlService();
        private readonly HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
        private readonly SemaphoreSlim lifecycle = new SemaphoreSlim(1, 1);
        private readonly RemoteExecutionGate executionGate = new RemoteExecutionGate();
        private string lastAuthorizationMode, lastTaskNotice;
        private readonly RemoteSessionBindings<StorageFolder> bindings = new RemoteSessionBindings<StorageFolder>();
        private CancellationTokenSource lifetime, activeTask, activeApproval;
        private bool resumeAfterRenewal;
        private string pendingApproval;
        private CoreDispatcher dispatcher;
        private StorageFolder folder;
        private RemoteDeviceSnapshot snapshot;
        private string origin, token, deviceId, deviceKey, activeSession, activeJob;
        private Task loop, work;
        private DateTimeOffset lastSuccess;
        private string health = "red";
        private int identityEpoch;
        public bool NeedsAttention { get; private set; }
        public bool IsEnabled { get; private set; }
        public string DeviceName { get; private set; } = "CX RAI PC";
        public string Health { get { return !IsEnabled || (snapshot != null && Store.IsBlocked(snapshot.Generation)) ? "red" : health == "red" ? "red" : (DateTimeOffset.UtcNow - lastSuccess > TimeSpan.FromSeconds(12) || RemoteCredentialPolicy.NeedsRefresh(token, DateTimeOffset.UtcNow)) ? "yellow" : health; } }
        public string Status { get; private set; } = UiText.T("未启用；电脑不会接受远程操作");
        private bool WebConsent { get { return snapshot?.EffectiveAuthorizationProtocol == RemoteAuthorizationProtocol.Web; } }
        public string AuthorizationStatus { get { return !IsEnabled ? UiText.T("远程执行已关闭") : !WebConsent ? UiText.T("旧许可：每次本机确认；如需由 Web 授权，请关闭后在本机重新明确启用。") :
            UiText.T("远程执行 · 由 Web 授权（逐次或持续授权）") + (lastAuthorizationMode == null ? UiText.T("；PC 可随时关闭") : UiText.T("；最近一次执行：") + (lastAuthorizationMode == "persistent" ? UiText.T("持续授权") : UiText.T("逐次授权")) + UiText.T("，当前许可状态以 Web 为准")) + (lastTaskNotice == null ? "" : "\n" + lastTaskNotice); } }
        private RemoteSnapshotStore Store { get { return new RemoteSnapshotStore(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "CommandBridge")); } }
        private CxRemoteControlService() { }
        private static void Cancel(CancellationTokenSource source) { try { source?.Cancel(); } catch (ObjectDisposedException) { } }

        // Synchronous invalidation precedes changes to account/origin/credentials.
        public void InvalidateIdentity()
        {
            Interlocked.Increment(ref identityEpoch);
            if (!IsEnabled && !Store.Exists) return;
            IsEnabled = false; health = "red";
            Cancel(lifetime); Cancel(activeTask); Cancel(activeApproval);
            try { Store.Block(); } catch { try { Store.Delete(); } catch { } }
            Status = UiText.T("账号或服务器已变更；连接已停止，需要重新明确启用");
            _ = DisableAsync();
        }
        public async Task EnableAsync()
        {
            await lifecycle.WaitAsync();
            try { await EnableCoreAsync(); }
            catch { await StopCoreAsync(); throw; }
            finally { lifecycle.Release(); }
        }
        private async Task EnableCoreAsync()
        {
            if (IsEnabled) return;
            await StopCoreAsync();
            int consentEpoch = Volatile.Read(ref identityEpoch);
            if (!CommandBridgeService.IsSupported) throw new InvalidOperationException(UiText.T("仅 Windows 电脑支持在线控制。"));
            if (!ServerConfig.IsLoggedIn()) throw new InvalidOperationException(UiText.T("请先登录账号。"));
            dispatcher = Window.Current.Dispatcher;
            var expectedToken = ServerConfig.GetToken();
            var expectedOrigin = ServerConfig.GetServerUrl();
            var expectedAccount = ServerConfig.GetEmail();
            Uri server;
            if (!Uri.TryCreate(expectedOrigin, UriKind.Absolute, out server) || server.Scheme != "https" || !string.IsNullOrEmpty(server.UserInfo) || server.AbsolutePath != "/" || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
                throw new InvalidOperationException(UiText.T("远程控制需要 HTTPS 服务器。"));
            var picked = await LocalComputerService.Instance.PickWorkingDirectoryAsync();
            if (picked == null) return;
            using (var consentDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(180)))
            {
                bool agreed = await ConfirmAsync(UiText.T("允许同账号 Web 授权远程执行"), UiText.T("开启后，同账号 Web 可以逐次授权或持续授权，在此电脑执行文件操作和全信任命令；不再要求每次回电脑确认。全信任命令可操作整台电脑，不受工作目录沙箱限制，请仅在可信账号/设备上启用。\n优先使用原云对话的本机目录；从未绑定时使用下方默认目录。目录实际目标及身份固定；不可用或变化会拒绝。Web 会在授权前显示完整实际目录，不能传入路径切根。\nhelper 仅保活/必要时唤醒 CX；不审批、不领取任务。授权加密保存在本 Windows 用户；关闭开关、退出 helper、注销或切换账号/服务器立即停止本机操作。Web 的持续授权直到撤销或该 Web 登录退出/失效。旧许可不会自动升级。\n默认目录：") + picked.Path, consentDeadline.Token, UiText.T("允许 Web 授权执行"));
                if (!agreed || expectedToken != ServerConfig.GetToken() || expectedOrigin != ServerConfig.GetServerUrl() || expectedAccount != ServerConfig.GetEmail()) return;
            }
            await CommandBridgeService.Instance.EnsureBridgeStartedAsync(CancellationToken.None);
            if (expectedToken != ServerConfig.GetToken() || expectedOrigin != ServerConfig.GetServerUrl() || expectedAccount != ServerConfig.GetEmail()) return;
            origin = expectedOrigin; token = expectedToken; folder = picked;
            DeviceName = DeviceService.Instance.GetCurrentDevice().DeviceName;
            if (DeviceName.Length > 80) DeviceName = DeviceName.Substring(0, 80);
            var version = Package.Current.Id.Version;
            string installationId = GetInstallationId();
            var registered = await RequestAsync(HttpMethod.Post, "/api/cx-remote/devices", new JObject {
                ["platform"] = "windows", ["authorizationProtocol"] = RemoteAuthorizationProtocol.Web, ["name"] = DeviceName, ["installationId"] = installationId,
                ["version"] = version.Major + "." + version.Minor + "." + version.Build
            }, CancellationToken.None);
            deviceId = registered["device"].Value<string>("id"); deviceKey = registered["device"].Value<string>("deviceKey");
            if (registered["device"].Value<string>("authorizationProtocol") != RemoteAuthorizationProtocol.Web)
            { await StopCoreAsync(); throw new InvalidOperationException(UiText.T("服务器不支持 web-v2；未启用远程执行。")); }
            const string folderToken = "CXRAI_Remote_Default";
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(folderToken, picked);
            using (var identity = new HttpRequestMessage())
            {
                ClientIdentity.AddHeaders(identity);
                snapshot = new RemoteDeviceSnapshot {
                    Generation = Guid.NewGuid().ToString("N"), InstallationId = installationId, AuthorizationProtocol = RemoteAuthorizationProtocol.Web,
                    Origin = origin, Account = expectedAccount, Token = token, DeviceId = deviceId,
                    DeviceKey = deviceKey, DeviceName = DeviceName, FolderToken = folderToken,
                    ClientKey = identity.Headers.GetValues("X-RAI-Client-Key").First(),
                    UserAgent = string.Join(" ", identity.Headers.GetValues("User-Agent"))
                };
            }
            await ComputeRootIdAsync(snapshot, picked, CancellationToken.None); // Require a stable local filesystem identity before persisting opt-in.
            await Store.SaveAsync(snapshot);
            if (consentEpoch != Volatile.Read(ref identityEpoch) || !snapshot.Matches(ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken())) { await StopCoreAsync(); return; }
            Store.AllowAfterConsent();
            StartPolling();
        }
        private string GetInstallationId()
        {
            string file = Path.Combine(Store.DirectoryPath, "remote-installation-id");
            if (File.Exists(file))
            {
                string value = File.ReadAllText(file);
                if (RemoteDeviceSnapshot.Id(value, 32, 128)) return value;
            }
            string id = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Store.DirectoryPath); File.WriteAllText(file, id); return id;
        }
        public async Task RestoreAsync()
        {
            if (!CommandBridgeService.IsSupported) return;
            bool refreshed = false;
            try { refreshed = await RefreshCredentialsInBackgroundAsync(); }
            catch { health = "yellow"; Status = UiText.T("后台续期暂不可用；等待验证原设备身份"); }
            await lifecycle.WaitAsync();
            try
            {
                if (loop != null && !loop.IsCompleted) return;
                dispatcher = Window.Current.Dispatcher;
                var saved = await Store.ReadAsync();
                if (saved == null) return;
                if (!ServerConfig.IsLoggedIn() || !saved.Matches(ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken()))
                { await StopCoreAsync(); return; }
                snapshot = saved; origin = saved.Origin; token = saved.Token; deviceId = saved.DeviceId; deviceKey = saved.DeviceKey; DeviceName = saved.DeviceName;
                folder = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(saved.FolderToken);
                await CommandBridgeService.Instance.EnsureBridgeStartedAsync(CancellationToken.None);
                if (!AccountCurrent()) { await StopCoreAsync(); return; }
                if (!RemoteCredentialPolicy.CanPoll(saved.Token, DateTimeOffset.UtcNow))
                {
                    IsEnabled = true; resumeAfterRenewal = true; health = "yellow";
                    Status = refreshed ? UiText.T("续期凭据尚未有效；等待 helper 后台续期") : UiText.T("后台续期未完成；保留原设备许可，等待 helper 重试");
                    return;
                }
                StartPolling(); // Registration here would revoke the approval that woke us.
            }
            catch { await StopCoreAsync(); Status = UiText.T("恢复失败；设备已停用，请检查登录、网络和目录权限后重新启用"); }
            finally { lifecycle.Release(); }
        }
        // Serialize the disk handoff with poll/restore/disable. No new registration or root grant.
        internal async Task<bool> UpdateRefreshedTokenAsync(string expectedOrigin, string expectedAccount, string expectedToken, string refreshedToken)
        {
            await lifecycle.WaitAsync();
            bool restart = false;
            try
            {
                if (!RemoteCredentialPolicy.ContextMatches(expectedOrigin, expectedAccount, expectedToken, ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken()) ||
                    !RemoteCredentialPolicy.SameSession(expectedToken, refreshedToken)) return false;
                // Expiry pauses keep loop; explicit suspension clears it. A windowless
                // renewal therefore resumes only polling that was previously active.
                restart = IsEnabled && (loop != null || resumeAfterRenewal);
                if (restart) await PauseCoreAsync();
                using (await Store.LockCredentialsAsync())
                {
                    var saved = await Store.ReadAsync();
                    if (saved != null && !saved.Matches(expectedOrigin, expectedAccount, expectedToken))
                    { await StopCoreAsync(); saved = null; }
                    var handoff = await RemoteCredentialHandoff.CommitAsync(saved, refreshedToken,
                        () => RemoteCredentialPolicy.ContextMatches(expectedOrigin, expectedAccount, expectedToken, ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken()),
                        generation => Store.IsBlocked(generation), next => Store.SaveAsync(next), generation => Store.Block(generation),
                        () => ServerConfig.UpdateRefreshedToken(expectedOrigin, expectedAccount, expectedToken, refreshedToken));
                    if (!handoff.Succeeded) return false;
                    if (snapshot != null && handoff.Snapshot != null) { snapshot = handoff.Snapshot; token = snapshot.Token; }
                }
                if (restart && AccountCurrent()) StartPolling();
                return true;
            }
            catch
            {
                // An incomplete protected handoff must never leave a green device or revive an opt-out.
                await StopCoreAsync(); throw;
            }
            finally { lifecycle.Release(); }
        }

        // Safe for an in-process AppService activation: no Window, directory picker, poll or tools.
        public async Task<bool> RefreshCredentialsInBackgroundAsync()
        {
            var saved = await Store.ReadAsync();
            if (saved == null || !ServerConfig.IsLoggedIn() || !saved.Matches(ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken())) return false;
            if (!RemoteCredentialPolicy.NeedsRefresh(saved.Token, DateTimeOffset.UtcNow)) return true;
            var result = await AuthService.Instance.TryRefreshAuthenticationWithDiagnosticAsync();
            if (result.CredentialInvalid)
                await RemoteRefreshFailureGuard.StopIfCurrentAsync(saved, lifecycle, () => Store.ReadAsync(),
                    () => ServerConfig.IsLoggedIn() && saved.Matches(ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken()),
                    () => StopCoreAsync());
            return result.Success;
        }

        private void StartPolling()
        {
            resumeAfterRenewal = false;
            lifetime?.Dispose(); lifetime = new CancellationTokenSource();
            IsEnabled = true; health = "yellow"; Status = UiText.T("正在验证在线连接；尚未授权任何新操作");
            loop = PollAsync(lifetime.Token);
        }
        public async Task PauseAsync()
        {
            await lifecycle.WaitAsync();
            try
            {
                await PauseCoreAsync();
            }
            finally { lifecycle.Release(); }
        }
        private async Task PauseCoreAsync()
        {
            resumeAfterRenewal = false;
            Cancel(lifetime); Cancel(activeTask); Cancel(activeApproval);
            if (loop != null) try { await loop; } catch { }
            if (work != null) try { await work; } catch { }
            loop = work = null;
            if (IsEnabled) { health = "yellow"; Status = WebConsent ? UiText.T("helper 保活中；Web 授权请求会唤醒 CX 执行") : UiText.T("helper 保活中；请求会唤醒此电脑确认"); }
        }
        public async Task DisableAsync()
        {
            Interlocked.Increment(ref identityEpoch);
            IsEnabled = false; health = "red";
            Cancel(lifetime); Cancel(activeTask); Cancel(activeApproval);
            try { Store.Block(); } catch { try { Store.Delete(); } catch { } }
            await lifecycle.WaitAsync();
            try { await StopCoreAsync(); }
            finally { lifecycle.Release(); }
        }
        private async Task StopCoreAsync()
        {
            resumeAfterRenewal = false;
            IsEnabled = false; health = "red"; Cancel(lifetime); Cancel(activeTask); Cancel(activeApproval);
            try { Store.Block(); } catch { }
            var old = snapshot;
            if (old == null) try { old = await Store.ReadAsync(true); } catch { }
            if (loop != null) try { await loop; } catch { }
            if (work != null) try { await work; } catch { }
            loop = work = null; bindings.Clear(); executionGate.Clear(); lastAuthorizationMode = lastTaskNotice = null;
            if (old != null)
            {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                using (var request = RemoteHeartbeatAgent.CreateRequest(old, HttpMethod.Delete, ""))
                { try { using (var response = await http.SendAsync(request, deadline.Token)) { } } catch { } }
            }
            else if (!string.IsNullOrEmpty(deviceId))
            {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                { try { await RequestAsync(HttpMethod.Delete, "/api/cx-remote/devices/" + deviceId, null, deadline.Token); } catch { } }
            }
            try { Store.Delete(); } catch { }
            lifetime?.Dispose(); lifetime = null; snapshot = null;
            deviceId = deviceKey = token = origin = null; folder = null;
            Status = UiText.T("已关闭；需要本机重新启用。网络不可达时服务器最迟 45 秒租约到期");
        }
        private bool AccountCurrent() => snapshot != null && !Store.IsBlocked(snapshot.Generation) && ServerConfig.IsLoggedIn() && snapshot.Matches(ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken());
        private async Task<JObject> RequestAsync(HttpMethod method, string path, JObject data, CancellationToken ct)
        {
            using (var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var req = new HttpRequestMessage(method, origin + path))
            {
                requestDeadline.CancelAfter(TimeSpan.FromSeconds(20)); ct = requestDeadline.Token;
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                ClientIdentity.AddHeaders(req);
                if (!string.IsNullOrEmpty(deviceKey)) req.Headers.TryAddWithoutValidation("X-CX-Device-Key", deviceKey);
                if (data != null) req.Content = new StringContent(data.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    if (!response.IsSuccessStatusCode) throw new RemoteHttpException((int)response.StatusCode);
                    if (response.Content.Headers.ContentLength > 200000) throw new InvalidOperationException(UiText.T("远程数据超限。"));
                    using (var stream = await response.Content.ReadAsStreamAsync())
                    using (var memory = new MemoryStream())
                    {
                        var buffer = new byte[8192]; int count;
                        while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                        {
                            if (memory.Length + count > 200000) throw new InvalidOperationException(UiText.T("远程数据超限。"));
                            memory.Write(buffer, 0, count);
                        }
                        return JObject.Parse(Encoding.UTF8.GetString(memory.ToArray()));
                    }
                }
            }
        }

        private async Task PollAsync(CancellationToken ct)
        {
            int transportFailures = 0;
            bool renewalPending = false;
            try
            {
                while (!ct.IsCancellationRequested && AccountCurrent())
                {
                    if (!RemoteCredentialPolicy.CanPoll(token, DateTimeOffset.UtcNow))
                    {
                        renewalPending = true; health = "yellow";
                        Status = UiText.T("凭据已到期；暂停操作，等待 helper 后台续期原设备身份");
                        Cancel(activeTask); Cancel(activeApproval);
                        break;
                    }
                    JObject data;
                    try
                    {
                        data = await RequestAsync(HttpMethod.Get, "/api/cx-remote/devices/" + deviceId + "/poll?busy=" + ((work != null && !work.IsCompleted) ? "1" : "0"), null, ct);
                        transportFailures = 0;
                    }
                    catch (Exception ex) when (RemoteFailurePolicy.RetrySameIdentity(ex, ct.IsCancellationRequested))
                    {
                        health = "red"; Status = UiText.T("网络/服务暂不可用；暂停操作，重试原设备身份（不会自动注册）"); Cancel(activeTask); Cancel(activeApproval);
                        await Task.Delay(Math.Min(10000, 2000 * ++transportFailures), ct);
                        continue;
                    }
                    if (ct.IsCancellationRequested || !AccountCurrent()) break;
                    if (data["success"]?.Type != JTokenType.Boolean || !data.Value<bool>("success"))
                        throw new RemoteAuthorizationException("cx_remote_poll_rejected");
                    lastSuccess = DateTimeOffset.UtcNow;
                    if (activeTask != null && ((activeSession != null && !(data["activeSessionIds"] as JArray ?? new JArray()).Values<string>().Contains(activeSession)) ||
                        (activeJob != null && !(data["activeJobIds"] as JArray ?? new JArray()).Values<string>().Contains(activeJob)))) Cancel(activeTask);
                    var approvals = data["approvals"] as JArray;
                    var tasks = data["tasks"] as JArray;
                    if (pendingApproval != null && !(approvals ?? new JArray()).OfType<JObject>().Any(a => a.Value<string>("id") == pendingApproval) &&
                        !(data["activeSessionIds"] as JArray ?? new JArray()).Values<string>().Contains(pendingApproval)) Cancel(activeApproval);
                    bool busy = work != null && !work.IsCompleted;
                    health = busy || (approvals != null && approvals.Count > 0) || (tasks != null && tasks.Count > 0) ? "yellow" : "green";
                    if (!busy)
                    {
                        Status = WebConsent ? UiText.T("在线 · 远程执行由 Web 授权；PC 可随时关闭") : UiText.T("在线；连接与每次操作都需要本机确认");
                        if (approvals != null && approvals.Count > 0) work = ApproveAsync((JObject)approvals[0], ct);
                        else if (tasks != null && tasks.Count > 0) work = ExecuteAsync((JObject)tasks[0], ct);
                    }
                    await Task.Delay(2000, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch { health = "red"; Status = UiText.T("设备/认证已失效；请在本机重新启用，不会自动注册"); }
            finally
            {
                if (!ct.IsCancellationRequested && !renewalPending)
                {
                    IsEnabled = false; health = "red"; Cancel(activeTask);
                    try { Store.Block(); } catch { }
                    _ = DisableAsync(); // StopCoreAsync joins this poll; never await it here.
                }
            }
        }
        private bool WorkCurrent(RemoteDeviceSnapshot expected, CancellationToken ct)
        {
            return !ct.IsCancellationRequested && IsEnabled && AccountCurrent() && RemoteCredentialPolicy.CanPoll(snapshot.Token, DateTimeOffset.UtcNow) &&
                RemoteCredentialPolicy.SameDevice(expected, snapshot) &&
                expected.Token == snapshot.Token && expected.CredentialRevision == snapshot.CredentialRevision;
        }
        private async Task<StorageFolder> ResolveLocalFolderAsync(string conversationId)
        {
            if (string.IsNullOrWhiteSpace(conversationId)) throw new RemoteAuthorizationException("cx_remote_conversation_missing");
            var conversationFolder = await LocalComputerService.Instance.TryGetWorkingDirectoryAsync(conversationId, true);
            bool hasBinding = LocalComputerService.Instance.HasWorkingDirectoryBinding(conversationId);
            return RemoteRootPolicy.SelectLocal(hasBinding, conversationFolder, folder);
        }
        private async Task<string> ComputeRootIdAsync(RemoteDeviceSnapshot expected, StorageFolder localFolder, CancellationToken ct)
        {
            try
            {
                var identity = await CommandBridgeService.Instance.GetRemoteDirectoryIdentityAsync(localFolder, ct);
                ct.ThrowIfCancellationRequested();
                return RemoteRootPolicy.CreateId(expected, localFolder.Path, identity);
            }
            catch (OperationCanceledException) { throw; }
            catch { throw new RemoteAuthorizationException("cx_remote_local_root_unavailable"); }
        }
        private static RemoteTaskAuthorization ReadAuthorization(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            var proof = value as JObject;
            if (proof == null || new[] { "protocol", "source", "mode", "rootId", "decisionId" }.Any(k => proof[k]?.Type != JTokenType.String))
                throw new RemoteAuthorizationException("cx_remote_authorization_invalid");
            return new RemoteTaskAuthorization { Protocol = (string)proof["protocol"], Source = (string)proof["source"], Mode = (string)proof["mode"],
                RootId = (string)proof["rootId"], DecisionId = (string)proof["decisionId"] };
        }
        private async Task ApproveAsync(JObject session, CancellationToken ct)
        {
            var expected = snapshot;
            try
            {
                using (var approval = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    activeApproval = approval; pendingApproval = session.Value<string>("id");
                    var left = (session.Value<long?>("approvalExpiresAt") ?? session.Value<long>("expiresAt")) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (left <= 0 || !RemoteDeviceSnapshot.Id(pendingApproval, 1, 128)) return;
                    approval.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(left, 180000)));
                    if (!RemoteAuthorizationProtocol.Matches(expected, session.Value<string>("authorizationProtocol")))
                        throw new RemoteAuthorizationException("cx_remote_authorization_protocol_mismatch");
                    bool web = expected.EffectiveAuthorizationProtocol == RemoteAuthorizationProtocol.Web;
                    string conversationId = session.Value<string>("conversationId");
                    var approvedFolder = bindings.Resolve(pendingApproval, conversationId);
                    if (approvedFolder == null && bindings.Contains(pendingApproval)) throw new RemoteAuthorizationException("cx_remote_conversation_changed");
                    approvedFolder = approvedFolder ?? await ResolveLocalFolderAsync(conversationId);
                    var directoryIdentity = web ? await CommandBridgeService.Instance.GetRemoteDirectoryIdentityAsync(approvedFolder, approval.Token) : null;
                    string rootId = web ? RemoteRootPolicy.CreateId(expected, approvedFolder.Path, directoryIdentity) : null;
                    if (web && bindings.Contains(pendingApproval) && bindings.RootId(pendingApproval, conversationId) != rootId)
                        throw new RemoteAuthorizationException("cx_remote_root_changed");
                    bool yes;
                    health = "yellow";
                    if (web) { yes = true; Status = UiText.T("已解析本机固定目录；等待 Web 逐次或持续授权"); }
                    else
                    {
                        Status = UiText.T("等待本机核对连接安全码和工作目录");
                        yes = await ConfirmAsync(UiText.T("Web 请求连接此电脑"), UiText.T("设备：") + DeviceName + UiText.T("\n账号：") + expected.Account + UiText.T("\n服务器：") + expected.Origin +
                            UiText.T("\n请与手机/网页核对安全码：") + session.Value<string>("code") + UiText.T("\n来源：") + session.Value<string>("requester") + UiText.T("\n云对话：") + conversationId +
                            UiText.T("\n固定本机目录：") + approvedFolder.Path + UiText.T("\n此连接固定使用上述目录，网页不能切换；每次操作仍须本机单独确认。"), approval.Token);
                    }
                    if (!WorkCurrent(expected, approval.Token)) return;
                    var body = new JObject { ["sessionId"] = pendingApproval, ["approved"] = yes };
                    if (web) { body["authorizationProtocol"] = RemoteAuthorizationProtocol.Web; body["rootId"] = rootId; body["rootLabel"] = directoryIdentity.DisplayPath; }
                    string sessionId = pendingApproval;
                    // Keep this ID observable by the concurrent poll until the reply finishes.
                    var reply = await RequestAsync(HttpMethod.Post, "/api/cx-remote/devices/" + deviceId + "/approve", body, approval.Token);
                    if (reply["success"]?.Type != JTokenType.Boolean || !reply.Value<bool>("success")) throw new RemoteAuthorizationException("cx_remote_approval_unavailable");
                    if (yes && WorkCurrent(expected, approval.Token)) bindings.Approve(sessionId, conversationId, approvedFolder, rootId);
                }
            }
            catch { Status = UiText.T("连接请求已过期、协议/目录不可用或授权被撤销；未授权。旧目录请在本机重新选择。"); }
            finally { pendingApproval = null; activeApproval = null; }
        }
        private async Task ExecuteAsync(JObject task, CancellationToken ct)
        {
            activeTask = CancellationTokenSource.CreateLinkedTokenSource(ct); activeSession = task.Value<string>("sessionId"); activeJob = task.Value<string>("id");
            var localCt = activeTask.Token;
            var expected = snapshot;
            try
            {
                var left = task.Value<long>("expiresAt") - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (left <= 0 || !RemoteDeviceSnapshot.Id(activeJob, 1, 128)) return;
                activeTask.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(left, 300000)));
                string name = task.Value<string>("tool"), jobId = activeJob, conversationId = task.Value<string>("conversationId");
                var args = task["parameters"] as JObject ?? new JObject();
                JObject result;
                try
                {
                    if (!RemoteTaskPolicy.IsSupported(name)) throw new RemoteAuthorizationException("cx_remote_tool_not_supported");
                    var proof = ReadAuthorization(task["authorization"]);
                    bool web = RemoteExecutionGate.Validate(expected, proof, proof?.RootId);
                    if (task["authorizationProtocol"] != null && !RemoteAuthorizationProtocol.Matches(expected, task.Value<string>("authorizationProtocol")))
                        throw new RemoteAuthorizationException("cx_remote_authorization_protocol_mismatch");
                    var approvedFolder = await RemoteRootPolicy.ResolveTaskAsync(bindings, activeSession, conversationId, web, proof?.RootId,
                        () => ResolveLocalFolderAsync(conversationId), root => ComputeRootIdAsync(expected, root, localCt), () => WorkCurrent(expected, localCt), localCt);
                    string actualRoot = web ? await ComputeRootIdAsync(expected, approvedFolder, localCt) : null;
                    var output = await executionGate.RunAsync(expected, jobId, proof, actualRoot, () => WorkCurrent(expected, localCt),
                        async () => {
                            health = "yellow"; Status = UiText.T("等待本机确认本次操作");
                            return await ConfirmAsync(UiText.T("手机/Web 请求操作电脑"), UiText.T("设备：") + DeviceName + UiText.T("\n连接安全码：") + task.Value<string>("confirmationCode") +
                                UiText.T("\n云对话：") + conversationId + UiText.T("\n工具：") + name + UiText.T("\n固定工作目录：") + approvedFolder.Path +
                                UiText.T("\n以下为完整操作参数；脚本可操作系统，请仔细检查：\n") + args.ToString(Formatting.Indented), localCt);
                        },
                        async () => await ComputeRootIdAsync(expected, approvedFolder, localCt) == actualRoot,
                        async start => {
                            var reply = await RequestAsync(HttpMethod.Post, "/api/cx-remote/devices/" + deviceId + "/tasks/" + jobId + "/start",
                                start == null ? new JObject() : JObject.Parse(RemoteJson.Encode(start)), localCt);
                            return new RemoteStartReply { Success = reply["success"]?.Type == JTokenType.Boolean && reply.Value<bool>("success"), Authorization = ReadAuthorization(reply["authorization"]) };
                        },
                        async () => {
                            if (!WorkCurrent(expected, localCt)) throw new OperationCanceledException(localCt);
                            if (web) lastAuthorizationMode = proof.Mode;
                            health = "yellow"; Status = web ? UiText.T("远程执行中 · 由 Web ") + (proof.Mode == "persistent" ? UiText.T("持续授权") : UiText.T("逐次授权")) + UiText.T("；PC 可随时关闭") : UiText.T("远程执行中 · 本机已确认");
                            return await OfficialTools.ExecuteAsync(name, args, approvedFolder, localCt);
                        }, localCt);
                    try { result = JObject.Parse(output); } catch { result = new JObject { ["success"] = false, ["error"] = "invalid_remote_tool_result" }; }
                    if (Encoding.UTF8.GetByteCount(result.ToString(Formatting.None)) > 120000)
                        result = new JObject { ["success"] = false, ["error"] = "cx_remote_result_too_large", ["message"] = UiText.T("结果超限；请缩小查询范围，文件未被删除。") };
                }
                catch (RemoteAuthorizationException ex) { result = new JObject { ["success"] = false, ["error"] = ex.Message }; }
                if (!WorkCurrent(expected, localCt)) return;
                try
                {
                    var receipt = await RequestAsync(HttpMethod.Post, "/api/cx-remote/devices/" + deviceId + "/tasks/" + jobId + "/result", new JObject { ["result"] = result }, localCt);
                    if (receipt["success"]?.Type != JTokenType.Boolean || !receipt.Value<bool>("success")) throw new InvalidOperationException("Result receipt missing");
                    Status = WebConsent ? UiText.T("本次请求已处理；后续操作仍须有效 Web 授权") : UiText.T("本次请求已处理；下次操作仍需本机单独确认");
                }
                catch { Status = lastTaskNotice = UiText.T("结果提交未确认（结果未知）；不会自动重新执行此任务"); }
            }
            catch (OperationCanceledException) { Status = UiText.T("操作被撤销或账号已变更；不会自动重试"); }
            catch { Status = lastTaskNotice = UiText.T("任务失效或执行/回执未知；不会自动重新执行此任务"); }
            finally { activeTask?.Dispose(); activeTask = null; activeSession = null; activeJob = null; }
        }

        private Task<bool> ConfirmAsync(string title, string detail, CancellationToken ct, string acceptLabel = "仅允许本次")
        {
            NeedsAttention = true;
            _ = CommandBridgeService.SetAppLifetimeAsync(false);
            var result = new TaskCompletionSource<bool>();
            // Suspension may prevent the queued UI callback from ever running. Cancellation must still release the deferral.
            var cancellation = ct.Register(() => result.TrySetResult(false));
            _ = result.Task.ContinueWith(_ => { cancellation.Dispose(); NeedsAttention = false; }, TaskScheduler.Default);
            var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                ContentDialog dialog = null;
                try
                {
                    if (ct.IsCancellationRequested) { result.TrySetResult(false); return; }
                    var content = new TextBox { Text = detail, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 100, MaxHeight = 420 };
                    dialog = new ContentDialog { Title = title, Content = content, PrimaryButtonText = acceptLabel, SecondaryButtonText = UiText.T("拒绝"), DefaultButton = ContentDialogButton.Secondary };
                    using (ct.Register(() => { var hide = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => dialog?.Hide()); }))
                    { var decision = await dialog.ShowAsync(); result.TrySetResult(!ct.IsCancellationRequested && decision == ContentDialogResult.Primary); }
                }
                catch { result.TrySetResult(false); }
            });
            return result.Task;
        }

    }
}
