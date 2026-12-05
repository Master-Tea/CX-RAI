using System;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsAccountPage : Page
    {
        private bool _isNavigatedAway;
        private readonly UserAvatarPresenter _userAvatarPresenter;
        private MembershipInfo _membership;
        private bool _hasLoadedAccount;
        private bool _isLoadingAccount = true;
        private int _membershipVersion;

        private static bool Uses14393Compatibility => ServerConfig.Is14393CompatibilityModeForced();

        public SettingsAccountPage()
        {
            InitializeComponent();
            Mdl2Presentation.ApplyFlatSection(MembershipSummarySurface);
            Mdl2Presentation.ApplyFlatSection(ProPlanCard);
            Mdl2Presentation.ApplyFlatSection(MaxPlanCard);
            if (UiStyleService.IsMdl2) MembershipBadgeBorder.CornerRadius = new CornerRadius(0);
            NavigationCacheMode = NavigationCacheMode.Enabled;
            _userAvatarPresenter = new UserAvatarPresenter(AvatarPreviewBorder, AvatarPreviewImageBorder, AvatarPreviewTextBlock);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            bool returning = _isNavigatedAway || !_hasLoadedAccount;
            _isNavigatedAway = false;
            if (returning)
            {
                _isLoadingAccount = true;
                try { LoadAccount(); }
                finally { _isLoadingAccount = false; }
            }
            _hasLoadedAccount = true;
            SettingsPageNavigation.SetTitle(UiText.T("账户"));
            if (ServerConfig.IsLoggedIn())
                _ = RefreshMembershipAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = true;
            _membershipVersion++;
            _userAvatarPresenter.Suspend();
        }

        private void LoadAccount()
        {
            AutoLoginCheckBox.IsChecked = ServerConfig.GetAutoLoginEnabled();
            if (!ServerConfig.IsLoggedIn())
            {
                _userAvatarPresenter.Show(null, null, null, null);
                UsernameTextBlock.Text = UiText.T("未登录");
                EmailTextBlock.Text = "";
                ChangeAvatarButton.Visibility = Visibility.Collapsed;
                EditUsernameButton.Visibility = Visibility.Collapsed;
                LogoutButton.Visibility = Visibility.Collapsed;
                DevicesButton.Visibility = Visibility.Collapsed;
                MembershipPanel.Visibility = Visibility.Collapsed;
                MembershipBadgeBorder.Visibility = Visibility.Collapsed;
                CheckinButton.Visibility = Visibility.Collapsed;
                return;
            }

            string username = ServerConfig.GetUsername();
            UsernameTextBlock.Text = string.IsNullOrWhiteSpace(username) ? UiText.T("用户") : username;
            EmailTextBlock.Text = ServerConfig.GetEmail();
            EditUsernameButton.Visibility = Visibility.Visible;
            MembershipPanel.Visibility = Visibility.Visible;
            string scope = ServerConfig.GetCacheScope();
            string origin = ServerConfig.GetServerUrl();
            string avatar = ServerConfig.GetAvatarUrl();
            _userAvatarPresenter.Show(origin, avatar, username, () =>
                !_isNavigatedAway && scope == ServerConfig.GetCacheScope() &&
                origin == ServerConfig.GetServerUrl() && avatar == ServerConfig.GetAvatarUrl(), scope);
        }

        private async Task RefreshMembershipAsync()
        {
            int version = ++_membershipVersion;
            MembershipSyncStatusTextBlock.Text = UiText.T("正在同步会员状态...");
            var result = await MembershipService.Instance.GetMembershipAsync();
            if (_isNavigatedAway || version != _membershipVersion) return;

            if (!result.success || result.membership == null)
            {
                MembershipSyncStatusTextBlock.Text = result.message ?? UiText.T("会员状态同步失败。");
                return;
            }

            _membership = result.membership;
            UpdateMembershipDisplay();
            MembershipSyncStatusTextBlock.Text = UiText.T("已与网页版会员状态同步。");
        }

        private void UpdateMembershipDisplay()
        {
            if (_membership == null) return;

            string tier = _membership.DisplayMembership;
            MembershipBadgeTextBlock.Text = tier;
            MembershipBadgeBorder.Background = new SolidColorBrush(tier == "Pro"
                ? Color.FromArgb(255, 0, 120, 212)
                : tier == "MAX"
                    ? Color.FromArgb(255, 244, 185, 66)
                    : Color.FromArgb(255, 108, 108, 108));
            if (UiStyleService.IsMdl2)
            {
                MembershipBadgeBorder.Background = (Brush)Application.Current.Resources["SystemControlBackgroundBaseLowBrush"];
                MembershipBadgeTextBlock.Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"];
            }
            MembershipBadgeBorder.Visibility = Visibility.Visible;
            MembershipStatusTextBlock.Text = UiText.T("当前会员: ") + tier;
            PointsTextBlock.Text = _membership.TotalPoints.ToString("N0");
            MembershipExpiryTextBlock.Text = _membership.MembershipEnd.HasValue
                ? UiText.T("当前到期: ") + _membership.MembershipEnd.Value.LocalDateTime.ToString("yyyy/M/d")
                : (tier == "free" ? UiText.T("点数可长期累积，可兑换 Pro 或 MAX。") : UiText.T("会员有效期由服务器同步。"));

            CheckinButton.Visibility = Visibility.Visible;
            CheckinButton.IsEnabled = _membership.CanCheckin;
            CheckinButton.Content = _membership.CanCheckin ? UiText.T("每日签到 +20") : UiText.T("今日已签到");

            UpdateRedeemButton(RedeemProButton, "Pro");
            UpdateRedeemButton(RedeemMaxButton, "MAX");
        }

        private void UpdateRedeemButton(Button button, string tier)
        {
            int cost = MembershipService.GetPointsCost(tier);
            bool activeTier = _membership.IsTierActive(tier);
            bool higherTierActive = tier == "Pro" && _membership.IsTierActive("MAX");
            button.IsEnabled = !higherTierActive && _membership.TotalPoints >= cost;
            button.Content = higherTierActive ? UiText.T("当前为更高档位") :
                activeTier ? UiText.T("续期 30 天") :
                (_membership.TotalPoints >= cost ? cost.ToString("N0") + UiText.T(" 点兑换") : UiText.T("点数不足"));
        }

        private async void CheckinButton_Click(object sender, RoutedEventArgs e)
        {
            CheckinButton.IsEnabled = false;
            CheckinButton.Content = UiText.T("签到中...");
            var result = await MembershipService.Instance.CheckinAsync();
            if (_isNavigatedAway) return;

            if (!result.success)
            {
                await ShowMessageAsync(UiText.T("签到失败"), result.message);
            }
            else
            {
                await ShowMessageAsync(UiText.T("签到成功"), UiText.T("每日签到奖励已到账。"));
            }
            await RefreshMembershipAsync();
        }

        private async void EditUsernameButton_Click(object sender, RoutedEventArgs e)
        {
            if (Uses14393Compatibility)
            {
                BeginInlineUsernameEdit();
                return;
            }

            var usernameInput = new TextBox
            {
                Text = ServerConfig.GetUsername(),
                PlaceholderText = UiText.T("输入用户名"),
                MaxLength = 80,
                MinWidth = 240
            };
            var dialog = new ContentDialog
            {
                Title = UiText.T("修改用户名"),
                Content = usernameInput,
                PrimaryButtonText = UiText.T("保存"),
                CloseButtonText = UiText.T("取消")
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            await SaveUsernameAsync((usernameInput.Text ?? string.Empty).Trim(), true);
        }

        private void BeginInlineUsernameEdit()
        {
            UsernameEditorTextBox.Text = ServerConfig.GetUsername();
            UsernameEditStatusTextBlock.Text = string.Empty;
            UsernameEditStatusTextBlock.Visibility = Visibility.Collapsed;
            UsernameEditorPanel.Visibility = Visibility.Visible;
            EditUsernameButton.Visibility = Visibility.Collapsed;
            UsernameEditorTextBox.Focus(FocusState.Programmatic);
        }

        private async void SaveUsernameButton_Click(object sender, RoutedEventArgs e)
        {
            await SaveInlineUsernameAsync();
        }

        private async void UsernameEditorTextBox_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && SaveUsernameButton.IsEnabled)
            {
                e.Handled = true;
                await SaveInlineUsernameAsync();
            }
        }

        private void CancelUsernameButton_Click(object sender, RoutedEventArgs e)
        {
            EndInlineUsernameEdit();
        }

        private async Task SaveInlineUsernameAsync()
        {
            SaveUsernameButton.IsEnabled = false;
            CancelUsernameButton.IsEnabled = false;
            bool saved = await SaveUsernameAsync((UsernameEditorTextBox.Text ?? string.Empty).Trim(), false);
            if (_isNavigatedAway) return;

            if (saved)
            {
                EndInlineUsernameEdit();
                return;
            }

            SaveUsernameButton.IsEnabled = true;
            CancelUsernameButton.IsEnabled = true;
        }

        private void EndInlineUsernameEdit()
        {
            UsernameEditorPanel.Visibility = Visibility.Collapsed;
            EditUsernameButton.Visibility = Visibility.Visible;
            SaveUsernameButton.IsEnabled = true;
            CancelUsernameButton.IsEnabled = true;
        }

        private async Task<bool> SaveUsernameAsync(string username, bool showDialogOnFailure)
        {
            if (username.Length > 80)
            {
                await ShowUsernameSaveFailureAsync(UiText.T("用户名不能超过 80 个字符。"), showDialogOnFailure);
                return false;
            }
            if (string.Equals(username, ServerConfig.GetUsername(), StringComparison.Ordinal))
                return true;

            EditUsernameButton.IsEnabled = false;
            var result = await AuthService.Instance.UpdateUsernameAsync(username);
            EditUsernameButton.IsEnabled = true;
            if (_isNavigatedAway) return false;

            if (!result.success)
            {
                await ShowUsernameSaveFailureAsync(result.message, showDialogOnFailure);
                return false;
            }

            string savedUsername = result.username ?? username;
            ServerConfig.SetUsername(savedUsername);
            UsernameTextBlock.Text = string.IsNullOrWhiteSpace(savedUsername) ? UiText.T("用户") : savedUsername;
            AvatarPreviewTextBlock.Text = string.IsNullOrWhiteSpace(savedUsername) ? "U" : savedUsername.Substring(0, 1).ToUpper();
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage) mainPage.RefreshUserAvatar();
            if (showDialogOnFailure)
                await ShowMessageAsync(UiText.T("用户名已更新"), UiText.T("已同步到服务器。"));
            return true;
        }

        private async Task ShowUsernameSaveFailureAsync(string message, bool showDialog)
        {
            if (!showDialog)
            {
                UsernameEditStatusTextBlock.Text = string.IsNullOrWhiteSpace(message) ? UiText.T("用户名更新失败。") : message;
                UsernameEditStatusTextBlock.Visibility = Visibility.Visible;
                return;
            }

            await ShowMessageAsync(UiText.T("用户名更新失败"), message);
        }

        private async void RedeemProButton_Click(object sender, RoutedEventArgs e) => await RedeemAsync("Pro");

        private async void RedeemMaxButton_Click(object sender, RoutedEventArgs e) => await RedeemAsync("MAX");

        private async Task RedeemAsync(string tier)
        {
            int cost = MembershipService.GetPointsCost(tier);
            var confirm = new ContentDialog
            {
                Title = UiText.T("兑换 ") + tier,
                Content = UiText.T("将使用 ") + cost.ToString("N0") + UiText.T(" 点数兑换 ") + tier + UiText.T(" 会员 30 天。"),
                PrimaryButtonText = UiText.T("确认兑换"),
                CloseButtonText = UiText.T("取消")
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            RedeemProButton.IsEnabled = false;
            RedeemMaxButton.IsEnabled = false;
            var result = await MembershipService.Instance.RedeemAsync(tier);
            if (_isNavigatedAway) return;

            await ShowMessageAsync(result.success ? UiText.T("兑换成功") : UiText.T("兑换失败"), result.success ? UiText.T("会员状态已更新。") : result.message);
            await RefreshMembershipAsync();
        }

        private void AutoLoginCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingAccount || _isNavigatedAway || SettingsPageNavigation.IsPreloading)
                return;
            ServerConfig.SetAutoLoginEnabled(AutoLoginCheckBox.IsChecked == true);
        }

        private async void ChangeAvatarButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".jpg"); picker.FileTypeFilter.Add(".jpeg"); picker.FileTypeFilter.Add(".png"); picker.FileTypeFilter.Add(".gif");
            StorageFile file = await picker.PickSingleFileAsync();
            if (file == null) return;
            ChangeAvatarButton.IsEnabled = false;
            ChangeAvatarButton.Content = UiText.T("上传中...");
            var result = await AuthService.Instance.UploadAvatarAsync(file);
            ChangeAvatarButton.IsEnabled = true;
            ChangeAvatarButton.Content = UiText.T("更换头像");
            if (result.success)
            {
                LoadAccount();
                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame?.Content is MainPage mainPage) mainPage.RefreshUserAvatar();
            }
            await ShowMessageAsync(result.success ? UiText.T("头像已更新") : UiText.T("头像上传失败"), result.message);
        }

        private async void LogoutButton_Click(object sender, RoutedEventArgs e)
        {
            await AuthService.Instance.LogoutAsync();
            (Window.Current.Content as Frame)?.Navigate(typeof(LoginPage));
        }

        private void DevicesButton_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SettingsDevicesPage));

        private void BackButton_Click(object sender, RoutedEventArgs e) { if (Frame.CanGoBack) Frame.GoBack(); }
        private static async System.Threading.Tasks.Task ShowMessageAsync(string title, string content) => await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
    }
}
