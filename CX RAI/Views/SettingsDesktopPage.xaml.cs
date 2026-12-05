using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsDesktopPage : Page
    {
        private bool _isLoading = true;
        private bool _suppressAutoStartToggled;
        private bool _suppressSelectionToggled;
        private bool _suppressAdminModeToggled;
        private bool _selectionUserChanged;
        private bool _lastKnownExplain;
        private bool _lastKnownTranslate;
        private bool _suppressPetEnabledToggled;

        public SettingsDesktopPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            SettingsPageNavigation.SetTitle(UiText.T("桌面程序"));
            _isLoading = true;
            ShowQuickEntrySwitches();
            LocalizeMainWindowCloseBehavior();
            MainWindowCloseBehaviorComboBox.SelectedIndex = ServerConfig.GetKeepRunningAfterMainWindowClose() ? 0 : 1;
            MainWindowCloseBehaviorComboBox.IsEnabled = CommandBridgeService.IsSupported;
            PetEnabledToggleSwitch.IsOn = ServerConfig.GetPetEnabled();
            SelectPetSize(ServerConfig.GetPetSize());
            string appearance = ServerConfig.GetPetAppearance();
            foreach (ComboBoxItem item in PetAppearanceComboBox.Items)
                if ((string)item.Tag == appearance) { PetAppearanceComboBox.SelectedItem = item; break; }
            PetAlwaysOnTopToggleSwitch.IsOn = ServerConfig.GetPetAlwaysOnTop();
            PetAnimEnabledToggleSwitch.IsOn = ServerConfig.GetPetAnimEnabled();
            SelectPetClickAction(ServerConfig.GetPetClickAction());
            SelectPetChatterFrequency(ServerConfig.GetPetChatterFrequency());
            SelectPetBubbleCorner(ServerConfig.GetPetBubbleCorner());
            _isLoading = false;
            // 宠物右键菜单隐藏/显示时，实时同步本页的"启用桌面宠物"开关
            PetBridgeService.PetVisibilityChanged -= PetBridgeService_PetVisibilityChanged;
            PetBridgeService.PetVisibilityChanged += PetBridgeService_PetVisibilityChanged;
            _ = LoadAutoStartStateAsync();
            _ = LoadSelectionStateAsync();
            _ = LoadAdminModeStateAsync();
        }

        private void ShowQuickEntrySwitches()
        {
            string cache = Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
            QuickEntrySwitches.Children.Clear();
            foreach (var entry in new[] { Tuple.Create("explorer", "资源管理器右键", "File Explorer", "檔案總管右鍵"), Tuple.Create("tray", "托盘快问", "Quick ask in the tray", "系統匣快問"), Tuple.Create("selection", "划词快问", "Quick ask on selection", "劃詞快問"), Tuple.Create("pet", "拖入桌宠", "Drop onto the mascot", "拖入桌寵"), Tuple.Create("jump", "任务栏新建快问", "Taskbar Quick ask", "工作列新增快問"), Tuple.Create("share", "接收系统分享", "Receive system shares", "接收系統分享") })
            {
                if (entry.Item1 == "explorer" && DeviceCompatibilityService.WindowsBuildNumber < 17134) continue;
                var toggle = new ToggleSwitch { Header = UiText.Get(entry.Item2, entry.Item3, entry.Item4), IsOn = Shared.QuickAskEntries.Enabled(cache, entry.Item1) };
                toggle.Toggled += async (sender, args) =>
                {
                    try { Shared.QuickAskEntries.Set(cache, entry.Item1, toggle.IsOn); if (entry.Item1 == "jump") await QuickAskDialog.RegisterJumpAsync(); }
                    catch (Exception error) { await new Windows.UI.Popups.MessageDialog(error.Message).ShowAsync(); }
                };
                QuickEntrySwitches.Children.Add(toggle);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            PetBridgeService.PetVisibilityChanged -= PetBridgeService_PetVisibilityChanged;
        }

        private void PetBridgeService_PetVisibilityChanged(object sender, bool visible)
        {
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_isLoading)
                    return;
                _suppressPetEnabledToggled = true;
                PetEnabledToggleSwitch.IsOn = visible;
                _suppressPetEnabledToggled = false;
            });
        }

        private async Task LoadSelectionStateAsync()
        {
            // 开关状态以本地记忆为准（应用重启后立即可恢复，无需等待桥接查询）
            _lastKnownExplain = ServerConfig.GetSelectionExplainEnabled();
            _lastKnownTranslate = ServerConfig.GetSelectionTranslateEnabled();
            _suppressSelectionToggled = true;
            SelectionExplainToggleSwitch.IsOn = _lastKnownExplain;
            SelectionTranslateToggleSwitch.IsOn = _lastKnownTranslate;
            _suppressSelectionToggled = false;

            await RefreshSelectionStatusAsync();
        }

        /// <summary>
        /// 查询辅助进程的钩子状态并刷新提示。
        ///
        /// 与开机自启一致做失败重试：辅助进程可能仍在启动、或钩子正在安装，
        /// 单次查询失败 / 未就绪都不应直接断言「钩子未在运行」——原实现只查一次就
        /// 下结论，用户在启动后立刻进入设置页几乎必然看到这条误导性提示。
        /// </summary>
        private async Task RefreshSelectionStatusAsync()
        {
            CommandBridgeService.SelectionFeatureStateResult result = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                result = await SelectionBridgeService.Instance.GetStateAsync();
                if (result != null && result.Success && result.Running)
                    break;
                if (attempt < 2)
                    await Task.Delay(1500);
            }

            if (_selectionUserChanged)
                return;

            bool anyEnabled = _lastKnownExplain || _lastKnownTranslate;
            bool queryFailed = result == null || !result.Success;
            bool running = result != null && result.Running;

            string message = string.Empty;
            if (anyEnabled && queryFailed)
            {
                // 区分「查询失败」与「钩子确实未运行」：前者是桥接通信问题，
                // 让用户去重启应用解决不了（重试路径已在其内部覆盖），
                // 提示也就不要照搬「关闭应用重开」那一套。
                message = UiText.T("无法与划词辅助进程通信。请稍后重试，或重启 CX RAI。");
            }
            else if (anyEnabled && !running)
            {
                message = UiText.T("划词钩子未在运行。请完全关闭 CX RAI（包括托盘里的 CXRAIHelper 进程）后重新打开，再试一次。");
            }

            SelectionStatusTextBlock.Text = message;
            SelectionStatusTextBlock.Visibility = string.IsNullOrEmpty(message)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        /// <summary>延迟复查钩子状态：安装收尾是异步的，给辅助进程留出时间后自动纠正提示。</summary>
        private async Task DelayRefreshSelectionStatusAsync()
        {
            try
            {
                await Task.Delay(3000);
                if (!_selectionUserChanged)
                    await RefreshSelectionStatusAsync();
            }
            catch
            {
            }
        }

        private async void SelectionExplainToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _suppressSelectionToggled)
                return;
            _selectionUserChanged = true;
            await ApplySelectionStateAsync();
        }

        private async void SelectionTranslateToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _suppressSelectionToggled)
                return;
            _selectionUserChanged = true;
            await ApplySelectionStateAsync();
        }

        private async Task ApplySelectionStateAsync()
        {
            bool explain = SelectionExplainToggleSwitch.IsOn;
            bool translate = SelectionTranslateToggleSwitch.IsOn;
            SelectionExplainToggleSwitch.IsEnabled = false;
            SelectionTranslateToggleSwitch.IsEnabled = false;
            try
            {
                CommandBridgeService.SelectionFeatureStateResult result =
                    await SelectionBridgeService.Instance.SetStateAsync(explain, translate);
                if (result.Success)
                {
                    _lastKnownExplain = result.Explain;
                    _lastKnownTranslate = result.Translate;
                    // 记忆开关状态：应用重启后自动恢复（本地设置为权威来源）
                    ServerConfig.SetSelectionExplainEnabled(result.Explain);
                    ServerConfig.SetSelectionTranslateEnabled(result.Translate);

                    // 提示同步刷新：开关变化会改变「是否有功能处于开启」这一前提，
                    // 原实现只在进入页面时刷新，关掉开关后提示会一直留在界面上。
                    // 辅助进程侧已同步等到钩子就绪，这里的 Running 即最终状态；
                    // 万一仍未就绪，延迟复查一次自动纠正。
                    bool anyEnabled = result.Explain || result.Translate;
                    SelectionStatusTextBlock.Text = anyEnabled && !result.Running
                        ? UiText.T("划词钩子未在运行。请完全关闭 CX RAI（包括托盘里的 CXRAIHelper 进程）后重新打开，再试一次。")
                        : string.Empty;
                    SelectionStatusTextBlock.Visibility = anyEnabled && !result.Running
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    if (anyEnabled && !result.Running)
                        _ = DelayRefreshSelectionStatusAsync();
                }
                else
                {
                    await RevertSelectionTogglesAsync(result.Error ?? UiText.T("无法更新系统划词功能状态，请确认辅助进程正在运行。"));
                }
            }
            catch (Exception ex)
            {
                await RevertSelectionTogglesAsync(ex.Message);
            }
            finally
            {
                SelectionExplainToggleSwitch.IsEnabled = true;
                SelectionTranslateToggleSwitch.IsEnabled = true;
            }
        }

        private async Task RevertSelectionTogglesAsync(string message)
        {
            CommandBridgeService.SelectionFeatureStateResult current = await SelectionBridgeService.Instance.GetStateAsync();
            _suppressSelectionToggled = true;
            SelectionExplainToggleSwitch.IsOn = current.Success ? current.Explain : _lastKnownExplain;
            SelectionTranslateToggleSwitch.IsOn = current.Success ? current.Translate : _lastKnownTranslate;
            _suppressSelectionToggled = false;
            await new ContentDialog
            {
                Title = UiText.T("划词功能设置失败"),
                Content = message,
                CloseButtonText = UiText.T("确定")
            }.ShowAsync();
        }

        private async Task LoadAutoStartStateAsync()
        {
            if (_isLoading)
                return;

            AutoStartToggleSwitch.IsEnabled = false;
            try
            {
                // 常驻进程可能还在启动（部署后首次启动/进程拉起较慢），失败自动重试
                CommandBridgeService.AutoStartResult result = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    result = await CommandBridgeService.Instance.GetAutoStartEnabledAsync(CancellationToken.None);
                    if (result.Success)
                        break;
                    if (attempt < 2)
                        await Task.Delay(3000);
                }

                if (result != null && result.Success)
                {
                    _suppressAutoStartToggled = true;
                    AutoStartToggleSwitch.IsOn = result.Enabled;
                    _suppressAutoStartToggled = false;
                    AutoStartToggleSwitch.IsEnabled = true;
                }
                else
                {
                    AutoStartDescriptionTextBlock.Text = UiText.T("无法读取开机自启状态：") + (result?.Error ?? UiText.T("未知错误"));
                }
            }
            catch (Exception ex)
            {
                AutoStartDescriptionTextBlock.Text = UiText.T("无法读取开机自启状态：") + ex.Message;
            }
        }

        private async void AutoStartToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _suppressAutoStartToggled)
                return;

            bool target = AutoStartToggleSwitch.IsOn;
            AutoStartToggleSwitch.IsEnabled = false;
            try
            {
                CommandBridgeService.AutoStartResult result =
                    await CommandBridgeService.Instance.SetAutoStartEnabledAsync(target, CancellationToken.None);
                if (!result.Success)
                {
                    _suppressAutoStartToggled = true;
                    AutoStartToggleSwitch.IsOn = !target;
                    _suppressAutoStartToggled = false;
                    AutoStartDescriptionTextBlock.Text = UiText.T("开机自启设置失败：") + result.Error;
                    var dialog = new ContentDialog
                    {
                        Title = UiText.T("开机自启设置失败"),
                        Content = result.Error,
                        CloseButtonText = UiText.T("确定")
                    };
                    await dialog.ShowAsync();
                }
            }
            catch (Exception ex)
            {
                AutoStartDescriptionTextBlock.Text = UiText.T("开机自启设置失败：") + ex.Message;
            }
            finally
            {
                AutoStartToggleSwitch.IsEnabled = true;
            }
        }

        // ── 辅助程序管理员模式 ───────────────────────────────

        private async Task LoadAdminModeStateAsync()
        {
            try
            {
                CommandBridgeService.AutoStartResult result =
                    await CommandBridgeService.Instance.GetAdminModeAsync(CancellationToken.None);
                if (!result.Success)
                    return;
                _suppressAdminModeToggled = true;
                HelperAdminModeToggleSwitch.IsOn = result.Enabled;
                _suppressAdminModeToggled = false;
            }
            catch
            {
            }
        }

        private async void HelperAdminModeToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _suppressAdminModeToggled)
                return;

            bool target = HelperAdminModeToggleSwitch.IsOn;
            HelperAdminModeToggleSwitch.IsEnabled = false;
            try
            {
                CommandBridgeService.AutoStartResult result =
                    await CommandBridgeService.Instance.SetAdminModeAsync(target, CancellationToken.None);
                if (!result.Success)
                {
                    _suppressAdminModeToggled = true;
                    HelperAdminModeToggleSwitch.IsOn = !target;
                    _suppressAdminModeToggled = false;
                    await new ContentDialog
                    {
                        Title = UiText.T("管理员模式设置失败"),
                        Content = result.Error ?? UiText.T("无法更新辅助程序管理员模式。"),
                        CloseButtonText = UiText.T("确定")
                    }.ShowAsync();
                }
            }
            catch (Exception ex)
            {
                _suppressAdminModeToggled = true;
                HelperAdminModeToggleSwitch.IsOn = !target;
                _suppressAdminModeToggled = false;
                await new ContentDialog
                {
                    Title = UiText.T("管理员模式设置失败"),
                    Content = ex.Message,
                    CloseButtonText = UiText.T("确定")
                }.ShowAsync();
            }
            finally
            {
                HelperAdminModeToggleSwitch.IsEnabled = true;
            }
        }

        // ── 桌面宠物设置（保存到本地并立即下发给辅助进程）──────────────────
        private void PetEnabledToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading || _suppressPetEnabledToggled)
                return;

            bool enabled = PetEnabledToggleSwitch.IsOn;
            ServerConfig.SetPetEnabled(enabled);
            // 先下发配置（辅助进程据此立即显示/隐藏），再补一个状态命令确保亮相
            _ = PetBridgeService.Instance.PushConfigAsync();
            _ = CommandBridgeService.Instance.NotifyPetStateAsync(enabled ? "idle" : "hide");
        }

        private void SelectPetSize(int size)
        {
            foreach (var item in PetSizeComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == size.ToString())
                {
                    PetSizeComboBox.SelectedItem = choice;
                    return;
                }
            PetSizeComboBox.SelectedIndex = 1;
        }

        private void SelectPetClickAction(string action)
        {
            foreach (var item in PetClickActionComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == action)
                {
                    PetClickActionComboBox.SelectedItem = choice;
                    return;
                }
            PetClickActionComboBox.SelectedIndex = 0;
        }

        private void PetSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PetSizeComboBox.SelectedItem is ComboBoxItem item))
                return;

            int size = 192;
            if (item.Tag?.ToString() == "128")
                size = 128;
            else if (item.Tag?.ToString() == "256")
                size = 256;

            ServerConfig.SetPetSize(size);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void PetAlwaysOnTopToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading)
                return;

            ServerConfig.SetPetAlwaysOnTop(PetAlwaysOnTopToggleSwitch.IsOn);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void PetAnimEnabledToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading)
                return;

            ServerConfig.SetPetAnimEnabled(PetAnimEnabledToggleSwitch.IsOn);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void PetClickActionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PetClickActionComboBox.SelectedItem is ComboBoxItem item))
                return;

            string action = item.Tag?.ToString() ?? "main";
            ServerConfig.SetPetClickAction(action);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void PetAppearance_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PetAppearanceComboBox.SelectedItem is ComboBoxItem item)) return;
            ServerConfig.SetPetAppearance(item.Tag as string);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void SelectPetChatterFrequency(string frequency)
        {
            foreach (var item in PetChatterFrequencyComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == frequency)
                {
                    PetChatterFrequencyComboBox.SelectedItem = choice;
                    return;
                }
            PetChatterFrequencyComboBox.SelectedIndex = 1;
        }

        private void PetChatterFrequencyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PetChatterFrequencyComboBox.SelectedItem is ComboBoxItem item))
                return;

            string frequency = item.Tag?.ToString() ?? "local";
            ServerConfig.SetPetChatterFrequency(frequency);
        }

        private void SelectPetBubbleCorner(string corner)
        {
            foreach (var item in PetBubbleCornerComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == corner)
                {
                    PetBubbleCornerComboBox.SelectedItem = choice;
                    return;
                }
            PetBubbleCornerComboBox.SelectedIndex = 0;
        }

        private void PetBubbleCornerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PetBubbleCornerComboBox.SelectedItem is ComboBoxItem item))
                return;

            string corner = item.Tag?.ToString() ?? "rounded";
            ServerConfig.SetPetBubbleCorner(corner);
            _ = PetBridgeService.Instance.PushConfigAsync();
        }

        private void LocalizeMainWindowCloseBehavior()
        {
            MainWindowCloseBehaviorComboBox.Header = UiText.Get("关闭主窗口后", "When the main window closes", "關閉主視窗後");
            foreach (var value in MainWindowCloseBehaviorComboBox.Items)
                if (value is ComboBoxItem item)
                    item.Content = item.Tag?.ToString() == "resident"
                        ? UiText.Get("保留划词、翻译和系统托盘（默认）", "Keep selection tools, translation and the system tray (default)", "保留劃詞、翻譯及系統匣（預設）")
                        : UiText.Get("退出应用和辅助程序", "Exit the app and helper", "結束應用程式及輔助程式");
            // The description follows this named control in XAML; localize it without
            // changing other desktop labels or adding a XAML field outside this scope.
            var panel = MainWindowCloseBehaviorComboBox.Parent as Panel;
            if (panel == null) return;
            int index = panel.Children.IndexOf(MainWindowCloseBehaviorComboBox);
            if (index >= 0 && index + 1 < panel.Children.Count && panel.Children[index + 1] is TextBlock description)
                description.Text = UiText.Get("常驻模式会保留后台处理服务；点击系统托盘图标可重新打开主窗口。托盘中的“退出”始终结束应用和辅助程序。",
                    "Resident mode keeps background processing available. Click the system tray icon to reopen the main window. Exit in the tray always stops both the app and helper.",
                    "常駐模式會保留背景處理服務；點選系統匣圖示可重新開啟主視窗。系統匣中的「結束」一律結束應用程式及輔助程式。");
        }

        private void MainWindowCloseBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || MainWindowCloseBehaviorComboBox.SelectedIndex < 0) return;
            ServerConfig.SetKeepRunningAfterMainWindowClose(MainWindowCloseBehaviorComboBox.SelectedIndex == 0);
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }
    }
}
