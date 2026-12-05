using System;
using System.Threading.Tasks;
using System.Threading;
using System.Diagnostics;
using System.Text;
using Windows.UI.Core;
using CX_RAI.Services;
using MicaNativeHarness.Pages;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace MicaNativeHarness.Harness
{
    internal sealed class StressScenario
    {
        private readonly Frame _pageFrame;
        private readonly Border _pixelProbe;
        private readonly Border _titleBarSurface;
        private readonly Border _sidebarSurface;
        private readonly Border _headerSurface;
        private readonly Border _headerOptOut;
        private readonly Border _assistantBubble;
        private readonly Border _userBubble;
        private readonly StackPanel _stackedSurfaces;
        private readonly ToggleSwitch _materialToggle;
        private readonly Button _menuButton;
        private readonly MenuFlyout _menuFlyout;
        private readonly Popup _popup;
        private readonly FlyoutPresenter _popupPresenter;
        private readonly StackPanel _popupHost;
        private bool _popupVisible;
        private Type _currentPageType;

        public StressScenario(Grid host)
        {
            Root = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
            Grid.SetRowSpan(Root, 3);
            _pageFrame = new Frame { Margin = new Thickness(0, 480, 0, 0) };
            _pixelProbe = new Border { Width = 280, Height = 180, Background = new SolidColorBrush(Colors.Transparent) };
            _pixelProbe.Child = new TextBlock { Text = "QA pixel probe", Margin = new Thickness(8), FontSize = 12 };

            _titleBarSurface = new Border { Tag = "TitleBarSurface", Height = 40, Background = new SolidColorBrush(Colors.Transparent) };
            _titleBarSurface.Child = new TextBlock { Text = "QA title bar", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _sidebarSurface = new Border { Tag = "SidebarSurface", Width = 220, Margin = new Thickness(0, 40, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
            _sidebarSurface.Child = new TextBlock { Text = "QA sidebar", Margin = new Thickness(8), FontSize = 12 };
            _headerSurface = new Border { Tag = "PageHeaderSurface", Height = 72, Margin = new Thickness(220, 40, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
            _headerSurface.Child = new TextBlock { Text = "QA fixed header", Margin = new Thickness(8), FontSize = 12 };
            _headerOptOut = new Border { Tag = "PageHeaderSurface", Name = "HeaderOptOut", Height = 48, Margin = new Thickness(220, 112, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
            _headerOptOut.Child = new TextBlock { Text = "QA image opt-out header", Margin = new Thickness(8), FontSize = 11 };

            _stackedSurfaces = new StackPanel { Margin = new Thickness(220, 160, 0, 0) };
            _stackedSurfaces.Children.Add(new Button { Content = "QA primary", Width = 180, HorizontalAlignment = HorizontalAlignment.Left });
            _stackedSurfaces.Children.Add(new TextBox { Text = "QA text", Width = 180, Margin = new Thickness(0, 8, 0, 0) });
            _stackedSurfaces.Children.Add(new CheckBox { Content = "QA check", Margin = new Thickness(0, 8, 0, 0) });
            _stackedSurfaces.Children.Add(new ToggleSwitch { Header = "QA switch", Margin = new Thickness(0, 8, 0, 0) });
            _materialToggle = new ToggleSwitch { Header = "QA material", IsOn = true, Margin = new Thickness(220, 300, 0, 0) };

            _assistantBubble = new Border { Width = 240, Height = 64, Margin = new Thickness(220, 344, 0, 0) };
            _assistantBubble.Child = new TextBlock { Text = "QA assistant bubble", Margin = new Thickness(8), FontSize = 12 };
            _userBubble = new Border { Width = 240, Height = 64, Margin = new Thickness(472, 344, 0, 0) };
            _userBubble.Child = new TextBlock { Text = "QA user bubble", Margin = new Thickness(8), FontSize = 12 };

            _menuButton = new Button { Content = "QA popup", Margin = new Thickness(220, 412, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            _menuFlyout = new MenuFlyout();
            _menuFlyout.Items.Add(new MenuFlyoutItem { Text = "QA item" });
            var subMenu = new MenuFlyoutSubItem { Text = "QA submenu" };
            subMenu.Items.Add(new MenuFlyoutItem { Text = "QA nested item" });
            _menuFlyout.Items.Add(subMenu);
            _menuButton.Flyout = _menuFlyout;

            _popupPresenter = new FlyoutPresenter { Background = new SolidColorBrush(Colors.Transparent), Margin = new Thickness(620, 240, 0, 0) };
            _popupPresenter.Content = new TextBlock { Text = "QA popup presenter", Margin = new Thickness(8) };
            _popupHost = new StackPanel { Visibility = Visibility.Collapsed };
            _popupHost.Children.Add(_popupPresenter);
            _popup = new Popup { Child = _popupHost, IsLightDismissEnabled = true, HorizontalOffset = 620, VerticalOffset = 240 };

            Root.Children.Add(_pixelProbe);
            Root.Children.Add(_titleBarSurface);
            Root.Children.Add(_sidebarSurface);
            Root.Children.Add(_headerSurface);
            Root.Children.Add(_headerOptOut);
            Root.Children.Add(_stackedSurfaces);
            Root.Children.Add(_materialToggle);
            Root.Children.Add(_assistantBubble);
            Root.Children.Add(_userBubble);
            Root.Children.Add(_menuButton);
            Root.Children.Add(_pageFrame);
            Root.Children.Add(_popup);
            host.Children.Add(Root);
        }

        public Grid Root { get; private set; }
        public bool VisualTransitions { get; set; }
        public int PageSwitchCount { get; private set; }
        public NativeAcceptance Acceptance { get; private set; }
        private HarnessBootstrapper _options;

        public async Task InitializeAsync()
        {
            CX_RAI.Models.ServerConfig.QaSetVisualEffectsEnabled(true);
            CX_RAI.Models.ServerConfig.QaSetMicaEffectEnabled(true);
            _pageFrame.Navigate(typeof(DashboardPage));
            _currentPageType = typeof(DashboardPage);
            PageSwitchCount++;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.PageSwitches++;
            await Task.Delay(80);
            Windows11VisualStyleService.InitializeWindow((Frame)Window.Current.Content);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.InitializeWindowCalls++;
            DpChangeInstrumentation.AttachTree(Root);
            Windows11VisualStyleService.RefreshElement(Root);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.RefreshElementCalls++;
            Windows11VisualStyleService.StyleAssistantReplyBubble(_assistantBubble);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.StyleAssistantReplyBubbleCalls++;
            Windows11VisualStyleService.StyleUserMessageBubble(_userBubble);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.StyleUserMessageBubbleCalls++;
            Windows11VisualStyleService.Refresh();
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.RefreshCalls++;
            await Task.Delay(48);
        }

        public void BeginRun(HarnessBootstrapper options)
        {
            _options = options; Acceptance = new NativeAcceptance(); Acceptance.Begin(options.MaxLagMs);
        }

        public async Task PrepareSweepAsync(int sweep, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (VisualTransitions) await ApplyThemeAsync((sweep % 2) == 0 ? ElementTheme.Light : ElementTheme.Dark);
            StressRunLoop.Phase("settings navigate begin");
            NavigateTracked(typeof(SettingsPage), sweep);
            StressRunLoop.Phase("settings navigate end; settle begin");
            Acceptance.SettingsOpened++;
            await Task.Delay(_options.SettleMs, token);
            DpChangeInstrumentation.AttachTree(Window.Current.Content);
            var settings = (SettingsPage)_pageFrame.Content;
            var dispatcher = Window.Current.Dispatcher;
            StressRunLoop.Phase("settings settled; stream start");
            Task stream = StreamAsync(dispatcher, sweep, token);
            try
            {
                StressRunLoop.Phase("mica off begin");
                settings.SetMica(false);
                StressRunLoop.Phase("mica off assigned; settle begin");
                await Task.Delay(_options.SettleMs, token);
                Acceptance.OffChecks++; Acceptance.CheckOwnership("mica-off", false);
                StressRunLoop.Phase("mica on begin");
                settings.SetMica(true);
                StressRunLoop.Phase("mica on assigned; settle begin");
                await Task.Delay(_options.SettleMs, token);
                Acceptance.OnChecks++; Acceptance.CheckOwnership("mica-on", null);
                StressRunLoop.Phase("dashboard navigate begin");
                NavigateTracked(typeof(DashboardPage), sweep);
                StressRunLoop.Phase("dashboard navigate end; settle begin");
                Acceptance.SettingsClosed++;
                await Task.Delay(_options.SettleMs, token);
                // A transient native control with an owned brush exercises detach + release.
                var transient = new Border { Background = new SolidColorBrush(Colors.CornflowerBlue), Width = 4, Height = 4 };
                Root.Children.Add(transient);
                DpChangeInstrumentation.AttachTree(transient);
                await Task.Delay(20, token);
                Root.Children.Remove(transient);
                DpChangeInstrumentation.DetachTree(transient);
                Acceptance.Retire(transient.Background, sweep);
                Acceptance.Retire(transient, sweep);
                transient = null;
            }
            finally { StressRunLoop.Phase("stream drain begin"); await stream; StressRunLoop.Phase("stream drain end"); }
            settings = null;
            // Drain layout/Loaded work before the idle-only brush-identity assertion.
            await Acceptance.MeasureDispatcherAsync();
            await Task.Delay(_options.SettleMs, token);
            DpChangeInstrumentation.AttachTree(Window.Current.Content);
            var rootFrame = (Frame)Window.Current.Content;
            StressRunLoop.Phase("idle refresh begin");
            Brush before = rootFrame.Background;
            DpChangeInstrumentation.BeginWindow();
            var refreshWatch = Stopwatch.StartNew();
            long longestRefreshMs = 0;
            for (int i = 0; i < _options.RefreshBurst; i++)
            {
                long callStarted = Stopwatch.GetTimestamp();
                Windows11VisualStyleService.Refresh();
                longestRefreshMs = Math.Max(longestRefreshMs, (Stopwatch.GetTimestamp() - callStarted) * 1000 / Stopwatch.Frequency);
                MicaNativeHarness.Stubs.MaterialAccessTelemetry.RefreshCalls++;
                Acceptance.RefreshRequests++;
            }
            Acceptance.RefreshTiming(refreshWatch.ElapsedMilliseconds, longestRefreshMs);
            await Acceptance.MeasureDispatcherAsync();
            await Task.Delay(_options.SettleMs, token);
            StressRunLoop.Phase("idle refresh settled");
            Acceptance.Stable(before, rootFrame.Background, DpChangeInstrumentation.EndWindow());
            Acceptance.CheckOwnership("idle-enabled", null);
            if (VisualTransitions && sweep % 10 == 0)
            {
                await SetCustomBackgroundAsync(true);
                Acceptance.CheckOwnership("QA-custom-background", false);
                await SetCustomBackgroundAsync(false);
                await StartMenuAsync(); await StopMenuAsync();
            }
        }

        private void NavigateTracked(Type pageType, int sweep)
        {
            object old = _pageFrame.Content;
            if (!_pageFrame.Navigate(pageType)) throw new InvalidOperationException("QA navigation failed");
            _pageFrame.BackStack.Clear(); _pageFrame.ForwardStack.Clear();
            Acceptance.Retire(old, sweep);
            _currentPageType = pageType; PageSwitchCount++;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.PageSwitches++;
        }

        private async Task StreamAsync(CoreDispatcher dispatcher, int sweep, CancellationToken token)
        {
            var text = (TextBlock)_assistantBubble.Child;
            var reveal = new StreamTextReveal();
            var buffer = new StringBuilder();
            await Task.Run(async () =>
            {
                for (int i = 0; i < _options.StreamChunks; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string chunk = "Native " + sweep + ":" + i + " \U0001F680 e\u0301 ";
                    if (i == 3) chunk += "~~~rai_ask_user\n{\"question\":\"QA\"}\n~~~\n";
                    buffer.Append(chunk);
                    var watch = Stopwatch.StartNew();
                    await dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        Acceptance.StreamChunks++;
                        text.Text = reveal.Advance(ChatPresentationPolicy.StreamingText(buffer.ToString()));
                        Acceptance.StreamApplied++;
                        Acceptance.StreamLatency(watch.ElapsedMilliseconds);
                    });
                    await Task.Delay(40, token);
                }
                await dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    string expected = ChatPresentationPolicy.StreamingText(buffer.ToString());
                    text.Text = expected; Acceptance.StreamTailFlushes++;
                    if (text.Text != expected || text.Text.Contains("rai_ask_user") || text.Text.Contains("{\"question\"")) Acceptance.StreamMismatches++;
                });
            }, token);
        }

        public async Task CleanupAsync(int sweep)
        {
            await HidePopupAsync(); await StopMenuAsync();
            object old = _pageFrame.Content;
            _pageFrame.Content = null; _pageFrame.BackStack.Clear(); _pageFrame.ForwardStack.Clear();
            Acceptance.Retire(old, sweep); old = null;
            BackgroundPersonalizationService.QaReset();
            CX_RAI.Models.ServerConfig.QaSetMicaEffectEnabled(true);
            Windows11VisualStyleService.Refresh();
            await Task.Delay(_options.SettleMs);
            await Acceptance.FinishAsync(sweep);
        }

        public async Task ToggleMaterialAsync()
        {
            _materialToggle.IsOn = !_materialToggle.IsOn;
            CX_RAI.Models.ServerConfig.QaSetMicaEffectEnabled(_materialToggle.IsOn);
            Windows11VisualStyleService.Refresh();
            _stackedSurfaces.Visibility = _materialToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.ToggleCalls++;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        public async Task ApplyThemeAsync(ElementTheme theme)
        {
            ((Frame)Window.Current.Content).RequestedTheme = theme;
            _pageFrame.RequestedTheme = theme;
            if (_pageFrame.Content is FrameworkElement content) content.RequestedTheme = theme;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.ThemeSwitches++;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        private void NavigateIfNeeded(Type pageType)
        {
            if (_currentPageType == pageType && _pageFrame.Content != null) return;
            _pageFrame.Navigate(pageType);
            _currentPageType = pageType;
            PageSwitchCount++;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.PageSwitches++;
        }

        private async Task SetCustomBackgroundAsync(bool active)
        {
            if (active)
            {
                var image = new WriteableBitmap(2, 2);
                var border = new Border { Background = new ImageBrush { ImageSource = image } };
                BackgroundPersonalizationService.QaConfigureCustom(true, border.Background, true);
                _pixelProbe.Background = new ImageBrush { ImageSource = image };
            }
            else
            {
                BackgroundPersonalizationService.QaConfigureCustom(false, null, false);
                _pixelProbe.Background = new SolidColorBrush(Colors.Transparent);
            }
            Windows11VisualStyleService.RefreshElement(Root);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.RefreshElementCalls++;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        private async Task StartMenuAsync()
        {
            _menuFlyout.ShowAt(_menuButton);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.StyleMenuFlyoutCalls++;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.MenuOpens++;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        private async Task StopMenuAsync()
        {
            _menuFlyout.Hide();
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        private async Task ShowPopupAsync()
        {
            _popupHost.Visibility = Visibility.Visible;
            _popupPresenter.Background = new SolidColorBrush(Colors.Transparent);
            Windows11VisualStyleService.StyleFlyoutPresenter(_popupPresenter);
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.StyleFlyoutPresenterCalls++;
            _popup.IsOpen = true;
            _popupVisible = true;
            MicaNativeHarness.Stubs.MaterialAccessTelemetry.FlyoutOpens++;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }

        private async Task HidePopupAsync()
        {
            if (_popupVisible)
            {
                _popup.IsOpen = false;
                _popupVisible = false;
            }
            _popupHost.Visibility = Visibility.Collapsed;
            await Task.Delay(VisualTransitions ? 500 : 16);
        }
    }
}