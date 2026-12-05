using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsNotificationsPage : Page
    {
        private bool _isLoading = true;

        public SettingsNotificationsPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        private void LoadSettings()
        {
            _isLoading = true;
            ReplyWindowsNotificationCheckBox.IsChecked = ServerConfig.GetReplyWindowsNotificationEnabled();
            ReplyUnreadBadgeCheckBox.IsChecked = ServerConfig.GetReplyUnreadBadgeEnabled();
            ImageDownloadNotificationCheckBox.IsChecked = ServerConfig.GetImageDownloadNotificationEnabled();
            ToolPermissionNotificationCheckBox.IsChecked = ServerConfig.GetToolPermissionNotificationEnabled();
            ToolFileNotificationCheckBox.IsChecked = ServerConfig.GetToolFileNotificationEnabled();
            HelperErrorNotificationCheckBox.IsChecked = ServerConfig.GetHelperErrorNotificationEnabled();
            _isLoading = false;
        }
        protected override void OnNavigatedTo(NavigationEventArgs e) { base.OnNavigatedTo(e); if (SettingsPageNavigation.IsPreloading) return; SettingsPageNavigation.SetTitle(UiText.T("通知")); LoadSettings(); }
        private void ReplyWindowsNotificationCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_isLoading) ServerConfig.SetReplyWindowsNotificationEnabled(ReplyWindowsNotificationCheckBox.IsChecked == true); }
        private void ReplyUnreadBadgeCheckBox_Changed(object sender, RoutedEventArgs e) { if (_isLoading) return; ServerConfig.SetReplyUnreadBadgeEnabled(ReplyUnreadBadgeCheckBox.IsChecked == true); var rootFrame = Window.Current.Content as Frame; if (rootFrame?.Content is MainPage mainPage) mainPage.RefreshReplyNotificationIndicators(); }
        private void ImageDownloadNotificationCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_isLoading) ServerConfig.SetImageDownloadNotificationEnabled(ImageDownloadNotificationCheckBox.IsChecked == true); }
        private void ToolPermissionNotificationCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_isLoading) ServerConfig.SetToolPermissionNotificationEnabled(ToolPermissionNotificationCheckBox.IsChecked == true); }
        private void ToolFileNotificationCheckBox_Changed(object sender, RoutedEventArgs e) { if (!_isLoading) ServerConfig.SetToolFileNotificationEnabled(ToolFileNotificationCheckBox.IsChecked == true); }
        private void HelperErrorNotificationCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            ServerConfig.SetHelperErrorNotificationEnabled(HelperErrorNotificationCheckBox.IsChecked == true);
            // 立即同步到常驻 CXRAIHelper，控制其划词失败托盘气泡；不必等下一次心跳。
            _ = CommandBridgeService.SetAppLifetimeAsync(false);
        }
        private void BackButton_Click(object sender, RoutedEventArgs e) { if (Frame.CanGoBack) Frame.GoBack(); }
    }
}
