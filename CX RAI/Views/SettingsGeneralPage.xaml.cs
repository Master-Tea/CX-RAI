using System;
using System.Linq;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsGeneralPage : Page
    {
        private bool _isLoading = true;
        private readonly DispatcherTimer _remoteStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private bool _changingRemote;

        public SettingsGeneralPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            _remoteStatusTimer.Tick += (sender, args) => { if (_changingRemote) return; _isLoading = true; CxRemoteControlToggle.IsOn = CxRemoteControlService.Instance.IsEnabled; UpdateRemoteStatus(); _isLoading = false; };
        }

        private void UpdateRemoteStatus()
        {
            var service = CxRemoteControlService.Instance;
            CxRemoteControlStatus.Text = service.Status;
            CxRemoteAuthorizationStatus.Text = service.AuthorizationStatus;
            CxRemoteDeviceName.Text = service.DeviceName;
            CxRemoteControlDot.Fill = new Windows.UI.Xaml.Media.SolidColorBrush(service.Health == "green" ? Windows.UI.Colors.ForestGreen : service.Health == "yellow" ? Windows.UI.Colors.DarkOrange : Windows.UI.Colors.Firebrick);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _ = LoadRuntimeModelsAsync();
            SettingsPageNavigation.SetTitle(UiText.T("通用"));
            _isLoading = true;
            foreach (var option in LanguageComboBox.Items)
                if (option is ComboBoxItem language && language.Tag?.ToString() == UiText.LanguagePreference)
                    LanguageComboBox.SelectedItem = language;
            SynchronizeCustomModelOption();
            SelectStartupDestination(ServerConfig.GetStartupDestination());
            CrfAutoImportToggleSwitch.IsOn = ServerConfig.GetCrfAutoImportEnabled();
            SelectDefaultModel(ServerConfig.GetDefaultModel());
            PopulateReasoningOptions();
            SelectChatFontSize(ServerConfig.GetChatFontSize());
            FullChatHistoryLimitItem.Visibility = DeviceCompatibilityService.UseDesktopWinUi
                ? Visibility.Visible
                : Visibility.Collapsed;
            SelectChatHistoryLimit(ServerConfig.GetChatHistoryLimit());
            EnterToSendCheckBox.IsChecked = ServerConfig.GetEnterToSendEnabled();
            bool is14393CompatibilityModeForced = ServerConfig.Is14393CompatibilityModeForced();
            CompatibilityModeToggleSwitch.IsOn = ServerConfig.Get14393CompatibilityModeEnabled();
            CompatibilityModeToggleSwitch.IsEnabled = !is14393CompatibilityModeForced;
            CompatibilityModeDescriptionTextBlock.Text = is14393CompatibilityModeForced
                ? UiText.T("当前系统为 Windows 10 build 14393，已强制开启且无法关闭。")
                : UiText.T("开启后，双因素验证使用兼容输入界面，Markdown 删除线按普通文本显示。");
            SelectSidebarMenuFontSize(ServerConfig.GetSidebarMenuFontSizeMode());
            bool is14393FolderNamingModeForced = ServerConfig.Is14393CompatibilityModeForced();
            DialogFolderNamingRadioButton.IsChecked = ServerConfig.GetFolderNamingMode() == "dialog";
            InlineFolderNamingRadioButton.IsChecked = ServerConfig.GetFolderNamingMode() == "inline";
            DialogFolderNamingRadioButton.IsEnabled = !is14393FolderNamingModeForced;
            InlineFolderNamingRadioButton.IsEnabled = !is14393FolderNamingModeForced;
            SelectConversationHeightMode(UncategorizedConversationHeightComboBox, ServerConfig.GetUncategorizedConversationHeightMode() == "collapsed" ? "collapsed" : "full");
            SelectConversationHeightMode(PinnedConversationHeightComboBox, ServerConfig.GetPinnedConversationHeightMode() == "collapsed" ? "collapsed" : "full");
            ReasoningProfileSlider.Value = GetReasoningProfileSliderValue(ServerConfig.GetReasoningProfile());
            _remoteStatusTimer.Start();
            CxRemoteControlToggle.IsEnabled = CommandBridgeService.IsSupported;
            CxRemoteControlToggle.IsOn = CxRemoteControlService.Instance.IsEnabled;
            UpdateRemoteStatus();
            _isLoading = false;
        }

        private async System.Threading.Tasks.Task LoadRuntimeModelsAsync()
        {
            try
            {
                await RuntimeModelCatalog.RefreshAsync();
                if (Frame?.Content != this) return;
                bool loading = _isLoading; _isLoading = true;
                string savedModel = ServerConfig.GetDefaultModel();
                string savedProfile = ServerConfig.GetReasoningProfile();
                SynchronizeCustomModelOption();
                SelectDefaultModel(savedModel);
                if (!ServerConfig.HasReasoningProfilePreference() && savedModel == "auto")
                    ServerConfig.SetReasoningProfile(ServerConfig.GetThinkingModeEnabled() ? RuntimeModelCatalog.SmartEffort : RuntimeModelCatalog.FastEffort);
                else
                {
                    string supported = RuntimeModelCatalog.NormalizeProfile(savedModel, savedProfile);
                    if (!string.IsNullOrEmpty(supported)) ServerConfig.SetReasoningProfile(supported);
                }
                PopulateReasoningOptions();
                _isLoading = loading;
            }
            catch { _isLoading = false; }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (SettingsPageNavigation.IsPreloading) { base.OnNavigatedFrom(e); return; }
            _remoteStatusTimer.Stop();
            base.OnNavigatedFrom(e);
        }

        private void UncategorizedConversationHeightComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(UncategorizedConversationHeightComboBox.SelectedItem is ComboBoxItem item))
                return;

            ServerConfig.SetUncategorizedConversationHeightMode(item.Tag?.ToString());
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
            {
                if (item.Tag?.ToString() == "collapsed")
                    mainPage.CollapseUncategorizedSection();
                else
                {
                    mainPage.ExpandUncategorizedSection();
                }
            }
        }

        private void PinnedConversationHeightComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(PinnedConversationHeightComboBox.SelectedItem is ComboBoxItem item))
                return;

            ServerConfig.SetPinnedConversationHeightMode(item.Tag?.ToString());
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
            {
                if (item.Tag?.ToString() == "collapsed")
                    mainPage.CollapsePinnedSection();
                else
                {
                    mainPage.ExpandPinnedSection();
                }
            }
        }

        private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && LanguageComboBox.SelectedItem is ComboBoxItem item)
                UiText.LanguagePreference = item.Tag?.ToString();
        }

        private void DefaultModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && DefaultModelComboBox.SelectedItem is ComboBoxItem item)
            {
                ServerConfig.SetDefaultModel(item.Tag?.ToString());
                bool loading = _isLoading; _isLoading = true; PopulateReasoningOptions(); _isLoading = loading;
                string supported = RuntimeModelCatalog.NormalizeProfile(item.Tag?.ToString(), ServerConfig.GetReasoningProfile());
                if (!string.IsNullOrEmpty(supported)) ServerConfig.SetReasoningProfile(supported);
                loading = _isLoading; _isLoading = true; PopulateReasoningOptions(); _isLoading = loading;
            }
        }

        private void StartupDestinationComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && StartupDestinationComboBox.SelectedItem is ComboBoxItem item)
                ServerConfig.SetStartupDestination(item.Tag?.ToString());
        }

        private void CrfAutoImportToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoading)
            {
                ServerConfig.SetCrfAutoImportEnabled(CrfAutoImportToggleSwitch.IsOn);
                if (!CrfAutoImportToggleSwitch.IsOn && Application.Current is App app)
                    _ = app.ProcessPendingCrfFileAsync();
            }
        }


        private void ChatFontSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && ChatFontSizeComboBox.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString(), out double size))
                ServerConfig.SetChatFontSize(size);
        }

        private void ChatHistoryLimitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && ChatHistoryLimitComboBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int limit))
                ServerConfig.SetChatHistoryLimit(limit);
        }

        private void EnterToSendCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoading)
                ServerConfig.SetEnterToSendEnabled(EnterToSendCheckBox.IsChecked == true);
        }

        private void CompatibilityModeToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoading)
                ServerConfig.Set14393CompatibilityModeEnabled(CompatibilityModeToggleSwitch.IsOn);
        }

        private void ReasoningProfileSlider_ValueChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_isLoading)
                ServerConfig.SetReasoningProfile(GetReasoningProfileForSliderValue(e.NewValue));
        }

        private static double GetReasoningProfileSliderValue(string profile)
        {
            switch (profile)
            {
                case "auto": return 0;
                case "low": return 1;
                case "medium": return 2;
                case "high": return 3;
                case "mixed":
                case "max": return 4;
                default: return 0;
            }
        }

        private static string GetReasoningProfileForSliderValue(double value)
        {
            switch ((int)Math.Round(value))
            {
                case 0: return "auto";
                case 1: return "low";
                case 2: return "medium";
                case 3: return "high";
                default: return "max";
            }
        }

        private void SidebarMenuFontSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || !(SidebarMenuFontSizeComboBox.SelectedItem is ComboBoxItem item))
                return;

            ServerConfig.SetSidebarMenuFontSizeMode(item.Tag?.ToString());
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
                mainPage.ApplySidebarMenuFontSizePreference();
        }

        private void FolderNamingModeRadioButton_Checked(object sender, RoutedEventArgs e)
        {
            if (_isLoading)
                return;

            ServerConfig.SetFolderNamingMode(sender == InlineFolderNamingRadioButton ? "inline" : "dialog");
        }

        private void SelectDefaultModel(string model)
        {
            foreach (var item in DefaultModelComboBox.Items)
                if (item is ComboBoxItem choice && string.Equals(choice.Tag?.ToString(), model, StringComparison.OrdinalIgnoreCase))
                {
                    DefaultModelComboBox.SelectedItem = choice;
                    return;
                }
            DefaultModelComboBox.SelectedIndex = 0;
        }

        private void SelectStartupDestination(string destination)
        {
            foreach (var item in StartupDestinationComboBox.Items)
                if (item is ComboBoxItem choice && string.Equals(choice.Tag?.ToString(), destination, StringComparison.OrdinalIgnoreCase))
                {
                    StartupDestinationComboBox.SelectedItem = choice;
                    return;
                }
            StartupDestinationComboBox.SelectedIndex = 0;
        }

        private void PopulateReasoningOptions()
        {
            if (ReasoningProfileOptions == null) return;
            string selected = ServerConfig.GetReasoningProfile();
            ReasoningProfileOptions.Items.Clear();
            var model = RuntimeModelCatalog.Resolve(ServerConfig.GetDefaultModel());
            foreach (string profile in model.Profiles)
            {
                var item = new ComboBoxItem { Tag = profile, Content = profile == "auto" ? UiText.T("自适应") : profile };
                ReasoningProfileOptions.Items.Add(item);
                if (profile == selected) ReasoningProfileOptions.SelectedItem = item;
            }
        }
        private void ReasoningProfileOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoading && ReasoningProfileOptions.SelectedItem is ComboBoxItem item) ServerConfig.SetReasoningProfile(item.Tag as string);
        }
        private void SynchronizeCustomModelOption()
        {
            var itemsToRemove = new System.Collections.Generic.List<ComboBoxItem>();
            foreach (var item in DefaultModelComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag as string != "auto")
                    itemsToRemove.Add(choice);
            foreach (var item in itemsToRemove)
                DefaultModelComboBox.Items.Remove(item);

            foreach (var model in RuntimeModelCatalog.MenuModels)
                DefaultModelComboBox.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.DisplayName, IsEnabled = model.Enabled });
            foreach (var customApi in CustomApiConfig.GetAll())
                if (customApi.IsConfigured)
                {
                    var item = new ComboBoxItem { Tag = customApi.ModelId, Content = customApi.DisplayName };
                    Windows11VisualStyleService.StyleRoundedControl(item);
                    DefaultModelComboBox.Items.Add(item);
                }
        }

        private void SelectChatFontSize(double size)
        {
            foreach (var item in ChatFontSizeComboBox.Items)
                if (item is ComboBoxItem choice && double.TryParse(choice.Tag?.ToString(), out double value) && value == size)
                {
                    ChatFontSizeComboBox.SelectedItem = choice;
                    return;
                }
            ChatFontSizeComboBox.SelectedIndex = 1;
        }

        private void SelectChatHistoryLimit(int limit)
        {
            foreach (var item in ChatHistoryLimitComboBox.Items)
                if (item is ComboBoxItem choice && int.TryParse(choice.Tag?.ToString(), out int value) && value == limit)
                {
                    ChatHistoryLimitComboBox.SelectedItem = choice;
                    return;
                }
            ChatHistoryLimitComboBox.SelectedIndex = 1;
        }

        private void SelectSidebarMenuFontSize(string mode)
        {
            foreach (var item in SidebarMenuFontSizeComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == mode)
                {
                    SidebarMenuFontSizeComboBox.SelectedItem = choice;
                    return;
                }
            SidebarMenuFontSizeComboBox.SelectedIndex = 1;
        }

        private static void SelectConversationHeightMode(ComboBox comboBox, string mode)
        {
            foreach (var item in comboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == mode)
                {
                    comboBox.SelectedItem = choice;
                    return;
                }
            comboBox.SelectedIndex = 0;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }
        private async void CxRemoteControlToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            _changingRemote = true;
            CxRemoteControlToggle.IsEnabled = false;
            bool failed = false;
            try
            {
                if (CxRemoteControlToggle.IsOn) await CxRemoteControlService.Instance.EnableAsync();
                else await CxRemoteControlService.Instance.DisableAsync();
            }
            catch (System.Exception) { failed = true; await CxRemoteControlService.Instance.DisableAsync(); }
            finally
            {
                _isLoading = true;
                CxRemoteControlToggle.IsOn = CxRemoteControlService.Instance.IsEnabled;
                CxRemoteControlToggle.IsEnabled = CommandBridgeService.IsSupported;
                _changingRemote = false;
                CxRemoteControlStatus.Text = failed ? UiText.T("无法启用在线连接；请确认已登录且网络可用。") : CxRemoteControlService.Instance.Status;
                _isLoading = false;
            }
        }
    }
}
