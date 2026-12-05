using Newtonsoft.Json.Linq;
using System;
using System.Threading.Tasks;
using Windows.System;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class LoginPage : Page
    {
        private QrLoginAttempt _qrAttempt;
        private ContentDialog _qrDialog;

        private async void QrLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_qrAttempt != null) return;
            if (!ServerConfig.TryNormalizeServerUrl(ServerUrlTextBox.Text.Trim(), out string server))
            { await ShowErrorAsync(UiText.T("请填写有效的 HTTPS 服务器地址")); return; }
            if (!string.Equals(ServerConfig.GetServerUrl(), server, StringComparison.OrdinalIgnoreCase))
            {
                ChatService.Instance.ClearSessionsCache();
                AuthService.Instance.ClearWebRefreshSessionCookies();
                ServerConfig.ClearSavedCredentials();
                ServerConfig.ClearLoginData();
            }
            ServerConfig.SetRememberPassword(RememberPasswordCheckBox.IsChecked == true);
            ServerConfig.SetServerUrl(server);
            var attempt = new QrLoginAttempt(server, ServerConfig.GetToken());
            _qrAttempt = attempt;
            var panel = new StackPanel();
            var image = new Windows.UI.Xaml.Controls.Image { Width = 240, Height = 240 };
            var status = new TextBlock { Text = UiText.T("正在生成二维码…"), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(new TextBlock { Text = UiText.T("用已登录 RAI 的手机扫码，核对安全码并确认。二维码每 3 秒轮换，2 分钟后失效。"), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(image); panel.Children.Add(status);
            var dialog = new ContentDialog { Title = UiText.T("扫码登录"), Content = panel, PrimaryButtonText = UiText.T("取消") };
            _qrDialog = dialog;
            bool closed = false, authenticated = false, busy = false;
            Newtonsoft.Json.Linq.JObject owner = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            var imageExpiry = new DispatcherTimer();
            imageExpiry.Tick += (s, args) => { image.Opacity = 0; imageExpiry.Stop(); };
            Func<Task> refresh = async () =>
            {
                if (closed || busy || owner == null) return;
                busy = true; image.Opacity = 0; imageExpiry.Stop();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var state = await AuthService.Instance.QrRequestAsync("image", owner, attempt);
                    if (closed) return;
                    string phase = state.Value<string>("status");
                    status.Text = UiText.T("安全码 ") + state.Value<string>("code") + (phase == "scanned" ? UiText.T(" · 请在手机确认") : UiText.T(" · 等待扫描"));
                    if (phase == "approved")
                    {
                        await AuthService.Instance.QrRequestAsync("consume", owner, attempt);
                        authenticated = true; dialog.Hide(); return;
                    }
                    if (phase == "denied") throw new InvalidOperationException(UiText.T("手机已拒绝此次登录"));
                    if (phase == "pending")
                    {
                        var data = state;
                        string encoded = data.Value<string>("image");
                        if (string.IsNullOrWhiteSpace(encoded) || closed) return;
                        byte[] bytes = Convert.FromBase64String(encoded.Substring(encoded.IndexOf(',') + 1));
                        using (var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                        {
                            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
                            { writer.WriteBytes(bytes); await writer.StoreAsync(); }
                            var bitmap = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                            await bitmap.SetSourceAsync(stream); if (!closed) image.Source = bitmap;
                        }
                        if (closed) return;
                        // Subtract all round-trip/decode time; never display a code past its server lifetime.
                        double remaining = Math.Min(3000, data.Value<double>("rotateAfterMs")) - clock.Elapsed.TotalMilliseconds;
                        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, remaining));
                        if (remaining > 100)
                        {
                            imageExpiry.Interval = TimeSpan.FromMilliseconds(remaining);
                            imageExpiry.Start();
                            image.Opacity = 1;
                        }
                    }
                }
                catch (OperationCanceledException) { timer.Stop(); imageExpiry.Stop(); image.Opacity = 0; }
                catch (Exception ex) { if (closed) return; DiagnosticLog.Write("auth", ex.GetType().Name); status.Text = UiText.T("扫码已失效、被拒绝或网络异常，请关闭后重试。"); timer.Stop(); imageExpiry.Stop(); image.Opacity = 0; }
                finally { busy = false; }
            };
            timer.Tick += async (s, args) => await refresh();
            dialog.Closed += (s, args) => { attempt.Close(); closed = true; timer.Stop(); imageExpiry.Stop(); image.Opacity = 0; };
            try
            {
                var shown = dialog.ShowAsync();
                var created = await AuthService.Instance.QrRequestAsync("create", new Newtonsoft.Json.Linq.JObject(), attempt);
                owner = new Newtonsoft.Json.Linq.JObject { ["id"] = created["id"], ["ownerSecret"] = created["ownerSecret"] };
                if (closed) return;
                timer.Start(); await refresh(); await shown;
                if (authenticated) await OpenMainPageAsync();
            }
            catch (OperationCanceledException) { dialog.Hide(); }
            catch (Exception ex) { if (closed) return; DiagnosticLog.Write("auth", ex.GetType().Name); dialog.Hide(); await ShowErrorAsync(UiText.T("扫码登录未完成，请检查网络后重新尝试。")); }
            finally
            {
                attempt.Close(); closed = true; timer.Stop(); imageExpiry.Stop(); image.Opacity = 0;
                _qrAttempt = null; _qrDialog = null;
                if (!authenticated && owner != null)
                { try { await AuthService.Instance.QrRequestAsync("cancel", owner, attempt); } catch { } }
            }
        }

        private LoginResult _twoFactorChallenge;
        private string _twoFactorEmail;
        private int _logoTapCount;
        private readonly DispatcherTimer _logoTapResetTimer;

        public LoginPage()
        {
            this.InitializeComponent();
            if (UiStyleService.IsMdl2)
            {
                Mdl2Presentation.ApplyFlatSection(LoginContainer);
                LoginContainer.Padding = new Thickness(24);
                Mdl2Presentation.ApplyFlatSection(TwoFactorPanel);
                Mdl2Presentation.ApplyTextStyle(LoginTitle, "HeaderTextBlockStyle");
            }
            _logoTapResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _logoTapResetTimer.Tick += LogoTapResetTimer_Tick;
            ConfigureLayoutForDevice();
            ServerUrlTextBox.Text = ServerConfig.GetServerUrl();
            LoadSavedCredentials();
        }

        private void AppLogoImage_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (ServerAddressPanel.Visibility == Visibility.Visible)
                return;

            _logoTapCount++;
            _logoTapResetTimer.Stop();
            _logoTapResetTimer.Start();

            if (_logoTapCount < 7)
                return;

            _logoTapCount = 0;
            _logoTapResetTimer.Stop();
            ServerAddressPanel.Visibility = Visibility.Visible;
            ServerUrlTextBox.Focus(FocusState.Programmatic);
        }

        private void LogoTapResetTimer_Tick(object sender, object e)
        {
            _logoTapCount = 0;
            _logoTapResetTimer.Stop();
        }

        private void FaqToggleButton_Click(object sender, RoutedEventArgs e)
        {
            bool isExpanded = FaqContentPanel.Visibility != Visibility.Visible;
            FaqContentPanel.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
            FaqToggleIcon.Glyph = isExpanded ? "\uE70E" : "\uE70D";
        }

        private void ConfigureLayoutForDevice()
        {
            if (!IsWindowsMobile)
                return;

            LoginContainer.Width = double.NaN;
            LoginContainer.Margin = new Thickness(0);
            LoginContainer.Padding = new Thickness(20, 28, 20, 20);
            LoginContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            LoginContainer.VerticalAlignment = VerticalAlignment.Stretch;
            LoginContainer.BorderThickness = new Thickness(0);
            LoginContainer.Background = null;
        }

        private void RememberPasswordCheckBox_Click(object sender, RoutedEventArgs e)
        {
            bool remember = RememberPasswordCheckBox.IsChecked == true;
            ServerConfig.SetRememberPassword(remember);
            if (!remember)
            {
                AuthService.Instance.ClearWebRefreshSessionCookies();
                ServerConfig.ClearSavedCredentials();
            }
        }

        private void LoadSavedCredentials()
        {
            RememberPasswordCheckBox.IsChecked = ServerConfig.GetRememberPassword();
            EmailTextBox.Text = ServerConfig.GetSavedEmail();
            PasswordBox.Password = ServerConfig.GetSavedPassword();
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ClearLoginMessage();
                HideTwoFactorChallenge();
                string serverUrl = ServerUrlTextBox.Text.Trim();
                string email = EmailTextBox.Text.Trim();
                string password = PasswordBox.Password;

                if (string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
                {
                    await ShowErrorAsync(UiText.T("请填写所有字段"));
                    return;
                }

                if (!ServerConfig.TryNormalizeServerUrl(serverUrl, out string normalizedServerUrl))
                {
                    await ShowErrorAsync(UiText.T("服务器地址必须是有效的 HTTPS 地址，例如 https://rai.rick.sarl"));
                    return;
                }

                LoginButton.IsEnabled = false;
                LoginButton.Content = UiText.T("登录中...");

                string previousServerUrl = ServerConfig.GetServerUrl();
                string previousEmail = ServerConfig.GetEmail();
                if (!string.Equals(previousServerUrl, normalizedServerUrl, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(previousEmail, email, StringComparison.OrdinalIgnoreCase))
                {
                    ChatService.Instance.ClearSessionsCache();
                    AuthService.Instance.ClearWebRefreshSessionCookies();
                    ServerConfig.ClearSavedCredentials();
                    ServerConfig.ClearLoginData();
                }
                ServerConfig.SetServerUrl(normalizedServerUrl);

                bool rememberPassword = RememberPasswordCheckBox.IsChecked == true;
                if (!rememberPassword)
                {
                    AuthService.Instance.ClearWebRefreshSessionCookies();
                    ServerConfig.ClearSavedCredentials();
                }
                // Persist both choices before authentication; false must not revert to the default.
                ServerConfig.SetRememberPassword(rememberPassword);

                LoginResult result = await AuthService.Instance.LoginAsync(email, password);
                if (result.RequiresTwoFactor)
                {
                    if (ServerConfig.Get14393CompatibilityModeEnabled())
                    {
                        ShowTwoFactorChallenge(result, email);
                        return;
                    }

                    string code = await PromptForTwoFactorCodeAsync();
                    if (code == null)
                        return;

                    result = await AuthService.Instance.VerifyTwoFactorAsync(email, result.TwoFactorToken, code);
                }

                if (result.Success)
                {
                    if (RememberPasswordCheckBox.IsChecked == true)
                        ServerConfig.SetSavedPassword(password);

                    if (!string.IsNullOrWhiteSpace(result.RefreshSessionWarning))
                        await ShowErrorAsync(result.RefreshSessionWarning);

                    await OpenMainPageAsync();
                }
                else
                {
                    await ShowErrorAsync(result.Message);
                }
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(UiText.Format("登录异常: {0}", ex.Message));
            }
            finally
            {
                if (_twoFactorChallenge == null)
                {
                    LoginButton.IsEnabled = true;
                    LoginButton.Content = UiText.T("登 录");
                }
            }
        }

        private async void VerifyTwoFactorButton_Click(object sender, RoutedEventArgs e)
        {
            if (_twoFactorChallenge == null)
                return;

            string code = TwoFactorCodeTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                await ShowErrorAsync(UiText.T("请输入双因素验证码"));
                return;
            }

            try
            {
                ClearLoginMessage();
                VerifyTwoFactorButton.IsEnabled = false;
                CancelTwoFactorButton.IsEnabled = false;
                VerifyTwoFactorButton.Content = UiText.T("验证中...");

                LoginResult result = await AuthService.Instance.VerifyTwoFactorAsync(_twoFactorEmail, _twoFactorChallenge.TwoFactorToken, code);
                if (!result.Success)
                {
                    await ShowErrorAsync(result.Message);
                    return;
                }

                if (RememberPasswordCheckBox.IsChecked == true)
                    ServerConfig.SetSavedPassword(PasswordBox.Password);

                if (await OpenMainPageAsync())
                    HideTwoFactorChallenge();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(UiText.Format("双因素验证异常: {0}", ex.Message));
            }
            finally
            {
                if (_twoFactorChallenge != null)
                {
                    VerifyTwoFactorButton.IsEnabled = true;
                    CancelTwoFactorButton.IsEnabled = true;
                    VerifyTwoFactorButton.Content = UiText.T("验 证");
                }
            }
        }

        private async Task<bool> OpenMainPageAsync()
        {
            try
            {
                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame == null || !rootFrame.Navigate(typeof(MainPage)))
                    throw new InvalidOperationException(UiText.T("无法跳转到主页，请重试"));
                if (Application.Current is App app)
                    await app.ProcessPendingCrfFileAsync();
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("navigation", "error", status: ex.HResult);
                await ShowErrorAsync(UiText.Format("登录已完成，但无法打开主页：{0}", ex.Message));
                return false;
            }
        }

        private void CancelTwoFactorButton_Click(object sender, RoutedEventArgs e)
        {
            HideTwoFactorChallenge();
            ClearLoginMessage();
            LoginButton.IsEnabled = true;
            LoginButton.Content = UiText.T("登 录");
        }

        private void TwoFactorCodeTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter || !VerifyTwoFactorButton.IsEnabled)
                return;

            e.Handled = true;
            VerifyTwoFactorButton_Click(VerifyTwoFactorButton, new RoutedEventArgs());
        }

        private void LoginInput_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter || !LoginButton.IsEnabled)
                return;

            e.Handled = true;
            if (sender == ServerUrlTextBox)
                EmailTextBox.Focus(FocusState.Programmatic);
            else if (sender == EmailTextBox)
                PasswordBox.Focus(FocusState.Programmatic);
            else
                LoginButton_Click(LoginButton, new RoutedEventArgs());
        }

        private void RegisterButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(LoginRegisterPage));
        }

        private async Task ShowErrorAsync(string message)
        {
            if (ServerConfig.Get14393CompatibilityModeEnabled())
            {
                ShowLoginMessage(message);
                return;
            }

            try
            {
                var dialog = new ContentDialog
                {
                    Title = UiText.T("提示"),
                    Content = message,
                    CloseButtonText = UiText.T("确定")
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[Login] Unable to show error dialog: " + ex.Message);
            }
        }

        private static bool IsWindowsMobile => string.Equals(
            AnalyticsInfo.VersionInfo.DeviceFamily,
            "Windows.Mobile",
            StringComparison.OrdinalIgnoreCase);

        private void ShowTwoFactorChallenge(LoginResult challenge, string email)
        {
            _twoFactorChallenge = challenge;
            _twoFactorEmail = email;
            TwoFactorCodeTextBox.Text = string.Empty;
            TwoFactorPanel.Visibility = Visibility.Visible;
            SetLoginInputsEnabled(false);
            LoginButton.IsEnabled = false;
            LoginButton.Content = UiText.T("等待验证码");
            ClearLoginMessage();
            TwoFactorCodeTextBox.Focus(FocusState.Programmatic);
        }

        private void HideTwoFactorChallenge()
        {
            _twoFactorChallenge = null;
            _twoFactorEmail = null;
            TwoFactorCodeTextBox.Text = string.Empty;
            TwoFactorPanel.Visibility = Visibility.Collapsed;
            SetLoginInputsEnabled(true);
        }

        private void SetLoginInputsEnabled(bool enabled)
        {
            ServerUrlTextBox.IsEnabled = enabled;
            EmailTextBox.IsEnabled = enabled;
            PasswordBox.IsEnabled = enabled;
            RememberPasswordCheckBox.IsEnabled = enabled;
        }

        private async Task<string> PromptForTwoFactorCodeAsync()
        {
            var codeTextBox = new TextBox
            {
                PlaceholderText = UiText.T("6 位验证码或恢复码"),
                MaxLength = 16,
                InputScope = new InputScope
                {
                    Names = { new InputScopeName { NameValue = InputScopeNameValue.AlphanumericHalfWidth } }
                }
            };
            Windows11VisualStyleService.StyleTextInput(codeTextBox);
            var dialog = new ContentDialog
            {
                Title = UiText.T("双因素认证"),
                Content = codeTextBox,
                PrimaryButtonText = UiText.T("验证"),
                CloseButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary ? codeTextBox.Text.Trim() : null;
        }

        private void ShowLoginMessage(string message)
        {
            LoginMessageTextBlock.Text = string.IsNullOrWhiteSpace(message) ? UiText.T("登录失败，请重试。") : message;
            LoginMessageTextBlock.Visibility = Visibility.Visible;
        }

        private void ClearLoginMessage()
        {
            LoginMessageTextBlock.Text = string.Empty;
            LoginMessageTextBlock.Visibility = Visibility.Collapsed;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _qrAttempt?.Close();
            _qrDialog?.Hide();
            base.OnNavigatedFrom(e);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is string message && !string.IsNullOrWhiteSpace(message))
                await ShowErrorAsync(message);
        }
    }
}
