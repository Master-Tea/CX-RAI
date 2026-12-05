using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Windows.Foundation.Metadata;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class Windows11VisualStyleService
    {
        private const int Windows11Build = 22000;
        private static readonly object ObservedElementsLock = new object();
        private static readonly ConditionalWeakTable<Frame, object> ObservedFrames = new ConditionalWeakTable<Frame, object>();
        private static readonly ConditionalWeakTable<Page, PageAppearance> OriginalPageAppearances = new ConditionalWeakTable<Page, PageAppearance>();
        private static readonly ConditionalWeakTable<Page, object> ObservedPages = new ConditionalWeakTable<Page, object>();
        private static readonly ConditionalWeakTable<Border, object> ObservedReplyBubbles = new ConditionalWeakTable<Border, object>();
        private static readonly ConditionalWeakTable<Border, object> ObservedUserBubbles = new ConditionalWeakTable<Border, object>();
        private static readonly ConditionalWeakTable<MenuFlyout, object> ObservedMenus = new ConditionalWeakTable<MenuFlyout, object>();
        private static readonly ConditionalWeakTable<MenuFlyoutSubItem, object> ObservedSubMenus = new ConditionalWeakTable<MenuFlyoutSubItem, object>();
        private static readonly ConditionalWeakTable<Control, object> ObservedTemplateCornerControls = new ConditionalWeakTable<Control, object>();
        private static readonly ConditionalWeakTable<Control, ControlAppearance> OriginalControlAppearances = new ConditionalWeakTable<Control, ControlAppearance>();
        private static readonly ConditionalWeakTable<Border, TemplateAppearance> OriginalTemplateAppearances = new ConditionalWeakTable<Border, TemplateAppearance>();
        private static readonly ConditionalWeakTable<Border, ReplyAppearance> OriginalReplyAppearances = new ConditionalWeakTable<Border, ReplyAppearance>();
        private static readonly ConditionalWeakTable<FontIcon, FontIconAppearance> OriginalSettingsIconAppearances = new ConditionalWeakTable<FontIcon, FontIconAppearance>();
        private static readonly ConditionalWeakTable<FrameworkElement, PageAppearance> OriginalHeaderAppearances = new ConditionalWeakTable<FrameworkElement, PageAppearance>();
        private static readonly ConditionalWeakTable<Windows.UI.Core.CoreDispatcher, Dictionary<string, AcrylicBrush>> AcrylicBrushCaches =
            new ConditionalWeakTable<Windows.UI.Core.CoreDispatcher, Dictionary<string, AcrylicBrush>>();
        private static readonly ConditionalWeakTable<Window, WindowBackdropState> WindowBackdropStates =
            new ConditionalWeakTable<Window, WindowBackdropState>();
        private const string RoundAvatarSurfaceTag = "UserAvatarSurface";

        public static bool IsSupported => IsDesktopDevice() &&
            GetWindowsBuildNumber() >= Windows11Build &&
            ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius") &&
            ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush");

        public static bool IsEnabled => IsSupported && ServerConfig.GetWindows11VisualEffectsEnabled();

        private static bool IsMicaEnabled => IsEnabled && ServerConfig.GetWindows11MicaEffectEnabled();

        public static void InitializeWindow(Frame rootFrame)
        {
            if (!IsSupported || rootFrame == null)
                return;

            ObserveFrame(rootFrame);
            EnsureWindowBackdrop();
        }

        public static void Refresh()
        {
            if (!IsSupported)
                return;

            try
            {
                var rootFrame = Window.Current?.Content as Frame;
                if (rootFrame == null)
                    return;

                if (IsMicaEnabled)
                    EnsureWindowBackdrop();
                else
                    RemoveWindowBackdrop(Window.Current);

                RefreshVisibleTree(rootFrame);
            }
            catch
            {
                // Visual refresh is best effort; a transient template/popup state must not
                // prevent the settings page from completing its toggle handler.
            }
        }

        /// <summary>刷新一个刚重新显示或刚完成模板加载的局部视觉树。</summary>
        public static void RefreshElement(DependencyObject root)
        {
            if (root == null)
                return;

            // 低版本没有材质服务：头栏透明由个性化背景服务维护（例如聊天空态遮罩）。
            if (!IsSupported)
            {
                BackgroundPersonalizationService.RefreshHeaderSurfaces(root);
                return;
            }

            try
            {
                if (IsMicaEnabled)
                    EnsureWindowBackdrop();
                RefreshVisibleTree(root);
            }
            catch
            {
            }
        }

        public static void StyleAssistantReplyBubble(Border bubble)
        {
            if (!IsSupported || bubble == null)
                return;

            bool shouldSubscribe = TryObserve(ObservedReplyBubbles, bubble);
            OriginalReplyAppearances.GetValue(bubble, key => new ReplyAppearance
            {
                Background = key.Background,
                CornerRadius = key.CornerRadius
            });
            if (shouldSubscribe)
            {
                bubble.PointerEntered += AssistantReplyBubble_PointerEntered;
                bubble.PointerExited += AssistantReplyBubble_PointerExited;
            }

            ApplyAssistantReplySurface(bubble, false);
        }

        public static void StyleUserMessageBubble(Border bubble)
        {
            if (!IsSupported || bubble == null)
                return;

            TryObserve(ObservedUserBubbles, bubble);
            OriginalReplyAppearances.GetValue(bubble, key => new ReplyAppearance
            {
                Background = key.Background,
                CornerRadius = key.CornerRadius
            });

            ApplyUserMessageCorner(bubble);
        }

        public static void StyleTextInput(Control control)
        {
            if (IsSupported && control != null)
                ApplyRoundedCorner(control);
        }

        public static void StyleCheckBox(CheckBox checkBox)
        {
            if (IsSupported && checkBox != null)
                ApplyControlCorner(checkBox, new CornerRadius(4));
        }

        public static void StyleRoundedControl(Control control)
        {
            if (!IsSupported || control == null)
                return;

            ApplyMicaSurface(control);
            ObserveTemplateCornerControl(control);
            ApplyRoundedCorner(control);
        }

        /// <summary>
        /// 给自定义 Flyout 的外层 Presenter 应用 Mica，并收紧外层托盘留白；
        /// 菜单内部按钮的尺寸由调用方继续控制。
        /// </summary>
        public static void StyleFlyoutPresenter(Control presenter)
        {
            if (!IsSupported || presenter == null)
                return;

            ApplyMicaSurface(presenter);
            ApplyMenuCorner(presenter);
            presenter.Padding = new Thickness(4);
        }

        public static void StyleMenuFlyout(MenuFlyout menu)
        {
            if (!IsSupported || menu == null)
                return;

            bool shouldSubscribe = TryObserve(ObservedMenus, menu);
            if (shouldSubscribe)
                menu.Opened += MenuFlyout_Opened;

            StyleMenuItems(menu.Items);
        }

        private static void ObserveFrame(Frame frame)
        {
            bool shouldSubscribe = TryObserve(ObservedFrames, frame);

            if (shouldSubscribe)
                frame.Navigated += Frame_Navigated;

            if (frame.Content is Page page)
                ObservePage(page);
        }

        private static void Frame_Navigated(object sender, NavigationEventArgs e)
        {
            if (e.Content is Page page)
                ObservePage(page);

            // Settings and chat use nested Frames. The outer MainPage remains alive while
            // the nested page is replaced, so its sidebar/header surfaces need a refresh
            // after the new page has finished layout as well.
            var dispatcher = Window.Current?.Dispatcher;
            if (dispatcher != null)
            {
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, () => Refresh());
            }
        }

        private static void ObservePage(Page page)
        {
            bool shouldSubscribe = TryObserve(ObservedPages, page);
            OriginalPageAppearances.GetValue(page, key => new PageAppearance { Background = key.Background });
            // Apply before the incoming navigation frame is painted, including cached pages.
            // Waiting for Loaded/low-priority refresh exposes one opaque frame during transitions.
            ApplyWindows11Background(page);
            if (!shouldSubscribe)
                return;
            page.Loaded += Page_Loaded;
            page.ActualThemeChanged += Page_ActualThemeChanged;
        }

        private static void Page_Loaded(object sender, RoutedEventArgs e)
        {
            var page = sender as Page;
            if (page == null)
                return;

            EnsureWindowBackdrop();
            ApplyWindows11Background(page);
            ApplyRoundedControls(page);
            StyleSettingsPage(page);
        }

        private static void Page_ActualThemeChanged(FrameworkElement sender, object args)
        {
            var page = sender as Page;
            if (page != null)
            {
                ApplyWindows11Background(page);
                ApplyRoundedControls(page);
            }
        }

        private static void ApplyWindows11Background(Page page)
        {
            var appearance = OriginalPageAppearances.GetValue(page, key => new PageAppearance { Background = key.Background });
            // 个性化背景（纯色/图片）优先于云母与主题背景；默认模式继续走原有逻辑。
            if (BackgroundPersonalizationService.TryGetBrush(out Brush customBackground))
            {
                // 每个窗口只由根 Page 绘制一层背景图；嵌套 Chat/Settings Page 透明透出根页面，
                // 避免降低不透明度时同一图片叠加成重影。
                page.Background = BackgroundPersonalizationService.IsRootPage(page)
                    ? customBackground
                    : BackgroundPersonalizationService.TransparentBrush;
                return;
            }

            if (!IsMicaEnabled)
            {
                // 首次观察若发生在自定义图片已应用之后，捕获值可能是旧图片笔刷，需回退主题背景。
                Brush restore = appearance.Background is ImageBrush
                    ? BackgroundPersonalizationService.GetThemePageBrush() ?? appearance.Background
                    : appearance.Background;
                page.Background = restore;
                return;
            }

            bool isDarkTheme = page.ActualTheme == ElementTheme.Dark;
            Color baseColor = isDarkTheme
                ? Color.FromArgb(255, 32, 32, 32)
                : Color.FromArgb(255, 243, 243, 243);

            // Use the platform brush so no third-party Win2D/Composition component is loaded at startup.
            page.Background = CreatePageAcrylicBrush(page.ActualTheme, baseColor);
        }

        // Semantic header colors (temporary chats) are saved before applying native material.
        // Never replace a live AcrylicBrush with an opaque brush on every title/session change.
        public static void SetPageHeaderBackground(FrameworkElement element, Brush background)
        {
            if (element == null) return;
            if (!IsSupported)
            {
                // 低版本没有材质服务，但自定义图片背景与“显示区域”开关仍需生效，
                // 否则每次设置标题色都会把图片背景盖成纯色。
                if (BackgroundPersonalizationService.IsCustomActive() &&
                    BackgroundPersonalizationService.ShouldShowBackgroundInHeader(element))
                {
                    SetHeaderBackground(element, new SolidColorBrush(Colors.Transparent));
                    return;
                }
                SetHeaderBackground(element, background);
                return;
            }
            var appearance = OriginalHeaderAppearances.GetValue(element, key => new PageAppearance());
            appearance.Background = background;
            ApplyPageHeaderBackground(element);
        }

        private const string PageHeaderSurfaceTag = "PageHeaderSurface";

        private static bool IsPageHeaderSurface(FrameworkElement element)
        {
            return element.Tag is string tag && string.Equals(tag, PageHeaderSurfaceTag, StringComparison.Ordinal);
        }

        /// <summary>固定头栏背景：与页面背景保持同一种亚克力/主题笔刷，不随内容滚动时不会出现色块断层。</summary>
        private static void ApplyPageHeaderBackground(FrameworkElement element)
        {
            var appearance = OriginalHeaderAppearances.GetValue(element, key => new PageAppearance { Background = GetHeaderBackground(key) });
            // 自定义图片背景：按“在以下区域显示背景图片”的勾选决定头栏是否透明；
            // 未勾选的侧边栏/标题栏回落云母或主题材质。
            if (BackgroundPersonalizationService.IsCustomActive() &&
                BackgroundPersonalizationService.ShouldShowBackgroundInHeader(element))
            {
                SetHeaderBackground(element, new SolidColorBrush(Colors.Transparent));
                return;
            }

            if (!IsMicaEnabled)
            {
                SetHeaderBackground(element, appearance.Background);
                return;
            }

            bool isDarkTheme = element.ActualTheme == ElementTheme.Dark;
            Color baseColor = isDarkTheme
                ? Color.FromArgb(255, 32, 32, 32)
                : Color.FromArgb(255, 243, 243, 243);
            var semantic = appearance.Background as SolidColorBrush;
            if (semantic != null && IsAccentSurface(semantic)) baseColor = semantic.Color;
            SetHeaderBackground(element, CreatePageAcrylicBrush(element.ActualTheme, baseColor));
        }

        private static Brush GetHeaderBackground(FrameworkElement element)
        {
            var border = element as Border;
            if (border != null)
                return border.Background;
            var panel = element as Panel;
            return panel?.Background;
        }

        private static void SetHeaderBackground(FrameworkElement element, Brush brush)
        {
            var border = element as Border;
            if (border != null)
            {
                border.Background = brush;
                return;
            }
            var panel = element as Panel;
            if (panel != null)
                panel.Background = brush;
        }

        private static void ApplyRoundedControls(DependencyObject root)
        {
            var elements = new Stack<DependencyObject>();
            elements.Push(root);

            while (elements.Count > 0)
            {
                DependencyObject element = elements.Pop();
                ApplyRoundedCorner(element);

                var button = element as Button;
                if (button?.Flyout is MenuFlyout menu)
                    StyleMenuFlyout(menu);

                var frame = element as Frame;
                if (frame != null)
                    ObserveFrame(frame);

                int childCount = VisualTreeHelper.GetChildrenCount(element);
                for (int index = 0; index < childCount; index++)
                    elements.Push(VisualTreeHelper.GetChild(element, index));
            }
        }

        private static void StyleSettingsPage(Page page)
        {
            if (!IsSettingsPage(page))
                return;

            var elements = new Stack<DependencyObject>();
            elements.Push(page);
            while (elements.Count > 0)
            {
                DependencyObject element = elements.Pop();
                var fontIcon = element as FontIcon;
                if (fontIcon != null)
                    ApplySettingsFontIcon(fontIcon);

                int childCount = VisualTreeHelper.GetChildrenCount(element);
                for (int index = 0; index < childCount; index++)
                    elements.Push(VisualTreeHelper.GetChild(element, index));
            }
        }

        private static void ApplyRoundedCorner(DependencyObject element)
        {
            var avatar = element as Border;
            if (avatar != null && IsRoundAvatarSurface(avatar))
            {
                PreserveAvatarCircle(avatar);
                return;
            }

            // 固定头栏（Tag=PageHeaderSurface）：Mica 开启时使用与页面一致的亚克力笔刷，
            // 关闭/旧系统时还原为页面主题背景，避免出现突兀的纯黑色块。
            var headerSurface = element as FrameworkElement;
            if (headerSurface != null && IsPageHeaderSurface(headerSurface))
            {
                ApplyPageHeaderBackground(headerSurface);
                return;
            }

            var button = element as Button;
            if (button != null)
            {
                ApplyControlCorner(button, new CornerRadius(8));
                ObserveTemplateCornerControl(button);
                ApplyMicaSurface(button);
                return;
            }

            var control = element as Control;
            if (control is TextBox || control is PasswordBox || control is ComboBox || control is ListViewItem ||
                control is CheckBox ||
                control is AutoSuggestBox || control is ToggleSwitch || control is MenuFlyoutItem ||
                control is MenuFlyoutSubItem)
            {
                ApplyControlCorner(control, new CornerRadius(control is AutoSuggestBox ? 10 : control is CheckBox ? 4 : 8));
                ObserveTemplateCornerControl(control);
                if (!(control is ToggleSwitch || control is MenuFlyoutItem || control is MenuFlyoutSubItem))
                    ApplyMicaSurface(control);
            }
        }

        private static void ObserveTemplateCornerControl(Control control)
        {
            bool shouldSubscribe = TryObserve(ObservedTemplateCornerControls, control);

            if (shouldSubscribe)
                control.Loaded += TemplateCornerControl_Loaded;

            ApplyTemplateCorner(control);
        }

        private static void TemplateCornerControl_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyTemplateCorner(sender as Control);
        }

        private static void ApplyTemplateCorner(Control control)
        {
            if (control == null)
                return;

            control.ApplyTemplate();
            Border templateRoot = FindTemplateSurfaceBorder(control);
            if (templateRoot == null)
                return;

            if (IsRoundAvatarSurface(templateRoot))
            {
                PreserveAvatarCircle(templateRoot);
                return;
            }

            var appearance = OriginalTemplateAppearances.GetValue(templateRoot, key => new TemplateAppearance
            {
                CornerRadius = key.CornerRadius,
                BorderBrush = key.BorderBrush,
                BorderThickness = key.BorderThickness
            });

            if (IsEnabled)
                templateRoot.CornerRadius = new CornerRadius(control is AutoSuggestBox ? 10 : control is CheckBox ? 4 : 8);
            else
            {
                templateRoot.CornerRadius = appearance.CornerRadius;
            }

            if (control is Button && IsMicaEnabled && !IsTransparent(control.Background) && !IsAccentSurface(control.Background))
            {
                templateRoot.BorderBrush = CreateMicaBorderBrush(control.ActualTheme);
                if (IsEmpty(templateRoot.BorderThickness))
                    templateRoot.BorderThickness = new Thickness(1);
                return;
            }

            templateRoot.BorderBrush = appearance.BorderBrush;
            templateRoot.BorderThickness = appearance.BorderThickness;
        }

        private static void ApplyMicaSurface(Control control)
        {
            // Active/hover backgrounds are owned by the conversation, not the theme.
            if (control is ListViewItem)
                return;
            var appearance = OriginalControlAppearances.GetValue(control, key => new ControlAppearance
            {
                Background = key.Background,
                Foreground = key.Foreground,
                BorderBrush = key.BorderBrush,
                BorderThickness = key.BorderThickness
            });
            if (!IsMicaEnabled)
            {
                control.Background = appearance.Background;
                control.Foreground = appearance.Foreground;
                control.BorderBrush = appearance.BorderBrush;
                control.BorderThickness = appearance.BorderThickness;
                return;
            }

            bool isFlyoutPresenter = string.Equals(control.GetType().Name, "FlyoutPresenter", StringComparison.Ordinal) ||
                string.Equals(control.GetType().Name, "MenuFlyoutPresenter", StringComparison.Ordinal);
            if ((!isFlyoutPresenter && IsTransparent(control.Background)) ||
                (control is Button && IsAccentSurface(control.Background)))
                return;

            control.Background = CreateAcrylicBrush(control.ActualTheme, false);
            if (control is Button || control is TextBox || control is PasswordBox || control is AutoSuggestBox)
            {
                control.Foreground = CreateSurfaceForegroundBrush(control.ActualTheme);
            }
            if (control is Button)
            {
                control.BorderBrush = CreateMicaBorderBrush(control.ActualTheme);
                if (IsEmpty(control.BorderThickness))
                    control.BorderThickness = new Thickness(1);
            }
        }

        private static void AssistantReplyBubble_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            ApplyAssistantReplySurface(sender as Border, true);
        }

        private static void AssistantReplyBubble_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            ApplyAssistantReplySurface(sender as Border, false);
        }

        private static void ApplyAssistantReplySurface(Border bubble, bool isHighlighted)
        {
            if (bubble == null)
                return;

            var appearance = OriginalReplyAppearances.GetValue(bubble, key => new ReplyAppearance
            {
                Background = key.Background,
                CornerRadius = key.CornerRadius
            });

            if (!IsEnabled)
            {
                bubble.CornerRadius = appearance.CornerRadius;
            }
            else
            {
                bubble.CornerRadius = new CornerRadius(10);
            }

            if (!IsMicaEnabled)
            {
                bubble.Background = appearance.Background;
                return;
            }

            bubble.Background = CreateAcrylicBrush(bubble.ActualTheme, isHighlighted);
        }

        private static void ApplyUserMessageCorner(Border bubble)
        {
            if (IsEnabled)
            {
                bubble.CornerRadius = new CornerRadius(10);
                return;
            }

            ReplyAppearance appearance;
            if (OriginalReplyAppearances.TryGetValue(bubble, out appearance))
                bubble.CornerRadius = appearance.CornerRadius;
        }

        private static void MenuFlyout_Opened(object sender, object e)
        {
            ApplyOpenMenuCorners();
        }

        private static void StyleMenuItems(IList<MenuFlyoutItemBase> items)
        {
            foreach (MenuFlyoutItemBase item in items)
            {
                var control = item as Control;
                if (control != null)
                    ApplyMenuCorner(control);

                var subMenu = item as MenuFlyoutSubItem;
                if (subMenu == null)
                    continue;

                bool shouldSubscribe = TryObserve(ObservedSubMenus, subMenu);
                if (shouldSubscribe)
                    subMenu.PointerEntered += MenuFlyoutSubItem_PointerEntered;
                StyleMenuItems(subMenu.Items);
            }
        }

        private static void MenuFlyoutSubItem_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (Window.Current == null)
                return;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
            timer.Tick += (timerSender, timerArgs) =>
            {
                timer.Stop();
                ApplyOpenMenuCorners();
            };
            timer.Start();
        }

        private static void ApplyOpenMenuCorners()
        {
            if (Window.Current == null)
                return;

            foreach (Popup popup in VisualTreeHelper.GetOpenPopups(Window.Current))
            {
                var presenter = FindFlyoutPresenter(popup.Child);
                if (presenter != null)
                    StyleFlyoutPresenter(presenter);
            }
        }

        private static void ApplyControlCorner(Control control, CornerRadius windows11CornerRadius)
        {
            var appearance = OriginalControlAppearances.GetValue(control, key => new ControlAppearance
            {
                Background = key.Background,
                Foreground = key.Foreground,
                BorderBrush = key.BorderBrush,
                BorderThickness = key.BorderThickness,
                CornerRadius = key.CornerRadius
            });

            if (IsEnabled)
            {
                control.CornerRadius = windows11CornerRadius;
                return;
            }

            control.CornerRadius = appearance.CornerRadius;
        }

        private static void ApplyMenuCorner(Control control)
        {
            ApplyControlCorner(control, new CornerRadius(control.GetType().Name == "MenuFlyoutPresenter" ? 10 : 8));
        }

        private static Control FindFlyoutPresenter(DependencyObject root)
        {
            var control = root as Control;
            if (control != null &&
                (string.Equals(control.GetType().Name, "MenuFlyoutPresenter", StringComparison.Ordinal) ||
                 string.Equals(control.GetType().Name, "FlyoutPresenter", StringComparison.Ordinal)))
                return control;

            if (root == null)
                return null;

            int childCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < childCount; index++)
            {
                control = FindFlyoutPresenter(VisualTreeHelper.GetChild(root, index));
                if (control != null)
                    return control;
            }
            return null;
        }

        private static AcrylicBrush CreateAcrylicBrush(ElementTheme theme, bool isHighlighted)
        {
            bool isDarkTheme = theme == ElementTheme.Dark;
            string cacheKey = (isDarkTheme ? "dark" : "light") + ":" + isHighlighted + ":" + ServerConfig.GetWindows11MicaOpacityMode();
            var dispatcher = Window.Current?.Dispatcher;
            if (dispatcher == null)
                return CreateUncachedAcrylicBrush(theme, isHighlighted);

            var cache = AcrylicBrushCaches.GetValue(dispatcher, key => new Dictionary<string, AcrylicBrush>());
            AcrylicBrush cachedBrush;
            lock (ObservedElementsLock)
            {
                if (cache.TryGetValue(cacheKey, out cachedBrush))
                    return cachedBrush;
            }

            var brush = CreateUncachedAcrylicBrush(theme, isHighlighted);
            lock (ObservedElementsLock)
                cache[cacheKey] = brush;
            return brush;
        }

        private static AcrylicBrush CreatePageAcrylicBrush(ElementTheme theme, Color baseColor)
        {
            var dispatcher = Window.Current?.Dispatcher;
            if (dispatcher == null)
                return CreateUncachedPageAcrylicBrush(baseColor);

            string cacheKey = "page:" + (theme == ElementTheme.Dark ? "dark" : "light") + ":" +
                ServerConfig.GetWindows11MicaOpacityMode() + ":" + baseColor.ToString();
            var cache = AcrylicBrushCaches.GetValue(dispatcher, key => new Dictionary<string, AcrylicBrush>());
            AcrylicBrush cachedBrush;
            lock (ObservedElementsLock)
            {
                if (cache.TryGetValue(cacheKey, out cachedBrush))
                    return cachedBrush;
            }

            var brush = CreateUncachedPageAcrylicBrush(baseColor);
            lock (ObservedElementsLock)
                cache[cacheKey] = brush;
            return brush;
        }

        private static AcrylicBrush CreateUncachedAcrylicBrush(ElementTheme theme, bool isHighlighted)
        {
            bool isDarkTheme = theme == ElementTheme.Dark;
            Color baseColor = isDarkTheme
                ? Color.FromArgb(255, isHighlighted ? (byte)52 : (byte)40, isHighlighted ? (byte)52 : (byte)40, isHighlighted ? (byte)58 : (byte)44)
                : Color.FromArgb(255, isHighlighted ? (byte)232 : (byte)244, isHighlighted ? (byte)239 : (byte)244, isHighlighted ? (byte)250 : (byte)244);

            var brush = new AcrylicBrush
            {
                BackgroundSource = AcrylicBackgroundSource.HostBackdrop,
                FallbackColor = baseColor,
                TintColor = baseColor,
                TintOpacity = GetMicaTintOpacity(true, isHighlighted)
            };
            return brush;
        }

        private static AcrylicBrush CreateUncachedPageAcrylicBrush(Color baseColor)
        {
            return new AcrylicBrush
            {
                BackgroundSource = AcrylicBackgroundSource.HostBackdrop,
                FallbackColor = baseColor,
                TintColor = baseColor,
                TintOpacity = GetMicaTintOpacity(false, false)
            };
        }

        private static Brush CreateSurfaceForegroundBrush(ElementTheme theme)
        {
            return new SolidColorBrush(theme == ElementTheme.Dark
                ? Color.FromArgb(255, 242, 242, 242)
                : Color.FromArgb(255, 30, 30, 30));
        }

        private static Brush CreateMicaBorderBrush(ElementTheme theme)
        {
            return new SolidColorBrush(theme == ElementTheme.Dark
                ? Color.FromArgb(120, 255, 255, 255)
                : Color.FromArgb(112, 0, 0, 0));
        }

        private static double GetMicaTintOpacity(bool isSurface, bool isHighlighted)
        {
            switch (ServerConfig.GetWindows11MicaOpacityMode())
            {
                case "low":
                    return isSurface ? (isHighlighted ? 0.52 : 0.58) : 0.54;
                case "high":
                    return isSurface ? (isHighlighted ? 0.80 : 0.85) : 0.82;
                default:
                    return isSurface ? (isHighlighted ? 0.65 : 0.72) : 0.68;
            }
        }

        private static bool IsTransparent(Brush brush)
        {
            var solidBrush = brush as SolidColorBrush;
            return solidBrush != null && solidBrush.Color.A == 0;
        }

        private static bool IsAccentSurface(Brush brush)
        {
            var solidBrush = brush as SolidColorBrush;
            if (solidBrush == null || solidBrush.Color.A == 0)
                return false;

            byte maximum = Math.Max(solidBrush.Color.R, Math.Max(solidBrush.Color.G, solidBrush.Color.B));
            byte minimum = Math.Min(solidBrush.Color.R, Math.Min(solidBrush.Color.G, solidBrush.Color.B));
            return maximum - minimum >= 24;
        }

        private static bool IsEmpty(Thickness thickness)
        {
            return thickness.Left <= 0 && thickness.Top <= 0 && thickness.Right <= 0 && thickness.Bottom <= 0;
        }

        private static Border FindTemplateSurfaceBorder(Control control)
        {
            var elements = new Queue<DependencyObject>();
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(control); index++)
                elements.Enqueue(VisualTreeHelper.GetChild(control, index));

            while (elements.Count > 0)
            {
                DependencyObject element = elements.Dequeue();
                var border = element as Border;
                if (border != null)
                    return border;

                int childCount = VisualTreeHelper.GetChildrenCount(element);
                for (int index = 0; index < childCount; index++)
                    elements.Enqueue(VisualTreeHelper.GetChild(element, index));
            }

            return null;
        }

        private static bool IsRoundAvatarSurface(Border border)
        {
            return border != null && border.Tag is string tag &&
                string.Equals(tag, RoundAvatarSurfaceTag, StringComparison.Ordinal);
        }

        private static void PreserveAvatarCircle(Border avatar)
        {
            double width = avatar.Width;
            double height = avatar.Height;
            double diameter = width > 0 && height > 0 ? Math.Min(width, height) : 32;
            avatar.CornerRadius = new CornerRadius(diameter / 2);
        }

        private static bool IsSettingsPage(Page page)
        {
            return page != null && page.GetType().Name.StartsWith("Settings", StringComparison.Ordinal);
        }

        private static void ApplySettingsFontIcon(FontIcon icon)
        {
            string taggedCategory = icon.Tag as string;
            if (!IsSettingsCategory(taggedCategory))
                return;

            var originalAppearance = OriginalSettingsIconAppearances.GetValue(icon, key => new FontIconAppearance
            {
                FontFamily = key.FontFamily,
                Glyph = key.Glyph,
                Foreground = key.Foreground
            });

            if (!IsEnabled)
            {
                icon.FontFamily = originalAppearance.FontFamily;
                icon.Glyph = originalAppearance.Glyph;
                icon.Foreground = originalAppearance.Foreground;
                return;
            }

            icon.FontFamily = new FontFamily("Segoe Fluent Icons");
            icon.Glyph = GetSettingsIconGlyph(taggedCategory, icon.Glyph);
            icon.Foreground = GetSettingsIconBrush(taggedCategory, icon.ActualTheme);
        }

        private static void RefreshVisibleTree(DependencyObject root)
        {
            var elements = new Stack<DependencyObject>();
            elements.Push(root);
            while (elements.Count > 0)
            {
                DependencyObject element = elements.Pop();
                var page = element as Page;
                if (page != null)
                {
                    ObservePage(page);
                    ApplyWindows11Background(page);
                    StyleSettingsPage(page);
                }

                var bubble = element as Border;
                if (bubble != null)
                {
                    object marker;
                    if (ObservedReplyBubbles.TryGetValue(bubble, out marker))
                        ApplyAssistantReplySurface(bubble, false);
                    else if (ObservedUserBubbles.TryGetValue(bubble, out marker))
                        ApplyUserMessageCorner(bubble);
                }

                ApplyRoundedCorner(element);
                var button = element as Button;
                if (button?.Flyout is MenuFlyout menu)
                    StyleMenuFlyout(menu);

                var frame = element as Frame;
                if (frame != null)
                    ObserveFrame(frame);

                int childCount = VisualTreeHelper.GetChildrenCount(element);
                for (int index = 0; index < childCount; index++)
                    elements.Push(VisualTreeHelper.GetChild(element, index));
            }

            ApplyOpenMenuCorners();
        }

        private static void EnsureWindowBackdrop()
        {
            if (!IsMicaEnabled) return;
            var window = Window.Current;
            if (window?.Content == null) return;
            var state = WindowBackdropStates.GetValue(window, key => new WindowBackdropState());
            if (state.Subscribed) return;
            // Native AcrylicBrush already owns the backdrop and OS accessibility fallback.
            // Do not insert tint sprites above the XAML root: they also cover text/menus.
            state.Subscribed = true;
            window.Activated += Window_Activated;
        }

        private static void RemoveWindowBackdrop(Window window)
        {
            if (window == null) return;
            WindowBackdropState state;
            if (!WindowBackdropStates.TryGetValue(window, out state) || !state.Subscribed) return;
            window.Activated -= Window_Activated;
            state.Subscribed = false;
        }

        private static void Window_Activated(object sender, WindowActivatedEventArgs e)
        {
            if (!IsMicaEnabled || e.WindowActivationState == CoreWindowActivationState.Deactivated) return;
            var window = sender as Window;
            if (window?.Content != null) RefreshVisibleTree(window.Content);
        }

        private static bool TryObserve<T>(ConditionalWeakTable<T, object> table, T value)
            where T : class
        {
            lock (ObservedElementsLock)
            {
                object marker;
                if (table.TryGetValue(value, out marker))
                    return false;

                table.Add(value, new object());
                return true;
            }
        }

        private static string GetSettingsIconGlyph(string category, string fallback)
        {
            switch (category)
            {
                case "general": return "\uE713";
                case "account": return "\uE77B";
                case "personalization": return "\uE771";
                case "memory": return "\uE8F1";
                case "notifications": return "\uE7F4";
                case "storage": return "\uE74E";
                case "server": return "\uE90F";
                case "about": return "\uE946";
                default: return fallback;
            }
        }

        private static Brush GetSettingsIconBrush(string category, ElementTheme theme)
        {
            bool isDarkTheme = theme == ElementTheme.Dark;
            switch (category)
            {
                case "general": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 105, 205, 240) : Color.FromArgb(255, 0, 106, 156));
                case "account": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 100, 220, 190) : Color.FromArgb(255, 0, 110, 85));
                case "personalization": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 245, 177, 94) : Color.FromArgb(255, 145, 75, 0));
                case "memory": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 194, 164, 255) : Color.FromArgb(255, 94, 58, 160));
                case "notifications": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 128, 180, 255) : Color.FromArgb(255, 0, 91, 185));
                case "storage": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 116, 207, 235) : Color.FromArgb(255, 0, 103, 134));
                case "server": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 125, 202, 222) : Color.FromArgb(255, 0, 101, 127));
                case "about": return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 136, 186, 255) : Color.FromArgb(255, 0, 90, 175));
                default: return new SolidColorBrush(isDarkTheme ? Color.FromArgb(255, 210, 220, 235) : Color.FromArgb(255, 38, 57, 75));
            }
        }

        private static bool IsSettingsCategory(string tag)
        {
            return tag == "general" || tag == "account" || tag == "personalization" ||
                tag == "memory" || tag == "notifications" || tag == "storage" || tag == "server" || tag == "about";
        }

        private sealed class FontIconAppearance
        {
            public FontFamily FontFamily { get; set; }
            public string Glyph { get; set; }
            public Brush Foreground { get; set; }
        }

        private sealed class PageAppearance
        {
            public Brush Background { get; set; }
        }

        private sealed class ControlAppearance
        {
            public Brush Background { get; set; }
            public Brush Foreground { get; set; }
            public Brush BorderBrush { get; set; }
            public Thickness BorderThickness { get; set; }
            public CornerRadius CornerRadius { get; set; }
        }

        private sealed class TemplateAppearance
        {
            public Brush BorderBrush { get; set; }
            public Thickness BorderThickness { get; set; }
            public CornerRadius CornerRadius { get; set; }
        }

        private sealed class ReplyAppearance
        {
            public Brush Background { get; set; }
            public CornerRadius CornerRadius { get; set; }
        }

        private sealed class WindowBackdropState
        {
            public bool Subscribed;
        }

        private static bool IsDesktopDevice()
        {
            return DeviceCompatibilityService.UseDesktopWinUi;
        }

        private static int GetWindowsBuildNumber()
        {
            return DeviceCompatibilityService.WindowsBuildNumber;
        }
    }
}
