using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    /// <summary>
    /// 技能管理页：列出官方（只读）与第三方（可写）技能，支持启用/停用、安装、导入、
    /// 重命名、移动与删除。所有写操作都走 <see cref="SkillRegistryService"/> 的闭合校验。
    /// </summary>
    public sealed partial class SettingsSkillPage : Page
    {
        private bool _busy;
        private bool _isActive;
        private bool _hasExternalRoot;
        private int _reloadVersion;
        private readonly List<Control> _skillActionControls = new List<Control>();
        private readonly List<SkillRowLayout> _skillRowLayouts = new List<SkillRowLayout>();
        private CancellationTokenSource _installCts;
        private bool AgentSkills => SkillModeSelector.SelectedIndex == 1;

        private async void SkillModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isActive && !_busy) await ReloadAsync();
        }

        public SettingsSkillPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            Loaded += (sender, args) => ApplySettingsAppearance();
            SizeChanged += (sender, args) => { if (_isActive) UpdateResponsiveLayout(); };
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isActive = true;
            SkillModeSelector.Header = UiText.T("技能适用模式");
            SettingsPageNavigation.SetTitle(UiText.T("技能管理"));
            ApplySettingsAppearance();
            UpdateResponsiveLayout();
            await ReloadAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isActive = false;
            _reloadVersion++;
            _installCts?.Cancel();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
        }

        // ── 列表渲染 ────────────────────────────────────────────────────────

        private async Task ReloadAsync()
        {
            if (!_isActive)
                return;
            int version = ++_reloadVersion;
            SkillRegistryService.Instance.Invalidate();
            InstalledSkillListPanel.Children.Clear();
            OfficialSkillListPanel.Children.Clear();
            _skillActionControls.Clear();
            _skillRowLayouts.Clear();
            SkillSummaryText.Text = UiText.T("正在读取技能…");

            IReadOnlyList<SkillDescriptor> skills;
            try
            {
                skills = await SkillRegistryService.Instance.GetSkillsAsync();
            }
            catch
            {
                if (_isActive && version == _reloadVersion)
                    SkillSummaryText.Text = UiText.T("读取技能列表失败。");
                return;
            }

            if (!_isActive || version != _reloadVersion)
                return;

            int official = skills.Count(skill => skill.IsOfficial);
            int installed = skills.Count - official;
            int enabled = skills.Count(skill => skill.EnabledForMode(AgentSkills));
            SkillSummaryText.Text = UiText.Format("共 {0} 个技能：内置 {1} 个，第三方 {2} 个；已启用 {3} 个", skills.Count, official, installed, enabled)
                + " · " + (AgentSkills ? "Agent" : "Chat");

            string externalPath = await SkillRegistryService.TryGetExternalRootAsync() is StorageFolder external
                ? external.Path
                : null;
            if (!_isActive || version != _reloadVersion)
                return;
            SkillRootText.Text = string.IsNullOrEmpty(externalPath)
                ? UiText.T("技能位置：应用内目录（LocalState\\skills）")
                : UiText.T("技能位置：应用内目录 + ") + externalPath;
            _hasExternalRoot = !string.IsNullOrEmpty(externalPath);
            ClearRootButton.IsEnabled = !_busy && _hasExternalRoot;

            // 第三方技能常驻展示
            var installedSkills = skills.Where(item => !item.IsOfficial).ToList();
            foreach (SkillDescriptor skill in installedSkills)
                InstalledSkillListPanel.Children.Add(CreateSkillRow(skill));
            NoSkillsCard.Visibility = installedSkills.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 内置技能放进可折叠区域，标题带上数量，折叠时也能看出有几个
            var officialSkills = skills.Where(item => item.IsOfficial).ToList();
            foreach (SkillDescriptor skill in officialSkills)
                OfficialSkillListPanel.Children.Add(CreateSkillRow(skill));
            int officialEnabled = officialSkills.Count(item => item.EnabledForMode(AgentSkills));
            OfficialSectionTitle.Text = UiText.Format("内置技能（{0}/{1} 已启用 · 只读）", officialEnabled, officialSkills.Count);
            OfficialSectionToggle.Visibility = officialSkills.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateResponsiveLayout();
        }

        private FrameworkElement CreateSkillRow(SkillDescriptor skill)
        {
            var card = new Border
            {
                Style = (Style)Resources["SkillCardStyle"],
                CornerRadius = SkillCardCornerRadius()
            };
            Mdl2Presentation.ApplyFlatSection(card);

            var layout = new StackPanel();

            // 头部：图标 | 名称+元信息 | 开关
            var header = new Grid();
            header.RowDefinitions.Add(new RowDefinition { Height = GridWidthAuto });
            header.RowDefinitions.Add(new RowDefinition { Height = GridWidthAuto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridWidthAuto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridWidthAuto });

            // 拼图图标：和标题一致，表示这是一个扩展技能
            var icon = new FontIcon
            {
                Glyph = string.IsNullOrEmpty(skill.Glyph) ? SkillRegistryService.SkillGlyph : skill.Glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 20,
                Width = 30,
                Margin = new Thickness(0, 2, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = skill.EnabledForMode(AgentSkills)
                    ? ResourceBrush("SystemControlHighlightAccentBrush", Color.FromArgb(255, 0, 120, 215))
                    : ResourceBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
            };
            icon.Margin = new Thickness(0, 2, 12, 0);
            header.Children.Add(icon);

            var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = skill.DisplayName,
                FontSize = 15,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ResourceBrush("SystemControlForegroundBaseHighBrush", Colors.White)
            };
            ToolTipService.SetToolTip(title, skill.DisplayName);
            titlePanel.Children.Add(title);

            // 元信息：来源 / 位置 / 版本 / 默认状态
            var metaParts = new List<string> { skill.IsOfficial ? UiText.T("内置") : UiText.T("第三方"), skill.RootLabel };
            metaParts.Add(skill.EnabledForMode(AgentSkills) ? UiText.T("已启用") : UiText.T("已停用"));
            if (!string.IsNullOrEmpty(skill.Version))
                metaParts.Add("v" + skill.Version);
            titlePanel.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metaParts),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = ResourceBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
            });
            Grid.SetColumn(titlePanel, 1);
            header.Children.Add(titlePanel);

            var toggle = new ToggleSwitch
            {
                IsOn = skill.EnabledForMode(AgentSkills),
                OnContent = UiText.T("启用"),
                OffContent = UiText.T("停用"),
                MinWidth = 0,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Tag = skill
            };
            toggle.Toggled += SkillEnabledToggle_Toggled;
            toggle.IsEnabled = !_busy;
            Windows11VisualStyleService.StyleRoundedControl(toggle);
            _skillActionControls.Add(toggle);
            Grid.SetColumn(toggle, 2);
            header.Children.Add(toggle);
            layout.Children.Add(header);

            var description = new TextBlock
            {
                Text = skill.SafeDescription,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(42, 8, 0, 12),
                Foreground = ResourceBrush("SystemControlForegroundBaseMediumHighBrush", Color.FromArgb(255, 200, 200, 200))
            };
            layout.Children.Add(description);

            // 操作行：横向排列，放不下时由 ScrollViewer 横向滚动（窄屏不折行挤压）
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(42, 0, 0, 0) };
            actions.Children.Add(CreateActionButton(UiText.T("重命名"), "\uE8AC", skill, RenameSkillButton_Click));
            if (!skill.IsOfficial)
            {
                actions.Children.Add(CreateActionButton(UiText.T("上移"), "\uE74A", skill, MoveUpButton_Click));
                actions.Children.Add(CreateActionButton(UiText.T("下移"), "\uE74B", skill, MoveDownButton_Click));
                actions.Children.Add(CreateActionButton(UiText.T("移动"), "\uE8DE", skill, MoveSkillButton_Click));
                actions.Children.Add(CreateActionButton(UiText.T("删除"), "\uE74D", skill, DeleteSkillButton_Click));
            }
            layout.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = actions
            });

            card.Child = layout;
            _skillRowLayouts.Add(new SkillRowLayout
            {
                Card = card,
                Title = titlePanel,
                Toggle = toggle,
                Description = description,
                Actions = actions
            });
            return card;
        }

        private static readonly GridLength GridWidthAuto = new GridLength(0, GridUnitType.Auto);

        private Button CreateActionButton(string text, string glyph, SkillDescriptor skill, RoutedEventHandler handler)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new FontIcon
            {
                Glyph = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Content = content,
                Tag = skill,
                Style = (Style)Resources["SkillActionButtonStyle"],
                FontSize = 13,
                Margin = new Thickness(0, 0, 6, 0)
            };
            button.Click += handler;
            if (UiStyleService.IsMdl2)
            {
                button.ClearValue(Control.StyleProperty);
                button.MinHeight = 40;
                button.Padding = new Thickness(12, 8, 12, 8);
            }
            button.IsEnabled = !_busy;
            // Rows are created after navigation, including inside the collapsed section.
            Windows11VisualStyleService.StyleRoundedControl(button);
            _skillActionControls.Add(button);
            return button;
        }

        private static Brush ResourceBrush(string key, Color fallback)
        {
            try
            {
                if (Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush)
                    return brush;
            }
            catch
            {
            }
            return new SolidColorBrush(fallback);
        }

        // ── 启用 / 停用 ─────────────────────────────────────────────────────

        private async void SkillEnabledToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_busy)
                return;
            if (!(sender is ToggleSwitch toggle) || !(toggle.Tag is SkillDescriptor skill))
                return;
            if (skill.EnabledForMode(AgentSkills) == toggle.IsOn)
                return;
            SkillRegistryService.Instance.SetEnabled(skill.Key, toggle.IsOn, AgentSkills);
            UserActivityLog.Record("ui", "skill_setting_changed", page: "SettingsSkillPage", control: skill.Key,
                context: new Newtonsoft.Json.Linq.JObject { ["mode"] = AgentSkills ? "agent" : "chat",
                    ["selectedSkills"] = new Newtonsoft.Json.Linq.JArray(skill.Key), ["features"] = new Newtonsoft.Json.Linq.JArray(toggle.IsOn ? "enabled" : "disabled") });
            await ReloadAsync();
        }

        // ── 安装 / 导入 ─────────────────────────────────────────────────────

        /// <summary>展开/折叠「内置技能」区域，默认折叠，让第三方技能列表保持靠前。</summary>
        private void OfficialSectionToggle_Click(object sender, RoutedEventArgs e)
        {
            bool expanding = OfficialSectionPanel.Visibility != Visibility.Visible;
            OfficialSectionPanel.Visibility = expanding ? Visibility.Visible : Visibility.Collapsed;
            OfficialSectionArrow.Glyph = expanding ? "\uE70D" : "\uE76C";
            if (expanding)
                Windows11VisualStyleService.RefreshElement(OfficialSectionPanel);
        }

        private async void InstallSkillButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
                return;
            string url = (SkillUrlTextBox.Text ?? string.Empty).Trim();
            if (url.Length == 0)
            {
                await ShowMessageAsync(UiText.T("需要安装地址"), UiText.T("请先填写技能下载地址（http/https 直链或 GitHub 地址）。"));
                return;
            }

            SetBusy(true);
            try
            {
                _installCts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                SkillInstallResult result = await SkillRegistryService.Instance.InstallFromUrlAsync(url, _installCts.Token);
                if (!_isActive)
                    return;
                if (!result.Success)
                {
                    await ShowMessageAsync(UiText.T("安装失败"), result.Error ?? UiText.T("未知错误"));
                    return;
                }
                SkillUrlTextBox.Text = string.Empty;
                await ReloadAsync();
                await ShowMessageAsync(UiText.T("技能已安装"),
                    UiText.T("已安装「") + result.Skill.DisplayName + UiText.T("」。\n可在聊天页的 @ 菜单中选择使用。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("安装失败"), ex.Message);
            }
            finally
            {
                _installCts?.Dispose();
                _installCts = null;
                SetBusy(false);
            }
        }

        private async void ImportSkillButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
                return;
            SetBusy(true);
            try
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".md");
                picker.FileTypeFilter.Add(".zip");
                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null || !_isActive)
                    return;

                _installCts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                SkillInstallResult result = await SkillRegistryService.Instance.ImportAsync(file, _installCts.Token);
                if (!_isActive)
                    return;
                if (!result.Success)
                {
                    await ShowMessageAsync(UiText.T("导入失败"), result.Error ?? UiText.T("未知错误"));
                    return;
                }
                await ReloadAsync();
                await ShowMessageAsync(UiText.T("技能已导入"),
                    UiText.T("已导入「") + result.Skill.DisplayName + UiText.T("」。\n它已加入 @ 菜单的可用技能列表。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("导入失败"), ex.Message);
            }
            finally
            {
                _installCts?.Dispose();
                _installCts = null;
                SetBusy(false);
            }
        }

        // ── 技能根 ──────────────────────────────────────────────────────────

        private async void ChooseRootButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
                return;
            SetBusy(true);
            try
            {
                var picker = new FolderPicker();
                picker.FileTypeFilter.Add("*");
                StorageFolder folder = await picker.PickSingleFolderAsync();
                if (folder == null || !_isActive)
                    return;
                SkillRegistryService.SetExternalRoot(folder);
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("无法选择目录"), ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void ClearRootButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
                return;
            SetBusy(true);
            try
            {
                SkillRegistryService.ClearExternalRoot();
                await ReloadAsync();
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ── 重命名 / 移动 / 排序 / 删除 ─────────────────────────────────────

        private async void RenameSkillButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !(sender is FrameworkElement element) || !(element.Tag is SkillDescriptor skill))
                return;

            var input = new TextBox { Text = skill.DisplayName, MaxLength = 60, SelectionStart = 0 };
            var dialog = new ContentDialog
            {
                Title = skill.IsOfficial ? UiText.T("重命名显示名") : UiText.T("重命名技能"),
                Content = input,
                PrimaryButtonText = UiText.T("保存"),
                SecondaryButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            SetBusy(true);
            try
            {
                string error = await SkillRegistryService.Instance.RenameAsync(skill, input.Text);
                if (error != null)
                {
                    await ShowMessageAsync(UiText.T("重命名失败"), error);
                    return;
                }
                await ReloadAsync();
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void MoveUpButton_Click(object sender, RoutedEventArgs e)
        {
            await MoveOrderAsync(sender, -1);
        }

        private async void MoveDownButton_Click(object sender, RoutedEventArgs e)
        {
            await MoveOrderAsync(sender, 1);
        }

        private async Task MoveOrderAsync(object sender, int direction)
        {
            if (_busy || !(sender is FrameworkElement element) || !(element.Tag is SkillDescriptor skill))
                return;
            SetBusy(true);
            try
            {
                string error = await SkillRegistryService.Instance.MoveOrderAsync(skill, direction);
                if (error != null)
                {
                    await ShowMessageAsync(UiText.T("调整顺序失败"), error);
                    return;
                }
                await ReloadAsync();
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void MoveSkillButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !(sender is FrameworkElement element) || !(element.Tag is SkillDescriptor skill))
                return;
            try
            {
                var picker = new FolderPicker();
                picker.FileTypeFilter.Add("*");
                StorageFolder destination = await picker.PickSingleFolderAsync();
                if (destination == null)
                    return;

                SetBusy(true);
                string error = await SkillRegistryService.Instance.MoveToRootAsync(skill, destination);
                if (error != null)
                {
                    await ShowMessageAsync(UiText.T("移动失败"), error);
                    return;
                }
                await ReloadAsync();
                await ShowMessageAsync(UiText.T("已移动技能"),
                    "「" + skill.DisplayName + UiText.T("」已移动到 ") + destination.Path + UiText.T("，该目录已登记为外部技能目录。"));
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.T("移动失败"), ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void DeleteSkillButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !(sender is FrameworkElement element) || !(element.Tag is SkillDescriptor skill))
                return;
            if (skill.IsOfficial)
            {
                await ShowMessageAsync(UiText.T("无法删除"), UiText.T("内置技能随应用提供，只能停用。"));
                return;
            }

            var dialog = new ContentDialog
            {
                Title = UiText.T("删除技能"),
                Content = UiText.T("将从本机删除「") + skill.DisplayName + UiText.T("」及其 SKILL.md，此操作不可撤销。"),
                PrimaryButtonText = UiText.T("删除"),
                SecondaryButtonText = UiText.T("取消"),
                DefaultButton = ContentDialogButton.Secondary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            SetBusy(true);
            try
            {
                string error = await SkillRegistryService.Instance.DeleteAsync(skill);
                if (error != null)
                {
                    await ShowMessageAsync(UiText.T("删除失败"), error);
                    return;
                }
                await ReloadAsync();
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ── 辅助 ────────────────────────────────────────────────────────────

        private static CornerRadius SkillCardCornerRadius()
        {
            return new CornerRadius(Windows11VisualStyleService.IsEnabled ? 8 : 0);
        }

        private void ApplySettingsAppearance()
        {
            if (UiStyleService.IsMdl2)
            {
                Mdl2Presentation.ApplyTextStyle(SkillPageTitle, "TitleTextBlockStyle");
                foreach (Border section in new[] { SkillSummaryCard, SkillInstallCard, SkillRootCard, NoSkillsCard })
                    Mdl2Presentation.ApplyFlatSection(section);
                foreach (SkillRowLayout row in _skillRowLayouts)
                    Mdl2Presentation.ApplyFlatSection(row.Card);
                OfficialSectionToggle.ClearValue(Control.BackgroundProperty);
                return;
            }
            CornerRadius radius = SkillCardCornerRadius();
            foreach (Border card in new[] { SkillSummaryCard, SkillInstallCard, SkillRootCard, NoSkillsCard })
                card.CornerRadius = radius;
            foreach (SkillRowLayout row in _skillRowLayouts)
                row.Card.CornerRadius = radius;
            foreach (Control control in new Control[] { InstallSkillButton, ImportSkillButton, ChooseRootButton, ClearRootButton, OfficialSectionToggle })
                Windows11VisualStyleService.StyleRoundedControl(control);
            Windows11VisualStyleService.StyleTextInput(SkillUrlTextBox);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            InstallSkillButton.IsEnabled = !busy;
            ImportSkillButton.IsEnabled = !busy;
            ChooseRootButton.IsEnabled = !busy;
            ClearRootButton.IsEnabled = !busy && _hasExternalRoot;
            SkillUrlTextBox.IsEnabled = !busy;
            SkillModeSelector.IsEnabled = !busy;
            foreach (Control control in _skillActionControls)
                control.IsEnabled = !busy;
            InstallProgressRing.IsActive = busy;
            InstallProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateResponsiveLayout()
        {
            bool narrow = ActualWidth > 0 && ActualWidth < 480;
            RootActionsPanel.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
            ClearRootButton.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
            Grid.SetColumnSpan(SkillUrlTextBox, narrow ? 2 : 1);
            Grid.SetColumn(InstallSkillButton, narrow ? 0 : 1);
            Grid.SetRow(InstallSkillButton, narrow ? 1 : 0);
            InstallSkillButton.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
            bool compactRows = ActualWidth > 0 && ActualWidth < 560;
            foreach (SkillRowLayout row in _skillRowLayouts)
            {
                Grid.SetColumnSpan(row.Title, compactRows ? 2 : 1);
                Grid.SetColumn(row.Toggle, compactRows ? 1 : 2);
                Grid.SetRow(row.Toggle, compactRows ? 1 : 0);
                row.Toggle.HorizontalAlignment = compactRows ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                row.Toggle.Margin = compactRows ? new Thickness(0, 10, 0, 0) : new Thickness(12, 0, 0, 0);
                row.Description.Margin = new Thickness(compactRows ? 0 : 42, 8, 0, 12);
                row.Actions.Margin = new Thickness(compactRows ? 0 : 42, 0, 0, 0);
            }
        }

        private sealed class SkillRowLayout
        {
            public Border Card;
            public StackPanel Title;
            public ToggleSwitch Toggle;
            public TextBlock Description;
            public StackPanel Actions;
        }

        private async Task ShowMessageAsync(string title, string content)
        {
            if (!_isActive)
                return;
            await new ContentDialog { Title = title, Content = content, CloseButtonText = UiText.T("确定") }.ShowAsync();
        }
    }
}
