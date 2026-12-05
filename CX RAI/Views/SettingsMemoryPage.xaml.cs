using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsMemoryPage : Page
    {
        private UserConfig _userConfig;
        private bool _isLoading = true;
        private bool _isNavigatedAway;
        private int _settingsLoadVersion;
        private readonly HashSet<int> _selectedMemoryIds = new HashSet<int>();
        private bool _memoryMutationPending;

        public SettingsMemoryPage()
        {
            InitializeComponent();
            SelectMemoryBatchButton.Content = UiText.Get("选择前 500 条", "Select first 500", "選擇前 500 條");
            DeleteSelectedMemoriesButton.Content = UiText.Get("移除所选", "Remove selected", "移除所選");
            MemoryBackupsButton.Content = UiText.Get("备份记录", "Backups", "備份記錄");
            NewMemoryTextBox.PlaceholderText = UiText.Get("每行一条，一次最多 500 条，每条 2–360 字", "One per line; up to 500, 2–360 characters each", "每行一條，一次最多 500 條，每條 2–360 字");
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = false;
            SettingsPageNavigation.SetTitle(UiText.T("RAI 记忆"));
            _isLoading = true;
            _ = LoadSettingsAsync(++_settingsLoadVersion);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = true;
            _settingsLoadVersion++;
        }

        private async System.Threading.Tasks.Task LoadSettingsAsync(int version)
        {
            try
            {
                var result = await ChatService.Instance.GetUserConfigAsync();
                if (_isNavigatedAway || version != _settingsLoadVersion)
                    return;

                if (result.config == null)
                {
                    await ShowMessageAsync(UiText.T("RAI 记忆不可用"), result.message ?? UiText.T("无法加载记忆设置，请检查网络后重试。"));
                    return;
                }

                _userConfig = result.config;
                LongMemoryToggleSwitch.IsOn = _userConfig.LongMemoryEnabled;
                UpdateMemoryControls();
                if (_userConfig.LongMemoryEnabled)
                    await LoadMemoriesAsync(version);
            }
            finally
            {
                if (version == _settingsLoadVersion)
                    _isLoading = false;
            }
        }

        private async System.Threading.Tasks.Task<bool> EnsureUserConfigAsync()
        {
            if (_userConfig != null)
                return true;

            var result = await ChatService.Instance.GetUserConfigAsync();
            if (_isNavigatedAway)
                return false;

            _userConfig = result.config;
            if (_userConfig != null)
                return true;

            await ShowMessageAsync(UiText.T("RAI 记忆不可用"), result.message ?? UiText.T("无法加载记忆设置，请检查网络后重试。"));
            return false;
        }

        private void UpdateMemoryControls()
        {
            MemoryManagementPanel.Visibility = LongMemoryToggleSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        }

        private async System.Threading.Tasks.Task LoadMemoriesAsync(int? version = null)
        {
            var result = await ChatService.Instance.GetUserMemoriesAsync();
            if (_isNavigatedAway || (version.HasValue && version.Value != _settingsLoadVersion))
                return;

            if (result.success)
            {
                RenderMemories(result.memories);
                return;
            }

            RenderMemories(null);
            await ShowMessageAsync(UiText.T("加载记忆失败"), result.message ?? UiText.T("无法加载长期记忆，请检查网络后重试。"));
        }

        private void RenderMemories(List<UserMemory> memories)
        {
            _selectedMemoryIds.Clear();
            DeleteSelectedMemoriesButton.IsEnabled = false;
            MemoryListPanel.Children.Clear();
            bool hasMemories = memories != null && memories.Count > 0;
            NoMemoriesTextBlock.Visibility = hasMemories ? Visibility.Collapsed : Visibility.Visible;
            ClearMemoriesButton.IsEnabled = hasMemories;
            if (!hasMemories)
                return;

            foreach (var memory in memories)
            {
                var content = new TextBlock
                {
                    Text = memory.Content,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var deleteButton = new Button
                {
                    Content = UiText.T("删除"),
                    FontSize = 12,
                    MinWidth = 56,
                    Margin = new Thickness(8, 0, 0, 0),
                    Tag = memory
                };
                deleteButton.Click += DeleteMemoryButton_Click;
                Windows11VisualStyleService.StyleRoundedControl(deleteButton);

                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var selection = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Tag = memory.Id, Margin = new Thickness(0, 0, 8, 0) };
                Windows.UI.Xaml.Automation.AutomationProperties.SetName(selection, UiText.Get("选择记忆", "Select memory", "選擇記憶"));
                selection.Checked += MemorySelectionChanged;
                selection.Unchecked += MemorySelectionChanged;
                row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(selection, 0);
                Grid.SetColumn(content, 1);
                row.Children.Add(selection);
                Grid.SetColumn(deleteButton, 2);
                row.Children.Add(content);
                row.Children.Add(deleteButton);
                MemoryListPanel.Children.Add(row);
            }
        }

        private async void LongMemoryToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoading)
                return;
            if (!await EnsureUserConfigAsync())
            {
                _isLoading = true;
                LongMemoryToggleSwitch.IsOn = _userConfig?.LongMemoryEnabled == true;
                _isLoading = false;
                return;
            }

            bool enabled = LongMemoryToggleSwitch.IsOn;
            bool previousValue = _userConfig.LongMemoryEnabled;
            _userConfig.LongMemoryEnabled = enabled;
            LongMemoryToggleSwitch.IsEnabled = false;
            try
            {
                var result = await ChatService.Instance.SaveUserConfigAsync(_userConfig);
                if (_isNavigatedAway)
                    return;

                if (!result.success)
                {
                    _userConfig.LongMemoryEnabled = previousValue;
                    _isLoading = true;
                    LongMemoryToggleSwitch.IsOn = previousValue;
                    _isLoading = false;
                    await ShowMessageAsync(UiText.T("保存失败"), result.message ?? UiText.T("无法更新长期记忆设置，请检查网络后重试。"));
                    return;
                }

                UpdateMemoryControls();
                if (enabled)
                    await LoadMemoriesAsync();
            }
            finally
            {
                LongMemoryToggleSwitch.IsEnabled = true;
            }
        }

        private async void AddMemoryButton_Click(object sender, RoutedEventArgs e)
        {
            string content = NewMemoryTextBox.Text?.Trim();
            if (string.IsNullOrEmpty(content))
                return;

            var contents = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
            if (contents.Count > 500 || contents.Any(line => line.Length < 2 || line.Length > 360))
            {
                await ShowMessageAsync(UiText.T("添加记忆失败"), UiText.Get("每批最多 500 条，每条须为 2–360 字；本批未提交。", "Up to 500 memories, 2–360 characters each. Nothing submitted.", "每批最多 500 條，每條須為 2–360 字；本批未提交。"));
                return;
            }
            if (_memoryMutationPending) return;
            _memoryMutationPending = true;
            AddMemoryButton.IsEnabled = false;
            AddMemoryButton.Content = UiText.T("正在添加...");
            try
            {
                var result = contents.Count == 1
                    ? await ChatService.Instance.AddUserMemoryAsync(contents[0])
                    : await ChatService.Instance.AddUserMemoriesAsync(contents);
                if (_isNavigatedAway)
                    return;

                if (!result.success)
                {
                    await ShowMessageAsync(UiText.T("添加记忆失败"), result.message ?? UiText.T("无法添加长期记忆，请检查网络后重试。"));
                    return;
                }

                NewMemoryTextBox.Text = string.Empty;
                RenderMemories(result.memories);
            }
            finally
            {
                _memoryMutationPending = false;
                AddMemoryButton.IsEnabled = true;
                AddMemoryButton.Content = UiText.T("添加记忆");
            }
        }

        private async void DeleteMemoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is UserMemory memory))
                return;

            var confirmationDialog = new ContentDialog
            {
                Title = UiText.T("删除记忆"),
                Content = UiText.T("确定要删除这条长期记忆吗？此操作无法撤销。"),
                PrimaryButtonText = UiText.T("删除"),
                SecondaryButtonText = UiText.Get("取消", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Secondary
            };
            if (await confirmationDialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            button.IsEnabled = false;
            try
            {
                var result = await ChatService.Instance.DeleteUserMemoryAsync(memory.Id);
                if (_isNavigatedAway)
                    return;

                if (!result.success)
                {
                    await ShowMessageAsync(UiText.T("删除记忆失败"), result.message ?? UiText.T("无法删除长期记忆，请检查网络后重试。"));
                    return;
                }

                RenderMemories(result.memories);
            }
            finally
            {
                button.IsEnabled = true;
            }
        }

        private void MemorySelectionChanged(object sender, RoutedEventArgs e)
        {
            if (!(sender is CheckBox check) || !(check.Tag is int id)) return;
            if (check.IsChecked == true)
            {
                if (_selectedMemoryIds.Count >= 500 && !_selectedMemoryIds.Contains(id)) { check.IsChecked = false; return; }
                _selectedMemoryIds.Add(id);
            }
            else _selectedMemoryIds.Remove(id);
            DeleteSelectedMemoriesButton.IsEnabled = _selectedMemoryIds.Count > 0 && !_memoryMutationPending;
        }

        private void SelectMemoryBatchButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (Grid row in MemoryListPanel.Children.OfType<Grid>())
                foreach (CheckBox check in row.Children.OfType<CheckBox>()) check.IsChecked = false;
            foreach (Grid row in MemoryListPanel.Children.OfType<Grid>().Take(500))
                foreach (CheckBox check in row.Children.OfType<CheckBox>()) check.IsChecked = true;
        }

        private async void DeleteSelectedMemoriesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_memoryMutationPending || _selectedMemoryIds.Count == 0) return;
            var ids = _selectedMemoryIds.ToList();
            var confirmation = new ContentDialog
            {
                Title = UiText.Get("移除所选记忆", "Remove selected memories", "移除所選記憶"),
                Content = UiText.Get($"移除所选 {ids.Count} 条记忆？修改前会自动备份。", $"Remove {ids.Count} memories? A backup is saved first.", $"移除所選 {ids.Count} 條記憶？修改前會自動備份。"),
                PrimaryButtonText = UiText.T("删除"), CloseButtonText = UiText.Get("取消", "Cancel", "取消"), DefaultButton = ContentDialogButton.Close
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            _memoryMutationPending = true;
            DeleteSelectedMemoriesButton.IsEnabled = false;
            try
            {
                var result = await ChatService.Instance.DeleteUserMemoriesAsync(ids);
                if (_isNavigatedAway) return;
                if (result.success) RenderMemories(result.memories);
                else await ShowMessageAsync(UiText.T("删除记忆失败"), result.message);
            }
            finally { _memoryMutationPending = false; DeleteSelectedMemoriesButton.IsEnabled = _selectedMemoryIds.Count > 0; }
        }

        private async void MemoryBackupsButton_Click(object sender, RoutedEventArgs e)
        {
            MemoryBackupsButton.IsEnabled = false;
            try
            {
                var result = await ChatService.Instance.GetUserMemoryBackupsAsync();
                if (_isNavigatedAway) return;
                if (!result.success) { await ShowMessageAsync(UiText.Get("备份记录", "Backups", "備份記錄"), result.message); return; }
                var versions = result.data["versions"] as JArray ?? new JArray();
                var selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 12) };
                var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 180, MaxHeight = 360 };
                var panel = new StackPanel { MinWidth = 240, MaxWidth = 520 };
                panel.Children.Add(new TextBlock { Text = UiText.Get("每次修改前的完整记忆版本。", "Complete memory state before each edit.", "每次修改前的完整記憶版本。"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
                panel.Children.Add(selector); panel.Children.Add(preview);
                foreach (JObject version in versions.OfType<JObject>())
                    selector.Items.Add(new ComboBoxItem { Tag = version.Value<int>("id"), Content = $"#{version["id"]} · {version["created_at"]} UTC · {version["operation"]} · {version["memory_count"]}" });
                selector.SelectionChanged += async (source, args) =>
                {
                    if (!(selector.SelectedItem is ComboBoxItem item) || !(item.Tag is int id)) return;
                    preview.Text = UiText.Get("正在读取...", "Loading...", "正在讀取...");
                    var backup = await ChatService.Instance.GetUserMemoryBackupsAsync(id);
                    if (selector.SelectedItem != item) return;
                    preview.Text = backup.success
                        ? string.Join("\r\n\r\n", (backup.data["version"]?["memories"] as JArray ?? new JArray()).OfType<JObject>().Select(memory => $"#{memory["id"]} [{memory["category"]}] {memory["content"]}"))
                        : backup.message;
                };
                if (versions.Count > 0) selector.SelectedIndex = 0;
                else preview.Text = UiText.Get("尚无备份，首次修改记忆时会自动创建。", "No backups yet. The first edit creates one automatically.", "尚無備份，首次修改記憶時會自動建立。");
                await new ContentDialog { Title = UiText.Get("备份记录", "Backups", "備份記錄"), Content = panel, CloseButtonText = UiText.T("确定") }.ShowAsync();
            }
            finally { MemoryBackupsButton.IsEnabled = true; }
        }

        private async void ClearMemoriesButton_Click(object sender, RoutedEventArgs e)
        {
            var confirmationDialog = new ContentDialog
            {
                Title = UiText.T("清空记忆"),
                Content = UiText.T("确定要清空全部长期记忆吗？此操作无法撤销。"),
                PrimaryButtonText = UiText.T("清空"),
                SecondaryButtonText = UiText.Get("取消", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Secondary
            };
            if (await confirmationDialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            ClearMemoriesButton.IsEnabled = false;
            ClearMemoriesButton.Content = UiText.T("正在清空...");
            try
            {
                var result = await ChatService.Instance.ClearUserMemoriesAsync();
                if (_isNavigatedAway)
                    return;

                if (!result.success)
                {
                    await ShowMessageAsync(UiText.T("清空记忆失败"), result.message ?? UiText.T("无法清空长期记忆，请检查网络后重试。"));
                    return;
                }

                RenderMemories(result.memories);
            }
            finally
            {
                ClearMemoriesButton.Content = UiText.T("清空记忆");
                ClearMemoriesButton.IsEnabled = MemoryListPanel.Children.Count > 0;
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private static async System.Threading.Tasks.Task ShowMessageAsync(string title, string content)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = UiText.T("确定")
            };
            await dialog.ShowAsync();
        }
    }
}
