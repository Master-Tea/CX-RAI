using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Shapes;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;
using CX_RAI.Models;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml.Automation;

namespace CX_RAI.Views
{
    public sealed partial class SettingsAboutPage : Page
    {
        private int _versionTapCount;
        private readonly DispatcherTimer _versionTapResetTimer;
        private bool _loadingUpdateSettings = true;
        private readonly List<ThirdPartyLicenseItem> _thirdPartyItems = new List<ThirdPartyLicenseItem>();
        private bool _thirdPartyLoaded;
        private bool _thirdPartyLoading;

        public SettingsAboutPage()
        {
            InitializeComponent();
            AboutHeadline.Text = UiText.Get("关于 CX RAI", "About CX RAI", "關於 CX RAI");
            AboutIntro.Text = UiText.Get("您的专属 AI 助理，由 Rick 创作。欢迎随时找我聊天、讨论。", "Your personal AI assistant, created by Rick. Come chat or explore an idea anytime.", "您的專屬 AI 助理，由 Rick 創作。歡迎隨時找我聊天、討論。");
            AuthorLabel.Text = UiText.Get("作者 Rick", "Author Rick", "作者 Rick");
            ReplayLabel.Text = UiText.Get("重新观看欢迎引导", "Replay the welcome guide", "重新觀看歡迎引導");
            StoryTitle.Text = UiText.Get("CX RAI 的成长故事", "The story of CX RAI", "CX RAI 的成長故事");
            StoryIntro.Text = UiText.Get("从有序的工具调用到可直接打开的文件，这些是 Windows 客户端一路走来的几个版本。", "From ordered tool calls to files you can open directly, here are a few milestones for the Windows app.", "從有序的工具呼叫到可直接開啟的檔案，這些是 Windows 用戶端一路走來的幾個版本。");
            AddMilestone("2026-11-21", "1.8.82", UiText.Get("文件交付、对话导航与新版关于页", "File delivery, chat navigation and a new About page", "檔案交付、對話導覽與新版關於頁"));
            AddMilestone("2026-11-19", "1.8.71", UiText.Get("桌面侧栏跟随 Windows 原生开合动画", "Desktop sidebar transitions follow Windows motion", "桌面側欄跟隨 Windows 原生開合動畫"));
            AddMilestone("2026-11-05", "1.8.54", UiText.Get("工具过程按执行顺序展示", "Tool activity appears in execution order", "工具過程依執行順序顯示"));
            ReleaseHistoryLink.Content = UiText.Get("查看 GitHub 更新记录", "View release history on GitHub", "查看 GitHub 更新記錄");
            NavigationCacheMode = NavigationCacheMode.Enabled;
            _versionTapResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _versionTapResetTimer.Tick += VersionTapResetTimer_Tick;
        }

        private void LoadAboutSettings()
        {
            AutomaticUpdatesToggle.IsOn = ServerConfig.GetAutomaticUpdatesEnabled();
            _loadingUpdateSettings = false;
            var version = Package.Current.Id.Version;
            AppVersionTextBlock.Text = $"CX RAI {version.Major}.{version.Minor}.{version.Build}";
            var device = Windows.System.Profile.AnalyticsInfo.VersionInfo;
            SystemInfoTextBlock.Text = ulong.TryParse(device.DeviceFamilyVersion, out ulong build)
                ? $"{device.DeviceFamily.Replace('.', ' ')} · {build >> 48}.{(build >> 32) & 65535}.{(build >> 16) & 65535}.{build & 65535}" : device.DeviceFamily;
            ThirdPartyTitle.Text = UiText.Get("开源软件与许可", "Open source software and licenses", "開源軟體與授權");
            AutomationProperties.SetName(ThirdPartyToggle, ThirdPartyTitle.Text);
            ThirdPartyDescription.Text = UiText.Get(
                "包含 NuGet SDK 与运行时依赖、离线图表、图标及安装程序运行时（含构建和各平台依赖）。选择项目可离线查看完整许可和版权声明。系统字体由 Windows 提供。",
                "Includes NuGet SDK and runtime dependencies, offline diagrams, icons and the installer runtime (including build and platform dependencies). Select a project to read its full licenses and copyright notices offline. System fonts are provided by Windows.",
                "包含 NuGet SDK 與執行階段依賴、離線圖表、圖示及安裝程式執行階段（含建置和各平台依賴）。選擇專案可離線查看完整授權和版權聲明。系統字型由 Windows 提供。");
            ThirdPartySearch.PlaceholderText = UiText.Get("搜索项目或许可证", "Search projects or licenses", "搜尋專案或授權");
            AutomationProperties.SetName(ThirdPartySearch, ThirdPartySearch.PlaceholderText);
            if (_thirdPartyLoaded) FilterThirdPartyItems();
        }

        private void AddMilestone(string date, string version, string description)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(79) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = date, FontSize = 12, Opacity = .75, Margin = new Thickness(0, 2, 0, 0) });
            var line = new Rectangle { Width = 1, Opacity = .22, Fill = Foreground };
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Foreground, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetColumn(line, 1); row.Children.Add(line);
            Grid.SetColumn(dot, 1); row.Children.Add(dot);
            var body = new StackPanel { Margin = new Thickness(12, 0, 0, 12) };
            body.Children.Add(new TextBlock { Text = version, FontSize = 16, FontWeight = Windows.UI.Text.FontWeights.Bold });
            body.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = .8, Margin = new Thickness(0, 4, 0, 0) });
            Grid.SetColumn(body, 2); row.Children.Add(body);
            StoryTimeline.Children.Add(row);
        }

        private void AboutLinks_SizeChanged(object sender, SizeChangedEventArgs args)
        {
            bool stacked = args.NewSize.Width < 600;
            var tiles = new[] { RepositoryTile, AuthorTile, ReplayTile };
            for (int index = 0; index < tiles.Length; index++)
            {
                var tile = tiles[index];
                Grid.SetColumn(tile, stacked ? 0 : index);
                Grid.SetRow(tile, stacked ? index : 0);
                Grid.SetColumnSpan(tile, stacked ? 3 : 1);
                tile.Margin = stacked ? new Thickness(0, index == 0 ? 0 : 1, 0, 0) : new Thickness(index == 0 ? 0 : 6, 0, index == 2 ? 0 : 6, 0);
                tile.CornerRadius = !stacked ? new CornerRadius(12) : index == 0 ? new CornerRadius(12, 12, 0, 0) : index == 2 ? new CornerRadius(0, 0, 12, 12) : new CornerRadius(0);
            }
        }

        private async void AboutLink_Click(object sender, RoutedEventArgs args)
        {
            try { if (await Launcher.LaunchUriAsync(new Uri((string)((Button)sender).Tag))) return; }
            catch (Exception) { }
            await ShowMessageAsync(UiText.T("关于"), UiText.Get("Windows 未能打开此链接。", "Windows could not open this link.", "Windows 未能開啟此連結。"));
        }

        private async void ThirdPartyToggle_Click(object sender, RoutedEventArgs e)
        {
            bool open = ThirdPartyPanel.Visibility != Visibility.Visible;
            ThirdPartyPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            ThirdPartyChevron.Glyph = open ? "\uE70E" : "\uE70D";
            if (!open || _thirdPartyLoaded || _thirdPartyLoading) return;
            _thirdPartyLoading = true;
            ThirdPartyStatus.Text = UiText.Get("正在读取许可…", "Loading licenses…", "正在讀取授權…");
            try
            {
                var file = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Assets/ThirdParty/manifest.json"));
                var manifest = JObject.Parse(await FileIO.ReadTextAsync(file));
                if ((int?)manifest["schemaVersion"] != 1) throw new InvalidOperationException("Unsupported license manifest");
                var components = manifest["components"] as JArray;
                if (components == null) throw new InvalidOperationException("Missing license components");
                var loaded = new List<ThirdPartyLicenseItem>();
                foreach (var component in components)
                {
                    loaded.Add(new ThirdPartyLicenseItem
                    {
                        Name = (string)component["name"] ?? string.Empty,
                        Version = (string)component["version"] ?? string.Empty,
                        License = (string)component["license"] ?? string.Empty,
                        Source = (string)component["source"] ?? string.Empty,
                        Notices = component["notices"] as JArray ?? new JArray()
                    });
                }
                _thirdPartyItems.Clear();
                _thirdPartyItems.AddRange(loaded);
                _thirdPartyLoaded = true;
                FilterThirdPartyItems();
            }
            catch
            {
                ThirdPartyStatus.Text = UiText.Get("许可未能读取，请收起后重新展开重试。", "Licenses could not be loaded. Close and reopen this section to retry.", "授權未能讀取，請收起後重新展開重試。");
            }
            finally { _thirdPartyLoading = false; }
        }

        private void ThirdPartySearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_thirdPartyLoaded) FilterThirdPartyItems();
        }

        private void FilterThirdPartyItems()
        {
            string query = (ThirdPartySearch.Text ?? string.Empty).Trim();
            var filtered = _thirdPartyItems.FindAll(item => query.Length == 0 ||
                item.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.License.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            ThirdPartyList.ItemsSource = filtered;
            ThirdPartyStatus.Text = string.Format(UiText.Get("{0} / {1} 项组件记录 · 点击查看许可", "{0} / {1} component records · Select to read licenses", "{0} / {1} 項元件記錄 · 點選查看授權"), filtered.Count, _thirdPartyItems.Count);
        }

        private async Task<string> ReadThirdPartyNoticeAsync(JToken notice)
        {
            string path = (string)notice["path"] ?? string.Empty;
            if (!System.Text.RegularExpressions.Regex.IsMatch(path, "^texts/[a-f0-9]{64}\\.txt$"))
                throw new InvalidOperationException("Invalid license path");
            var file = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Assets/ThirdParty/" + path));
            return await FileIO.ReadTextAsync(file);
        }

        private async void ThirdPartyList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as ThirdPartyLicenseItem;
            if (item == null || item.Notices.Count == 0) return;
            ThirdPartyList.IsEnabled = false;
            try
            {
                var body = new StackPanel();
                body.Children.Add(new TextBlock { Text = item.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
                Uri source;
                if (Uri.TryCreate(item.Source, UriKind.Absolute, out source) && source.Scheme == "https" && string.IsNullOrEmpty(source.UserInfo))
                    body.Children.Add(new HyperlinkButton { Content = UiText.Get("官方来源", "Official source", "官方來源"), NavigateUri = source, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) });
                var names = new List<string>();
                foreach (var notice in item.Notices) names.Add((string)notice["name"] ?? "LICENSE");
                var picker = new ComboBox { ItemsSource = names, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 8) };
                AutomationProperties.SetName(picker, UiText.Get("许可文件", "License document", "授權檔案"));
                body.Children.Add(picker);
                var text = new TextBlock { Text = await ReadThirdPartyNoticeAsync(item.Notices[0]), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                var scroll = new ScrollViewer { Content = text, MaxHeight = Math.Max(120, Math.Min(340, Window.Current.Bounds.Height * 0.42)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                body.Children.Add(scroll);
                int documentRevision = 0;
                picker.SelectionChanged += async (control, args) =>
                {
                    int revision = ++documentRevision;
                    int index = picker.SelectedIndex;
                    if (index < 0 || index >= item.Notices.Count) return;
                    try
                    {
                        string value = await ReadThirdPartyNoticeAsync(item.Notices[index]);
                        if (revision != documentRevision) return;
                        text.Text = value;
                        scroll.ChangeView(null, 0, null);
                    }
                    catch { if (revision == documentRevision) text.Text = UiText.Get("许可未能读取。", "This license could not be read.", "授權未能讀取。"); }
                };
                await new ContentDialog { Title = item.Name, Content = body, CloseButtonText = UiText.Get("关闭", "Close", "關閉") }.ShowAsync();
            }
            catch
            {
                ThirdPartyStatus.Text = UiText.Get("许可未能读取，请重试。", "This license could not be read. Please retry.", "授權未能讀取，請重試。");
            }
            finally { ThirdPartyList.IsEnabled = true; }
        }

        private async void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            ExportDiagnosticsButton.IsEnabled = false;
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "CX-RAI-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmm") };
                picker.FileTypeChoices.Add(UiText.T("脱敏诊断 JSON"), new List<string> { ".json" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) { DiagnosticsStatusText.Text = UiText.T("已取消导出，未上传任何日志。"); return; }
                await DiagnosticLog.ExportAsync(file);
                DiagnosticsStatusText.Text = UiText.T("诊断已保存。分享前可以自行检查文件；应用不会自动上传。");
            }
            catch { DiagnosticsStatusText.Text = UiText.T("导出未完成，请重新选择保存位置。"); }
            finally { ExportDiagnosticsButton.IsEnabled = true; }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _loadingUpdateSettings = true;
            LoadAboutSettings();
            SettingsPageNavigation.SetTitle(UiText.T("关于"));
            UpdateStatusTextBlock.Text = await AutomaticUpdateService.Instance.ReadStatusAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _versionTapResetTimer.Stop();
            _versionTapCount = 0;
        }

        private async void AutomaticUpdatesToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_loadingUpdateSettings) return;
            await AutomaticUpdateService.Instance.SetEnabledAsync(AutomaticUpdatesToggle.IsOn);
            UpdateStatusTextBlock.Text = AutomaticUpdateService.Instance.Status;
        }
        private void VersionButton_Click(object sender, RoutedEventArgs e)
        {
            _versionTapCount++;
            _versionTapResetTimer.Stop();
            _versionTapResetTimer.Start();

            if (_versionTapCount < 7)
                return;

            _versionTapCount = 0;
            _versionTapResetTimer.Stop();
            SettingsPageNavigation.UnlockServerMenu();
        }

        private void VersionTapResetTimer_Tick(object sender, object e)
        {
            _versionTapCount = 0;
            _versionTapResetTimer.Stop();
        }

        private async void ExportSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (await ConfirmAsync(UiText.T("导出设置"), UiText.T("导出的 TXT 文件包含所有自定义 API Key 和本地设置。请务必妥善保存文件，谨防 API Key 泄露。"), UiText.T("继续导出")) != ContentDialogResult.Primary)
                return;

            string exportDate = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var picker = new FileSavePicker { SuggestedFileName = "CX-RAI-Settings-" + exportDate + ".txt", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add(UiText.T("TXT 文档"), new List<string> { ".txt" });
            StorageFile file = await picker.PickSaveFileAsync();
            if (file == null)
                return;

            ExportSettingsButton.IsEnabled = false;
            try
            {
                await FileIO.WriteTextAsync(file, SettingsBackupService.ExportToText());
                SettingsBackupStatusTextBlock.Text = UiText.T("设置已导出。文件包含 API Key，请妥善保存并避免分享。");
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("导出失败"), ex.Message);
            }
            finally
            {
                ExportSettingsButton.IsEnabled = true;
            }
        }

        private async void ImportSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".txt");
            StorageFile file = await picker.PickSingleFileAsync();
            if (file == null)
                return;

            if (await ConfirmAsync(UiText.T("导入设置"), UiText.T("导入会覆盖当前自定义 API 和备份中包含的本地设置。导入文件可能包含 API Key，请确认文件来源可信。"), UiText.T("覆盖并导入")) != ContentDialogResult.Primary)
                return;

            ImportSettingsButton.IsEnabled = false;
            try
            {
                SettingsBackupService.ImportFromText(await FileIO.ReadTextAsync(file));
                SettingsBackupStatusTextBlock.Text = UiText.T("设置已导入。请检查自定义 API 配置后再发送请求。");
                await ShowMessageAsync(UiText.T("导入成功"), UiText.T("自定义 API 和本地设置已导入。请妥善处理备份文件，谨防 API Key 泄露。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("导入失败"), ex.Message);
            }
            finally
            {
                ImportSettingsButton.IsEnabled = true;
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e) { if (Frame.CanGoBack) Frame.GoBack(); }

        private void ReplayFirstLightButton_Click(object sender, RoutedEventArgs e) => FirstLightGuide.Replay();

        private static async Task<ContentDialogResult> ConfirmAsync(string title, string content, string primary)
        {
            return await new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = primary,
                SecondaryButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Secondary
            }.ShowAsync();
        }

        private static async Task ShowMessageAsync(string title, string content)
        {
            await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
        }
    }

    public sealed class ThirdPartyLicenseItem
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string License { get; set; }
        public string Source { get; set; }
        public JArray Notices { get; set; }
        public string Title { get { return Name + " " + Version; } }
        public string Description { get { return License; } }
    }
}
