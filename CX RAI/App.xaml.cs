using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.UI.Core.Preview;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Core;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;

namespace CX_RAI
{
    sealed partial class App : Application
    {
        private bool _isRestoringSession;
        private bool _startupServicesStarted;
        private bool _isValidatingStartupSession;
        private CoreWindow _subscribedMainWindow;
        [ThreadStatic] private static bool _appearanceResourcesInitialized;
        private bool _handlingMainClose;
        private bool _mainViewResident;
        private bool _returnAfterQuickAsk;

        private bool _isProcessingPendingCrfFile;
        private StorageFile _pendingCrfFile;
        private CoreDispatcher _uiDispatcher;
        public static bool IsWindowVisible { get; private set; } = true;
        public static bool IsClosedToTray { get; private set; }
        internal static CoreDispatcher MainWindowDispatcher => (Current as App)?._uiDispatcher;

        public App()
        {
            UiText.Initialize();
            UiStyleService.Initialize();
            this.InitializeComponent();
            DeveloperRequestDiagnostics.SetEnabled(ServerConfig.GetDeveloperRequestDiagnosticsEnabled());
            DiagnosticLog.Write("app", "started");
            DiagnosticStreamScope.ActivityObserver = (action, trace, context, control, stage) => UserActivityLog.Record("stream", action, trace: trace, context: context, control: control, stage: stage);
            this.UnhandledException += (sender, args) => {
                DiagnosticLog.Write("app", args.Exception.GetType().Name, 0, args.Exception.HResult);
                UserActivityLog.Record("error", "unhandled_exception", error: args.Exception, stage: "application");
            };
            this.Suspending += OnSuspending;
            this.Resuming += OnResuming;
            ChatService.Instance.OnUnauthorized += ChatService_OnUnauthorized;
        }

        protected override void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            var details = args.TaskInstance.TriggerDetails as Windows.ApplicationModel.AppService.AppServiceTriggerDetails;
            if (details != null && details.Name == "CXRAIResidentWorker" &&
                details.CallerPackageFamilyName == Package.Current.Id.FamilyName)
            {
                var workerConnection = details.AppServiceConnection;
                var workerLifetime = args.TaskInstance.GetDeferral();
                int workerCompleted = 0;
                Action finishWorker = () => { if (System.Threading.Interlocked.Exchange(ref workerCompleted, 1) == 0) workerLifetime.Complete(); };
                args.TaskInstance.Canceled += (sender, reason) => finishWorker();
                workerConnection.ServiceClosed += (sender, reason) => finishWorker();
                if (!_startupServicesStarted)
                {
                    _mainViewResident = true;
                    IsClosedToTray = true;
                    IsWindowVisible = false;
                    _ = CommandBridgeService.SetAppResidentAsync(true);
                }
                PetBridgeService.Instance.Start();
                CommandBridgeService.StartAppLifetimeHeartbeat();
                workerConnection.RequestReceived += async (sender, request) =>
                {
                    var requestLifetime = request.GetDeferral();
                    try
                    {
                        object operation;
                        bool ready = request.Request.Message.Count == 1 &&
                            request.Request.Message.TryGetValue("operation", out operation) && (operation as string) == "ping";
                        await request.Request.SendResponseAsync(new Windows.Foundation.Collections.ValueSet { ["ready"] = ready });
                    }
                    catch (Exception ex) { DiagnosticLog.Write("lifetime", "resident-request-failed", 0, ex.HResult); }
                    finally { requestLifetime.Complete(); }
                };
                return;
            }
            if (details == null || details.Name != CXRemote.RemoteRefreshRequestPolicy.ServiceName ||
                details.CallerPackageFamilyName != Package.Current.Id.FamilyName) return;
            var connection = details.AppServiceConnection;
            var lifetime = args.TaskInstance.GetDeferral();
            int completed = 0;
            Action finish = () => { if (System.Threading.Interlocked.Exchange(ref completed, 1) == 0) lifetime.Complete(); };
            args.TaskInstance.Canceled += (sender, reason) => finish();
            connection.ServiceClosed += (sender, reason) => finish();
            connection.RequestReceived += async (sender, request) =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    var message = request.Request.Message;
                    object operation;
                    bool allowed = message.TryGetValue("operation", out operation) &&
                        CXRemote.RemoteRefreshRequestPolicy.Allows(details.CallerPackageFamilyName, Package.Current.Id.FamilyName, operation as string, message.Count);
                    bool refreshed = allowed && await CxRemoteControlService.Instance.RefreshCredentialsInBackgroundAsync();
                    await request.Request.SendResponseAsync(new Windows.Foundation.Collections.ValueSet { ["refreshed"] = refreshed });
                }
                catch { /* Helper sees no new protected revision; never fall back to foreground activation. */ }
                finally { deferral.Complete(); }
            };
            // Do NOT create/activate a Window, start polling, or restore execution grants here.
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (!e.PrelaunchActivated) _returnAfterQuickAsk = e.Arguments == "rai.quick" && (_mainViewResident || _subscribedMainWindow == null);
            Frame rootFrame = EnsureRootFrame();

            if (e.PrelaunchActivated == false)
            {
                MarkMainWindowReopened();
                _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Low, StartBackgroundServices);
                if (string.IsNullOrEmpty(e.Arguments) && FirstLightGuide.TryShowOnLaunch(() => ContinueForegroundLaunch(rootFrame)))
                {
                    Window.Current.Activate();
                    return;
                }
                FirstLightGuide.Interrupt();
                if (e.Arguments == "rai.quick" && QuickEntryEnabled("jump")) { _ = OpenJumpQuickAsync(rootFrame); return; }
                ContinueForegroundLaunch(rootFrame);
                Window.Current.Activate();
            }
        }

        private async Task OpenJumpQuickAsync(Frame frame)
        {
            await ShareTargetService.Instance.StageAsync(new List<StorageFile>(), null);
            ContinueForegroundLaunch(frame); Window.Current.Activate();
        }

        internal static bool QuickEntryEnabled(string entry) => Shared.QuickAskEntries.Enabled(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, entry);

        private void ContinueForegroundLaunch(Frame rootFrame)
        {
            if (rootFrame.Content == null)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                {
                    rootFrame.Navigate(typeof(StartupPage));
                    _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RestoreSession(rootFrame));
                }
            }
            else if (rootFrame.Content is MainPage mainPage)
            {
                _ = mainPage.OpenPendingSharedFileAsync();
                _ = ProcessPendingCrfFileAsync();
            }
            else if (rootFrame.Content is StartupPage)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                    RestoreSession(rootFrame);
            }
        }

        private void StartBackgroundServices()
        {
            if (_startupServicesStarted) return;
            _startupServicesStarted = true;
            // 桌面端：拉起常驻后台辅助进程（托盘图标 + 管理员命令执行），
            // 已在运行（心跳新鲜）时不会重复弹出 UAC；同时启动划词请求轮询
            if (CommandBridgeService.IsSupported)
            {
                // Publish the resolved language before the helper starts reading its bridge.
                // This avoids a first-launch race where the tray stays in the OS fallback language.
                _ = StartHelperBridgeAsync();
                PetBridgeService.Instance.Start();
                // 后台保活：划词/宠物/托盘退出联动依赖应用在后台持续处理桥接文件，
                // Win11 挂起后台应用更激进，申请 ExtendedExecution 保持存活
                KeepAliveService.Start();
                CommandBridgeService.StartAppLifetimeHeartbeat();
                _ = CxRemoteControlService.Instance.RestoreAsync();
            }

            // 多线路自动择优：应用启动即开始拉取线路与周期测速
            EndpointSwitchService.Instance.Start();
            AutomaticUpdateService.Instance.Start();
            if (CommandBridgeService.IsSupported) _ = QuickAskDialog.RegisterJumpAsync();

            // 设置工具注册表：启动时后台拉取（失败静默用本地缓存）
            _ = SettingsToolService.RefreshRegistryAsync();

            if (CommandBridgeService.IsSupported)
                _ = NotifyPetHelloAfterBridgeStartAsync();
        }

        private async Task StartHelperBridgeAsync()
        {
            await UiText.PublishHelperLanguageAsync();
            await DesktopRuntimePublisher.PublishAsync();
            await CommandBridgeService.Instance.EnsureBridgeStartedAsync(System.Threading.CancellationToken.None);
        }

        protected override async void OnFileActivated(FileActivatedEventArgs e)
        {
            _returnAfterQuickAsk = (e.Verb == "rai.ask" || e.Verb == "rai.ask.here") && (_returnAfterQuickAsk || _mainViewResident || _subscribedMainWindow == null);
            FirstLightGuide.Interrupt();
            Frame rootFrame = EnsureRootFrame();
            MarkMainWindowReopened();
            if (e.Verb == "rai.ask" || e.Verb == "rai.ask.here")
            {
                Window.Current.Activate();
                try
                {
                    var folders = e.Files.OfType<StorageFolder>().ToList();
                    if (folders.Count > 0 && e.Files.Count != 1) throw new InvalidOperationException("请选择单个目录或一组文件。");
                    if (!QuickEntryEnabled("explorer")) throw new InvalidOperationException(UiText.T("资源管理器快问已关闭。"));
                    if (folders.Count == 1) await ShareTargetService.Instance.StageFolderAsync(folders[0], e.Verb == "rai.ask.here");
                    else await ShareTargetService.Instance.StageAsync(e.Files.OfType<StorageFile>().ToList(), null);
                    ContinueForegroundLaunch(rootFrame);
                }
                catch (Exception error) { await new Windows.UI.Popups.MessageDialog(error.Message, "CX RAI").ShowAsync(); }
                return;
            }
            StorageFile file = null;
            foreach (var item in e.Files)
            {
                var candidate = item as StorageFile;
                if (candidate != null && string.Equals(candidate.FileType, ".crf", StringComparison.OrdinalIgnoreCase))
                {
                    file = candidate;
                    break;
                }
            }

            _pendingCrfFile = ServerConfig.GetCrfAutoImportEnabled() ? file : null;

            if (rootFrame.Content == null)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                {
                    rootFrame.Navigate(typeof(StartupPage));
                    _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RestoreSession(rootFrame));
                }
            }
            else if (rootFrame.Content is MainPage mainPage)
            {
                _ = ProcessPendingCrfFileAsync();
            }
            else if (rootFrame.Content is StartupPage)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                    RestoreSession(rootFrame);
            }

            Window.Current.Activate();
        }

        public async System.Threading.Tasks.Task ProcessPendingCrfFileAsync()
        {
            if (_isProcessingPendingCrfFile)
                return;

            if (!ServerConfig.GetCrfAutoImportEnabled())
            {
                _pendingCrfFile = null;
                return;
            }

            Frame rootFrame = Window.Current.Content as Frame;
            if (!(rootFrame?.Content is MainPage mainPage) || _pendingCrfFile == null)
                return;

            _isProcessingPendingCrfFile = true;
            StorageFile file = _pendingCrfFile;
            _pendingCrfFile = null;
            try
            {
                await mainPage.ImportCrfFileAsync(file);
            }
            finally
            {
                _isProcessingPendingCrfFile = false;
                if (_pendingCrfFile != null)
                    _ = ProcessPendingCrfFileAsync();
            }
        }

        protected override async void OnShareTargetActivated(ShareTargetActivatedEventArgs e)
        {
            ShareOperation shareOperation = e.ShareOperation;
            if (!QuickEntryEnabled("share")) { shareOperation.ReportError(UiText.T("已在 CX RAI 设置中关闭系统分享。")); return; }

            try
            {
                var data = shareOperation.Data;
                var files = new List<StorageFile>();
                if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                {
                    foreach (var item in await data.GetStorageItemsAsync())
                        files.Add(item as StorageFile ?? throw new InvalidOperationException(item.Name + ": 请选择文件。"));
                }
                string text = data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text) ? await data.GetTextAsync() : null;
                if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
                {
                    var link = await data.GetWebLinkAsync();
                    if (link != null) text = (text == null ? "" : text + "\n") + "URL: " + link.AbsoluteUri;
                }
                await ShareTargetService.Instance.StageAsync(files, text);
                shareOperation.ReportDataRetrieved();
                if (await Launcher.LaunchUriAsync(new Uri("cxrai://share"))) shareOperation.ReportCompleted();
                else shareOperation.ReportError(UiText.T("无法打开 CX RAI，请重试。"));
            }
            catch (Exception error)
            {
                shareOperation.ReportError(UiText.T("处理分享的文件时发生错误，请重试。") + " " + error.Message);
            }
        }

        protected override async void OnActivated(IActivatedEventArgs e)
        {
            if (e.Kind != ActivationKind.Protocol)
            {
                base.OnActivated(e);
                return;
            }

            string host = (e as ProtocolActivatedEventArgs)?.Uri?.Host;
            _returnAfterQuickAsk = (host == "quick-ask" || host == "share") && (_returnAfterQuickAsk || _mainViewResident || _subscribedMainWindow == null);
            FirstLightGuide.Interrupt();
            Frame rootFrame = EnsureRootFrame();
            MarkMainWindowReopened();
            _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Low, StartBackgroundServices);
            var protocolArgs = e as ProtocolActivatedEventArgs;
            if (protocolArgs?.Uri?.Host == "quick-ask")
            {
                try { await ShareTargetService.Instance.StageAsync(new List<StorageFile>(), null); }
                catch { return; }
                ContinueForegroundLaunch(rootFrame);
                Window.Current.Activate();
                return;
            }
            if (string.Equals(protocolArgs?.Uri?.Host, "open-conversation", StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(protocolArgs?.Uri?.Host, "conversation", StringComparison.OrdinalIgnoreCase) && protocolArgs.Uri.Query.Contains("conversationId=")))
            {
                var waitingPage = rootFrame.Content == null ? new StartupPage() : null;
                if (waitingPage != null) rootFrame.Content = waitingPage;
                Window.Current.Activate();
                _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    await NativeConversationService.OpenAsync(protocolArgs.Uri);
                    if (waitingPage != null && rootFrame.Content == waitingPage) ContinueForegroundLaunch(rootFrame);
                });
                return;
            }
            if (string.Equals(protocolArgs?.Uri?.Host, "conversation", StringComparison.OrdinalIgnoreCase))
            {
                if (rootFrame.Content == null) rootFrame.Navigate(typeof(LoginPage));
                Window.Current.Activate();
                _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => await SharedConversationService.OpenAsync(protocolArgs.Uri));
                return;
            }
            bool opensPendingShare = protocolArgs != null &&
                string.Equals(protocolArgs.Uri?.Host, "share", StringComparison.OrdinalIgnoreCase);
            if (rootFrame.Content == null)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                {
                    rootFrame.Navigate(typeof(StartupPage));
                    _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RestoreSession(rootFrame));
                }
            }
            else if (opensPendingShare && rootFrame.Content is MainPage mainPage)
            {
                _ = mainPage.OpenPendingSharedFileAsync();
            }
            else if (rootFrame.Content is StartupPage)
            {
                if (HasCachedStartupSession())
                    ShowCachedMainPage(rootFrame);
                else
                    RestoreSession(rootFrame);
            }
            Window.Current.Activate();
        }

        private Frame EnsureRootFrame()
        {
            EnsureAppearanceResources();
            AccentColorService.EnsureInitialized();
            _ = AttachmentCacheService.CleanExpiredAsync();
            _uiDispatcher = Window.Current.Dispatcher;
            if (_subscribedMainWindow != Window.Current.CoreWindow)
            {
                Window.Current.CoreWindow.Activated += CoreWindow_Activated;
                Window.Current.CoreWindow.VisibilityChanged += CoreWindow_VisibilityChanged;
                IsWindowVisible = Window.Current.CoreWindow.Visible;
                if (CommandBridgeService.IsSupported)
                {
                    Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().Consolidated += MainView_Consolidated;
                    if (ApiInformation.IsTypePresent("Windows.UI.Core.Preview.SystemNavigationManagerPreview"))
                    {
                        try { SystemNavigationManagerPreview.GetForCurrentView().CloseRequested += MainView_CloseRequested; }
                        catch (Exception ex) { DiagnosticLog.Write("lifetime", "close-hook-unavailable", 0, ex.HResult); }
                    }
                }
                _subscribedMainWindow = Window.Current.CoreWindow;
            }

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
                UserActivityUi.Attach(rootFrame);
            }

            // 显示模式（跟随系统/浅色/深色）：在页面加载前覆盖根 Frame 主题，保证首帧正确。
            AppThemeService.Apply(rootFrame);

            // 页面切换原生转场：UWP 的 Frame 默认不播放 NavigationThemeTransition，
            // 不显式挂上则页面之间是硬切（启动页 → 主页面 → 登录页 全程无过渡）。
            if (rootFrame.ContentTransitions == null)
            {
                rootFrame.ContentTransitions = new TransitionCollection
                {
                    new NavigationThemeTransition()
                };
            }

            Windows11VisualStyleService.InitializeWindow(rootFrame);
            BackgroundPersonalizationService.Initialize(rootFrame);
            return rootFrame;
        }

        internal static void EnsureAppearanceResources()
        {
            if (_appearanceResourcesInitialized) return;
            // UWP initializes Application.Resources after construction, separately for each UI thread.
            Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(UiStyleService.IsMdl2 ? "ms-appx:///Themes/Mdl2.xaml" : "ms-appx:///Themes/Current.xaml")
            });
            _appearanceResourcesInitialized = true;
        }

        /// <summary>应用正式启动后：等辅助进程心跳就绪，再下发宠物配置并让宠物亮相（失败静默）。</summary>
        private static async System.Threading.Tasks.Task NotifyPetHelloAfterBridgeStartAsync()
        {
            try
            {
                await CommandBridgeService.Instance.EnsureBridgeStartedAsync(System.Threading.CancellationToken.None);
                await PetBridgeService.Instance.PushConfigAsync();
                await CommandBridgeService.Instance.NotifyPetStateAsync("hello");
                // 宠物亮相后，联网让 AI 说一句问候语（服务端节流/失败时静默）
                await System.Threading.Tasks.Task.Delay(1200);
                PetChatterService.Instance.TriggerGreeting();
            }
            catch
            {
            }
        }

        private static bool HasCachedStartupSession()
        {
            try
            {
                // The cached shell is safe to render immediately. Network validation runs after
                // the first frame and can still redirect to LoginPage when credentials are rejected.
                return ServerConfig.GetAutoLoginEnabled() &&
                    (ServerConfig.IsLoggedIn() ||
                     (ServerConfig.UsesMobilePersistentAuthentication() && ServerConfig.HasSavedCredentials()));
            }
            catch
            {
                return false;
            }
        }

        private void ShowCachedMainPage(Frame rootFrame)
        {
            NavigateFromStartup(rootFrame, typeof(MainPage));

            // Defer the first network/cache work until the main page has had a chance to render.
            _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (rootFrame.Content is MainPage mainPage)
                {
                    _ = mainPage.OpenStartupDestinationAsync();
                    _ = ProcessPendingCrfFileAsync();
                }
                _ = ValidateCachedStartupSessionAsync(rootFrame);
            });
        }

        private async void RestoreSession(Frame rootFrame)
        {
            if (_isRestoringSession)
                return;

            _isRestoringSession = true;
            bool authenticated = false;

            try
            {
                // A persisted access token is enough to render the cached shell immediately.
                // Token/capability validation continues in the background so a slow network
                // cannot hold the first screen on the splash page.
                if (HasCachedStartupSession())
                {
                    ShowCachedMainPage(rootFrame);
                    return;
                }

                var capabilities = await ClientIdentity.VerifyCapabilitiesAsync();
                if (!capabilities.success)
                {
                    NavigateFromStartup(rootFrame, typeof(LoginPage), capabilities.message);
                    return;
                }

                if (HasCachedStartupSession())
                    authenticated = await AuthService.Instance.VerifyTokenAsync();

                AutoLoginResult autoLoginResult = null;
                if (!authenticated)
                {
                    autoLoginResult = await AuthService.Instance.TryAutoLoginWithDiagnosticAsync();
                    authenticated = autoLoginResult.Success;
                }

                if (authenticated)
                {
                    NavigateFromStartup(rootFrame, typeof(MainPage));
                    if (rootFrame.Content is MainPage mainPage)
                    {
                        await mainPage.OpenStartupDestinationAsync();
                        await ProcessPendingCrfFileAsync();
                    }
                }
                else
                    NavigateFromStartup(rootFrame, typeof(LoginPage), autoLoginResult?.Message);
            }
            catch (Exception)
            {
                NavigateFromStartup(rootFrame, typeof(LoginPage), UiText.T("启动恢复会话失败，请手动登录。"));
            }
            finally
            {
                _isRestoringSession = false;
            }
        }

        private async System.Threading.Tasks.Task ValidateCachedStartupSessionAsync(Frame rootFrame)
        {
            if (_isValidatingStartupSession)
                return;

            _isValidatingStartupSession = true;
            try
            {
                var capabilities = await ClientIdentity.VerifyCapabilitiesAsync();
                if (!capabilities.success)
                {
                    Debug.WriteLine("[Startup] Capability validation deferred: " + capabilities.message);
                    return;
                }

                AutoLoginResult verifyResult = await AuthService.Instance.VerifyTokenWithDiagnosticAsync();
                if (verifyResult.Success)
                    return;

                AutoLoginResult refreshResult = await AuthService.Instance.TryAutoLoginWithDiagnosticAsync();
                if (refreshResult.Success)
                    return;

                // A refresh rejection is authoritative. Network failures keep the cached UI
                // usable and let the normal request-level 401 recovery handle them later.
                if (!refreshResult.CredentialInvalid &&
                    (!verifyResult.CredentialInvalid || ServerConfig.HasSavedCredentials()))
                {
                    Debug.WriteLine("[Startup] Session validation deferred: " + (refreshResult.Message ?? verifyResult.Message ?? "no refresh result"));
                    return;
                }

                if (rootFrame.Content is MainPage)
                    NavigateFromStartup(rootFrame, typeof(LoginPage), refreshResult.Message ?? verifyResult.Message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Startup] Background session validation failed: " + ex.Message);
            }
            finally
            {
                _isValidatingStartupSession = false;
            }
        }

        private static void NavigateFromStartup(Frame rootFrame, Type pageType, object parameter = null)
        {
            rootFrame.Navigate(pageType, parameter);
            rootFrame.BackStack.Clear();
        }

        private void ChatService_OnUnauthorized()
        {
            if (_uiDispatcher == null) return;

            _ = _uiDispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                Frame rootFrame = Window.Current.Content as Frame;
                if (rootFrame == null || _isRestoringSession)
                    return;

                _isRestoringSession = true;
                try
                {
                    AutoLoginResult autoLoginResult = await AuthService.Instance.TryAutoLoginWithDiagnosticAsync();
                    if (autoLoginResult.Success)
                    {
                        // Keep the active chat or settings page when a token refresh succeeds.
                        if (!(rootFrame.Content is MainPage))
                            rootFrame.Navigate(typeof(MainPage));
                    }
                    else if (autoLoginResult.CredentialInvalid)
                    {
                        await ChatWindowService.CloseAllAsync();
                        rootFrame.Navigate(typeof(LoginPage), autoLoginResult.Message);
                    }
                    else
                        await ShowAuthenticationRecoveryErrorAsync(autoLoginResult.Message);
                }
                catch
                {
                    await ShowAuthenticationRecoveryErrorAsync(UiText.T("刷新登录状态时发生未知错误，请检查网络后重试。"));
                }
                finally
                {
                    _isRestoringSession = false;
                }

            });
        }

        private void MarkMainWindowReopened()
        {
            IsClosedToTray = false;
            if (!_mainViewResident) return;
            _mainViewResident = false;
            _ = CommandBridgeService.SetAppResidentAsync(false);
            KeepAliveService.Start();
        }

        private void CoreWindow_Activated(CoreWindow sender, WindowActivatedEventArgs args)
        {
            // A detached/cloaked CoreWindow can report Visible/Activated while
            // closed to tray. Only explicit launch/protocol/file activation may
            // end residency; shell focus events must not restore an empty frame.
            if (args.WindowActivationState != CoreWindowActivationState.Deactivated && !_handlingMainClose && !_mainViewResident && sender.Visible)
            {
                IsWindowVisible = true;
            }
        }

        private static async System.Threading.Tasks.Task ShowAuthenticationRecoveryErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("登录状态未恢复"),
                Content = string.IsNullOrWhiteSpace(message) ? UiText.T("无法刷新登录状态，请检查网络后重试。") : message,
                CloseButtonText = UiText.T("确定")
            };
            await dialog.ShowAsync();
        }

        internal async Task FinishExternalQuickAskAsync(bool cancelled)
        {
            bool restore = _returnAfterQuickAsk; _returnAfterQuickAsk = false;
            if (cancelled && restore && CommandBridgeService.IsSupported && Window.Current.CoreWindow.Visible) await CloseMainWindowAsync();
        }

        private async void MainView_CloseRequested(object sender, SystemNavigationCloseRequestedPreviewEventArgs args)
        {
            // Release the native X synchronously; desktop features run in the independent Helper.
            args.Handled = true;
            await CloseMainWindowAsync();
        }

        private async Task CloseMainWindowAsync()
        {
            if (_handlingMainClose) return;
            _handlingMainClose = true;
            bool keepRunning = true;
            bool hidden = false;
            try
            {
                keepRunning = ServerConfig.GetKeepRunningAfterMainWindowClose();
                _mainViewResident = true;
                IsClosedToTray = true;
                IsWindowVisible = false;
                await CommandBridgeService.SetAppResidentAsync(true);
                await CommandBridgeService.Instance.EnsureBridgeStartedAsync(System.Threading.CancellationToken.None);
                if (keepRunning)
                {
                    try
                    {
                        var worker = await CommandBridgeService.Instance.PrepareResidentWorkerAsync();
                        if (!worker.Success) DiagnosticLog.Write("lifetime", "resident-worker-unavailable", 0, 0);
                    }
                    catch (Exception ex) { DiagnosticLog.Write("lifetime", "resident-worker-unavailable", 0, ex.HResult); }
                }
                hidden = await Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().TryConsolidateAsync();
                if (!hidden) throw new InvalidOperationException("Native main-view consolidation unavailable");
            }
            catch (Exception ex)
            {
                _mainViewResident = false;
                IsClosedToTray = false;
                IsWindowVisible = true;
                await CommandBridgeService.SetAppResidentAsync(false);
                DiagnosticLog.Write("lifetime", "resident-close-failed", 0, ex.HResult);
            }
            finally { _handlingMainClose = false; }

            if (!hidden)
            {
                await new ContentDialog { Title = UiText.T("无法关闭窗口"), Content = UiText.T("系统未能关闭主窗口，请稍后重试。"), CloseButtonText = UiText.T("确定") }.ShowAsync();
                return;
            }
            // Finish the native close before the optional update handshake. An
            // updater timeout/failure must not undo an already accepted close or
            // restore its HWND and taskbar registration through the hide catch.
            try
            {
                if (await AutomaticUpdateService.Instance.TryApplyOnCloseAsync()) return;
            }
            catch (Exception ex) { DiagnosticLog.Write("update", "close-apply-failed", 0, ex.HResult); }
            if (!keepRunning && IsClosedToTray) await ExitDesktopApplicationAsync();
        }

        private async Task ExitDesktopApplicationAsync()
        {
            UserActivityLog.SavePending();
            // Window close is not remote opt-out. Tray Exit / logout / settings revoke explicitly.
            await CxRemoteControlService.Instance.PauseAsync();
            _mainViewResident = false;
            IsClosedToTray = false;
            await CommandBridgeService.SetAppLifetimeAsync(true);
            KeepAliveService.Stop();
            await ChatWindowService.CloseAllAsync();
            Exit();
        }

        internal async Task ExitForAutomaticUpdateAsync()
        {
            if (Window.Current?.Content is Frame rootFrame)
            {
                if (rootFrame.Content is MainPage mainPage) mainPage.PrepareForSuspension();
                else if (rootFrame.Content is ChatPage chatPage) chatPage.SaveSuspensionState();
            }
            await ExitDesktopApplicationAsync();
        }

        private async void MainView_Consolidated(Windows.UI.ViewManagement.ApplicationView sender, Windows.UI.ViewManagement.ApplicationViewConsolidatedEventArgs args)
        {
            // The AppService entry owns background work after a native tray close.
            if (_mainViewResident) return;
            await ExitDesktopApplicationAsync();
        }

        private void CoreWindow_VisibilityChanged(CoreWindow sender, VisibilityChangedEventArgs args)
        {
            IsWindowVisible = args.Visible && !_mainViewResident;
        }

        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            e.Handled = true;
            Debug.WriteLine("[Navigation] Failed to load " + e.SourcePageType?.FullName + ": " + e.Exception?.Message);

            var rootFrame = sender as Frame;
            if (rootFrame != null && e.SourcePageType != typeof(LoginPage))
                rootFrame.Navigate(typeof(LoginPage), UiText.T("无法打开主页，请重新登录。") + (string.IsNullOrWhiteSpace(e.Exception?.Message) ? string.Empty : " " + e.Exception.Message));
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            UserActivityLog.SavePending();
            IsWindowVisible = false;
            // 桌面宠物不随应用挂起隐藏：启用置顶时保持常驻（开关在设置-桌面程序中关闭时才会隐藏）
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                await CxRemoteControlService.Instance.PauseAsync();
                if (Window.Current?.Content is Frame rootFrame)
                {
                    if (rootFrame.Content is MainPage mainPage)
                        mainPage.PrepareForSuspension();
                    else if (rootFrame.Content is ChatPage chatPage)
                        chatPage.SaveSuspensionState();
                }
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnResuming(object sender, object e)
        {
            _ = AttachmentCacheService.CleanExpiredAsync();
            if (_uiDispatcher == null)
                return;

            _ = _uiDispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                IsWindowVisible = Window.Current.CoreWindow.Visible && !_mainViewResident;
                if (ServerConfig.IsLoggedIn() || ServerConfig.HasSavedCredentials())
                {
                    if (ServerConfig.UsesMobilePersistentAuthentication())
                        await AuthService.Instance.RefreshAuthenticationIfNeededAsync();
                    else
                        await AuthService.Instance.TryRefreshAuthenticationAsync();
                }
                if (Window.Current.Content is Frame rootFrame && rootFrame.Content is MainPage mainPage)
                    mainPage.RefreshActiveChatAfterResume();
                await CxRemoteControlService.Instance.RestoreAsync();
                // 恢复后重新申请后台保活（挂起期间被系统吊销的会话不会自动续上）
                if (CommandBridgeService.IsSupported)
                    KeepAliveService.Start();
            });
        }
    }
}
