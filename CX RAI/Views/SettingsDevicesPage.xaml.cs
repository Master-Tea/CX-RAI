using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsDevicesPage : Page
    {
        private bool _isNavigatedAway;
        private int _loadVersion;

        public SettingsDevicesPage()
        {
            InitializeComponent();
            Mdl2Presentation.ApplyFlatSection(CurrentDeviceSurface);
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = false;
            RenderCurrentDevice();
            SettingsPageNavigation.SetTitle(UiText.T("登录设备管理"));
            _ = LoadDevicesAsync(++_loadVersion);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = true;
            _loadVersion++;
        }

        private void RenderCurrentDevice()
        {
            LoginDevice device = DeviceService.Instance.GetCurrentDevice();
            CurrentDeviceNameTextBlock.Text = device.DeviceName + UiText.T("（本机）");
            CurrentDeviceSystemTextBlock.Text = UiText.T("系统版本：") + device.OsName + " " + device.OsVersion;
            CurrentDeviceEngineTextBlock.Text = UiText.T("浏览器内核：") + device.BrowserName;
        }

        private async Task LoadDevicesAsync(int? version = null)
        {
            SetLoadingState(true, UiText.T("正在加载登录设备..."));
            var result = await DeviceService.Instance.GetDevicesAsync();
            if (_isNavigatedAway || (version.HasValue && version.Value != _loadVersion))
                return;

            SetLoadingState(false, result.success ? UiText.T("已更新登录设备列表。") : result.message);
            if (!result.success)
            {
                NoActiveDevicesTextBlock.Visibility = Visibility.Visible;
                NoActiveDevicesTextBlock.Text = UiText.T("暂时无法加载活动会话。");
                return;
            }

            RenderDevices(result.active, ActiveDeviceListPanel, NoActiveDevicesTextBlock, UiText.T("没有活动登录会话。"));
            RenderDevices(result.history, HistoryDeviceListPanel, NoHistoryDevicesTextBlock, UiText.T("没有历史登录会话。"));
        }

        private static void RenderDevices(List<LoginDevice> devices, StackPanel panel, TextBlock emptyText, string emptyMessage)
        {
            panel.Children.Clear();
            bool hasDevices = devices != null && devices.Count > 0;
            emptyText.Visibility = hasDevices ? Visibility.Collapsed : Visibility.Visible;
            emptyText.Text = emptyMessage;
            if (!hasDevices)
                return;

            foreach (LoginDevice device in devices)
            {
                var name = new TextBlock
                {
                    Text = (string.IsNullOrWhiteSpace(device.DeviceName) ? UiText.T("未命名设备") : device.DeviceName) + (device.IsCurrent ? UiText.T("（本机）") : ""),
                    FontSize = 15,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                string revocation = device.RevokedAt.HasValue ? UiText.T("\n撤销时间：") + FormatTimestamp(device.RevokedAt.Value) +
                    (string.IsNullOrWhiteSpace(device.RevokeReason) ? "" : UiText.T("\n撤销原因：") + device.RevokeReason) : "";
                var details = new TextBlock
                {
                    Text = UiText.T("位置：") + (device.Location ?? "Unknown location") + UiText.T("\n浏览器：") + FormatBrowser(device) +
                        UiText.T("\n系统：") + FormatSystem(device) + UiText.T("\n登录方式：") + (device.AuthMethod ?? UiText.T("未知")) +
                        UiText.T("\n创建时间：") + FormatTimestamp(device.CreatedAt) + UiText.T("\n最后活动：") + FormatTimestamp(device.LastUsedAt) +
                        UiText.T("\n过期时间：") + FormatTimestamp(device.ExpiresAt) + revocation,
                    FontSize = 13,
                    Foreground = (Windows.UI.Xaml.Media.Brush)Application.Current.Resources["RaiSecondaryTextBrush"],
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 5, 0, 0)
                };
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                row.Children.Add(name);
                row.Children.Add(details);
                panel.Children.Add(row);
            }
        }

        private static string FormatBrowser(LoginDevice device)
        {
            return string.IsNullOrWhiteSpace(device.BrowserVersion) ? (device.BrowserName ?? "Unknown browser") :
                (device.BrowserName ?? "Unknown browser") + " " + device.BrowserVersion;
        }

        private static string FormatSystem(LoginDevice device)
        {
            return string.IsNullOrWhiteSpace(device.OsVersion) ? (device.OsName ?? UiText.T("未知")) :
                (device.OsName ?? UiText.T("未知")) + " " + device.OsVersion;
        }

        private static string FormatTimestamp(long value)
        {
            if (value <= 0)
                return UiText.T("未知");

            // The API currently returns Unix seconds; retain support for millisecond values.
            DateTimeOffset timestamp = value < 100000000000L
                ? DateTimeOffset.FromUnixTimeSeconds(value)
                : DateTimeOffset.FromUnixTimeMilliseconds(value);
            return timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadDevicesAsync();
        }

        private async void LogoutAllDevicesButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = new ContentDialog
            {
                Title = UiText.T("登出所有设备"),
                Content = UiText.T("这将立即退出包括本机在内的所有登录设备。"),
                PrimaryButtonText = UiText.T("确认登出"),
                CloseButtonText = UiText.T("取消")
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                return;

            LogoutAllDevicesButton.IsEnabled = false;
            LogoutAllDevicesButton.Content = UiText.T("正在登出...");
            var result = await AuthService.Instance.LogoutAllDevicesAsync();
            if (_isNavigatedAway)
                return;

            if (!result.success)
            {
                LogoutAllDevicesButton.IsEnabled = true;
                LogoutAllDevicesButton.Content = UiText.T("登出所有设备");
                StatusTextBlock.Text = result.message;
                await new ContentDialog { Title = UiText.T("登出失败"), Content = result.message, CloseButtonText = UiText.T("确定") }.ShowAsync();
                return;
            }

            (Window.Current.Content as Frame)?.Navigate(typeof(LoginPage));
        }

        private void SetLoadingState(bool loading, string message)
        {
            RefreshButton.IsEnabled = !loading;
            RefreshButton.Content = loading ? UiText.T("正在刷新...") : UiText.T("刷新登录设备");
            StatusTextBlock.Text = message ?? string.Empty;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }
    }
}
