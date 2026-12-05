using System;
using System.Collections.Generic;
using Windows.System.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    internal sealed class SettingsCategoryDefinition
    {
        public SettingsCategoryDefinition(
            string key,
            string name,
            string description,
            string iconGlyph,
            Type pageType,
            bool isDesktopOnly = false,
            bool isServerOnly = false)
        {
            Key = key;
            Name = UiText.T(name);
            Description = UiText.T(description);
            IconGlyph = iconGlyph;
            PageType = pageType;
            IsDesktopOnly = isDesktopOnly;
            IsServerOnly = isServerOnly;
        }

        public string Key { get; }
        public string Name { get; }
        public string Description { get; }
        public string IconGlyph { get; }
        public Type PageType { get; }
        public bool IsDesktopOnly { get; }
        public bool IsServerOnly { get; }
    }

    internal static class SettingsPageNavigation
    {
        private static bool _serverMenuUnlocked;
        [ThreadStatic]
        private static bool _isPreloading;

        private static readonly IReadOnlyList<SettingsCategoryDefinition> _categories =
            new List<SettingsCategoryDefinition>
            {
                new SettingsCategoryDefinition("general", "通用", "侧边栏、聊天和默认模型", "\uE713", typeof(SettingsGeneralPage)),
                new SettingsCategoryDefinition("custom-api", "导入自定义 API", "模型名称、API URL 和 API Key", "\uE8F2", typeof(SettingsCustomApiPage)),
                new SettingsCategoryDefinition("account", "账户", "头像、登录和自动登录", "\uE77B", typeof(SettingsAccountPage)),
                new SettingsCategoryDefinition("personalization", "个性化", "主题、界面背景和桌面视觉效果", "\uE771", typeof(SettingsPersonalizationPage)),
                new SettingsCategoryDefinition("memory", "RAI 记忆", "管理长期记忆和个人偏好", "\uE8F1", typeof(SettingsMemoryPage)),
                new SettingsCategoryDefinition("skills", "技能管理", "安装、导入与管理 Skill 扩展", "\uEA86", typeof(SettingsSkillPage)),
                new SettingsCategoryDefinition("notifications", "通知", "回复、未读提醒和下载通知", "\uE789", typeof(SettingsNotificationsPage)),
                new SettingsCategoryDefinition("desktop", "桌面程序", "开机自启、系统划词和桌面宠物", "\uE968", typeof(SettingsDesktopPage), isDesktopOnly: true),
                new SettingsCategoryDefinition("storage", "缓存与存储", "文字消息与生成图片缓存", "\uE74E", typeof(SettingsStoragePage)),
                new SettingsCategoryDefinition("server", "开发者选项", "请求诊断、token 用量、缓存率和服务器", "\uE90F", typeof(SettingsServerPage), isServerOnly: true),
                new SettingsCategoryDefinition("about", "关于", "版本、系统信息和项目链接", "\uE946", typeof(SettingsAboutPage))
            };

        public static IReadOnlyList<SettingsCategoryDefinition> Categories => _categories;

        public static bool IsServerMenuUnlocked => _serverMenuUnlocked;

        internal static bool IsPreloading
        {
            get => _isPreloading;
            set => _isPreloading = value;
        }

        internal static bool IsSettingsPage(Type pageType)
        {
            if (pageType == typeof(SettingsPage) || pageType == typeof(SettingsDevicesPage) || pageType == typeof(SettingsAdminPage))
                return true;
            foreach (SettingsCategoryDefinition category in _categories)
            {
                if (category.PageType == pageType)
                    return true;
            }
            return false;
        }

        public static SettingsCategoryDefinition GetCategory(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;

            foreach (SettingsCategoryDefinition category in _categories)
            {
                if (string.Equals(category.Key, key, StringComparison.OrdinalIgnoreCase))
                    return category;
            }

            return null;
        }

        public static bool IsCategoryVisible(string key)
        {
            SettingsCategoryDefinition category = GetCategory(key);
            if (category == null)
                return false;

            if (category.IsServerOnly && !IsServerMenuUnlocked)
                return false;

            if (category.IsDesktopOnly && DeviceCompatibilityService.IsWindowsMobile)
                return false;

            return true;
        }

        public static void UnlockServerMenu()
        {
            _serverMenuUnlocked = true;
        }

        public static void SetTitle(string title)
        {
            if (IsPreloading)
                return;
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
                mainPage.SetTopBarTitle(title);
        }
    }

    public sealed class SettingsBackHeader : DependencyObject
    {
        public static readonly DependencyProperty IsMobileOnlyProperty = DependencyProperty.RegisterAttached(
            "IsMobileOnly", typeof(bool), typeof(SettingsBackHeader),
            new PropertyMetadata(false, OnIsMobileOnlyChanged));

        public static bool GetIsMobileOnly(DependencyObject element)
        {
            return (bool)element.GetValue(IsMobileOnlyProperty);
        }

        public static void SetIsMobileOnly(DependencyObject element, bool value)
        {
            element.SetValue(IsMobileOnlyProperty, value);
        }

        private static void OnIsMobileOnlyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            if (!(sender is FrameworkElement header))
                return;

            // Desktop uses the shared title-bar entry; WP uses system/hardware Back.
            // Unknown device families retain the in-page compatibility entry.
            header.Visibility = (bool)args.NewValue &&
                (DeviceCompatibilityService.UseDesktopWinUi || DeviceCompatibilityService.IsWindowsMobile)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }
}
