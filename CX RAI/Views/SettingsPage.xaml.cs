using System;
using System.Collections.Generic;
using System.Linq;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsPage : Page
    {
        private readonly PointerEventHandler _nativeSettingsPointerIntent;
        private readonly PointerEventHandler _nativeSettingsPointerCancel;

        public SettingsPage()
        {
            _nativeSettingsPointerIntent = Mdl2SettingsTarget_PointerIntent;
            _nativeSettingsPointerCancel = SettingsTarget_CancelPointerIntent;
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            foreach (UIElement child in SettingsCategoriesPanel.Children)
                if (child is Button button)
                {
                    button.PointerEntered += SettingsTarget_PointerIntent;
                    button.PointerExited += SettingsTarget_CancelPointerIntent;
                    button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SettingsTarget_CancelPointerIntent), true);
                }
            if (UiStyleService.IsMdl2)
            {
                CurrentSettingsScrollViewer.Visibility = Visibility.Collapsed;
                Mdl2SettingsList.Visibility = Visibility.Visible;
                Mdl2SettingsEmpty.Text = UiText.T("没有找到匹配的设置。");
            }
        }

        private void SettingsTarget_PointerIntent(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.IsInContact) return;
            for (DependencyObject target = e.OriginalSource as DependencyObject; target != null; target = VisualTreeHelper.GetParent(target))
            {
                if (!(target is Button button)) continue;
                SettingsCategoryDefinition category = SettingsPageNavigation.GetCategory(button.Tag as string);
                if (category != null && Window.Current.Content is Frame root && root.Content is MainPage main)
                    main.PreloadSettingsPage(category.PageType);
                return;
            }
        }

        private void SettingsTarget_CancelPointerIntent(object sender, PointerRoutedEventArgs e)
        {
            if (Window.Current.Content is Frame root && root.Content is MainPage main)
                main.CancelSettingsPagePreload();
        }

        private void Mdl2SettingsTarget_PointerIntent(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.IsInContact) return;
            if (sender is ListViewItem container && container.Content is NativeSettingEntry entry &&
                entry.PageType != null && Window.Current.Content is Frame root && root.Content is MainPage main)
                main.PreloadSettingsPage(entry.PageType);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            SettingsPageNavigation.SetTitle(UiText.T("设置"));
            Visibility serverMenuVisibility = SettingsPageNavigation.IsServerMenuUnlocked
                ? Visibility.Visible
                : Visibility.Collapsed;
            ServerMenuButton.Visibility = serverMenuVisibility;
            ServerMenuSeparator.Visibility = serverMenuVisibility;
            bool isMobileDevice = DeviceCompatibilityService.IsWindowsMobile;
            DesktopMenuButton.Visibility = isMobileDevice ? Visibility.Collapsed : Visibility.Visible;

            // Rebuild from the registered settings each time so newly added items are searchable immediately.
            SettingsSearchService.RebuildIndex();
            UpdateSettingsSearchResults();
        }

        private void SettingsSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            UpdateSettingsSearchResults();
        }

        private void SettingsSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            UpdateSettingsSearchResults();
        }

        private void UpdateSettingsSearchResults()
        {
            string query = SettingsSearchBox?.Text;
            bool hasQuery = !string.IsNullOrWhiteSpace(query);
            if (UiStyleService.IsMdl2)
            {
                var entries = hasQuery
                    ? SettingsSearchService.Search(query).Select(result => new NativeSettingEntry
                    {
                        Name = result.Name,
                        Description = result.CategoryName,
                        Glyph = result.IconGlyph,
                        PageType = result.PageType
                    }).ToList()
                    : GetNativeSettingsCategories();
                Mdl2SettingsList.ItemsSource = entries;
                Mdl2SettingsEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            SettingsCategoriesPanel.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
            SettingsSearchResultsListView.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;

            if (!hasQuery)
            {
                SettingsSearchResultsListView.ItemsSource = null;
                SettingsSearchEmptyTextBlock.Visibility = Visibility.Collapsed;
                return;
            }

            IReadOnlyList<SettingsSearchResult> results = SettingsSearchService.Search(query);
            SettingsSearchResultsListView.ItemsSource = results;
            SettingsSearchEmptyTextBlock.Visibility = results.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void SettingsSearchResult_Click(object sender, ItemClickEventArgs e)
        {
            SettingsTarget_CancelPointerIntent(sender, null);
            if (e.ClickedItem is SettingsSearchResult result && result.PageType != null)
                Frame.Navigate(result.PageType);
        }

        public sealed class NativeSettingEntry
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public string Glyph { get; set; }
            public Type PageType { get; set; }
        }

        private List<NativeSettingEntry> GetNativeSettingsCategories()
        {
            var categories = new List<NativeSettingEntry>
            {
                NativeCategory("通用", "侧边栏、聊天和默认模型", "\uE713", typeof(SettingsGeneralPage)),
                NativeCategory("导入自定义 API", "模型名称、API URL 和 API Key", "\uE8F2", typeof(SettingsCustomApiPage)),
                NativeCategory("账户", "头像、登录和自动登录", "\uE77B", typeof(SettingsAccountPage)),
                NativeCategory("个性化", "主题、背景和桌面视觉效果", "\uE771", typeof(SettingsPersonalizationPage)),
                NativeCategory("RAI 记忆", "长期记忆和个人偏好管理", "\uE8F1", typeof(SettingsMemoryPage)),
                NativeCategory("技能管理", "安装、导入与管理 Skill 扩展", "\uEA86", typeof(SettingsSkillPage)),
                NativeCategory("通知", "回复、未读提醒和下载通知", "\uE91C", typeof(SettingsNotificationsPage))
            };
            if (!DeviceCompatibilityService.IsWindowsMobile)
                categories.Add(NativeCategory("桌面程序", "开机自启、系统划词和桌面宠物", "\uE968", typeof(SettingsDesktopPage)));
            categories.Add(NativeCategory("缓存与存储", "文字消息与生成图片缓存", "\uE74E", typeof(SettingsStoragePage)));
            if (SettingsPageNavigation.IsServerMenuUnlocked)
                categories.Add(NativeCategory("开发者选项", "请求诊断、token 用量、缓存率和服务器", "\uE90F", typeof(SettingsServerPage)));
            categories.Add(NativeCategory("关于", "版本、系统信息和项目链接", "\uE946", typeof(SettingsAboutPage)));
            return categories;
        }

        private static NativeSettingEntry NativeCategory(string name, string description, string glyph, Type pageType)
        {
            return new NativeSettingEntry { Name = UiText.T(name), Description = UiText.T(description), Glyph = glyph, PageType = pageType };
        }

        private void Mdl2SettingsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            SettingsTarget_CancelPointerIntent(sender, null);
            if (e.ClickedItem is NativeSettingEntry entry && entry.PageType != null)
                Frame.Navigate(entry.PageType);
        }

        private void Mdl2SettingsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue) return;
            // Recycled native rows keep the same intent/cancellation rules as the current category buttons.
            args.ItemContainer.PointerEntered -= _nativeSettingsPointerIntent;
            args.ItemContainer.PointerEntered += _nativeSettingsPointerIntent;
            args.ItemContainer.PointerExited -= _nativeSettingsPointerCancel;
            args.ItemContainer.PointerExited += _nativeSettingsPointerCancel;
            args.ItemContainer.RemoveHandler(UIElement.PointerPressedEvent, _nativeSettingsPointerCancel);
            args.ItemContainer.AddHandler(UIElement.PointerPressedEvent, _nativeSettingsPointerCancel, true);
            Mdl2ControlStyles.TryApplyReveal(args.ItemContainer, "ListViewItemRevealStyle");
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.Padding = new Thickness(12);
        }

        private void SettingsCategoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button)) return;
            SettingsTarget_CancelPointerIntent(sender, null);
            switch (button.Tag?.ToString())
            {
                case "general": Frame.Navigate(typeof(SettingsGeneralPage)); break;
                case "custom-api": Frame.Navigate(typeof(SettingsCustomApiPage)); break;
                case "account": Frame.Navigate(typeof(SettingsAccountPage)); break;
                case "personalization": Frame.Navigate(typeof(SettingsPersonalizationPage)); break;
                case "memory": Frame.Navigate(typeof(SettingsMemoryPage)); break;
                case "skills": Frame.Navigate(typeof(SettingsSkillPage)); break;
                case "notifications": Frame.Navigate(typeof(SettingsNotificationsPage)); break;
                case "desktop": Frame.Navigate(typeof(SettingsDesktopPage)); break;
                case "storage": Frame.Navigate(typeof(SettingsStoragePage)); break;
                case "server": Frame.Navigate(typeof(SettingsServerPage)); break;
                case "about": Frame.Navigate(typeof(SettingsAboutPage)); break;
            }
        }
    }
}
