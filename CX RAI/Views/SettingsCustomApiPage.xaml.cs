using System;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsCustomApiPage : Page
    {
        private string _selectedApiId;
        private bool _isLoading = true;

        public SettingsCustomApiPage()
        {
            InitializeComponent();
            RequestUsageToggle.Header = UiText.T("请求流式用量");
            CustomApiAccountNotice.Text = UiText.T("第三方对话同步到 RAI 账号，API Key 只保存在本机并直连服务商。日志仅记录用量与缓存计费；服务商不支持流式用量时可关闭，未知数据不会记为零。");
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            if (!ServerConfig.IsLoggedIn()) { Frame.Navigate(typeof(LoginPage)); return; }
            SettingsPageNavigation.SetTitle(UiText.T("自定义 API 管理"));
            _isLoading = true;
            SaveLocalConversationsToggleSwitch.IsOn = ServerConfig.GetCustomApiLocalChatSavingEnabled();
            _isLoading = false;
            RefreshApiList();
            ClearEditor();
        }

        private void SaveLocalConversationsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading)
                return;

            ServerConfig.SetCustomApiLocalChatSavingEnabled(SaveLocalConversationsToggleSwitch.IsOn);
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
                _ = mainPage.RefreshCustomLocalSessionsAsync();
        }

        private async void ImportCrfButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".crf");
            StorageFile file = await picker.PickSingleFileAsync();
            if (file == null)
                return;

            ImportCrfButton.IsEnabled = false;
            ImportCrfButton.Content = UiText.T("正在导入...");
            try
            {
                var rootFrame = Window.Current.Content as Frame;
                if (rootFrame?.Content is MainPage mainPage)
                    await mainPage.ImportCrfFileAsync(file);
                else
                    await ShowMessageAsync(UiText.T("导入成功"), UiText.T("对话已导入到第三方模型对话。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("导入失败"), ex.Message);
            }
            finally
            {
                ImportCrfButton.IsEnabled = true;
                ImportCrfButton.Content = UiText.T("导入 CRF 文件");
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (CustomApiConfig.TrySave(_selectedApiId, DisplayNameTextBox.Text, ModelNameTextBox.Text, ApiUrlTextBox.Text, ApiKeyPasswordBox.Password, out string savedId, out string error, RequestUsageToggle.IsOn))
            {
                _selectedApiId = savedId;
                RefreshApiList();
                SelectApi(savedId);
                StatusTextBlock.Text = UiText.T("已保存，可在模型选择器中使用。");
            }
            else
                StatusTextBlock.Text = UiText.T(error);
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_selectedApiId))
                return;

            CustomApiConfig.Remove(_selectedApiId);
            RefreshApiList();
            ClearEditor();
            StatusTextBlock.Text = UiText.T("已删除 API。");
        }

        private void NewApiButton_Click(object sender, RoutedEventArgs e)
        {
            ApiListView.SelectedItem = null;
            ClearEditor();
        }

        private void ApiListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ApiListView.SelectedItem is ListViewItem item && item.Tag is CustomApiConfig config)
                LoadEditor(config);
        }

        private void RefreshApiList()
        {
            ApiListView.Items.Clear();
            foreach (var config in CustomApiConfig.GetAll())
            {
                var details = new StackPanel();
                details.Children.Add(new TextBlock { Text = config.DisplayName, FontSize = 15 });
                details.Children.Add(new TextBlock { Text = config.ModelName, FontSize = 12, Foreground = (Windows.UI.Xaml.Media.Brush)Application.Current.Resources["RaiSecondaryTextBrush"] });
                details.Children.Add(new TextBlock { Text = config.ApiUrl, FontSize = 12, Foreground = (Windows.UI.Xaml.Media.Brush)Application.Current.Resources["RaiSecondaryTextBrush"], TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new ListViewItem { Content = details, Tag = config };
                Windows11VisualStyleService.StyleRoundedControl(item);
                Mdl2ControlStyles.TryApplyReveal(item, "ListViewItemRevealStyle");
                ApiListView.Items.Add(item);
            }
        }

        private void SelectApi(string id)
        {
            foreach (var item in ApiListView.Items)
            {
                if (item is ListViewItem listItem && listItem.Tag is CustomApiConfig config && config.Id == id)
                {
                    ApiListView.SelectedItem = listItem;
                    return;
                }
            }
        }

        private void LoadEditor(CustomApiConfig config)
        {
            _selectedApiId = config.Id;
            EditorTitleTextBlock.Text = UiText.T("编辑 API");
            DisplayNameTextBox.Text = config.DisplayName;
            ModelNameTextBox.Text = config.ModelName;
            ApiUrlTextBox.Text = config.ApiUrl;
            ApiKeyPasswordBox.Password = config.ApiKey;
            RequestUsageToggle.IsOn = config.RequestUsage;
            RemoveButton.IsEnabled = true;
            StatusTextBlock.Text = string.Empty;
        }

        private void ClearEditor()
        {
            _selectedApiId = null;
            EditorTitleTextBlock.Text = UiText.T("新增 API");
            DisplayNameTextBox.Text = string.Empty;
            ModelNameTextBox.Text = string.Empty;
            ApiUrlTextBox.Text = string.Empty;
            ApiKeyPasswordBox.Password = string.Empty;
            RequestUsageToggle.IsOn = true;
            RemoveButton.IsEnabled = false;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private static async System.Threading.Tasks.Task ShowMessageAsync(string title, string content)
        {
            await new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = UiText.T("确定")
            }.ShowAsync();
        }
    }
}
