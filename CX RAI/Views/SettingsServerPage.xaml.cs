using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsServerPage : Page
    {
        private static bool IsMobileDevice => DeviceCompatibilityService.IsWindowsMobile;
        private readonly DispatcherTimer _diagnosticTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private bool _initializingDiagnostics = true;
        private long _diagnosticRevision = -1;
        private IReadOnlyList<JObject> _requestDiagnostics = new List<JObject>();

        public SettingsServerPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            _diagnosticTimer.Tick += (sender, args) => RefreshRequestDiagnostics();
        }

        private void LoadSettings()
        {
            _initializingDiagnostics = true;
            ServerUrlTextBox.Text = ServerConfig.GetServerUrl();
            CrfTemporarySignatureServerUrlTextBox.Text = ServerConfig.GetCrfTemporarySignatureServerUrl();
            CrfTemporarySignatureServerToggleSwitch.IsOn = ServerConfig.GetCrfTemporarySignatureServerEnabled();
            UpdateCrfTemporarySignatureServerControls();
            // 桌宠仅桌面端存在：移动端隐藏调试按钮
            PetBubbleDebugPanel.Visibility = IsMobileDevice ? Visibility.Collapsed : Visibility.Visible;
            RequestDiagnosticsToggleSwitch.IsOn = ServerConfig.GetDeveloperRequestDiagnosticsEnabled();
            RequestUsageToggleSwitch.IsOn = ServerConfig.GetDeveloperRequestUsageEnabled();
            DeveloperRequestDiagnostics.SetEnabled(RequestDiagnosticsToggleSwitch.IsOn);
            _initializingDiagnostics = false;
            RefreshRequestDiagnostics(true);
        }
        private void AdminPanelButton_Click(object sender, RoutedEventArgs e)
        {
            if (SettingsPageNavigation.IsServerMenuUnlocked) Frame.Navigate(typeof(SettingsAdminPage));
        }
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            LoadSettings();
            SettingsPageNavigation.SetTitle(UiText.T("开发者选项"));
            // 进入设置页时立即刷新线路列表（失败自动用缓存或默认直连）
            _ = EndpointSwitchService.Instance.RefreshEndpointsAsync();
            _diagnosticTimer.Start();
        }
        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (SettingsPageNavigation.IsPreloading) return;
            _diagnosticTimer.Stop();
            base.OnNavigatedFrom(e);
        }

        private void RequestDiagnosticsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializingDiagnostics) return;
            ServerConfig.SetDeveloperRequestDiagnosticsEnabled(RequestDiagnosticsToggleSwitch.IsOn);
            RefreshRequestDiagnostics(true);
        }

        private void RequestUsageToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializingDiagnostics) return;
            ServerConfig.SetDeveloperRequestUsageEnabled(RequestUsageToggleSwitch.IsOn);
        }

        private void RefreshRequestDiagnostics(bool force = false)
        {
            if (!force && (_diagnosticRevision == DeveloperRequestDiagnostics.Revision ||
                RequestDiagnosticsComboBox.IsDropDownOpen || RequestDiagnosticsDetailTextBox.FocusState != FocusState.Unfocused)) return;
            _diagnosticRevision = DeveloperRequestDiagnostics.Revision;
            int selectedIndex = RequestDiagnosticsComboBox.SelectedIndex;
            string selected = selectedIndex >= 0 && selectedIndex < _requestDiagnostics.Count
                ? (string)_requestDiagnostics[selectedIndex]["clientRequestId"] : null;
            _requestDiagnostics = DeveloperRequestDiagnostics.Snapshot();
            RequestDiagnosticsSummaryText.Text = DeveloperRequestDiagnostics.Enabled
                ? DeveloperRequestDiagnostics.Summary() : UiText.T("请求诊断已关闭。开启后发送新消息，再到此页查看；不会补录历史消息。");
            RequestDiagnosticsComboBox.Items.Clear();
            foreach (var record in _requestDiagnostics)
                RequestDiagnosticsComboBox.Items.Add(((string)record["time"]) + " · " +
                    ((string)record["reportedModel"] ?? (string)record["requestedModel"] ?? UiText.T("未提供模型")) + " · " + (string)record["action"]);
            int index = selectedIndex <= 0 || selected == null ? 0 : _requestDiagnostics.ToList().FindIndex(item => (string)item["clientRequestId"] == selected);
            RequestDiagnosticsComboBox.SelectedIndex = _requestDiagnostics.Count == 0 ? -1 : Math.Max(0, index);
            UpdateRequestDiagnosticDetail();
        }

        private void UpdateRequestDiagnosticDetail()
        {
            int index = RequestDiagnosticsComboBox.SelectedIndex;
            RequestDiagnosticsDetailTextBox.Text = index >= 0 && index < _requestDiagnostics.Count
                ? DeveloperRequestDiagnostics.Describe(_requestDiagnostics[index])
                : UiText.T("暂无模型请求诊断。启用后发送新消息；未提供的用量不会用字符数估算。");
        }

        private void RequestDiagnosticsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initializingDiagnostics) UpdateRequestDiagnosticDetail();
        }

        private void RefreshRequestDiagnostics_Click(object sender, RoutedEventArgs e) => RefreshRequestDiagnostics(true);

        private void ClearRequestDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            DeveloperRequestDiagnostics.Clear();
            RefreshRequestDiagnostics(true);
            RequestDiagnosticsStatusText.Text = UiText.T("内存中的请求诊断已清空；不影响聊天和已有本地诊断日志。");
        }

        private async void ExportRequestDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            ExportRequestDiagnosticsButton.IsEnabled = false;
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "CX-RAI-request-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null) { RequestDiagnosticsStatusText.Text = UiText.T("已取消导出。"); return; }
                await FileIO.WriteTextAsync(file, DeveloperRequestDiagnostics.ExportJson());
                RequestDiagnosticsStatusText.Text = UiText.T("已保存到你选择的本地文件，未上传。");
            }
            catch { RequestDiagnosticsStatusText.Text = UiText.T("导出未完成，请重新选择保存位置。"); }
            finally { ExportRequestDiagnosticsButton.IsEnabled = true; }
        }
        private async void SaveServerButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!ServerConfig.TryNormalizeServerUrl(ServerUrlTextBox.Text.Trim(), out string normalizedUrl))
                {
                    await ShowMessageAsync(UiText.T("服务器地址无效"), UiText.T("请输入有效的 HTTPS 地址，例如 https://rai.rick.sarl"));
                    return;
                }
                if (string.Equals(ServerConfig.GetServerUrl(), normalizedUrl, StringComparison.OrdinalIgnoreCase)) return;
                var dialog = new ContentDialog { Title = UiText.T("切换服务器"), Content = UiText.T("切换后将退出当前账号并清除本机保存的聊天列表，以保护你的账号和聊天隐私。"), PrimaryButtonText = UiText.T("切换并退出登录"), SecondaryButtonText = UiText.T("取消"), DefaultButton = ContentDialogButton.Secondary };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                ChatService.Instance.ClearSessionsCache();
                ServerConfig.ClearLoginData();
                ServerConfig.ClearSavedCredentials();
                ServerConfig.SetServerUrl(normalizedUrl);
                (Window.Current.Content as Frame)?.Navigate(typeof(LoginPage));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("切换服务器失败"), ex.Message);
            }
        }
        private async void CrfTemporarySignatureServerToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            ServerConfig.SetCrfTemporarySignatureServerEnabled(CrfTemporarySignatureServerToggleSwitch.IsOn);
            UpdateCrfTemporarySignatureServerControls();
            await CrfSignatureService.RefreshPublicKeysAsync();
        }

        private async void SaveCrfTemporarySignatureServerButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!ServerConfig.TryNormalizeCrfSignatureServerUrl(CrfTemporarySignatureServerUrlTextBox.Text.Trim(), out string normalizedUrl))
                {
                    await ShowMessageAsync(UiText.T("地址无效"), UiText.T("请输入有效的 HTTP 或 HTTPS 根地址，例如 https://rai.rick.sarl:3005"));
                    return;
                }

                ServerConfig.SetCrfTemporarySignatureServerUrl(normalizedUrl);
                CrfTemporarySignatureServerUrlTextBox.Text = normalizedUrl;
                if (ServerConfig.GetCrfTemporarySignatureServerEnabled())
                    await CrfSignatureService.RefreshPublicKeysAsync();
                await ShowMessageAsync(UiText.T("保存成功"), UiText.T("临时 CRF 签名服务器地址已保存。") +
                    (ServerConfig.GetCrfTemporarySignatureServerEnabled() ? UiText.T("\n当前已启用。") : UiText.T("\n当前未启用。")));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("保存失败"), ex.Message);
            }
        }

        private void UpdateCrfTemporarySignatureServerControls()
        {
            CrfTemporarySignatureServerUrlTextBox.IsEnabled = true;
            SaveCrfTemporarySignatureServerButton.IsEnabled = true;
            CrfTemporarySignatureServerToggleSwitch.OffContent = UiText.T("关闭");
            CrfTemporarySignatureServerToggleSwitch.OnContent = UiText.T("启用");
        }

        /// <summary>桌宠调试：立即冒一句本地语录（不改变自动调度计划）。</summary>
        private async void PetBubbleLocalButton_Click(object sender, RoutedEventArgs e)
        {
            PetBubbleLocalButton.IsEnabled = false;
            try
            {
                bool delivered = await PetChatterService.Instance.TriggerLocalNowAsync();
                PetBubbleStatusTextBlock.Text = delivered
                    ? UiText.T("本地闲话已发送到桌面宠物。")
                    : UiText.T("本地闲话发送失败，请确认桌宠已开启并重新打开 CX RAI。");
            }
            finally
            {
                PetBubbleLocalButton.IsEnabled = true;
            }
        }

        /// <summary>桌宠调试：立即请求并冒一条 AI 闲话（服务端节流/失败时静默）。</summary>
        private async void PetBubbleAiButton_Click(object sender, RoutedEventArgs e)
        {
            PetBubbleAiButton.IsEnabled = false;
            PetBubbleStatusTextBlock.Text = UiText.T("正在请求 AI 闲话，请稍候……");
            try
            {
                PetChatterService.ChatterResult result = await PetChatterService.Instance.TriggerAiNowAsync();
                PetBubbleStatusTextBlock.Text = result.UserMessage;
            }
            catch (Exception)
            {
                PetBubbleStatusTextBlock.Text = UiText.T("AI 闲话请求失败，请检查网络后重试。");
            }
            finally
            {
                PetBubbleAiButton.IsEnabled = true;
            }
        }

        /// <summary>手动选择线路：先动态拉取服务端最新线路，再用 MenuFlyout 列出（含当前与实测延迟），点选即切换。</summary>
        private async void ManualEndpointButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 动态拉取服务端 /api/network/endpoints 最新线路（失败自动回退缓存/默认直连）
                IReadOnlyList<EndpointCandidate> candidates = await EndpointSwitchService.Instance.GetCurrentEndpointsAsync();
                var flyout = new MenuFlyout();
                if (candidates.Count == 0)
                {
                    flyout.Items.Add(new MenuFlyoutItem { Text = UiText.T("未能获取可用线路") });
                }
                else
                {
                    string currentBase = ServerConfig.GetServerUrl();
                    foreach (EndpointCandidate candidate in candidates)
                    {
                        string baseUrl = candidate.Base;
                        var item = new MenuFlyoutItem { Text = BuildEndpointDisplay(candidate, currentBase) };
                        item.Click += async (s, ev) => await SwitchToEndpointAsync(baseUrl);
                        flyout.Items.Add(item);
                    }
                }
                flyout.ShowAt((FrameworkElement)sender);
            }
            catch (Exception ex)
            {
                _ = ShowMessageAsync(UiText.T("选择线路失败"), ex.Message);
            }
        }

        private async Task SwitchToEndpointAsync(string baseUrl)
        {
            try
            {
                bool success = await EndpointSwitchService.Instance.ManualSwitchAsync(baseUrl);
                await ShowMessageAsync(success ? UiText.T("线路已切换") : UiText.T("切换失败"),
                    success
                        ? UiText.T("已切换到：") + baseUrl
                        : UiText.T("目标线路不可达，已回退原线路：") + ServerConfig.GetServerUrl());
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("切换失败"), ex.Message);
            }
        }

        /// <summary>恢复自动择优：清除节流并立即执行一轮自动选择，把线路交还给系统。</summary>
        private async void ResumeAutomaticButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string result = await EndpointSwitchService.Instance.ResumeAutomaticAsync();
                await ShowMessageAsync(result != null ? UiText.T("已恢复自动择优") : UiText.T("恢复失败"),
                    result != null
                        ? UiText.T("当前线路：") + result + UiText.T("，系统将按实测延迟自动选择更优线路。")
                        : UiText.T("恢复自动择优失败，请检查网络后重试。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("恢复失败"), ex.Message);
            }
        }

        private static string BuildEndpointDisplay(EndpointCandidate candidate, string currentBase)
        {
            string label = (string.IsNullOrWhiteSpace(candidate.Name) ? UiText.T("线路") : candidate.Name) + "  " + candidate.Base;
            if (string.Equals(candidate.Base, currentBase, StringComparison.OrdinalIgnoreCase))
                label += UiText.T("  （当前）");
            if (candidate.MedianMs.HasValue)
                label += "  " + Math.Round(candidate.MedianMs.Value) + "ms";
            else
                label += UiText.T("  （尚未测速）");
            return label;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e) { if (Frame.CanGoBack) Frame.GoBack(); }
        private static async System.Threading.Tasks.Task ShowMessageAsync(string title, string content) => await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
    }
}
