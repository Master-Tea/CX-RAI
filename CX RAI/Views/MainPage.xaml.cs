using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Input;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;
using Windows.UI.Core;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class MainPage : Page
    {
        internal ChatPage ActivityChatPage => ContentFrame.Content as ChatPage;
        private List<SessionInfo> _sessions = new List<SessionInfo>();
        private List<SessionInfo> _customLocalSessions = new List<SessionInfo>();
        private DispatcherTimer _refreshTimer;
        private bool _isSizeChangedSubscribed = false;
        private bool _isSidebarOpen = false;
        private bool _isAnimating = false;
        private bool _isSidebarPinned = false;
        private Storyboard _activeSidebarStoryboard;
        private Storyboard _titleBackTransition;
        private bool _isBackRequestedSubscribed = false;
        private bool _isNavigatedAway;
        private bool _isRefreshingSessionList = false;
        private bool _cacheLoadScheduled;
        private bool _hasLoadedSessions;
        // Data can load successfully while a transient XAML failure leaves the sidebar unfinished.
        private bool _sessionListNeedsRefresh = true;
        private readonly UserAvatarPresenter _userAvatarPresenter;
        private bool _isOpeningSharedFile;
        private bool _isImportingCrfFile;
        private readonly SemaphoreSlim _sessionRefreshLock = new SemaphoreSlim(1, 1);
        private bool _isAutomaticRefreshPending;
        private static readonly TimeSpan AutomaticFolderRefreshInterval = TimeSpan.FromSeconds(30);
        private long _lastAutomaticFolderRefreshTimestamp;
        private double _activeSidebarWidth = SidebarWidth;
        private string _activeSessionId;
        private Brush _defaultTopBarBackground;
        private List<ChatFolder> _folders = new List<ChatFolder>();
        private bool _areFoldersExpanded = ServerConfig.GetFoldersExpanded();
        private bool _arePinnedSessionsExpanded = ServerConfig.GetPinnedConversationHeightMode() != "collapsed";
        private bool _areUncategorizedSessionsExpanded = ServerConfig.GetUncategorizedConversationHeightMode() != "collapsed";
        private bool _areCustomLocalSessionsExpanded = true;
        private string _renamingFolderId;
        private bool _isCreatingFolder;
        private SettingsFrameCache _settingsCache;
        private CancellationTokenSource _startupPreloadCancellation;
        private long _lastStartupPreloadInteraction;
        private long _startupPreloadDeadline;
        private bool _memoryPressureSubscribed;
        private readonly SidebarSwipeGesture _sidebarSwipe = new SidebarSwipeGesture();
        private uint? _sidebarSwipePointer;
        private bool _sidebarSwipeCaptured;
        private bool UsesMdl2SwipePane => UiStyleService.IsMdl2 && DeviceCompatibilityService.IsWindowsMobile;

        private const double SidebarWidth = 280;
        private const int AnimationDurationMs = 250;

        private sealed class SessionFolderAction
        {
            public SessionInfo Session { get; set; }
            public string FolderId { get; set; }
            public bool AddToFolder { get; set; }
        }

        private sealed class SessionPinAction
        {
            public SessionInfo Session { get; set; }
            public bool IsPinned { get; set; }
        }

        private sealed class FolderRenameAction
        {
            public ChatFolder Folder { get; set; }
            public TextBox NameBox { get; set; }
        }

        private sealed class FolderCreateAction
        {
            public TextBox NameBox { get; set; }
        }

        public MainPage()
        {
            this.InitializeComponent();
            ScanLoginButton.Content = CreateSidebarQrScannerIcon();
            InitializeMdl2Navigation();
            InitializeCompactSidebar();
            _userAvatarPresenter = new UserAvatarPresenter(UserAvatarBorder, UserAvatarImageBorder, AvatarTextBlock);
            _defaultTopBarBackground = TopBar.Background;
            TryExtendTitleBar();
            ApplyMobileStatusBarTint();
            // Windows 10 1809+：侧边栏亚克力透明效果；14393/Mobile 与 Windows 11 自动回退/交给云母服务。
            BackgroundPersonalizationService.RegisterSidebarSurface(SidebarPanel);
            BackgroundPersonalizationService.RegisterSidebarSurface(SidebarFooter);
            BackgroundPersonalizationService.RegisterTitleBarSurface(TopBar);
            NavigationService.Instance.Frame = ContentFrame;
            NavigationService.Instance.SettingsNavigate = ShowSettingsPage;
            ContentFrame.NavigationFailed += ContentFrame_NavigationFailed;
            ContentFrame.Navigated += (sender, args) => UpdateSettingsBackButton();
            ToolTipService.SetToolTip(SettingsBackButton, UiText.T("返回"));
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(SettingsBackButton, UiText.T("返回"));
            string paneLabel = UiText.Get("切换侧边栏", "Toggle sidebar", "切換側邊欄");
            ToolTipService.SetToolTip(HamburgerButton, paneLabel);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(HamburgerButton, paneLabel);
            MainRoot.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SidebarSwipe_PointerPressed), true);
            MainRoot.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(SidebarSwipe_PointerMoved), true);
            MainRoot.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SidebarSwipe_PointerReleased), true);
            MainRoot.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(SidebarSwipe_PointerCanceled), true);
            MainRoot.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(SidebarSwipe_PointerCanceled), true);
            MainRoot.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(StartupPreload_PointerInteraction), true);
            MainRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(StartupPreload_KeyDown), true);
            if (ApiInformation.IsEventPresent(typeof(FrameworkElement).FullName, "ActualThemeChanged"))
            {
                ActualThemeChanged += MainPage_ActualThemeChanged;
            }
            UpdateUnreadReplyIndicator();
            ApplySidebarMenuFontSizePreference();

            if (!ServerConfig.IsLoggedIn())
            {
                return;
            }

            LoadUserInfo();
            // Render the local session snapshot before any network work so cold start never waits on the server.
            LoadCachedSessionsImmediately();
            SearchBox.TextChanged += SearchBox_TextChanged;
            Loaded += MainPage_Loaded;

            _refreshTimer = new DispatcherTimer();
            // Keep the cached list responsive while synchronizing in the background.
            _refreshTimer.Interval = TimeSpan.FromSeconds(5);
            _refreshTimer.Tick += RefreshTimer_Tick;
        }

        private bool _initialized = false;

        /// <summary>
        /// 桌面端把应用顶栏合并进系统标题栏（类似 Edge）：扩展视图到标题栏，
        /// 顶栏即窗口拖拽区，右侧留出最小化/最大化/关闭按钮的宽度。
        /// Windows 10 Mobile 没有系统标题栏，自动跳过，保持原有页内顶栏（兼容性不受影响）。
        /// </summary>
        private void TryExtendTitleBar()
        {
            try
            {
                if (!DeviceCompatibilityService.UseDesktopWinUi)
                    return;

                Windows.ApplicationModel.Core.CoreApplicationViewTitleBar titleBar =
                    Windows.ApplicationModel.Core.CoreApplication.GetCurrentView().TitleBar;
                if (titleBar == null)
                    return;

                titleBar.ExtendViewIntoTitleBar = true;
                Windows.UI.ViewManagement.ApplicationViewTitleBar appTitleBar =
                    Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().TitleBar;
                appTitleBar.ButtonBackgroundColor = Colors.Transparent;
                appTitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
                appTitleBar.ButtonHoverBackgroundColor = Color.FromArgb(32, 128, 128, 128);
                appTitleBar.ButtonPressedBackgroundColor = Color.FromArgb(64, 128, 128, 128);

                // 只把底层透明拖拽区设为标题栏：按钮在上层，仍能正常接收点击
                Window.Current.SetTitleBar(TitleBarDragRegion);
                UpdateTitleBarInsets(titleBar);
                titleBar.LayoutMetricsChanged += (sender, args) => UpdateTitleBarInsets(sender);
            }
            catch
            {
                // 旧系统/移动端不支持自定义标题栏：保持默认窗口边框
            }
        }

        private void UpdateTitleBarInsets(Windows.ApplicationModel.Core.CoreApplicationViewTitleBar titleBar)
        {
            try
            {
                // 关键：SystemOverlayRightInset 在部分 Windows 10/11 版本上返回 0（窗口尚未完成
                // 布局或非全屏布局变化未触发），不兜底的话刷新按钮会正好压在系统的最小化/最大化/
                // 关闭按钮下面：点击全部被系统接管、悬停高亮的也是系统关闭按钮，看起来就是
                // 「刷新按钮一直是触发态且点不动」。这里给出保守兜底宽度，保证按钮永远在系统按钮左侧。
                double rightInset = titleBar?.SystemOverlayRightInset ?? 0;
                if (rightInset <= 0)
                {
                    var appView = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
                    if (appView != null && !appView.IsFullScreenMode)
                        rightInset = 140;
                }
                RefreshCurrentChatButton.Margin = new Thickness(0, 0, rightInset, 0);
            }
            catch
            {
            }
        }

        private void RefreshTitleBarInsets()
        {
            try
            {
                UpdateTitleBarInsets(Windows.ApplicationModel.Core.CoreApplication.GetCurrentView()?.TitleBar);
            }
            catch
            {
            }
        }

        private void Current_SizeChanged(object sender, Windows.UI.Core.WindowSizeChangedEventArgs e)
        {
            try
            {
                if (!_initialized) return;
                UpdateSidebarLayout(e.Size.Width);
                RefreshTitleBarInsets();
            }
            catch { }
        }

        private void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isNavigatedAway = false;
            _initialized = true;
            Windows11VisualStyleService.RefreshElement(this);

            if (!_cacheLoadScheduled)
            {
                _cacheLoadScheduled = true;
                // The cache was rendered synchronously in the constructor. Start the server refresh
                // independently so the first sidebar paint is never blocked by network latency.
                _ = RefreshSessionsFromServer();
                _ = RefreshCustomLocalSessionsAsync();
            }
            _refreshTimer.Start();
            UpdateSidebarLayout(Window.Current.Bounds.Width);
            RefreshTitleBarInsets();
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, RefreshTitleBarInsets);

            if (!_isSizeChangedSubscribed)
            {
                Window.Current.SizeChanged += Current_SizeChanged;
                _isSizeChangedSubscribed = true;
            }

            if (!_isBackRequestedSubscribed)
            {
                try
                {
                    SystemNavigationManager.GetForCurrentView().BackRequested += MainPage_BackRequested;
                    _isBackRequestedSubscribed = true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[MainPage] Unable to subscribe to BackRequested: " + ex.Message);
                }
            }

            _ = OpenPendingSharedFileAsync();
            if (ContentFrame.Content == null && SettingsFrameHost.Visibility != Visibility.Visible)
                ShowEmptyNewChat();
            SubscribeMemoryPressure();
            ScheduleStartupPreload();
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, async () => await SharedConversationService.ResumePendingAsync());
        }

        private SettingsFrameCache GetSettingsCache()
        {
            string scope = ServerConfig.GetCacheScope();
            if (_settingsCache != null && string.Equals(_settingsCache.Scope, scope, StringComparison.Ordinal))
                return _settingsCache;

            HideSettingsFrame();
            if (_settingsCache != null)
            {
                _settingsCache.Frame.Navigated -= SettingsFrame_Navigated;
                _settingsCache.Frame.NavigationFailed -= ContentFrame_NavigationFailed;
            }
            SettingsFrameHost.Children.Clear();
            _settingsCache = new SettingsFrameCache(scope);
            _settingsCache.Frame.NavigationFailed += ContentFrame_NavigationFailed;
            _settingsCache.Frame.Navigated += SettingsFrame_Navigated;
            SettingsFrameHost.Children.Add(_settingsCache.Frame);
            return _settingsCache;
        }

        private void ScheduleStartupPreload()
        {
            if (_startupPreloadCancellation != null)
                return;
            _startupPreloadCancellation = new CancellationTokenSource();
            DiagnosticLog.Write("startup_preload", "scheduled");
            _ = PreloadStartupAsync(_startupPreloadCancellation.Token);
        }

        private async Task PreloadStartupAsync(CancellationToken cancellationToken)
        {
            string scope = ServerConfig.GetCacheScope();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                DiagnosticLog.Write("startup_preload", "started");
                Interlocked.Exchange(ref _startupPreloadDeadline, System.Diagnostics.Stopwatch.GetTimestamp() +
                    System.Diagnostics.Stopwatch.Frequency * StartupPreloadBudget.MaximumStartupWindowSeconds);
                var window = System.Diagnostics.Stopwatch.StartNew();
                bool settingsComplete = false;
                bool historyComplete = false;
                bool memoryConstrained = false;
                bool settingsStarted = false;
                bool historyStarted = false;
                while (!_isNavigatedAway && scope == ServerConfig.GetCacheScope() &&
                    window.Elapsed.TotalSeconds < StartupPreloadBudget.MaximumStartupWindowSeconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!HasStartupPreloadMemoryHeadroom())
                    {
                        if (!memoryConstrained)
                        {
                            _settingsCache?.TrimInactiveMemory();
                            ChatService.Instance.TrimSessionMessageMemory();
                            CustomLocalChatService.Instance.TrimMessageMemory();
                            DiagnosticLog.Write("startup_preload", "memory_yield");
                            memoryConstrained = true;
                        }
                        await Task.Delay(1000, cancellationToken);
                        continue;
                    }
                    memoryConstrained = false;
                    if (!CanContinueStartupPreload(scope) || _isAnimating || _sidebarSwipePointer.HasValue)
                    {
                        await Task.Delay(500, cancellationToken);
                        continue;
                    }

                    // Do not overlap native page creation with message IO/JSON allocations.
                    if (!settingsComplete && SettingsFrameHost.Visibility != Visibility.Visible)
                    {
                        SettingsFrameCache cache = GetSettingsCache();
                        if (!settingsStarted)
                        {
                            DiagnosticLog.Write("startup_preload", "settings_started");
                            settingsStarted = true;
                        }
                        settingsComplete = await cache.PreloadAsync(
                            () => CanContinueStartupPreload(scope) && !_isAnimating &&
                                !_sidebarSwipePointer.HasValue && SettingsFrameHost.Visibility != Visibility.Visible,
                            cancellationToken);
                        if (settingsComplete)
                            DiagnosticLog.Write("startup_preload", "settings_completed");
                    }
                    if (!historyComplete && _sessions.Count == 0 && _hasLoadedSessions)
                    {
                        historyComplete = true;
                        DiagnosticLog.Write("startup_preload", "history_pass_completed");
                    }
                    if (!historyComplete && _sessions.Count > 0 && CanContinueStartupPreload(scope))
                    {
                        int sessionCount = _sessions.Count;
                        if (!historyStarted)
                        {
                            DiagnosticLog.Write("startup_preload", "history_started", Math.Min(sessionCount, SessionMessageCache.DiskCapacity));
                            historyStarted = true;
                        }
                        await PreloadSessionHistoryAsync(_sessions.ToList(), cancellationToken,
                            () => CanContinueStartupPreload(scope));
                        historyComplete = sessionCount > 0 && CanContinueStartupPreload(scope);
                        if (historyComplete)
                            DiagnosticLog.Write("startup_preload", "history_pass_completed", Math.Min(sessionCount, SessionMessageCache.DiskCapacity));
                    }
                    if (settingsComplete && historyComplete)
                    {
                        DiagnosticLog.Write("startup_preload", "completed", durationMs: window.ElapsedMilliseconds);
                        return;
                    }
                    await Task.Delay(500, cancellationToken);
                }
                DiagnosticLog.Write("startup_preload", "incomplete", durationMs: window.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) { DiagnosticLog.Write("startup_preload", "cancelled"); }
            catch (Exception ex) { DiagnosticLog.Write("startup_preload", "settings", 0, ex.HResult); }
            finally { Interlocked.Exchange(ref _startupPreloadDeadline, 0); }
        }

        private bool CanContinueStartupPreload(string scope)
        {
            // This predicate also runs on the history worker. Never read XAML objects here.
            if (Volatile.Read(ref _isNavigatedAway) || !App.IsWindowVisible ||
                scope != ServerConfig.GetCacheScope() || ChatService.Instance.HasActiveStreams())
                return false;
            long deadline = Interlocked.Read(ref _startupPreloadDeadline);
            if (deadline != 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                return false;
            return StartupPreloadBudget.IsInteractionQuiet(Interlocked.Read(ref _lastStartupPreloadInteraction),
                System.Diagnostics.Stopwatch.GetTimestamp(), System.Diagnostics.Stopwatch.Frequency) &&
                HasStartupPreloadMemoryHeadroom();
        }

        private static bool HasStartupPreloadMemoryHeadroom()
        {
            try
            {
                if (!ApiInformation.IsPropertyPresent("Windows.System.MemoryManager", "AppMemoryUsage") ||
                    !ApiInformation.IsPropertyPresent("Windows.System.MemoryManager", "AppMemoryUsageLimit"))
                    return false;
                return StartupPreloadBudget.HasMemoryHeadroom(MemoryManager.AppMemoryUsage, MemoryManager.AppMemoryUsageLimit);
            }
            catch { return false; }
        }

        private void MarkStartupPreloadInteraction()
        {
            Interlocked.Exchange(ref _lastStartupPreloadInteraction, System.Diagnostics.Stopwatch.GetTimestamp());
        }

        private void StartupPreload_PointerInteraction(object sender, PointerRoutedEventArgs e)
        {
            MarkStartupPreloadInteraction();
        }

        private void StartupPreload_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            MarkStartupPreloadInteraction();
        }

        private void SubscribeMemoryPressure()
        {
            if (_memoryPressureSubscribed ||
                !ApiInformation.IsEventPresent("Windows.System.MemoryManager", "AppMemoryUsageIncreased"))
                return;
            try
            {
                MemoryManager.AppMemoryUsageIncreased += MainPage_AppMemoryUsageIncreased;
                _memoryPressureSubscribed = true;
            }
            catch (Exception ex) { DiagnosticLog.Write("startup_preload", "memory_event_unavailable", 0, ex.HResult); }
        }

        private void MainPage_AppMemoryUsageIncreased(object sender, object args)
        {
            _ = ReleasePreloadMemoryAsync();
        }

        private async Task ReleasePreloadMemoryAsync()
        {
            try
            {
                if (HasStartupPreloadMemoryHeadroom())
                    return;
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (_isNavigatedAway || HasStartupPreloadMemoryHeadroom())
                        return;
                    _startupPreloadCancellation?.Cancel();
                    _settingsCache?.TrimInactiveMemory();
                    ChatService.Instance.TrimSessionMessageMemory();
                    CustomLocalChatService.Instance.TrimMessageMemory();
                    (ContentFrame.Content as ChatPage)?.ReleaseInactivePresentationCache();
                    DiagnosticLog.Write("startup_preload", "memory_released");
                });
            }
            catch (Exception ex) { DiagnosticLog.Write("startup_preload", "memory_release_unavailable", 0, ex.HResult); }
        }

        private async Task PreloadSessionHistoryAsync(List<SessionInfo> sessions, CancellationToken cancellationToken,
            Func<bool> canContinue)
        {
            try
            {
                await ChatService.Instance.PreloadRecentSessionMessagesAsync(sessions, cancellationToken, canContinue);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLog.Write("startup_preload", "history", 0, ex.HResult); }
        }

        internal void PreloadSettingsPage(Type pageType)
        {
            if (!_isNavigatedAway && _settingsCache != null)
                _ = _settingsCache.PreloadPageAsync(pageType);
        }

        internal void CancelSettingsPagePreload() => _settingsCache?.CancelPagePreload();

        private void Mdl2SessionRow_PointerIntent(object sender, PointerRoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.Tag is SessionInfo session)
                PrefetchSidebarSession(session.Id);
        }

        public bool ShowSettingsPage(Type pageType, object parameter = null)
        {
            if (_isNavigatedAway || !SettingsPageNavigation.IsSettingsPage(pageType))
                return false;

            try
            {
                HideSidebar(true);
                SettingsFrameCache cache = GetSettingsCache();
                bool openingRoot = !cache.IsActive;
                if (!cache.IsActive)
                {
                    if (!cache.Navigate(typeof(SettingsPage)))
                        return false;
                    cache.Frame.BackStack.Clear();
                    cache.Frame.ForwardStack.Clear();
                }
                // Always re-enter the root so live visibility/preferences refresh on a repeated click.
                if ((!openingRoot || pageType != typeof(SettingsPage)) && !cache.Navigate(pageType, parameter))
                    return false;
                if (pageType == typeof(SettingsPage))
                {
                    cache.Frame.BackStack.Clear();
                    cache.Frame.ForwardStack.Clear();
                }

                string settingsTitle = TopBarTitle.Text;
                ChatPage leavingChat = ContentFrame.Content as ChatPage;
                if (ContentFrame.Content is Page && !(ContentFrame.Content is SettingsCachePlaceholderPage))
                    ContentFrame.Navigate(typeof(SettingsCachePlaceholderPage), null, new SuppressNavigationTransitionInfo());
                leavingChat?.ReleaseInactivePresentationCache();
                SetTopBarTitle(settingsTitle);
                _activeSessionId = null;
                UpdateSessionSelectionVisuals();
                ContentFrame.Visibility = Visibility.Collapsed;
                SettingsFrameHost.Visibility = Visibility.Visible;
                SetCurrentChatRefreshVisible(false);
                Windows11VisualStyleService.RefreshElement(cache.Frame);
                UpdateSettingsBackButton();
                return true;
            }
            catch (Exception ex)
            {
                if (SettingsFrameHost.Visibility != Visibility.Visible)
                    HideSettingsFrame();
                ShowContentNavigationFailure(pageType, ex);
                return false;
            }
        }

        private void HideSettingsFrame()
        {
            SettingsFrameHost.Visibility = Visibility.Collapsed;
            UpdateSettingsBackButton();
            if (_settingsCache == null || !_settingsCache.IsActive)
                return;
            _settingsCache.IsActive = false;
            try
            {
                // Stop page timers/subscriptions; the native bounded cache retains reusable pages.
                _settingsCache.Frame.Navigate(typeof(SettingsCachePlaceholderPage), null, new SuppressNavigationTransitionInfo());
                _settingsCache.Frame.BackStack.Clear();
                _settingsCache.Frame.ForwardStack.Clear();
            }
            catch (Exception ex) { DiagnosticLog.Write("settings_cache", "deactivate", 0, ex.HResult); }
        }

        private bool CanNavigateSettingsBack()
        {
            return SettingsFrameHost.Visibility == Visibility.Visible && _settingsCache?.IsActive == true &&
                _settingsCache.Frame.Content is Page && !(_settingsCache.Frame.Content is SettingsPage) &&
                _settingsCache.Frame.CanGoBack;
        }

        private bool TryNavigateSettingsBack()
        {
            if (!CanNavigateSettingsBack()) return false;
            _settingsCache.Frame.GoBack();
            UpdateSettingsBackButton();
            return true;
        }

        private void UpdateSettingsBackButton()
        {
            SetTitleBackVisible(DeviceCompatibilityService.UseDesktopWinUi && (CanNavigateSettingsBack() || CanNavigateExplanationBack()));
        }

        private bool CanNavigateExplanationBack() => SettingsFrameHost.Visibility != Visibility.Visible &&
            ContentFrame.Visibility == Visibility.Visible && ContentFrame.Content is ExplanationPage && ContentFrame.CanGoBack;

        private void SetTitleBackVisible(bool visible)
        {
            if (SettingsBackButton.IsEnabled == visible) return;
            double width = SettingsBackButton.Visibility == Visibility.Visible ? SettingsBackButton.Width : 0;
            double opacity = width > 0 ? SettingsBackButton.Opacity : 0;
            _titleBackTransition?.Stop();
            _titleBackTransition = null;
            if (!visible && SettingsBackButton.FocusState == FocusState.Keyboard) HamburgerButton.Focus(FocusState.Keyboard);
            SettingsBackButton.IsEnabled = visible;
            SettingsBackButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            SettingsBackButton.Width = visible ? 40 : 0;
            SettingsBackButton.Opacity = visible ? 1 : 0;
            if (_isNavigatedAway || TopBar.ActualWidth == 0 || (!visible && width <= 0) || !Mdl2GroupAnimationsEnabled()) return;
            var transition = new Storyboard { FillBehavior = FillBehavior.Stop };
            var duration = TimeSpan.FromMilliseconds(160);
            if (!visible)
            {
                var duringExit = new ObjectAnimationUsingKeyFrames { Duration = duration };
                duringExit.KeyFrames.Add(new DiscreteObjectKeyFrame { KeyTime = TimeSpan.Zero, Value = Visibility.Visible });
                Storyboard.SetTarget(duringExit, SettingsBackButton);
                Storyboard.SetTargetProperty(duringExit, "Visibility");
                transition.Children.Add(duringExit);
            }
            void Animate(string property, double from, double to)
            {
                var animation = new DoubleAnimation { From = from, To = to, Duration = duration,
                    EnableDependentAnimation = property == "Width", EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(animation, SettingsBackButton);
                Storyboard.SetTargetProperty(animation, property);
                transition.Children.Add(animation);
            }
            Animate("Width", width, visible ? 40 : 0);
            Animate("Opacity", opacity, visible ? 1 : 0);
            _titleBackTransition = transition;
            transition.Begin();
        }

        private void SettingsFrame_Navigated(object sender, NavigationEventArgs e)
        {
            if (SettingsPageNavigation.IsPreloading || !ReferenceEquals(sender, _settingsCache?.Frame)) return;
            UpdateSettingsBackButton();
        }

        private void SettingsBackButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryNavigateSettingsBack() && CanNavigateExplanationBack()) ContentFrame.GoBack();
        }

        public async System.Threading.Tasks.Task OpenPendingSharedFileAsync()
        {
            if (_isOpeningSharedFile)
                return;

            _isOpeningSharedFile = true;
            bool opened = false, sent = false;
            try
            {
                SharedFileChatRequest request;
                while ((request = await ShareTargetService.Instance.GetPendingFileAsync()) != null)
                {
                    opened = true;
                    if (await QuickAskDialog.EditAsync(request))
                    {
                        if (ContentFrame.Content is ChatPage existing && existing.HasUnsentComposer)
                            throw new InvalidOperationException(UiText.Get("请先处理输入框中的草稿，再打开材料篮。", "Finish your composer draft before reopening Quick ask.", "請先處理輸入框中的草稿，再打開材料籃。"));
                        var consumed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        request.Prepared = consumed;
                        if (!OpenChat(UiText.T("新对话"), request)) throw new InvalidOperationException(UiText.T("无法打开对话"));
                        if (!await consumed.Task) throw new InvalidOperationException(UiText.Get("发送未开始，原始材料仍在本地。", "Sending did not start. The original material is still stored locally.", "傳送未開始，原始材料仍在本機。"));
                        sent = true;
                    }
                    await ShareTargetService.Instance.DeleteStagingFolderAsync(request.StagingFolder);
                }
                if (ContentFrame.Content == null) ShowEmptyNewChat();
                if (opened) await ((App)Application.Current).FinishExternalQuickAskAsync(!sent);
            }
            catch (Exception error) { await new Windows.UI.Popups.MessageDialog(error.Message, QuickAskDialog.Title).ShowAsync(); }
            finally
            {
                _isOpeningSharedFile = false;
            }
        }

        private void UpdateSidebarLayout(double windowWidth)
        {
            if (UiStyleService.IsMdl2 || UsesCompactSidebar)
            {
                UpdateMdl2SidebarLayout(windowWidth);
                return;
            }
            if (windowWidth <= 0) return;

            _activeSidebarWidth = Math.Min(SidebarWidth, Math.Max(240, windowWidth - 24));
            SidebarPanel.Width = _activeSidebarWidth;
            bool shouldPinSidebar = SidebarWidth < windowWidth / 3;
            // The floating layer owns its material/image so chat content cannot show through it.
            SidebarOverlayBackdrop.Visibility = shouldPinSidebar ? Visibility.Collapsed : Visibility.Visible;
            if (shouldPinSidebar)
            {
                if (!_isSidebarPinned)
                {
                    _isSidebarOpen = true;
                }
                _isSidebarPinned = true;
                // A finished slide animation keeps holding TranslateX (FillBehavior.HoldEnd)
                // and wins over the local values set below, so it must be stopped first.
                StopSidebarAnimation();
                SidebarColumn.Width = new GridLength(_isSidebarOpen ? SidebarWidth : 0);
                SidebarOverlay.Visibility = Visibility.Collapsed;
                SidebarOverlay.Opacity = 0;
                SidebarPanel.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
                SidebarTransform.TranslateX = _isSidebarOpen ? 0 : -_activeSidebarWidth;
                return;
            }

            if (_isSidebarPinned)
            {
                _isSidebarPinned = false;
                _isSidebarOpen = false;
                StopSidebarAnimation();
                SidebarColumn.Width = new GridLength(0);
                SidebarOverlay.Visibility = Visibility.Collapsed;
                SidebarOverlay.Opacity = 0;
                SidebarPanel.Visibility = Visibility.Collapsed;
                SidebarTransform.TranslateX = -_activeSidebarWidth;
            }
        }

        private void StopSidebarAnimation()
        {
            var storyboard = _activeSidebarStoryboard;
            _activeSidebarStoryboard = null;
            _isAnimating = false;
            if (storyboard == null) return;

            try { storyboard.Stop(); }
            catch { }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _isNavigatedAway = true;
            CancelCompactSidebarMotion();
            _startupPreloadCancellation?.Cancel();
            _startupPreloadCancellation?.Dispose();
            _startupPreloadCancellation = null;
            if (_memoryPressureSubscribed)
            {
                MemoryManager.AppMemoryUsageIncreased -= MainPage_AppMemoryUsageIncreased;
                _memoryPressureSubscribed = false;
            }
            CancelSidebarSwipe();
            CancelMdl2GroupTransitions();
            HideSettingsFrame();
            _userAvatarPresenter.Cancel();
            CloseQrApproval();
            _refreshTimer?.Stop();
            SelectionBridgeService.TranslationSaved -= SelectionBridgeService_TranslationSaved;
            if (_isSizeChangedSubscribed)
            {
                Window.Current.SizeChanged -= Current_SizeChanged;
                _isSizeChangedSubscribed = false;
            }
            if (_isBackRequestedSubscribed)
            {
                try
                {
                    SystemNavigationManager.GetForCurrentView().BackRequested -= MainPage_BackRequested;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[MainPage] Unable to unsubscribe from BackRequested: " + ex.Message);
                }
                _isBackRequestedSubscribed = false;
            }
        }

        private bool _navigationErrorVisible;

        private void ContentFrame_NavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            if (SettingsPageNavigation.IsPreloading)
                return;
            e.Handled = true;
            ShowContentNavigationFailure(e.SourcePageType, e.Exception);
        }

        private async void ShowContentNavigationFailure(Type pageType, Exception exception)
        {
            DiagnosticLog.Write("navigation", pageType?.Name ?? "unknown_page", 0, exception?.HResult ?? 0);
            // Retain the displayed page and report failed navigation without losing its conversation.
            bool hasSettings = SettingsFrameHost.Visibility == Visibility.Visible && _settingsCache?.Frame.Content is Page;
            bool hasPage = ContentFrame.Content is Page;
            ContentFrame.Visibility = hasPage && !hasSettings ? Visibility.Visible : Visibility.Collapsed;
            if (!hasPage && !hasSettings && pageType != typeof(ChatPage)) ShowEmptyNewChat();
            if (_navigationErrorVisible) return;
            _navigationErrorVisible = true;
            try
            {
                await new ContentDialog
                {
                    Title = pageType == typeof(FileLibraryPage) ? UiText.T("文件暂时无法打开") : UiText.T("页面暂时无法打开"),
                    Content = UiText.T("请关闭提示后重试。若仍失败，请在反馈中说明操作时间，以便核对诊断日志。"),
                    CloseButtonText = UiText.T("知道了")
                }.ShowAsync();
            }
            catch (Exception dialogError)
            {
                DiagnosticLog.Write("navigation", "error_dialog_unavailable", 0, dialogError.HResult);
            }
            finally { _navigationErrorVisible = false; }
        }

        private async void RefreshTimer_Tick(object sender, object e)
        {
            if (!App.IsWindowVisible || _isNavigatedAway || _isAutomaticRefreshPending)
                return;

            _isAutomaticRefreshPending = true;
            try
            {
                if (ServerConfig.UsesMobilePersistentAuthentication())
                    await AuthService.Instance.RefreshAuthenticationIfNeededAsync();
                await RefreshSessionsFromServer(automatic: true);
            }
            catch { }
            finally { _isAutomaticRefreshPending = false; }
        }

        private void LoadCachedSessionsImmediately()
        {
            try
            {
                var cached = _sessions.Count > 0 ? _sessions : ChatService.Instance.LoadSessionsFromCache();
                if (cached != null && (cached.Count > 0 || _hasLoadedSessions))
                {
                    _sessions = cached;
                    if (_folders.Count == 0)
                        _folders = ChatFolderService.Instance.LoadFoldersFromCache(cached);
                    RefreshSessionList();
                    _hasLoadedSessions = true;
                    ShowLoading(false);
                }
                else
                {
                    ShowLoading(true);
                }
            }
            catch
            {
                ShowLoading(true);
            }
        }

        private bool TryBeginAutomaticFolderRefresh(bool sessionsChanged, long timestamp)
        {
            long interval = (long)(System.Diagnostics.Stopwatch.Frequency * AutomaticFolderRefreshInterval.TotalSeconds);
            if (!sessionsChanged && _lastAutomaticFolderRefreshTimestamp != 0 &&
                timestamp - _lastAutomaticFolderRefreshTimestamp < interval)
                return false;
            _lastAutomaticFolderRefreshTimestamp = timestamp;
            return true;
        }

        private async System.Threading.Tasks.Task RefreshSessionsFromServer(bool automatic = false)
        {
            // Timer ticks never queue behind slow network work. Explicit refreshes must
            // wait for the lock and execute; later ticks cannot invalidate user intent.
            if (automatic)
            {
                if (!await _sessionRefreshLock.WaitAsync(0))
                    return;
            }
            else
            {
                await _sessionRefreshLock.WaitAsync();
            }
            try
            {
                if (_isNavigatedAway)
                    return;

                // Retry an unfinished paint even if the next request fails or returns identical data.
                if (_sessionListNeedsRefresh && _hasLoadedSessions)
                    RefreshSessionList(SearchBox?.Text, preserveScrollPosition: automatic);

                var sessions = await ChatService.Instance.GetSessionsAsync();
                if (_isNavigatedAway)
                    return;

                if (sessions != null)
                {
                    SessionInfo previousActiveSession = _sessions.FirstOrDefault(item =>
                        string.Equals(item.Id, _activeSessionId, StringComparison.Ordinal));
                    foreach (var session in sessions)
                    {
                        var cachedSession = _sessions.FirstOrDefault(item =>
                            string.Equals(item.Id, session.Id, StringComparison.Ordinal) &&
                            string.Equals(item.SessionKind, ChatService.ImportedOfficialSessionKind, StringComparison.OrdinalIgnoreCase));
                        if (cachedSession != null)
                            session.SessionKind = ChatService.ImportedOfficialSessionKind;
                    }
                    SessionInfo updatedActiveSession = sessions.FirstOrDefault(item =>
                        string.Equals(item.Id, _activeSessionId, StringComparison.Ordinal));
                    bool activeConversationChanged = HasSessionMetadataChanged(previousActiveSession, updatedActiveSession);
                    bool sessionsChanged = !_hasLoadedSessions || !SessionListsEqual(_sessions, sessions);
                    bool cacheChanged = sessionsChanged || !SessionMetadataListsEqual(_sessions, sessions);
                    _sessions = sessions;
                    _hasLoadedSessions = true;
                    if (cacheChanged)
                        ChatService.Instance.SaveSessionsToCache(sessions);
                    if (sessionsChanged || _sessionListNeedsRefresh)
                        RefreshSessionList(SearchBox?.Text, preserveScrollPosition: automatic);
                    // Folder refresh is one request plus one request per folder; on idle screens it does
                    // not need the 5-second session cadence. Sessions/other devices still trigger it, and
                    // user folder actions call RefreshFoldersFromServerAsync directly.
                    if (!automatic || TryBeginAutomaticFolderRefresh(sessionsChanged, System.Diagnostics.Stopwatch.GetTimestamp()))
                    {
                        try
                        {
                            await RefreshFoldersFromServerAsync(preserveScrollPosition: automatic);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine("[MainPage] Folder refresh failed: " + ex.Message);
                        }
                    }
                    if (activeConversationChanged && ContentFrame.Content is ChatPage activeChatPage)
                        activeChatPage.RefreshCurrentConversation();
                }
                await RefreshCustomLocalSessionsAsync();
                ShowLoading(false);
            }
            catch
            {
                ShowLoading(false);
            }
            finally
            {
                _sessionRefreshLock.Release();
            }
        }

        private static bool HasSessionMetadataChanged(SessionInfo previous, SessionInfo current)
        {
            if (previous == null || current == null)
                return false;

            return !string.Equals(previous.UpdatedAt, current.UpdatedAt, StringComparison.Ordinal) ||
                !string.Equals(previous.LastMessage, current.LastMessage, StringComparison.Ordinal);
        }

        private static bool SessionListsEqual(IList<SessionInfo> previous, IList<SessionInfo> current)
        {
            if (previous == null || current == null || previous.Count != current.Count)
                return false;
            for (int i = 0; i < previous.Count; i++)
            {
                SessionInfo a = previous[i];
                SessionInfo b = current[i];
                if (a == null || b == null ||
                    a.Id != b.Id || a.Title != b.Title || a.Model != b.Model || a.IsPinned != b.IsPinned ||
                    a.SessionKind != b.SessionKind || a.LocalComputerUsedFlag != b.LocalComputerUsedFlag ||
                    a.WorkingDirectory != b.WorkingDirectory || a.UpdatedAt != b.UpdatedAt || a.CreatedAt != b.CreatedAt)
                    return false;
            }
            return true;
        }

        private static bool SessionMetadataListsEqual(IList<SessionInfo> previous, IList<SessionInfo> current)
        {
            if (previous == null || current == null || previous.Count != current.Count)
                return false;
            for (int i = 0; i < previous.Count; i++)
            {
                if (previous[i]?.UpdatedAt != current[i]?.UpdatedAt ||
                    previous[i]?.LastMessage != current[i]?.LastMessage)
                    return false;
            }
            return true;
        }

        private async System.Threading.Tasks.Task RefreshFoldersFromServerAsync(bool preserveScrollPosition = false)
        {
            var folders = await ChatFolderService.Instance.GetFoldersAsync();
            if (folders == null || _isNavigatedAway)
                return;

            using (var folderRequestLock = new SemaphoreSlim(3, 3))
            {
                var loadSessionsTasks = folders.Select(async folder =>
                {
                    await folderRequestLock.WaitAsync();
                    try
                    {
                        var existing = _folders.FirstOrDefault(item => item.Id == folder.Id);
                        folder.IsExpanded = existing?.IsExpanded ?? false;
                        var folderSessions = await ChatFolderService.Instance.GetFolderSessionsAsync(folder.Id) ?? new List<SessionInfo>();
                        folder.Sessions = folderSessions.Select(session =>
                            _sessions.FirstOrDefault(item => item.Id == session.Id) ?? session).ToList();
                    }
                    finally
                    {
                        folderRequestLock.Release();
                    }
                }).ToList();
                await System.Threading.Tasks.Task.WhenAll(loadSessionsTasks);
            }
            if (_isNavigatedAway)
                return;
            bool foldersChanged = !FolderListsEqual(_folders, folders);
            if (foldersChanged)
            {
                _folders = folders;
                ChatFolderService.Instance.SaveFoldersToCache(folders);
                RefreshSessionList(SearchBox.Text, preserveScrollPosition: preserveScrollPosition);
            }
        }

        private static bool FolderListsEqual(IList<ChatFolder> previous, IList<ChatFolder> current)
        {
            if (previous == null || current == null || previous.Count != current.Count)
                return false;
            for (int i = 0; i < previous.Count; i++)
            {
                ChatFolder a = previous[i];
                ChatFolder b = current[i];
                if (a.Id != b.Id || a.Name != b.Name || a.SessionCount != b.SessionCount ||
                    a.IsExpanded != b.IsExpanded || !SessionListsEqual(a.Sessions, b.Sessions))
                    return false;
            }
            return true;
        }

        private void ShowLoading(bool show)
        {
            try
            {
                LoadingPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                LoadingRing.IsActive = show;
            }
            catch { }
        }

        public void SetTopBarTitle(string title, string sessionKind = null)
        {
            try
            {
                TopBarTitle.Text = string.IsNullOrEmpty(title) ? "CX RAI" : title;
                if (UiStyleService.IsMdl2 && string.Equals(sessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
                    TopBarTitle.Text += " · " + UiText.T("保存型临时对话");
                else if (UiStyleService.IsMdl2 && string.Equals(sessionKind, "temporary", StringComparison.OrdinalIgnoreCase))
                    TopBarTitle.Text += " · " + UiText.T("传统临时对话");
                SetTopBarColor(sessionKind);
            }
            catch { }
        }

        public void SetCurrentChatRefreshVisible(bool visible)
        {
            // 刷新按钮已隐藏（评估：手动刷新价值低——会话列表 30s 自动刷新、打开对话即重载、
            // 流式/后台回复走事件推送；且按钮位置紧邻系统关闭按钮容易误触）。
            // 控件与点击逻辑保留，后续需要可从设置里恢复入口。
            RefreshCurrentChatButton.Visibility = Visibility.Collapsed;
        }

        public void SetCurrentChatRefreshEnabled(bool enabled)
        {
            RefreshCurrentChatButton.IsEnabled = enabled;
        }

        private void SetTopBarColor(string sessionKind = null)
        {
            _activeTopBarSessionKind = sessionKind;
            if (string.Equals(sessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
            {
                Windows11VisualStyleService.SetPageHeaderBackground(TopBar, ResolveTopBarBrush("SavedTemporaryChatBrush"));
            }
            else if (string.Equals(sessionKind, "temporary", StringComparison.OrdinalIgnoreCase))
            {
                Windows11VisualStyleService.SetPageHeaderBackground(TopBar, ResolveTopBarBrush("ClassicTemporaryChatBrush"));
            }
            else
            {
                Windows11VisualStyleService.SetPageHeaderBackground(TopBar, ResolveTopBarBrush("SystemControlBackgroundChromeMediumBrush"));
            }
            ApplyMobileStatusBarTint();
        }

        /// <summary>
        /// 移动端默认让系统状态栏跟随顶栏；WP 个性化设置可覆盖为独立颜色。
        /// PC 的标题栏用 ApplicationView.TitleBar 定制，
        /// 移动端状态栏是 StatusBar（两套 API）。WP 没有系统标题栏，页内顶栏常驻在状态栏下方，
        /// 同色后顶部视觉连成一体，不会出现两块颜色断层。
        /// StatusBar 属于 Windows Mobile 扩展 API 集，桌面目标不引用该类型，
        /// 因此用反射调用（非移动端不会执行到），避免为编译期引入移动扩展引用。
        /// </summary>
        private void ApplyMobileStatusBarTint()
        {
            try
            {
                if (!DeviceCompatibilityService.IsWindowsMobile)
                    return;

                Type statusBarType = Type.GetType("Windows.UI.ViewManagement.StatusBar, Windows")
                    ?? typeof(Windows.UI.ViewManagement.ApplicationView).GetTypeInfo().Assembly.GetType("Windows.UI.ViewManagement.StatusBar");
                if (statusBarType == null)
                    return;

                MethodInfo getForCurrentView = statusBarType.GetMethod(
                    "GetForCurrentView",
                    BindingFlags.Public | BindingFlags.Static);
                object statusBar = getForCurrentView?.Invoke(null, null);
                if (statusBar == null)
                    return;

                Color background = GetMobileStatusBarBackgroundColor();
                double luminance = 0.299 * background.R + 0.587 * background.G + 0.114 * background.B;
                Color foreground = luminance > 160 ? Colors.Black : Colors.White;
                statusBarType.GetProperty("BackgroundColor")?.SetValue(statusBar, background);
                statusBarType.GetProperty("BackgroundOpacity")?.SetValue(statusBar, 1.0);
                statusBarType.GetProperty("ForegroundColor")?.SetValue(statusBar, foreground);
            }
            catch
            {
            }
        }

        public void RefreshMobileStatusBarTint()
        {
            ApplyMobileStatusBarTint();
        }

        private Color GetMobileStatusBarBackgroundColor()
        {
            if (AccentColorService.TryParseColor(ServerConfig.GetMobileStatusBarColor(), out Color customColor))
                return Color.FromArgb(255, customColor.R, customColor.G, customColor.B);

            SolidColorBrush brush = TopBar.Background as SolidColorBrush;
            if (brush == null || brush.Color.A == 0)
            {
                string fallbackKey = string.Equals(_activeTopBarSessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase)
                    ? "SavedTemporaryChatBrush"
                    : string.Equals(_activeTopBarSessionKind, "temporary", StringComparison.OrdinalIgnoreCase)
                        ? "ClassicTemporaryChatBrush"
                        : null;
                brush = (fallbackKey == null ? _defaultTopBarBackground : ResolveTopBarBrush(fallbackKey)) as SolidColorBrush;
            }

            if (brush == null || brush.Color.A == 0)
            {
                brush = ResolveTopBarBrush("SystemControlBackgroundChromeMediumBrush") as SolidColorBrush
                    ?? _defaultTopBarBackground as SolidColorBrush;
            }

            if (brush != null && brush.Color.A > 0)
                return Color.FromArgb(255, brush.Color.R, brush.Color.G, brush.Color.B);

            return AppThemeService.IsDarkThemeActive()
                ? Color.FromArgb(255, 32, 32, 32)
                : Color.FromArgb(255, 243, 243, 243);
        }

        private string _activeTopBarSessionKind;

        private Brush ResolveTopBarBrush(string key)
        {
            try
            {
                object value = Resources[key];
                if (value is Brush)
                    return (Brush)value;
            }
            catch { }

            try
            {
                return Application.Current.Resources[key] as Brush;
            }
            catch { }

            return null;
        }

        private void MainPage_ActualThemeChanged(FrameworkElement sender, object args)
        {
            SetTopBarColor(_activeTopBarSessionKind);
        }

        private void LoadUserInfo()
        {
            try
            {
                string username = ServerConfig.GetUsername();
                if (!string.IsNullOrEmpty(username))
                {
                    UsernameTextBlock.Text = username;
                }

                LoadUserAvatar();
            }
            catch { }
        }

        private void LoadUserAvatar()
        {
            string scope = ServerConfig.GetCacheScope();
            string origin = ServerConfig.GetServerUrl();
            string avatar = ServerConfig.GetAvatarUrl();
            _userAvatarPresenter.Show(origin, avatar, ServerConfig.GetUsername(), () =>
                !_isNavigatedAway && scope == ServerConfig.GetCacheScope() &&
                origin == ServerConfig.GetServerUrl() && avatar == ServerConfig.GetAvatarUrl(), scope);
        }

        public void RefreshUserAvatar()
        {
            LoadUserInfo();
        }

        public void NotifyUnviewedAiReply(string sessionId)
        {
            ReplyNotificationService.NotifyUnviewedReply(sessionId);
            UpdateUnreadReplyIndicator();
            RefreshUnreadRows(sessionId);
        }

        public void MarkChatReplyRead(string sessionId)
        {
            ReplyNotificationService.MarkReplyRead(sessionId);
            UpdateUnreadReplyIndicator();
            RefreshUnreadRows(sessionId);
        }

        public void RefreshReplyNotificationIndicators()
        {
            UpdateUnreadReplyIndicator();
            RefreshSessionList(SearchBox.Text);
        }

        public void ShowWelcomeAfterSessionDeleted(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId) || !string.Equals(_activeSessionId, sessionId, StringComparison.Ordinal))
                return;

            _activeSessionId = null;
            UpdateSessionSelectionVisuals();
            ShowEmptyNewChat();
        }

        private void UpdateUnreadReplyIndicator()
        {
            UnreadReplyIndicator.Visibility = ServerConfig.GetReplyUnreadBadgeEnabled() && ReplyNotificationService.HasUnreadReplies()
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private ScrollViewer GetSidebarScrollViewer()
        {
            if (!UiStyleService.IsMdl2) return SidebarScrollViewer;
            for (DependencyObject element = Mdl2SessionList.ItemsPanelRoot; element != null; element = VisualTreeHelper.GetParent(element))
                if (element is ScrollViewer viewer) return viewer;
            return null;
        }

        private void RefreshSessionList(string filter = "", bool refreshPinned = true, bool preserveScrollPosition = false)
        {
            ScrollViewer scrollViewer = preserveScrollPosition ? GetSidebarScrollViewer() : null;
            double scrollOffset = scrollViewer?.VerticalOffset ?? 0;
            // A partial folder update cannot complete an earlier failed full sidebar paint.
            refreshPinned = refreshPinned || _sessionListNeedsRefresh;
            _sessionListNeedsRefresh = true;
            try
            {
                _isRefreshingSessionList = true;
                if (UiStyleService.IsMdl2)
                {
                    RefreshMdl2Sidebar(filter);
                    _sessionListNeedsRefresh = false;
                    return;
                }
                SessionListView.Items.Clear();
                if (refreshPinned) PinnedSessionListView.Items.Clear();
                CustomLocalSessionListView.Items.Clear();
                FolderListPanel.Children.Clear();
                ClearSidebarIndexesForOwner(SessionListView);
                ClearSidebarIndexesForOwner(CustomLocalSessionListView);
                ClearSidebarIndexesForOwner(FolderListPanel);
                if (refreshPinned) ClearSidebarIndexesForOwner(PinnedSessionListView);
                foreach (var state in _folderVisuals.Values) state.PopulationVersion++;
                _folderVisuals.Clear();

                var officialSessions = _sessions.Where(session => !CustomLocalChatService.IsLocalSession(session)).ToList();
                var filtered = string.IsNullOrEmpty(filter)
                    ? officialSessions
                    : officialSessions.Where(session => session.Title != null && session.Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                RefreshFolderList(filter);

                var uncategorizedSessions = filtered.Where(session => !IsSessionInAnyFolder(session.Id)).ToList();
                var pinnedSessions = filtered.Where(session => session.IsPinned).ToList();
                var regularSessions = uncategorizedSessions.Where(session => !session.IsPinned).ToList();

                if (refreshPinned)
                {
                    foreach (var session in pinnedSessions)
                        PinnedSessionListView.Items.Add(CreateSessionListItem(session, PinnedSessionListView));
                    PinnedSectionHeader.Visibility = pinnedSessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    PinnedSessionListView.Visibility = pinnedSessions.Count > 0 && _arePinnedSessionsExpanded ? Visibility.Visible : Visibility.Collapsed;
                    PinnedSessionCountText.Text = pinnedSessions.Count.ToString();
                    PinnedSectionChevron.Glyph = _arePinnedSessionsExpanded ? "\uE70D" : "\uE76C";
                }

                UncategorizedSectionHeaderButton.Visibility = regularSessions.Count > 0 || (pinnedSessions.Count == 0 && FolderListPanel.Children.Count == 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                UncategorizedSessionCountText.Text = regularSessions.Count.ToString();
                UncategorizedSectionChevron.Glyph = _areUncategorizedSessionsExpanded ? "\uE70D" : "\uE76C";
                SessionListView.Visibility = _areUncategorizedSessionsExpanded ? Visibility.Visible : Visibility.Collapsed;
                AddDatedSessionItems(SessionListView, regularSessions);

                RefreshCustomLocalSessionList(filter);
                ApplySidebarTextSizes(SidebarPanel, GetSidebarMenuFontScale());
                _sessionListNeedsRefresh = false;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("sessions", "sidebar_render_failed", 0, ex.HResult);
            }
            finally
            {
                _isRefreshingSessionList = false;
                if (!_sessionListNeedsRefresh && scrollOffset > 0)
                {
                    scrollViewer.UpdateLayout();
                    scrollViewer.ChangeView(null, Math.Min(scrollOffset, scrollViewer.ScrollableHeight), null, true);
                }
            }
        }

        public async System.Threading.Tasks.Task RefreshCustomLocalSessionsAsync()
        {
            try
            {
                var sessions = await CustomLocalChatService.Instance.GetSessionsAsync();
                bool changed = !SessionListsEqual(_customLocalSessions, sessions);
                _customLocalSessions = sessions.Where(session => !_sessions.Any(cloud => cloud.Id == session.Id)).ToList();
                if (changed)
                    RefreshSessionList(SearchBox?.Text, preserveScrollPosition: true);
            }
            catch
            {
            }
        }

        private void RefreshCustomLocalSessionList(string filter)
        {
            ClearSidebarIndexesForOwner(CustomLocalSessionListView);
            if (!ServerConfig.GetCustomApiLocalChatSavingEnabled())
            {
                CustomLocalSectionHeaderButton.Visibility = Visibility.Collapsed;
                CustomLocalSessionListView.Visibility = Visibility.Collapsed;
                CustomLocalSessionListView.Items.Clear();
                return;
            }

            var localSessions = _customLocalSessions.Where(CustomLocalChatService.IsLocalSession).ToList();
            var sessions = string.IsNullOrEmpty(filter)
                ? localSessions
                : localSessions.Where(session => (session.Title ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            CustomLocalSectionHeaderButton.Visibility = sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CustomLocalSessionCountText.Text = sessions.Count.ToString();
            CustomLocalSectionChevron.Glyph = _areCustomLocalSessionsExpanded ? "\uE70D" : "\uE76C";
            CustomLocalSessionListView.Items.Clear();
            CustomLocalSessionListView.Visibility = sessions.Count > 0 && _areCustomLocalSessionsExpanded ? Visibility.Visible : Visibility.Collapsed;
            AddDatedSessionItems(CustomLocalSessionListView, sessions);
        }

        private bool IsSessionInAnyFolder(string sessionId)
        {
            return !string.IsNullOrEmpty(sessionId) && _folders.Any(folder =>
                folder.Sessions != null && folder.Sessions.Any(session => session.Id == sessionId));
        }

        private void RefreshFolderList(string filter)
        {
            FolderListPanel.Children.Clear();
            FolderSectionChevron.Glyph = _areFoldersExpanded ? "\uE70D" : "\uE76C";
            FolderSectionCountText.Text = _folders.Count.ToString();
            NewFolderButton.Visibility = _areFoldersExpanded && !_isCreatingFolder ? Visibility.Visible : Visibility.Collapsed;
            FolderListPanel.Visibility = _areFoldersExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (_isCreatingFolder)
                FolderListPanel.Children.Add(CreateNewFolderControl());

            foreach (var folder in _folders)
            {
                var sessions = (folder.Sessions ?? new List<SessionInfo>())
                    .Where(session => string.IsNullOrEmpty(filter) ||
                        (session.Title ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
                bool folderNameMatches = !string.IsNullOrEmpty(filter) &&
                    (folder.Name ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!string.IsNullOrEmpty(filter) && !folderNameMatches && sessions.Count == 0)
                    continue;
                var displayedSessions = folderNameMatches ? folder.Sessions ?? new List<SessionInfo>() : sessions;
                FolderListPanel.Children.Add(CreateFolderControl(folder, displayedSessions));
            }
        }

        private UIElement CreateNewFolderControl()
        {
            var grid = new Grid { Margin = new Thickness(4, 0, 4, 2), Height = 34 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 14,
                Margin = new Thickness(4, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            var nameBox = new TextBox
            {
                PlaceholderText = UiText.T("文件夹名称"),
                MaxLength = 80,
                VerticalAlignment = VerticalAlignment.Center
            };
            var action = new FolderCreateAction { NameBox = nameBox };
            nameBox.Tag = action;
            nameBox.KeyDown += NewFolderNameBox_KeyDown;
            nameBox.Loaded += (sender, args) => nameBox.Focus(FocusState.Programmatic);
            Grid.SetColumn(nameBox, 1);
            grid.Children.Add(nameBox);

            var actionPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var createButton = new Button
            {
                Content = "\uE73E",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Tag = action
            };
            ToolTipService.SetToolTip(createButton, UiText.T("创建文件夹"));
            createButton.Click += CreateFolderButton_Click;
            actionPanel.Children.Add(createButton);
            var cancelButton = new Button
            {
                Content = "\uE711",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(cancelButton, UiText.T("取消新建文件夹"));
            cancelButton.Click += CancelNewFolderButton_Click;
            actionPanel.Children.Add(cancelButton);
            Grid.SetColumn(actionPanel, 2);
            grid.Children.Add(actionPanel);
            return grid;
        }

        private UIElement CreateFolderControl(ChatFolder folder, IList<SessionInfo> displayedSessions)
        {
            var folderContainer = new StackPanel();
            var header = new Grid { Margin = new Thickness(4, 0, 4, 0), Height = 34 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var headerContentGrid = new Grid { Margin = new Thickness(2, 0, 0, 0) };
            headerContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var folderChevron = new FontIcon
            {
                Glyph = folder.IsExpanded ? "\uE70D" : "\uE76C",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Width = 26,
                VerticalAlignment = VerticalAlignment.Center
            };
            headerContentGrid.Children.Add(folderChevron);
            var folderIcon = new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 14,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(folderIcon, 1);
            headerContentGrid.Children.Add(folderIcon);
            var folderName = new TextBlock
            {
                Text = folder.Name,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(folderName, 2);
            headerContentGrid.Children.Add(folderName);
            var count = new TextBlock
            {
                Text = folder.SessionCount.ToString(),
                FontSize = 12,
                Foreground = new SolidColorBrush(Colors.Gray),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(count, 3);
            headerContentGrid.Children.Add(count);

            if (string.Equals(_renamingFolderId, folder.Id, StringComparison.Ordinal))
            {
                folderName.Visibility = Visibility.Collapsed;
                count.Visibility = Visibility.Collapsed;
                var nameBox = new TextBox
                {
                    Text = folder.Name,
                    MaxLength = 80,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var renameAction = new FolderRenameAction { Folder = folder, NameBox = nameBox };
                nameBox.Tag = renameAction;
                nameBox.KeyDown += FolderRenameNameBox_KeyDown;
                nameBox.Loaded += (sender, args) =>
                {
                    nameBox.Focus(FocusState.Programmatic);
                    nameBox.SelectAll();
                };
                Grid.SetColumn(nameBox, 2);
                headerContentGrid.Children.Add(nameBox);

                var actionPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var saveButton = new Button
                {
                    Content = "\uE73E",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13,
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Tag = renameAction
                };
                ToolTipService.SetToolTip(saveButton, UiText.T("保存文件夹名称"));
                saveButton.Click += SaveFolderRenameButton_Click;
                actionPanel.Children.Add(saveButton);
                var cancelButton = new Button
                {
                    Content = "\uE711",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13,
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Tag = folder
                };
                ToolTipService.SetToolTip(cancelButton, UiText.T("取消重命名"));
                cancelButton.Click += CancelFolderRenameButton_Click;
                actionPanel.Children.Add(cancelButton);
                Grid.SetColumn(actionPanel, 3);
                headerContentGrid.Children.Add(actionPanel);
                Grid.SetColumn(headerContentGrid, 0);
                header.Children.Add(headerContentGrid);
            }
            else
            {
                var headerContent = new Button
                {
                    Content = headerContentGrid,
                    Tag = folder,
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Background = GetFolderHeaderBackground(folder),
                    BorderThickness = new Thickness(0)
                };
                Windows11VisualStyleService.StyleRoundedControl(headerContent);
                ToolTipService.SetToolTip(headerContent, folder.IsExpanded ? UiText.T("收起文件夹") : UiText.T("展开文件夹"));
                headerContent.Click += FolderHeaderButton_Click;
                headerContent.PointerEntered += FolderHeaderButton_PointerEntered;
                headerContent.PointerExited += FolderHeaderButton_PointerExited;
                Grid.SetColumn(headerContent, 0);
                header.Children.Add(headerContent);
            }

            var moreButton = new Button
            {
                Content = "\uE712",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Tag = folder
            };
            ToolTipService.SetToolTip(moreButton, UiText.T("文件夹选项"));
            moreButton.Flyout = CreateFolderFlyout(folder);
            Grid.SetColumn(moreButton, 1);
            header.Children.Add(moreButton);
            folderContainer.Children.Add(header);

            var conversationScrollViewer = new Border { Visibility = Visibility.Collapsed };
            folderContainer.Children.Add(conversationScrollViewer);
            RegisterFolderVisual(folder, folderChevron, conversationScrollViewer, displayedSessions);

            return folderContainer;
        }

        private Brush GetFolderHeaderBackground(ChatFolder folder)
        {
            return new SolidColorBrush(Colors.Transparent);
        }

        private void FolderHeaderButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            var button = sender as Button;
            if (button?.Tag is ChatFolder folder && !folder.IsExpanded)
                button.Background = (Brush)Resources["SessionItemPointerOverBrush"];
        }

        private void FolderHeaderButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            var button = sender as Button;
            if (button?.Tag is ChatFolder folder)
                button.Background = GetFolderHeaderBackground(folder);
        }

        private void AddDatedSessionItems(ListView list, IEnumerable<SessionInfo> sessions)
        {
            DateTime now = DateTime.Now;
            string lastGroup = null;
            foreach (var session in sessions.OrderByDescending(item => SessionDateHelper.GetLocalDate(item.UpdatedAt, item.CreatedAt)))
            {
                string group = SessionDateHelper.GetGroupLabel(SessionDateHelper.GetLocalDate(session.UpdatedAt, session.CreatedAt), now, UiText.IsEnglish);
                if (group != lastGroup)
                {
                    list.Items.Add(new ListViewItem
                    {
                        IsHitTestVisible = false,
                        IsTabStop = false,
                        MinHeight = 0,
                        Padding = new Thickness(8, 10, 8, 4),
                        Background = new SolidColorBrush(Colors.Transparent),
                        Content = new TextBlock
                        {
                            Text = group,
                            FontSize = 12,
                            Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseMediumBrush"]
                        }
                    });
                    lastGroup = group;
                }
                list.Items.Add(CreateSessionListItem(session, list));
            }
        }

        private ListViewItem CreateSessionListItem(SessionInfo session, object owner = null)
        {
            bool isSavedTemporary = string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase);
            var grid = CreateSessionContent(session, false, owner);
            var item = new ListViewItem
            {
                Content = grid,
                Tag = session,
                Background = GetSessionBackground(session, isSavedTemporary)
            };
            Windows11VisualStyleService.StyleRoundedControl(item);
            RegisterSidebarRow(session.Id, item, owner);
            return item;
        }

        private UIElement CreateFolderSessionControl(SessionInfo session)
        {
            bool isSavedTemporary = string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase);
            var sessionBorder = new Border
            {
                Margin = new Thickness(28, 1, 4, 1),
                Background = GetSessionBackground(session, isSavedTemporary),
                Tag = session,
                Child = CreateSessionContent(session, true, FolderListPanel),
                CornerRadius = Windows11VisualStyleService.IsEnabled ? new CornerRadius(8) : new CornerRadius(0)
            };
            sessionBorder.PointerEntered += FolderSessionBorder_PointerEntered;
            sessionBorder.PointerExited += FolderSessionBorder_PointerExited;
            sessionBorder.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(FolderSessionBorder_PointerPressed), true);
            sessionBorder.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(FolderSessionBorder_PointerReleased), true);
            sessionBorder.PointerCanceled += FolderSessionBorder_PointerExited;
            sessionBorder.PointerCaptureLost += FolderSessionBorder_PointerExited;
            RegisterSidebarRow(session.Id, sessionBorder, FolderListPanel);
            return sessionBorder;
        }

        private void FolderSessionBorder_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            var border = sender as Border;
            var session = border?.Tag as SessionInfo;
            if (border != null && session != null && session.Id != _activeSessionId)
                border.Background = (Brush)Resources["SessionItemPointerOverBrush"];
        }

        private void FolderSessionBorder_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Border border && (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || e.GetCurrentPoint(border).Properties.IsLeftButtonPressed))
                border.Background = (Brush)Application.Current.Resources["SystemControlHighlightListAccentMediumBrush"];
        }

        private void FolderSessionBorder_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            FolderSessionBorder_PointerExited(sender, e);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && sender is Border border)
            {
                var position = e.GetCurrentPoint(border).Position;
                if (position.X >= 0 && position.Y >= 0 && position.X < border.ActualWidth && position.Y < border.ActualHeight)
                    FolderSessionBorder_PointerEntered(sender, e);
            }
        }

        private void FolderSessionBorder_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            var border = sender as Border;
            var session = border?.Tag as SessionInfo;
            if (border != null && session != null)
            {
                bool isSavedTemporary = string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase);
                border.Background = GetSessionBackground(session, isSavedTemporary);
            }
        }

        private Brush GetSessionBackground(SessionInfo session, bool isSavedTemporary)
        {
            if (session.Id == _activeSessionId)
                return GetMenuSelectedBackground();
            return new SolidColorBrush(Colors.Transparent);
        }

        private static Brush GetMenuSelectedBackground()
        {
            return (Brush)Application.Current.Resources["SystemControlHighlightListAccentLowBrush"];
        }

        private Grid CreateSessionContent(SessionInfo session, bool openOnClick, object owner)
        {
            var grid = new Grid { Height = 34 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            bool isUnread = ServerConfig.GetReplyUnreadBadgeEnabled() && ReplyNotificationService.IsReplyUnread(session.Id);
            var titleContent = new Grid();
            titleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var unreadIndicator = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(Color.FromArgb(255, 232, 17, 35)),
                Margin = new Thickness(8, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = isUnread ? Visibility.Visible : Visibility.Collapsed
            };
            titleContent.Children.Add(unreadIndicator);
            var titleText = new TextBlock
            {
                Text = session.Title ?? UiText.T("新对话"),
                FontSize = 13 * GetSidebarMenuFontScale(),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 0, 0)
            };
            if (isUnread)
                titleText.Margin = new Thickness(0);
            Grid.SetColumn(titleText, 1);
            titleContent.Children.Add(titleText);
            RegisterUnreadIndicator(session.Id, unreadIndicator, titleText, owner);
            if (openOnClick)
            {
                var titleButton = new Button
                {
                    Content = titleContent,
                    Tag = session,
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0)
                };
                titleButton.Click += OpenSessionButton_Click;
                grid.Children.Add(titleButton);
            }
            else
            {
                grid.Children.Add(titleContent);
            }

            var moreButton = new Button
            {
                Content = "\uE712",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Tag = session,
                Flyout = CreateSessionFlyout(session)
            };
            ToolTipService.SetToolTip(moreButton, UiText.T("对话选项"));

            // 使用过本地电脑的会话：三个点左侧显示电脑图标（官方/第三方/本地会话均适用）。
            // 本地设置只在本机有效，服务端字段保证重启/换设备后标识不消失。
            bool usedWorkingDirectory = LocalComputerService.HasSessionUsedWorkingDirectory(session.Id)
                || session.LocalComputerUsed;
            var workDirectoryIcon = new FontIcon
            {
                Glyph = "\uE968",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = usedWorkingDirectory ? Visibility.Visible : Visibility.Collapsed
            };
            ToolTipService.SetToolTip(workDirectoryIcon, string.IsNullOrWhiteSpace(session.WorkingDirectory)
                ? UiText.T("此对话使用过 Agent 模式")
                : UiText.T("此对话使用过 Agent 模式\n最近工作目录：") + session.WorkingDirectory);

            var rightPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            string timestamp = SessionDateHelper.GetTimeLabel(SessionDateHelper.GetLocalDate(session.UpdatedAt, session.CreatedAt), DateTime.Now);
            if (!string.IsNullOrEmpty(timestamp))
                rightPanel.Children.Add(new TextBlock
                {
                    Text = timestamp,
                    FontSize = 11,
                    Margin = new Thickness(6, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseMediumBrush"]
                });
            rightPanel.Children.Add(workDirectoryIcon);
            rightPanel.Children.Add(moreButton);
            Grid.SetColumn(rightPanel, 1);
            grid.Children.Add(rightPanel);

            // 右键（触屏长按）整行对话：弹出与右侧三个点相同的菜单
            grid.Tag = session;
            grid.RightTapped += SessionContent_RightTapped;
            return grid;
        }

        /// <summary>右键侧边栏对话：弹出与右侧三个点相同的菜单，位置跟随指针。</summary>
        private void SessionContent_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            try
            {
                var element = sender as FrameworkElement;
                var session = element?.Tag as SessionInfo;
                if (element == null || session == null)
                    return;

                var flyout = CreateSessionFlyout(session);
                flyout.ShowAt(element, e.GetPosition(element));
                e.Handled = true;
            }
            catch
            {
            }
        }

        private MenuFlyout CreateFolderFlyout(ChatFolder folder)
        {
            var flyout = new MenuFlyout();
            UserActivityUi.TrackMenu(flyout, this);
            var renameItem = new MenuFlyoutItem { Text = UiText.T("重命名"), Tag = folder };
            renameItem.Click += RenameFolderMenuItem_Click;
            var deleteItem = new MenuFlyoutItem { Text = UiText.T("删除文件夹"), Tag = folder };
            deleteItem.Click += DeleteFolderMenuItem_Click;
            flyout.Items.Add(renameItem);
            flyout.Items.Add(deleteItem);
            Windows11VisualStyleService.StyleMenuFlyout(flyout);
            return flyout;
        }

        private void FolderSectionHeaderButton_Click(object sender, RoutedEventArgs e)
        {
            _areFoldersExpanded = !_areFoldersExpanded;
            ServerConfig.SetFoldersExpanded(_areFoldersExpanded);
            NewFolderButton.Visibility = _areFoldersExpanded && !_isCreatingFolder ? Visibility.Visible : Visibility.Collapsed;
            UpdateTopLevelSection(FolderListPanel, FolderSectionChevron, _areFoldersExpanded);
            foreach (var state in _folderVisuals.Values)
            {
                state.PopulationVersion++;
                if (_areFoldersExpanded) UpdateFolderVisual(state, false);
            }
        }

        private void UncategorizedSectionHeaderButton_Click(object sender, RoutedEventArgs e)
        {
            _areUncategorizedSessionsExpanded = !_areUncategorizedSessionsExpanded;
            if (_areUncategorizedSessionsExpanded)
            {
                if (ServerConfig.GetUncategorizedConversationHeightMode() == "collapsed")
                    ServerConfig.SetUncategorizedConversationHeightMode(ServerConfig.GetUncategorizedConversationHeightPreviousMode());
            }
            else
                ServerConfig.SetUncategorizedConversationHeightMode("collapsed");
            UpdateTopLevelSection(SessionListView, UncategorizedSectionChevron, _areUncategorizedSessionsExpanded);
        }

        private void CustomLocalSectionHeaderButton_Click(object sender, RoutedEventArgs e)
        {
            _areCustomLocalSessionsExpanded = !_areCustomLocalSessionsExpanded;
            UpdateTopLevelSection(CustomLocalSessionListView, CustomLocalSectionChevron, _areCustomLocalSessionsExpanded);
        }

        public async System.Threading.Tasks.Task ImportCrfFileAsync(StorageFile file)
        {
            if (file == null || _isImportingCrfFile)
                return;

            _isImportingCrfFile = true;
            try
            {
                CrfConversation crf = await CrfConversationService.ImportAsync(file);
                if (crf == null || crf.Messages == null || crf.Messages.Count == 0)
                    throw new InvalidOperationException(UiText.T("CRF 文件中没有可导入的消息。"));

                bool isThirdPartySource = CrfConversationService.IsThirdPartySource(crf.Source);
                bool importAsThirdParty = isThirdPartySource;
                if (!isThirdPartySource && crf.SignatureStatus != CrfSignatureStatus.Verified)
                {
                    CrfTamperedImportAction action = await ConfirmUnverifiedOfficialCrfImportAsync();
                    if (action != CrfTamperedImportAction.ImportAsThirdParty)
                        return;
                    importAsThirdParty = true;
                }
                else if (crf.SignatureStatus == CrfSignatureStatus.Tampered)
                {
                    CrfTamperedImportAction action = await ConfirmTamperedCrfImportAsync();
                    if (action != CrfTamperedImportAction.ImportAsThirdParty)
                        return;
                }

                string importModel = importAsThirdParty
                    ? GetThirdPartyImportModel(crf.Model)
                    : crf.Model;

                SessionInfo session;
                if (!importAsThirdParty)
                {
                    string importScope = ServerConfig.GetCacheScope();
                    string sessionId = await ChatService.Instance.CreateSessionAsync(crf.Title, importModel, "chat");
                    if (string.IsNullOrWhiteSpace(sessionId))
                        throw new InvalidOperationException(UiText.T("无法创建官方对话。"));

                    session = new SessionInfo
                    {
                        Id = sessionId,
                        Title = string.IsNullOrWhiteSpace(crf.Title) ? UiText.T("导入的官方对话") : crf.Title,
                        Model = importModel,
                        SessionKind = ChatService.ImportedOfficialSessionKind,
                        UpdatedAt = DateTimeOffset.UtcNow.ToString("o")
                    };
                    await PersistImportedOfficialMessagesAsync(importScope, session.Id, crf.Messages);
                    _sessions.Insert(0, session);
                    ChatService.Instance.SaveSessionsToCache(_sessions);
                }
                else
                {
                    ServerConfig.SetCustomApiLocalChatSavingEnabled(true);
                    session = await CustomLocalChatService.Instance.ImportSessionAsync(crf.Title, importModel, crf.Messages);
                }
                if (session == null)
                    throw new InvalidOperationException(UiText.T("无法创建本地新对话。"));

                if (!string.IsNullOrWhiteSpace(crf.WorkDirectory))
                    await RestoreImportedWorkingDirectoryAsync(session, crf.WorkDirectory);

                if (CustomLocalChatService.IsLocalSession(session))
                    await RefreshCustomLocalSessionsAsync();
                else
                    RefreshSessionList(SearchBox?.Text);
                OpenImportedSession(session);
                await ShowStorageMessageAsync(UiText.T("导入成功"), GetCrfSignatureStatusText(crf, importAsThirdParty));
            }
            catch (Exception ex)
            {
                await ShowStorageMessageAsync(UiText.T("导入失败"), ex.Message);
            }
            finally
            {
                _isImportingCrfFile = false;
            }
        }

        private static async Task PersistImportedOfficialMessagesAsync(string scope, string sessionId, List<ChatMessage> messages)
        {
            if (string.IsNullOrWhiteSpace(scope) || !string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
                throw new InvalidOperationException(UiText.T("导入过程中账户或服务器已改变，未完成导入，请切回原账户后重试。"));

            // An imported official conversation has no server-side message body to recover from.
            bool persisted = await ChatService.Instance.SaveSessionMessagesToCacheWithResultAsync(sessionId, messages);
            if (!string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
                throw new InvalidOperationException(UiText.T("导入过程中账户或服务器已改变，未完成导入，请切回原账户后重试。"));
            if (!persisted)
                throw new InvalidOperationException(UiText.T("未能完整保存导入的消息，未完成导入。原始 CRF 文件未被修改，请检查本地存储空间，稍后重试。"));
        }

        private async System.Threading.Tasks.Task RestoreImportedWorkingDirectoryAsync(SessionInfo session, string workDirectory)
        {
            if (!LocalComputerService.IsSupported || string.IsNullOrWhiteSpace(session?.Id) || string.IsNullOrWhiteSpace(workDirectory))
                return;

            try
            {
                int generation = ServerConfig.AuthGeneration;
                var dialog = new ContentDialog
                {
                    Title = UiText.Get("选择 Agent 工作目录？", "Choose an Agent working folder?", "選擇 Agent 工作目錄？"),
                    Content = UiText.Get("文件中的路径不会自动授权。可以在本机选择文件夹，也可以跳过。", "The imported path does not grant access. Choose a folder on this device or skip this step.", "檔案中的路徑不會自動授權。可以在本機選擇資料夾，也可以略過。"),
                    PrimaryButtonText = UiText.T("选择文件夹"),
                    SecondaryButtonText = UiText.T("忽略"),
                    DefaultButton = ContentDialogButton.Secondary
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && generation == ServerConfig.AuthGeneration)
                {
                    StorageFolder picked = await LocalComputerService.Instance.PickWorkingDirectoryAsync();
                    if (picked != null && generation == ServerConfig.AuthGeneration)
                        LocalComputerService.Instance.SaveWorkingDirectory(session.Id, picked);
                }
            }
            catch
            {
            }
        }

        private static async System.Threading.Tasks.Task<CrfTamperedImportAction> ConfirmTamperedCrfImportAsync()
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("CRF 文件可能已被篡改"),
                Content = UiText.T("文件签名验证失败。为避免将被修改的内容识别为官方对话，只能将其导入至第三方 AI 本地对话。"),
                PrimaryButtonText = UiText.T("导入至第三方 AI"),
                CloseButtonText = UiText.T("取消导入"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? CrfTamperedImportAction.ImportAsThirdParty
                : CrfTamperedImportAction.Cancel;
        }

        private static async System.Threading.Tasks.Task<CrfTamperedImportAction> ConfirmUnverifiedOfficialCrfImportAsync()
        {
            var dialog = new ContentDialog
            {
                Title = UiText.T("无法验证 CRF 来源"),
                Content = UiText.T("无法验证此CRF的来源，您可将其导入第三方模型对话或终止导入。"),
                PrimaryButtonText = UiText.T("导入第三方模型对话"),
                CloseButtonText = UiText.T("终止导入"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? CrfTamperedImportAction.ImportAsThirdParty
                : CrfTamperedImportAction.Cancel;
        }

        private static string GetCrfSignatureStatusText(CrfConversation crf, bool importedAsThirdParty)
        {
            if (crf.SignatureStatus == CrfSignatureStatus.Verified)
            {
                if (CrfConversationService.IsThirdPartySource(crf.Source))
                    return UiText.T("✓ 官方导出 · 内容未被篡改");

                try
                {
                    string exportedAt = DateTimeOffset.FromUnixTimeSeconds(crf.SignatureTimestamp).ToLocalTime().ToString("g");
                    return UiText.T("✓ 官方认证 · 导出于 ") + exportedAt;
                }
                catch
                {
                    return UiText.T("✓ 官方认证");
                }
            }
            if (importedAsThirdParty && !CrfConversationService.IsThirdPartySource(crf.Source))
                return UiText.T("无法验证来源 · 已导入至第三方 AI 本地对话。");
            if (crf.SignatureStatus == CrfSignatureStatus.Unavailable)
                return UiText.T("未认证 · 当前无法完成验签，对话已正常导入。");
            if (crf.SignatureStatus == CrfSignatureStatus.Tampered)
                return UiText.T("签名验证失败 · 已导入至第三方 AI 本地对话。");
            return UiText.T("未认证 · 对话已正常导入。");
        }

        private static string GetThirdPartyImportModel(string model)
        {
            if (CustomApiConfig.IsCustomModelId(model) && CustomApiConfig.HasValidConfiguration(model))
                return model;

            CustomApiConfig configuredApi = CustomApiConfig.GetAll().FirstOrDefault(api => api.IsConfigured);
            return configuredApi?.ModelId ?? CustomApiConfig.ModelIdPrefix + "unconfigured";
        }

        private void PinnedSectionHeaderButton_Click(object sender, RoutedEventArgs e)
        {
            _arePinnedSessionsExpanded = !_arePinnedSessionsExpanded;
            if (_arePinnedSessionsExpanded)
            {
                if (ServerConfig.GetPinnedConversationHeightMode() == "collapsed")
                    ServerConfig.SetPinnedConversationHeightMode(ServerConfig.GetPinnedConversationHeightPreviousMode());
            }
            else
                ServerConfig.SetPinnedConversationHeightMode("collapsed");
            UpdateTopLevelSection(PinnedSessionListView, PinnedSectionChevron, _arePinnedSessionsExpanded);
        }

        private void NewFolderButton_Click(object sender, RoutedEventArgs e)
        {
            if (ServerConfig.GetFolderNamingMode() == "dialog")
            {
                ShowCreateFolderDialogAsync();
                return;
            }
            if (UiStyleService.IsMdl2)
            {
                ShowMdl2FolderEditor(null);
                return;
            }

            _isCreatingFolder = true;
            RefreshSessionList(SearchBox.Text);
        }

        private async void ShowCreateFolderDialogAsync()
        {
            var nameBox = new TextBox { PlaceholderText = UiText.T("文件夹名称"), MaxLength = 80 };
            var dialog = new ContentDialog
            {
                Title = UiText.T("新建文件夹"),
                Content = nameBox,
                PrimaryButtonText = UiText.T("创建"),
                CloseButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await CreateFolderAsync(nameBox.Text);
        }

        private async void CreateFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var action = (sender as Button)?.Tag as FolderCreateAction;
            if (action?.NameBox == null)
                return;

            await CreateFolderAsync(action.NameBox.Text);
        }

        private async void NewFolderNameBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            var action = (sender as TextBox)?.Tag as FolderCreateAction;
            if (action?.NameBox == null)
                return;

            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await CreateFolderAsync(action.NameBox.Text);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CancelNewFolder();
            }
        }

        private void CancelNewFolderButton_Click(object sender, RoutedEventArgs e)
        {
            CancelNewFolder();
        }

        private void CancelNewFolder()
        {
            if (!_isCreatingFolder)
                return;

            _isCreatingFolder = false;
            RefreshSessionList(SearchBox.Text);
        }

        private async System.Threading.Tasks.Task CreateFolderAsync(string proposedName)
        {
            string name = proposedName?.Trim();
            if (string.IsNullOrEmpty(name))
                return;

            if (await ChatFolderService.Instance.CreateFolderAsync(name) != null)
            {
                _isCreatingFolder = false;
                await RefreshFoldersFromServerAsync();
                RefreshSessionList(SearchBox.Text);
            }
        }

        private void FolderHeaderButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is ChatFolder folder)
            {
                ToggleFolderExpansion(folder);
            }
        }

        private void ToggleFolderExpansion(ChatFolder folder)
        {
            bool expandFolder = !folder.IsExpanded;
            foreach (var item in _folders)
                item.IsExpanded = false;
            folder.IsExpanded = expandFolder;
            foreach (var state in _folderVisuals.Values)
                UpdateFolderVisual(state, ReferenceEquals(state.Folder, folder) && expandFolder);
            ScheduleFolderCacheSave();
        }

        private void AnimateFolderConversationExpansion(UIElement conversationScrollViewer)
        {
            AnimateSectionPopup(conversationScrollViewer);
        }

        private void AnimateTopLevelSectionExpansion(UIElement sectionContent)
        {
            AnimateSectionPopup(sectionContent);
        }

        private void AnimateSectionPopup(UIElement sectionContent)
        {
            sectionContent.Opacity = 0;
            sectionContent.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0);
            sectionContent.RenderTransform = new CompositeTransform
            {
                TranslateY = -10,
                ScaleY = 0.96
            };

            var storyboard = new Storyboard();
            var easing = new ExponentialEase
            {
                EasingMode = EasingMode.EaseOut,
                Exponent = 5
            };
            var fadeAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(210)),
                EasingFunction = easing
            };
            var translateAnimation = new DoubleAnimation
            {
                From = -10,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(210)),
                EasingFunction = easing
            };
            var scaleAnimation = new DoubleAnimation
            {
                From = 0.96,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(210)),
                EasingFunction = easing
            };
            Storyboard.SetTarget(fadeAnimation, sectionContent);
            Storyboard.SetTargetProperty(fadeAnimation, "Opacity");
            storyboard.Children.Add(fadeAnimation);
            Storyboard.SetTarget(translateAnimation, sectionContent);
            Storyboard.SetTargetProperty(translateAnimation, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)");
            storyboard.Children.Add(translateAnimation);
            Storyboard.SetTarget(scaleAnimation, sectionContent);
            Storyboard.SetTargetProperty(scaleAnimation, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
            storyboard.Children.Add(scaleAnimation);
            storyboard.Begin();
        }

        public void CollapsePinnedSection()
        {
            if (!_arePinnedSessionsExpanded)
                return;
            _arePinnedSessionsExpanded = false;
            if (UiStyleService.IsMdl2) { RefreshMdl2Sidebar(SearchBox.Text); return; }
            if (PinnedSessionListView == null)
                return;
            PinnedSessionListView.Visibility = Visibility.Collapsed;
            PinnedSectionChevron.Glyph = "\uE76C";
        }

        public void CollapseUncategorizedSection()
        {
            if (!_areUncategorizedSessionsExpanded)
                return;
            _areUncategorizedSessionsExpanded = false;
            if (UiStyleService.IsMdl2) { RefreshMdl2Sidebar(SearchBox.Text); return; }
            if (SessionListView == null)
                return;
            SessionListView.Visibility = Visibility.Collapsed;
            UncategorizedSectionChevron.Glyph = "\uE76C";
        }

        public void ExpandUncategorizedSection()
        {
            if (_areUncategorizedSessionsExpanded)
                return;
            _areUncategorizedSessionsExpanded = true;
            if (UiStyleService.IsMdl2) { RefreshMdl2Sidebar(SearchBox.Text); return; }
            if (SessionListView == null)
                return;
            SessionListView.Visibility = Visibility.Visible;
            UncategorizedSectionChevron.Glyph = "\uE70D";
        }

        public void ExpandPinnedSection()
        {
            if (_arePinnedSessionsExpanded)
                return;
            _arePinnedSessionsExpanded = true;
            if (UiStyleService.IsMdl2) { RefreshMdl2Sidebar(SearchBox.Text); return; }
            if (PinnedSessionListView == null)
                return;
            PinnedSessionListView.Visibility = Visibility.Visible;
            PinnedSectionChevron.Glyph = "\uE70D";
        }

        public void ApplySidebarMenuFontSizePreference()
        {
            if (!_isRefreshingSessionList && SessionListView != null)
                RefreshSessionList(SearchBox?.Text);

            if (UiStyleService.IsMdl2)
            {
                double size = 14 * GetSidebarMenuFontScale();
                SearchBox.FontSize = size;
                NewChatLabel.FontSize = size;
                TemporaryChatLabel.FontSize = size;
                UsernameTextBlock.FontSize = size;
                return;
            }
            ApplySidebarTextSizes(SidebarPanel, GetSidebarMenuFontScale());
        }

        private static double GetSidebarMenuFontScale()
        {
            switch (ServerConfig.GetSidebarMenuFontSizeMode())
            {
                case "small": return 0.90;
                case "large": return 1.15;
                default: return 1.00;
            }
        }

        private static void ApplySidebarTextSizes(DependencyObject element, double scale)
        {
            if (element is TextBlock textBlock)
            {
                if (!(textBlock.Tag is double))
                    textBlock.Tag = textBlock.FontSize;
                textBlock.FontSize = (double)textBlock.Tag * scale;
            }
            else if (element is AutoSuggestBox autoSuggestBox)
            {
                if (!(autoSuggestBox.Tag is double))
                    autoSuggestBox.Tag = autoSuggestBox.FontSize;
                autoSuggestBox.FontSize = (double)autoSuggestBox.Tag * scale;
            }

            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                ApplySidebarTextSizes(VisualTreeHelper.GetChild(element, index), scale);
        }

        private void RenameFolderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is ChatFolder folder))
                return;

            if (ServerConfig.GetFolderNamingMode() == "dialog")
            {
                ShowRenameFolderDialogAsync(folder);
                return;
            }
            if (UiStyleService.IsMdl2)
            {
                ShowMdl2FolderEditor(folder);
                return;
            }

            _renamingFolderId = folder.Id;
            RefreshSessionList(SearchBox.Text);
        }

        private async void ShowRenameFolderDialogAsync(ChatFolder folder)
        {
            var nameBox = new TextBox { Text = folder.Name, MaxLength = 80 };
            var dialog = new ContentDialog
            {
                Title = UiText.T("重命名文件夹"),
                Content = nameBox,
                PrimaryButtonText = UiText.T("保存"),
                CloseButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await SaveFolderRenameAsync(folder, nameBox.Text);
        }

        private async void SaveFolderRenameButton_Click(object sender, RoutedEventArgs e)
        {
            var action = (sender as Button)?.Tag as FolderRenameAction;
            if (action?.Folder == null || action.NameBox == null)
                return;

            await SaveFolderRenameAsync(action.Folder, action.NameBox.Text);
        }

        private async void FolderRenameNameBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            var action = (sender as TextBox)?.Tag as FolderRenameAction;
            if (action?.Folder == null)
                return;

            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await SaveFolderRenameAsync(action.Folder, action.NameBox.Text);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CancelFolderRename(action.Folder.Id);
            }
        }

        private void CancelFolderRenameButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is ChatFolder folder)
                CancelFolderRename(folder.Id);
        }

        private void CancelFolderRename(string folderId)
        {
            if (!string.Equals(_renamingFolderId, folderId, StringComparison.Ordinal))
                return;

            _renamingFolderId = null;
            RefreshSessionList(SearchBox.Text);
        }

        private async System.Threading.Tasks.Task SaveFolderRenameAsync(ChatFolder folder, string proposedName)
        {
            string name = proposedName?.Trim();
            if (string.IsNullOrEmpty(name))
                return;

            if (string.Equals(folder.Name, name, StringComparison.Ordinal))
            {
                CancelFolderRename(folder.Id);
                return;
            }

            if (await ChatFolderService.Instance.RenameFolderAsync(folder.Id, name))
            {
                _renamingFolderId = null;
                await RefreshFoldersFromServerAsync();
                RefreshSessionList(SearchBox.Text);
            }
        }

        private async void DeleteFolderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is ChatFolder folder))
                return;

            var dialog = new ContentDialog
            {
                Title = UiText.T("删除文件夹"),
                Content = UiText.Format("确定要删除「{0}」吗？其中的对话会保留在对话列表中。", folder.Name),
                PrimaryButtonText = UiText.T("删除"),
                CloseButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Secondary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            if (await ChatFolderService.Instance.DeleteFolderAsync(folder.Id))
            {
                await RefreshFoldersFromServerAsync();
                RefreshSessionList(SearchBox.Text);
            }
        }

        private async void MoveSessionMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionFolderAction action) || string.IsNullOrEmpty(action.Session?.Id))
                return;

            var folder = _folders.FirstOrDefault(candidate => candidate.Id == action.FolderId);
            if (folder == null)
                return;

            var sessionIds = (folder.Sessions ?? new List<SessionInfo>()).Select(session => session.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();
            if (action.AddToFolder)
            {
                if (!sessionIds.Contains(action.Session.Id))
                    sessionIds.Add(action.Session.Id);
            }
            else
            {
                sessionIds.RemoveAll(id => id == action.Session.Id);
            }

            if (await ChatFolderService.Instance.ReplaceFolderSessionsAsync(folder.Id, sessionIds))
            {
                await RefreshFoldersFromServerAsync();
                RefreshSessionList(SearchBox.Text);
            }
        }

        private void OpenSessionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is SessionInfo session)
                OpenSession(session);
        }

        public void OpenImportedSession(SessionInfo session)
        {
            OpenSession(session);
        }

        private void OpenSession(SessionInfo session, bool keepSidebarOpen = false)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.Id))
                return;

            HideSettingsFrame();
            if (string.Equals(_activeSessionId, session.Id, StringComparison.Ordinal) && ContentFrame.Content is ChatPage)
            {
                if (!keepSidebarOpen)
                    HideSidebar(true);
                return;
            }

            if (!keepSidebarOpen)
                HideSidebar(true);
            ContentFrame.Visibility = Visibility.Visible;
            _activeSessionId = session.Id;
            UpdateSessionSelectionVisuals();
            SetTopBarTitle(session.Title ?? UiText.T("对话"), session.SessionKind);
            SetCurrentChatRefreshVisible(true);
            try { NavigateContentFrame(typeof(ChatPage), session); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[MainPage] OpenSession Navigate: {ex.Message}"); }
        }

        private void UpdateSessionSelectionVisuals()
        {
            if (UiStyleService.IsMdl2)
            {
                SelectMdl2Session();
                return;
            }
            RefreshSelectedSidebarRows(_selectedSidebarSessionId);
            RefreshSelectedSidebarRows(_activeSessionId);
            _selectedSidebarSessionId = _activeSessionId;
        }

        private MenuFlyout CreateSessionFlyout(SessionInfo session)
        {
            var flyout = new MenuFlyout();
            UserActivityUi.TrackMenu(flyout, this, () => CustomLocalChatService.IsLocalSession(session) ? null : session.Id);
            var exportVerifiableItem = new MenuFlyoutItem { Text = UiText.T("导出可验证对话"), Tag = session };
            exportVerifiableItem.Click += ExportVerifiableConversationMenuItem_Click;
            flyout.Items.Add(exportVerifiableItem);
            var exportCrfItem = new MenuFlyoutItem { Text = UiText.T("导出为 CRF"), Tag = session };
            exportCrfItem.Click += ExportCrfMenuItem_Click;
            flyout.Items.Add(exportCrfItem);
            flyout.Items.Add(new MenuFlyoutSeparator());

            if (CustomLocalChatService.IsLocalSession(session))
            {
                if (ChatWindowService.IsSupported)
                {
                    var openInWindowItem = new MenuFlyoutItem { Text = UiText.T("在独立窗口打开"), Tag = session };
                    openInWindowItem.Click += OpenSessionInNewWindowMenuItem_Click;
                    flyout.Items.Add(openInWindowItem);
                    flyout.Items.Add(new MenuFlyoutSeparator());
                }
                var renameLocalItem = new MenuFlyoutItem { Text = UiText.T("修改对话名称"), Tag = session };
                renameLocalItem.Click += RenameSessionMenuItem_Click;
                flyout.Items.Add(renameLocalItem);
                var deleteLocalItem = new MenuFlyoutItem { Text = UiText.T("删除对话"), Tag = session };
                deleteLocalItem.Click += DeleteSessionButton_Click;
                flyout.Items.Add(deleteLocalItem);
                Windows11VisualStyleService.StyleMenuFlyout(flyout);
                return flyout;
            }
            if (ChatWindowService.IsSupported)
            {
                var openInWindowItem = new MenuFlyoutItem { Text = UiText.T("在独立窗口打开"), Tag = session };
                openInWindowItem.Click += OpenSessionInNewWindowMenuItem_Click;
                flyout.Items.Add(openInWindowItem);
                flyout.Items.Add(new MenuFlyoutSeparator());
            }
            if (ConversationSharePolicy.IsShareableKind(session.SessionKind))
            {
                var shareItem = new MenuFlyoutItem { Text = UiText.T("分享对话"), Tag = session };
                shareItem.Click += async (sender, args) => await ConversationShareService.ShowAsync(session, false);
                flyout.Items.Add(shareItem);
                var revokeShareItem = new MenuFlyoutItem { Text = UiText.T("撤销分享"), Tag = session };
                revokeShareItem.Click += async (sender, args) => await ConversationShareService.ShowAsync(session, true);
                flyout.Items.Add(revokeShareItem);
            }
            var foldersContainingSession = _folders.Where(folder => (folder.Sessions ?? new List<SessionInfo>()).Any(item => item.Id == session.Id)).ToList();
            bool hasFolderActions = false;
            if (_folders.Count > 0)
            {
                var moveSubMenu = new MenuFlyoutSubItem { Text = UiText.T("添加到文件夹") };
                foreach (var folder in _folders.Where(folder => foldersContainingSession.All(current => current.Id != folder.Id)))
                {
                    var moveItem = new MenuFlyoutItem { Text = folder.Name, Tag = new SessionFolderAction { Session = session, FolderId = folder.Id, AddToFolder = true } };
                    moveItem.Click += MoveSessionMenuItem_Click;
                    moveSubMenu.Items.Add(moveItem);
                }
                if (moveSubMenu.Items.Count > 0)
                {
                    flyout.Items.Add(moveSubMenu);
                    hasFolderActions = true;
                }
            }
            if (foldersContainingSession.Count > 0)
            {
                var removeSubMenu = new MenuFlyoutSubItem { Text = UiText.T("移出文件夹") };
                foreach (var folder in foldersContainingSession)
                {
                    var removeItem = new MenuFlyoutItem { Text = folder.Name, Tag = new SessionFolderAction { Session = session, FolderId = folder.Id } };
                    removeItem.Click += MoveSessionMenuItem_Click;
                    removeSubMenu.Items.Add(removeItem);
                }
                flyout.Items.Add(removeSubMenu);
                hasFolderActions = true;
            }

            if (hasFolderActions)
                flyout.Items.Add(new MenuFlyoutSeparator());
            var pinItem = new MenuFlyoutItem
            {
                Text = session.IsPinned ? UiText.T("取消置顶") : UiText.T("置顶"),
                Tag = new SessionPinAction { Session = session, IsPinned = session.IsPinned }
            };
            pinItem.Click += ToggleSessionPinMenuItem_Click;
            flyout.Items.Add(pinItem);
            var explanationsItem = new MenuFlyoutItem { Text = UiText.T("查看本对话解释"), Tag = session };
            explanationsItem.Click += ViewSessionExplanationsMenuItem_Click;
            flyout.Items.Add(explanationsItem);
            var renameItem = new MenuFlyoutItem { Text = UiText.T("修改对话名称"), Tag = session };
            renameItem.Click += RenameSessionMenuItem_Click;
            flyout.Items.Add(renameItem);
            var deleteItem = new MenuFlyoutItem { Text = UiText.T("删除对话"), Tag = session };
            deleteItem.Click += DeleteSessionButton_Click;
            flyout.Items.Add(deleteItem);
            Windows11VisualStyleService.StyleMenuFlyout(flyout);
            return flyout;
        }

        private async void ExportVerifiableConversationMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionInfo session) || string.IsNullOrWhiteSpace(session.Id))
                return;

            item.IsEnabled = false;
            try
            {
                bool isLocalSession = CustomLocalChatService.IsLocalSession(session);

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = GetSafeFileName(session.Title, "CX-RAI-verifiable-conversation"),
                    DefaultFileExtension = ".json"
                };
                picker.FileTypeChoices.Add(UiText.T("JSON 对话文件"), new List<string> { ".json" });
                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null)
                    return;

                var confirmDialog = new ContentDialog
                {
                    Title = UiText.T("导出可验证对话"),
                    Content = UiText.T("JSON 对话仅作为存档使用，无法直接在 CX RAI 客户端中导入。仍要导出吗？"),
                    PrimaryButtonText = UiText.T("仍要导出"),
                    SecondaryButtonText = UiText.T("取消"),
                    DefaultButton = ContentDialogButton.Secondary
                };
                if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
                    return;

                string exportMessage;
                if (isLocalSession)
                {
                    List<ChatMessage> messages = await CustomLocalChatService.Instance.GetMessagesAsync(session.Id);
                    if (messages == null || messages.Count == 0)
                    {
                        await ShowStorageMessageAsync(UiText.T("导出失败"), UiText.T("此对话没有可导出的消息。"));
                        return;
                    }

                    ConversationExportResult exportResult = await ConversationExportService.ExportThirdPartyJsonAsync(file, session.Title, session.Model, messages);
                    exportMessage = UiText.T("对话已保存为 UTF-8 编码的 JSON 文件。");
                    if (exportResult.IsSigned)
                        exportMessage += UiText.T("\n\n已包含签名，可在 ") + ServerConfig.GetCrfVerifyUrl() + UiText.T(" 验签。");
                    else
                        exportMessage += UiText.T("\n\n当前无法获取签名，此文件无法通过验签。");
                }
                else
                {
                    await ConversationExportService.ExportOfficialAsync(file, session.Id, true);
                    exportMessage = UiText.T("对话已从服务器导出为 JSON 文件，已包含官方签名。\n\n可在 ") + ServerConfig.GetCrfVerifyUrl() + UiText.T(" 验签。");
                }
                await ShowStorageMessageAsync(UiText.T("导出成功"), exportMessage);
            }
            catch (Exception ex)
            {
                await ShowStorageMessageAsync(UiText.T("导出失败"), ex.Message);
            }
            finally
            {
                item.IsEnabled = true;
            }
        }

        private async void ExportCrfMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionInfo session) || string.IsNullOrWhiteSpace(session.Id))
                return;

            await ExportCrfSessionAsync(session, item);
        }

        private async Task ExportCrfSessionAsync(SessionInfo session, Control item)
        {
            if (!item.IsEnabled) return;
            item.IsEnabled = false;
            try
            {
                bool isLocalSession = CustomLocalChatService.IsLocalSession(session);

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = GetSafeFileName(session.Title, "CX-RAI-conversation"),
                    DefaultFileExtension = ".crf"
                };
                picker.FileTypeChoices.Add(UiText.T("CX RAI 对话文件"), new List<string> { ".crf" });
                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null)
                    return;

                string exportMessage;
                if (isLocalSession)
                {
                    List<ChatMessage> messages = await CustomLocalChatService.Instance.GetMessagesAsync(session.Id);
                    if (messages == null || messages.Count == 0)
                    {
                        await ShowStorageMessageAsync(UiText.T("导出失败"), UiText.T("此对话没有可导出的消息。"));
                        return;
                    }

                    CustomApiConfig customApi = CustomApiConfig.GetByModelId(session.Model);
                    string source = CrfConversationService.GetThirdPartySource(customApi?.DisplayName ?? customApi?.ModelName ?? session.Model);
                    string workDirectory = null;
                    StorageFolder workFolder = await LocalComputerService.Instance.TryGetWorkingDirectoryAsync(session.Id);
                    if (workFolder != null)
                        workDirectory = workFolder.Path;
                    CrfExportResult exportResult = await CrfConversationService.ExportAsync(file, session.Title, session.Model, messages, source, workDirectory);
                    exportMessage = UiText.T("对话已保存为 UTF-8 编码的 CRF 文件。");
                    if (!exportResult.IsSigned)
                        exportMessage += UiText.T("\n\n当前无法获取签名，已导出无签名 CRF 文件。");
                }
                else
                {
                    await ConversationExportService.ExportOfficialAsync(file, session.Id, false);
                    exportMessage = UiText.T("对话已从服务器导出为 CRF 文件，已包含官方签名。\n\n可在 ") + ServerConfig.GetCrfVerifyUrl() + UiText.T(" 验签。");
                }
                await ShowStorageMessageAsync(UiText.T("导出成功"), exportMessage);
            }
            catch (Exception ex)
            {
                await ShowStorageMessageAsync(UiText.T("导出失败"), ex.Message);
            }
            finally
            {
                item.IsEnabled = true;
            }
        }

        private static string GetSafeFileName(string title, string fallback)
        {
            string name = string.IsNullOrWhiteSpace(title) ? fallback : title.Trim();
            foreach (char invalidCharacter in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(invalidCharacter, '_');
            return string.IsNullOrWhiteSpace(name) ? fallback : name;
        }

        private static async System.Threading.Tasks.Task ShowStorageMessageAsync(string title, string content)
        {
            await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
        }

        private async void ViewSessionExplanationsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionInfo session) || string.IsNullOrWhiteSpace(session.Id))
                return;

            if (ServerConfig.Is14393CompatibilityModeForced())
            {
                ShowExplanationPage(new ExplanationPageRequest { Session = session });
                return;
            }

            item.IsEnabled = false;
            var contentPanel = new StackPanel();
            contentPanel.Children.Add(new TextBlock
            {
                Text = UiText.T("正在加载解释记录..."),
                Foreground = new SolidColorBrush(Colors.Gray),
                Margin = new Thickness(0, 0, 0, 12)
            });
            var dialog = new ContentDialog
            {
                Title = UiText.T("本对话解释"),
                Content = new ScrollViewer
                {
                    Content = contentPanel,
                    MaxHeight = 520,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                CloseButtonText = UiText.T("关闭")
            };
            bool closed = false;
            dialog.Closed += (s, args) => closed = true;
            var showTask = dialog.ShowAsync();
            var result = await ChatService.Instance.GetSessionSelectionExplanationsAsync(session.Id);
            item.IsEnabled = true;
            if (closed)
                return;

            contentPanel.Children.Clear();
            if (!result.Success)
            {
                contentPanel.Children.Add(new TextBlock
                {
                    Text = result.Message ?? UiText.T("无法加载解释记录。"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else if (result.Cards.Count == 0)
            {
                contentPanel.Children.Add(new TextBlock { Text = UiText.T("本对话还没有选词解释记录。") });
            }
            else
            {
                foreach (var card in result.Cards)
                {
                    var cardPanel = new StackPanel();
                    if (!string.IsNullOrWhiteSpace(card.SelectedText))
                    {
                        cardPanel.Children.Add(new TextBlock
                        {
                            Text = card.SelectedText,
                            TextWrapping = TextWrapping.Wrap,
                            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 0, 8)
                        });
                    }
                    var renderedCardContent = MarkdownHelper.RenderMarkdown(
                        ChatPage.NormalizeAiOrdinalEmojis(card.Content, true),
                        ServerConfig.GetChatFontSize());
                    renderedCardContent.Margin = new Thickness(0, 0, 0, 8);
                    cardPanel.Children.Add(renderedCardContent);
                    if (!string.IsNullOrWhiteSpace(card.CreatedAt))
                    {
                        cardPanel.Children.Add(new TextBlock
                        {
                            Text = card.CreatedAt,
                            FontSize = 12,
                            Foreground = new SolidColorBrush(Colors.Gray),
                            Margin = new Thickness(0, 0, 0, 8)
                        });
                    }
                    contentPanel.Children.Add(new Border
                    {
                        Padding = new Thickness(10),
                        Margin = new Thickness(0, 0, 0, 12),
                        BorderThickness = new Thickness(1),
                        BorderBrush = Application.Current.Resources["SystemControlForegroundBaseLowBrush"] as Brush,
                        Child = cardPanel
                    });
                }
            }

            await showTask;
        }

        public void ShowExplanationPage(ExplanationPageRequest request)
        {
            if (request?.Session == null || string.IsNullOrWhiteSpace(request.Session.Id))
                return;

            HideSettingsFrame();
            HideSidebar(true);
            ContentFrame.Visibility = Visibility.Visible;
            SetTopBarTitle(request.IsSelection ? UiText.T("选区解释") : UiText.T("本对话解释"));
            SetCurrentChatRefreshVisible(false);
            ContentFrame.Navigate(typeof(ExplanationPage), request);
        }

        private async void OpenSessionInNewWindowMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionInfo session))
                return;

            item.IsEnabled = false;
            if (!await ChatWindowService.OpenAsync(session))
            {
                item.IsEnabled = true;
                OpenSession(session);
            }
        }

        private async void ToggleSessionPinMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionPinAction action) || string.IsNullOrEmpty(action.Session?.Id))
                return;

            item.IsEnabled = false;
            if (await ChatService.Instance.SetSessionPinnedAsync(action.Session.Id, !action.IsPinned))
                await RefreshSessionsFromServer();
            else
                item.IsEnabled = true;
        }

        private async void RenameSessionMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!(sender is MenuFlyoutItem item) || !(item.Tag is SessionInfo session) || string.IsNullOrWhiteSpace(session.Id))
                    return;

                var nameBox = new TextBox { Text = session.Title ?? UiText.T("新对话"), MaxLength = 80 };
                nameBox.SelectAll();
                var dialog = new ContentDialog
                {
                    Title = UiText.T("修改对话名称"),
                    Content = nameBox,
                    PrimaryButtonText = UiText.T("保存"),
                    CloseButtonText = UiText.T("取消"),
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                    return;

                string newTitle = nameBox.Text?.Trim();
                if (string.IsNullOrEmpty(newTitle))
                {
                    await ShowStorageMessageAsync(UiText.T("修改失败"), UiText.T("对话名称不能为空。"));
                    return;
                }
                if (string.Equals(session.Title, newTitle, StringComparison.Ordinal))
                    return;

                item.IsEnabled = false;
                string appliedTitle = null;
                bool isLocalCustomSession = CustomLocalChatService.IsLocalSession(session);
                if (isLocalCustomSession)
                {
                    if (await CustomLocalChatService.Instance.RenameSessionAsync(session.Id, newTitle))
                        appliedTitle = newTitle;
                    else
                        await ShowStorageMessageAsync(UiText.T("修改失败"), UiText.T("无法修改对话名称，请稍后重试。"));
                }
                else
                {
                    var result = await ChatService.Instance.RenameSessionAsync(session.Id, newTitle);
                    if (result.Success)
                    {
                        appliedTitle = result.Title ?? newTitle;
                    }
                    else
                    {
                        string errorMessage = UiText.T("无法修改对话名称，请检查网络连接后重试。");
                        if (result.Error == RenameSessionError.InvalidTitle)
                            errorMessage = UiText.T("该名称无效，不能为空或使用默认占位标题。");
                        else if (result.Error == RenameSessionError.NotFound)
                            errorMessage = UiText.T("该对话不存在或已被删除。");
                        else if (result.Error == RenameSessionError.Unauthorized)
                            errorMessage = UiText.T("登录状态已失效，请重新登录后再试。");
                        await ShowStorageMessageAsync(UiText.T("修改失败"), errorMessage);
                    }
                }

                if (appliedTitle != null)
                {
                    session.Title = appliedTitle;
                    if (isLocalCustomSession)
                    {
                        foreach (var localSession in _customLocalSessions.Where(s => string.Equals(s.Id, session.Id, StringComparison.Ordinal)))
                            localSession.Title = appliedTitle;
                    }
                    else
                    {
                        foreach (var serverSession in _sessions.Where(s => string.Equals(s.Id, session.Id, StringComparison.Ordinal)))
                            serverSession.Title = appliedTitle;
                        ChatService.Instance.SaveSessionsToCache(_sessions);
                        try { await RefreshFoldersFromServerAsync(); }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[MainPage] Folder refresh after rename failed: " + ex.Message); }
                        if (string.Equals(_activeSessionId, session.Id, StringComparison.Ordinal))
                            SetTopBarTitle(appliedTitle, session.SessionKind);
                    }
                    RefreshSessionList(SearchBox.Text);
                }
            }
            catch
            {
            }
            finally
            {
                if (sender is MenuFlyoutItem menuItem)
                    menuItem.IsEnabled = true;
            }
        }

        private async void DeleteSessionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!(sender is Control control) || !(control.Tag is SessionInfo session)) return;

                var dialog = new ContentDialog
                {
                    Title = UiText.T("删除对话"),
                    Content = UiText.Format("确定要删除「{0}」吗？此操作不可撤销。", session.Title ?? "新对话"),
                    PrimaryButtonText = UiText.T("删除"),
                    SecondaryButtonText = UiText.T("取消"),
                    DefaultButton = ContentDialogButton.Secondary
                };

                var result = await dialog.ShowAsync();
                if (result != ContentDialogResult.Primary) return;

                control.IsEnabled = false;

                bool isLocalCustomSession = CustomLocalChatService.IsLocalSession(session);
                bool deleted = isLocalCustomSession
                    ? await CustomLocalChatService.Instance.DeleteSessionAsync(session.Id)
                    : await ChatService.Instance.DeleteSessionAsync(session.Id);

                if (deleted)
                {
                    if (!isLocalCustomSession && string.Equals(ServerConfig.GetLastOpenedCloudSessionId(), session.Id, StringComparison.Ordinal))
                        ServerConfig.ClearLastOpenedCloudSessionId();
                    if (isLocalCustomSession)
                    {
                        _customLocalSessions.RemoveAll(s => s.Id == session.Id);
                        ShowWelcomeAfterSessionDeleted(session.Id);
                    }
                    else
                    {
                        _sessions.RemoveAll(s => s.Id == session.Id);
                        ChatService.Instance.SaveSessionsToCache(_sessions);
                        await ChatService.Instance.ClearSessionMessagesCacheAsync(session.Id);
                        await RefreshFoldersFromServerAsync();
                    }
                    RefreshSessionList(SearchBox.Text);
                }
                else
                {
                    control.IsEnabled = true;

                    var errorDialog = new ContentDialog
                    {
                        Title = UiText.T("删除失败"),
                        Content = UiText.T("无法删除该对话，请检查网络连接后重试。"),
                        CloseButtonText = UiText.T("确定")
                    };
                    await errorDialog.ShowAsync();
                }
            }
            catch { }
        }

        private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            try
            {
                if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    RefreshSessionList(sender.Text);
                }
            }
            catch { }
        }

        private void HamburgerButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (UiStyleService.IsMdl2 || UsesCompactSidebar)
                {
                    SetMdl2PaneOpen(!_isSidebarOpen);
                    return;
                }
                if (_isAnimating) return;
                if (_isSidebarPinned)
                {
                    _isSidebarOpen = !_isSidebarOpen;
                    StopSidebarAnimation();
                    SidebarColumn.Width = new GridLength(_isSidebarOpen ? SidebarWidth : 0);
                    SidebarPanel.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
                    SidebarTransform.TranslateX = _isSidebarOpen ? 0 : -_activeSidebarWidth;
                    if (_isSidebarOpen)
                        Windows11VisualStyleService.RefreshElement(SidebarPanel);
                    return;
                }
                if (_isSidebarOpen)
                    HideSidebar(true);
                else
                    ShowSidebar();
            }
            catch { }
        }

        private void HamburgerButton_GotFocus(object sender, RoutedEventArgs e)
        {
            if (UiStyleService.IsMdl2 || UsesCompactSidebar) return;
            if (sender is Button button && button.FocusState == FocusState.Keyboard)
            {
                button.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
                button.BorderThickness = new Thickness(1);
            }
        }

        private void HamburgerButton_LostFocus(object sender, RoutedEventArgs e)
        {
            if (UiStyleService.IsMdl2 || UsesCompactSidebar) return;
            if (sender is Button button)
            {
                button.BorderBrush = new SolidColorBrush(Colors.Transparent);
                button.BorderThickness = new Thickness(0);
            }
        }

        private void SidebarOverlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_sidebarSwipePointer.HasValue) return;
                if (_isAnimating || !_isSidebarOpen) return;
                HideSidebar(true);
            }
            catch { }
        }

        private void MainPage_BackRequested(object sender, BackRequestedEventArgs e)
        {
            if (e.Handled || FirstLightGuide.IsOpen) return;
            if (_isSidebarOpen && !_isSidebarPinned)
            {
                HideSidebar(true);
                e.Handled = true;
                return;
            }

            if (SettingsFrameHost.Visibility == Visibility.Visible)
            {
                if (!TryNavigateSettingsBack())
                {
                    HideSettingsFrame();
                    if (ContentFrame.Content is SettingsCachePlaceholderPage && ContentFrame.CanGoBack)
                        ContentFrame.GoBack();
                    ContentFrame.Visibility = ContentFrame.Content is Page && !(ContentFrame.Content is SettingsCachePlaceholderPage)
                        ? Visibility.Visible : Visibility.Collapsed;
                    if (ContentFrame.Visibility != Visibility.Visible)
                        ShowEmptyNewChat();
                    else if (ContentFrame.Content is ChatPage)
                    {
                        SetCurrentChatRefreshVisible(true);
                    }
                }
                e.Handled = true;
                return;
            }

            e.Handled = TryNavigateContentBack();
        }

        private bool TryNavigateContentBack()
        {
            if (ContentFrame.CanGoBack)
            {
                ContentFrame.GoBack();
                return true;
            }

            if (ContentFrame.Visibility == Visibility.Visible)
            {
                if (ContentFrame.Content is ChatPage && string.IsNullOrEmpty(_activeSessionId) &&
                    string.IsNullOrEmpty(_activeTopBarSessionKind)) return false;
                ShowEmptyNewChat();
                return true;
            }
            return false;
        }

        private void SidebarSwipe_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            MarkStartupPreloadInteraction();
            if (UsesCompactSidebar || (UiStyleService.IsMdl2 && !UsesMdl2SwipePane)) return;
            if (_isSidebarPinned || _isAnimating || _isNavigatedAway ||
                e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
                return;
            if (_sidebarSwipePointer.HasValue)
            {
                CancelSidebarSwipe();
                return;
            }

            var point = e.GetCurrentPoint(MainRoot);
            if (point.Position.Y < MainContent.TransformToVisual(MainRoot).TransformPoint(new Windows.Foundation.Point()).Y)
                return;
            if (_sidebarSwipe.Begin(point.Position.X, point.Position.Y, _activeSidebarWidth, _isSidebarOpen, SwipeTimestamp()))
                _sidebarSwipePointer = e.Pointer.PointerId;
        }

        private void SidebarSwipe_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (e.GetCurrentPoint(MainRoot).IsInContact)
                MarkStartupPreloadInteraction();
            if (_sidebarSwipePointer != e.Pointer.PointerId)
                return;

            var point = e.GetCurrentPoint(MainRoot);
            SidebarSwipeState state = _sidebarSwipe.Move(point.Position.X, point.Position.Y, SwipeTimestamp());
            if (state == SidebarSwipeState.Rejected)
            {
                _sidebarSwipePointer = null;
                return;
            }
            if (state != SidebarSwipeState.Dragging)
                return;

            if (!_sidebarSwipeCaptured)
            {
                // Yield vertical input untouched; only a confirmed edge drag cancels ancestor panning.
                (e.OriginalSource as UIElement)?.CancelDirectManipulations();
                if (_sidebarSwipePointer != e.Pointer.PointerId)
                    return;
                if (!MainRoot.CapturePointer(e.Pointer))
                {
                    _sidebarSwipePointer = null;
                    return;
                }
                _sidebarSwipeCaptured = true;
                StopSidebarAnimation();
                SidebarPanel.Visibility = Visibility.Visible;
                SidebarOverlay.Visibility = Visibility.Visible;
                PrepareSidebarSurface();
            }
            ApplySidebarSwipePresentation();
            e.Handled = true;
        }

        private void ApplySidebarSwipePresentation()
        {
            SidebarTransform.TranslateX = _sidebarSwipe.Translation;
            SidebarOverlay.Opacity = 0.35 * _sidebarSwipe.OpenProgress;
        }

        private void SidebarSwipe_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (_sidebarSwipePointer != e.Pointer.PointerId)
                return;
            if (!_sidebarSwipeCaptured)
            {
                _sidebarSwipePointer = null;
                return;
            }
            bool open = _sidebarSwipe.ShouldOpen(SwipeTimestamp());
            _sidebarSwipePointer = null;
            _sidebarSwipeCaptured = false;
            MainRoot.ReleasePointerCapture(e.Pointer);
            SettleSidebarSwipe(open);
            e.Handled = true;
        }

        private void SidebarSwipe_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            if (_sidebarSwipePointer == e.Pointer.PointerId)
                CancelSidebarSwipe();
        }

        private void CancelSidebarSwipe()
        {
            bool wasDragging = _sidebarSwipeCaptured;
            _sidebarSwipePointer = null;
            _sidebarSwipeCaptured = false;
            MainRoot.ReleasePointerCaptures();
            if (wasDragging)
                SettleSidebarSwipe(_sidebarSwipe.StartedOpen);
        }

        private void SettleSidebarSwipe(bool open)
        {
            if (_isSidebarPinned || _isNavigatedAway)
                return;
            if (open)
                ShowSidebar();
            else
            {
                _isSidebarOpen = true;
                HideSidebar(true);
            }
        }

        private static long SwipeTimestamp()
        {
            return System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;
        }

        private void PrepareSidebarSurface()
        {
            BackgroundPersonalizationService.PrepareSidebarSurfaces(SidebarPanel, SidebarFooter, SidebarOverlayBackdrop);
        }

        private void ShowSidebar()
        {
            if (UsesCompactSidebar || (UiStyleService.IsMdl2 && !UsesMdl2SwipePane))
            {
                SetMdl2PaneOpen(true);
                return;
            }
            if (_isSidebarPinned || _isAnimating) return;
            _isAnimating = true;
            _isSidebarOpen = true;
            if (UsesMdl2SwipePane) SynchronizeMdl2PaneState();

            SidebarOverlay.Visibility = Visibility.Visible;
            SidebarPanel.Visibility = Visibility.Visible;
            PrepareSidebarSurface();

            var duration = new Duration(TimeSpan.FromMilliseconds(AnimationDurationMs));
            var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3 };

            var storyboard = new Storyboard();

            var slideAnimation = new DoubleAnimation
            {
                From = SidebarTransform.TranslateX,
                To = 0,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideAnimation, SidebarTransform);
            Storyboard.SetTargetProperty(slideAnimation, "TranslateX");
            storyboard.Children.Add(slideAnimation);

            var fadeAnimation = new DoubleAnimation
            {
                From = SidebarOverlay.Opacity,
                To = 0.35,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(fadeAnimation, SidebarOverlay);
            Storyboard.SetTargetProperty(fadeAnimation, "Opacity");
            storyboard.Children.Add(fadeAnimation);

            _activeSidebarStoryboard = storyboard;
            storyboard.Completed += (s, e) =>
            {
                if (!ReferenceEquals(_activeSidebarStoryboard, storyboard)) return;
                storyboard.Stop();
                _activeSidebarStoryboard = null;
                SidebarTransform.TranslateX = 0;
                SidebarOverlay.Opacity = 0.35;
                _isAnimating = false;
            };
            storyboard.Begin();
        }

        private void HideSidebar(bool animate)
        {
            if (UsesCompactSidebar || (UiStyleService.IsMdl2 && !UsesMdl2SwipePane))
            {
                if (!_isSidebarPinned) SetMdl2PaneOpen(false);
                return;
            }
            if (_isSidebarPinned || _isAnimating) return;
            // Nothing to hide: starting the slide-out animation anyway would leave
            // TranslateX held off-screen (FillBehavior.HoldEnd) once the sidebar is
            // pinned right afterwards during the startup navigation race.
            if (!_isSidebarOpen) return;

            if (!animate)
            {
                SidebarOverlay.Visibility = Visibility.Collapsed;
                SidebarOverlay.Opacity = 0;
                SidebarPanel.Visibility = Visibility.Collapsed;
                SidebarTransform.TranslateX = -_activeSidebarWidth;
                _isSidebarOpen = false;
                if (UsesMdl2SwipePane) SynchronizeMdl2PaneState();
                return;
            }

            _isAnimating = true;

            var duration = new Duration(TimeSpan.FromMilliseconds(AnimationDurationMs));
            var ease = new ExponentialEase { EasingMode = EasingMode.EaseIn, Exponent = 3 };

            var storyboard = new Storyboard();

            var slideAnimation = new DoubleAnimation
            {
                From = SidebarTransform.TranslateX,
                To = -_activeSidebarWidth,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideAnimation, SidebarTransform);
            Storyboard.SetTargetProperty(slideAnimation, "TranslateX");
            storyboard.Children.Add(slideAnimation);

            var fadeAnimation = new DoubleAnimation
            {
                From = SidebarOverlay.Opacity,
                To = 0,
                Duration = duration,
                EasingFunction = ease
            };
            Storyboard.SetTarget(fadeAnimation, SidebarOverlay);
            Storyboard.SetTargetProperty(fadeAnimation, "Opacity");
            storyboard.Children.Add(fadeAnimation);

            _activeSidebarStoryboard = storyboard;
            storyboard.Completed += (s, e) =>
            {
                if (!ReferenceEquals(_activeSidebarStoryboard, storyboard)) return;
                storyboard.Stop();
                _activeSidebarStoryboard = null;
                if (_isSidebarPinned) return;
                SidebarOverlay.Visibility = Visibility.Collapsed;
                SidebarOverlay.Opacity = 0;
                SidebarPanel.Visibility = Visibility.Collapsed;
                SidebarTransform.TranslateX = -_activeSidebarWidth;
                _isSidebarOpen = false;
                _isAnimating = false;
                if (UsesMdl2SwipePane) SynchronizeMdl2PaneState();
            };
            storyboard.Begin();
        }

        private void NewChatButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                OpenChat(UiText.T("新对话"), null);
            }
            catch { }
        }

        private async void TemporaryChatMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!(sender is MenuFlyoutItem item)) return;

                if (string.Equals(item.Tag?.ToString(), "saved", StringComparison.OrdinalIgnoreCase))
                {
                    item.IsEnabled = false;
                    string sessionId = await ChatService.Instance.CreateSessionAsync(UiText.T("临时对话"), "auto", "temporary_saved");
                    item.IsEnabled = true;
                    if (string.IsNullOrEmpty(sessionId))
                    {
                        var dialog = new ContentDialog
                        {
                            Title = UiText.T("创建失败"),
                            Content = UiText.T("无法创建临时对话，请检查网络连接后重试。"),
                            CloseButtonText = UiText.T("确定")
                        };
                        await dialog.ShowAsync();
                        return;
                    }

                    await RefreshSessionsFromServer();
                    OpenChat(UiText.T("临时对话"), new SessionInfo
                    {
                        Id = sessionId,
                        Title = UiText.T("临时对话"),
                        Model = "auto",
                        SessionKind = "temporary_saved"
                    });
                    return;
                }

                OpenChat(UiText.T("临时对话"), new SessionInfo
                {
                    Title = UiText.T("临时对话"),
                    SessionKind = "temporary"
                });
            }
            catch { }
        }

        private bool OpenChat(string title, object parameter)
        {
            HideSettingsFrame();
            HideSidebar(true);
            ContentFrame.Visibility = Visibility.Visible;
            _activeSessionId = (parameter as SessionInfo)?.Id;
            UpdateSessionSelectionVisuals();
            SetTopBarTitle(title, (parameter as SessionInfo)?.SessionKind);
            SetCurrentChatRefreshVisible(true);
            try { return NavigateContentFrame(typeof(ChatPage), parameter); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[MainPage] OpenChat Navigate: {ex.Message}"); return false; }
        }

        /// <summary>
        /// Open the normal lazy conversation; its server session is created only on the first send.
        /// </summary>
        private void ShowEmptyNewChat()
        {
            if (_isNavigatedAway)
                return;

            try
            {
                OpenChat(UiText.T("新对话"), null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainPage] ShowEmptyNewChat: {ex.Message}");
            }
        }

        private bool NavigateContentFrame(Type pageType, object parameter = null)
        {
            HideSettingsFrame();
            // ChatPage 的底部输入框需要常驻不动：Frame 转场作用于整个页面，会让输入框跟着滑动，
            // 因此对 ChatPage 抑制整页转场，改由 ChatPage 内部只对消息区播放进入过渡。
            bool opened = pageType == typeof(ChatPage) ? ContentFrame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo()) : ContentFrame.Navigate(pageType, parameter);
            if (opened) ContentFrame.BackStack.Clear();
            return opened;
        }

        // ── 桌面宠物点击行为（由 PetBridgeService 调用）───────────────────

        /// <summary>桌面宠物点击：新建对话。</summary>
        public void OpenNewChat()
        {
            if (_isNavigatedAway)
                return;
            try
            {
                OpenChat(UiText.T("新对话"), null);
            }
            catch
            {
            }
        }

        /// <summary>桌面宠物点击：新建普通（传统）临时对话。</summary>
        public void OpenNewTemporaryChat()
        {
            if (_isNavigatedAway)
                return;
            try
            {
                OpenChat(UiText.T("临时对话"), new SessionInfo
                {
                    Title = UiText.T("临时对话"),
                    SessionKind = "temporary"
                });
            }
            catch
            {
            }
        }

        /// <summary>桌面宠物点击：新建保存型临时对话。返回是否创建成功。</summary>
        public async System.Threading.Tasks.Task<bool> OpenNewSavedTemporaryChatAsync()
        {
            if (_isNavigatedAway)
                return false;
            try
            {
                string sessionId = await ChatService.Instance.CreateSessionAsync(UiText.T("临时对话"), "auto", "temporary_saved");
                if (string.IsNullOrEmpty(sessionId))
                    return false;

                await RefreshSessionsFromServer();
                OpenChat(UiText.T("临时对话"), new SessionInfo
                {
                    Id = sessionId,
                    Title = UiText.T("临时对话"),
                    Model = "auto",
                    SessionKind = "temporary_saved"
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void PrepareForSuspension()
        {
            if (ContentFrame.Content is ChatPage chatPage)
                chatPage.SaveSuspensionState();
            else
                SuspendedChatStateService.Clear();
        }

        public async System.Threading.Tasks.Task OpenStartupDestinationAsync()
        {
            string destination = ServerConfig.GetStartupDestination();
            if (destination == "new")
            {
                SuspendedChatStateService.Clear();
                OpenChat(UiText.T("新对话"), null);
                return;
            }

            if (destination != "last")
            {
                SuspendedChatStateService.Clear();
                ShowEmptyNewChat();
                return;
            }

            SuspendedChatState state = await SuspendedChatStateService.TakeAsync();
            string sessionId = state?.SessionId;
            if (state != null && string.Equals(state.SessionKind, CustomLocalChatService.SessionKind, StringComparison.OrdinalIgnoreCase))
            {
                var localSession = (await CustomLocalChatService.Instance.GetSessionsAsync())
                    .FirstOrDefault(item => string.Equals(item.Id, sessionId, StringComparison.Ordinal));
                if (_isNavigatedAway)
                    return;
                if (localSession == null) { ShowEmptyNewChat(); return; }

                OpenSession(localSession, true);
                if (ContentFrame.Content is ChatPage localChatPage)
                    await localChatPage.RestoreSuspensionStateAsync(state);
                return;
            }

            if (state != null && string.Equals(state.SessionKind, "temporary", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(sessionId))
            {
                OpenChat(UiText.T("临时对话"), new SessionInfo { Title = UiText.T("临时对话"), SessionKind = "temporary" });
                if (ContentFrame.Content is ChatPage temporaryChatPage)
                    await temporaryChatPage.RestoreSuspensionStateAsync(state);
                return;
            }

            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = ServerConfig.GetLastOpenedCloudSessionId();
            if (_isNavigatedAway)
                return;
            if (string.IsNullOrWhiteSpace(sessionId)) { ShowEmptyNewChat(); return; }

            // Restore the last cloud conversation from the list cache immediately. The normal
            // five-second list refresh will reconcile metadata and refresh its messages only
            // when the server reports a newer conversation.
            if (_sessions.Count == 0)
            {
                var cachedSessions = ChatService.Instance.LoadSessionsFromCache();
                if (cachedSessions.Count > 0)
                {
                    _sessions = cachedSessions;
                    RefreshSessionList(SearchBox.Text);
                }
            }

            SessionInfo cachedSession = _sessions.FirstOrDefault(item =>
                string.Equals(item.Id, sessionId, StringComparison.Ordinal));
            if (cachedSession != null)
            {
                OpenSession(cachedSession, true);
                if (state != null && ContentFrame.Content is ChatPage cachedChatPage)
                    await cachedChatPage.RestoreSuspensionStateAsync(state);
                return;
            }

            var sessions = await ChatService.Instance.GetSessionsAsync();
            if (_isNavigatedAway)
                return;
            if (sessions == null) { ShowEmptyNewChat(); return; }

            SessionInfo session = sessions.FirstOrDefault(item => string.Equals(item.Id, sessionId, StringComparison.Ordinal));
            if (session == null)
            {
                ServerConfig.ClearLastOpenedCloudSessionId();
                ShowEmptyNewChat();
                return;
            }

            SessionInfo cachedImportedSession = _sessions.FirstOrDefault(item =>
                string.Equals(item.Id, session.Id, StringComparison.Ordinal) &&
                string.Equals(item.SessionKind, ChatService.ImportedOfficialSessionKind, StringComparison.OrdinalIgnoreCase));
            if (cachedImportedSession != null)
                session.SessionKind = ChatService.ImportedOfficialSessionKind;

            _sessions = sessions;
            ChatService.Instance.SaveSessionsToCache(sessions);
            OpenSession(session, true);
            if (state != null && ContentFrame.Content is ChatPage chatPage)
                await chatPage.RestoreSuspensionStateAsync(state);
        }

        public async System.Threading.Tasks.Task RestoreSuspendedChatAsync()
        {
            SuspendedChatState state = await SuspendedChatStateService.TakeAsync();
            if (state == null || _isNavigatedAway)
                return;

            string title = string.Equals(state.SessionKind, "temporary", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(state.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase)
                ? UiText.T("临时对话")
                : UiText.T("对话");
            string model = "auto";
            if (string.Equals(state.SessionKind, CustomLocalChatService.SessionKind, StringComparison.OrdinalIgnoreCase))
            {
                var localSession = (await CustomLocalChatService.Instance.GetSessionsAsync())
                    .FirstOrDefault(session => string.Equals(session.Id, state.SessionId, StringComparison.Ordinal));
                if (localSession == null)
                    return;

                title = localSession.Title ?? title;
                model = localSession.Model;
            }
            OpenChat(title, new SessionInfo
            {
                Id = state.SessionId,
                Title = title,
                Model = model,
                SessionKind = state.SessionKind
            });

            if (ContentFrame.Content is ChatPage chatPage)
                await chatPage.RestoreSuspensionStateAsync(state);
        }

        public void RefreshActiveChatAfterResume()
        {
            _ = RefreshAuthenticationAndChatAsync();
        }

        private System.Threading.Tasks.Task RefreshAuthenticationAndChatAsync()
        {
            if (ContentFrame.Content is ChatPage chatPage)
                chatPage.RefreshCurrentConversation();
            return System.Threading.Tasks.Task.CompletedTask;
        }

        private void SessionListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (_isRefreshingSessionList) return;
                if (sender is ListView listView && listView.SelectedItem is ListViewItem item && item.Tag is SessionInfo session)
                {
                    listView.SelectedItem = null;
                    OpenSession(session);
                }
            }
            catch { }
        }

        private void FileLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            DiagnosticLog.Write("files", "open_clicked");
            try
            {
                HideSettingsFrame();
                HideSidebar(true);
                if (!ContentFrame.Navigate(typeof(FileLibraryPage)))
                {
                    ShowContentNavigationFailure(typeof(FileLibraryPage), new InvalidOperationException("file_navigation_rejected"));
                    return;
                }
                ContentFrame.BackStack.Clear();
                ContentFrame.Visibility = Visibility.Visible;
                _activeSessionId = null;
                UpdateSessionSelectionVisuals();
                SetTopBarTitle(UiText.T("文件"));
                SetCurrentChatRefreshVisible(false);
                DiagnosticLog.Write("files", "navigation_completed");
            }
            catch (Exception ex) { ShowContentNavigationFailure(typeof(FileLibraryPage), ex); }
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShowSettingsPage(typeof(SettingsPage));
            }
            catch { }
        }

        /// <summary>侧边栏左下角头像/用户名：点击直接进入账户设置页。</summary>
        private void UserProfileButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShowSettingsPage(typeof(SettingsAccountPage));
            }
            catch { }
        }

        /// <summary>顶栏唯一刷新按钮：刷新对话列表（含文件夹/本地会话）+ 当前对话内容。</summary>
        private async void RefreshCurrentChatButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                RefreshCurrentChatButton.IsEnabled = false;
                RefreshCurrentChatButton.Content = "\uE895";
                if (ContentFrame.Content is ChatPage chatPage)
                    chatPage.RefreshCurrentConversation();
                // 刷新必须在有限时间内收尾：网络请求悬挂时 _sessionRefreshLock 会一直占着，
                // 按钮永远停在「已触发」样式且点不动。超时后无条件恢复按钮，后台任务继续。
                System.Threading.Tasks.Task refreshTask = RefreshSessionsFromServer();
                await System.Threading.Tasks.Task.WhenAny(
                    refreshTask,
                    System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(20)));
            }
            catch
            {
            }
            finally
            {
                RefreshCurrentChatButton.Content = "\uE72C";
                RefreshCurrentChatButton.IsEnabled = true;
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);
                _isNavigatedAway = false;
                if (_initialized) LoadUserInfo();
                if (e.Parameter is string username && !string.IsNullOrEmpty(username))
                {
                    UsernameTextBlock.Text = username;
                }
                // 划词翻译完成后刷新侧边栏，显示/更新置顶的划词翻译对话
                SelectionBridgeService.TranslationSaved -= SelectionBridgeService_TranslationSaved;
                SelectionBridgeService.TranslationSaved += SelectionBridgeService_TranslationSaved;
            }
            catch { }
        }

        /// <summary>划词翻译保存到临时对话后刷新会话列表（事件在后台线程触发，需切回 UI 线程）。</summary>
        private void SelectionBridgeService_TranslationSaved(object sender, EventArgs e)
        {
            try
            {
                var dispatcher = Dispatcher;
                if (dispatcher == null)
                    return;
                _ = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                {
                    if (_isNavigatedAway)
                        return;
                    await RefreshSessionsFromServer();
                });
            }
            catch { }
        }
    }
}
