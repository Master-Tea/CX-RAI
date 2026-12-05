using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using Windows.ApplicationModel.Core;
using Windows.System.Profile;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Controls;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class Windows11VisualStyleService
    {
        private const int Windows11Build = 22000;
        private static readonly object ObservedElementsLock = new object();
        private static readonly ConditionalWeakTable<Frame, object> ObservedFrames = new ConditionalWeakTable<Frame, object>();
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
        private static readonly ConditionalWeakTable<Windows.UI.Core.CoreDispatcher, Dictionary<string, Brush>> MaterialBrushCaches =
            new ConditionalWeakTable<Windows.UI.Core.CoreDispatcher, Dictionary<string, Brush>>();
        private static readonly ConditionalWeakTable<Window, WindowBackdropState> WindowBackdropStates =
            new ConditionalWeakTable<Window, WindowBackdropState>();
        private static readonly ConditionalWeakTable<Control, TemplateCornerState> TemplateCornerStates = new ConditionalWeakTable<Control, TemplateCornerState>();
        private const string RoundAvatarSurfaceTag = "UserAvatarSurface";

        [ThreadStatic]
        private static RefreshSettings ActiveRefreshSettings;

        public static bool IsSupported => ActiveRefreshSettings != null ? ActiveRefreshSettings.Supported : UiStyleService.IsCurrent && IsDesktopDevice() &&
            GetWindowsBuildNumber() >= Windows11Build &&
            ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.Control", "CornerRadius") &&
            ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.AcrylicBrush");

        public static bool IsEnabled => ActiveRefreshSettings != null ? ActiveRefreshSettings.Enabled : IsSupported;

        private static bool IsMicaEnabled => ActiveRefreshSettings != null ? ActiveRefreshSettings.Mica :
            IsSupported && (ServerConfig.HasExplicitMaterialKind() || ServerConfig.GetWindows11MicaEffectEnabled()) &&
            MaterialEffectService.IsEnabled && !IsHighContrastActive();

        public static bool OwnsWindowBackground => IsMicaEnabled && !BackgroundPersonalizationService.IsCustomActive();

        public static void InitializeWindow(Frame rootFrame)
        {
            MaterialEffectService.InitializeWindow();
            PointerLightService.InitializeWindow(rootFrame);
            if (rootFrame == null)
                return;

            var window = Window.Current;
            if (window == null || WindowBackdropStates.GetValue(window, key => new WindowBackdropState()).Closed) return;
            ObserveFrame(rootFrame);
            EnsureWindowBackdrop();
        }

        public static void Refresh()
        {
            ScheduleWindowRefresh(Window.Current);
        }

        /// <summary>刷新一个刚重新显示或刚完成模板加载的局部视觉树。</summary>
        public static void RefreshAllWindows()
        {
            foreach (CoreApplicationView view in CoreApplication.Views)
            {
                var dispatcher = view.Dispatcher;
                if (dispatcher.HasThreadAccess) Refresh();
                else _ = DispatchWindowRefreshRequestAsync(dispatcher);
            }
        }

        public static void RefreshElement(DependencyObject root)
        {
            if (root == null)
                return;

            // 低版本没有材质服务：头栏透明由个性化背景服务维护（例如聊天空态遮罩）。
            if (!IsSupported)
            {
                BackgroundPersonalizationService.RefreshHeaderSurfaces(root);
                if (UiStyleService.IsMdl2 && MaterialEffectService.ShouldOverrideNativeSurface) ApplyOpenMenuCorners();
                return;
            }

            try
            {
                EnsureWindowBackdrop();
                if (root is Page page)
                {
                    ObservePage(page);
                    Refresh();
                    return;
                }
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
            if (bubble == null)
                return;
            if (UiStyleService.IsMdl2)
            {
                bubble.CornerRadius = new CornerRadius(0);
                return;
            }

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
            if (UiStyleService.IsMdl2) return;
            if (control != null) ApplyThinOutline(control);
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
            if (UiStyleService.IsMdl2) return;
            if (control != null) ApplyThinOutline(control);
            if (!IsSupported || control == null)
                return;

            ApplyMicaSurface(control);
            ObserveTemplateCornerControl(control);
            ApplyRoundedCorner(control);
        }

        public static void StyleMarkdownCard(Border card)
        {
            if (UiStyleService.IsMdl2 || card == null) return;
            card.CornerRadius = new CornerRadius(IsEnabled ? 10 : 0);
            if (IsSupported && card.Child is Grid panel && panel.Children.Count > 0 && panel.Children[0] is Grid header)
                header.CornerRadius = IsEnabled ? new CornerRadius(9, 9, 0, 0) : new CornerRadius(0);
        }

        /// <summary>
        /// 给自定义 Flyout 的外层 Presenter 应用 Mica，并收紧外层托盘留白；
        /// 菜单内部按钮的尺寸由调用方继续控制。
        /// </summary>
        public static void StyleFlyoutPresenter(Control presenter)
        {
            if (presenter == null) return;
            if (UiStyleService.IsMdl2)
            {
                ApplyNativePresenterMaterial(presenter);
                return;
            }

            presenter.BorderThickness = new Thickness(0);
            if (presenter.Tag as string == "CompactMenuPresenter" ||
                (presenter is ContentControl content && content.Content is FrameworkElement surface && surface.Tag as string == "CompactMenuSurface"))
            {
                StyleCompactMenuPresenter(presenter);
                return;
            }

            if (!IsSupported)
            {
                presenter.Background = MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(presenter));
                RefreshBorderlessTree(presenter);
                return;
            }

            ApplyMicaSurface(presenter);
            presenter.Background = MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(presenter));
            presenter.BorderThickness = new Thickness(0);
            ApplyMenuCorner(presenter);
            presenter.Padding = new Thickness(4);
        }

        public static void StyleCompactMenuPresenter(Control presenter)
        {
            if (presenter == null) return;
            if (UiStyleService.IsMdl2)
            {
                ApplyNativePresenterMaterial(presenter);
                return;
            }
            // Content owns the only background and outline, just like the inline skill picker.
            presenter.Tag = "CompactMenuPresenter";
            if (IsSupported) ApplyMenuCorner(presenter);
            presenter.Background = GetTransparentBrush();
            presenter.BorderThickness = new Thickness(0);
            presenter.Padding = new Thickness(0);
            if (IsSupported) ObserveTemplateCornerControl(presenter);
            if (presenter is ContentControl content && content.Content is DependencyObject surface)
            {
                if (IsSupported) RefreshVisibleTree(surface, false);
                else RefreshBorderlessTree(surface);
            }
        }

        private static void ApplyNativePresenterMaterial(Control presenter)
        {
            if (MaterialEffectService.ShouldOverrideNativeSurface)
                presenter.Background = MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(presenter));
        }

        public static void StyleMenuFlyout(MenuFlyout menu)
        {
            if (menu == null) return;

            bool shouldSubscribe = TryObserve(ObservedMenus, menu);
            if (shouldSubscribe)
                menu.Opened += MenuFlyout_Opened;

            if (UiStyleService.IsMdl2) return;
            StyleMenuItems(menu.Items);
        }

        private static void ObserveFrame(Frame frame)
        {
            bool shouldSubscribe = TryObserve(ObservedFrames, frame);

            if (shouldSubscribe)
                frame.Navigated += Frame_Navigated;

            if (shouldSubscribe && frame.Content is Page page)
                ObservePage(page);
        }

        private static void Frame_Navigated(object sender, NavigationEventArgs e)
        {
            if (e.Content is Page page) ObservePage(page);
            // Both personalization and nested Frames may request this in one UI turn.
            // Queue one pass, rather than one full walk for each navigation callback.
            Refresh();
        }

        private static void ObservePage(Page page)
        {
            bool shouldSubscribe = TryObserve(ObservedPages, page);
            // Apply before the incoming navigation frame is painted, including cached pages.
            // Waiting for Loaded/low-priority refresh exposes one opaque frame during transitions.
            ApplyWindows11Background(page);
            if (page.GetType().Name.StartsWith("Settings", StringComparison.Ordinal)) PrepareNavigationHeaders(page);
            if (!shouldSubscribe)
                return;
            page.Loaded += Page_Loaded;
            if (ApiInformation.IsEventPresent("Windows.UI.Xaml.FrameworkElement", "ActualThemeChanged"))
                page.ActualThemeChanged += Page_ActualThemeChanged;
        }

        private static void Page_Loaded(object sender, RoutedEventArgs e)
        {
            var page = sender as Page;
            if (page == null) return;
            EnsureWindowBackdrop();
            ApplyWindows11Background(page);
            Refresh();
        }

        private static void Page_ActualThemeChanged(FrameworkElement sender, object args)
        {
            if (sender is Page page) ApplyWindows11Background(page);
            Refresh();
        }

        private static void ApplyWindows11Background(Page page)
        {
            if (UiStyleService.IsMdl2) return;
            if (BackgroundPersonalizationService.TryGetBrush(out Brush customBackground))
            {
                SetBackgroundIfChanged(page, BackgroundPersonalizationService.IsRootPage(page)
                    ? customBackground : GetTransparentBrush());
                return;
            }
            // A single long-lived host material lives on the window's root Frame.
            // Nested cached pages must not each own an independent HostBackdrop brush.
            SetBackgroundIfChanged(page, IsMicaEnabled ? GetTransparentBrush() : GetThemePageBrush(ThemeCompatibilityService.GetElementTheme(page)));
        }

        // Semantic header colors (temporary chats) are saved before applying native material.
        // Never replace a live AcrylicBrush with an opaque brush on every title/session change.
        public static void SetPageHeaderBackground(FrameworkElement element, Brush background)
        {
            if (element == null) return;
            if (UiStyleService.IsMdl2) return;
            if (!IsSupported)
            {
                // 低版本没有材质服务，但自定义图片背景与“显示区域”开关仍需生效，
                // 否则每次设置标题色都会把图片背景盖成纯色。
                if (BackgroundPersonalizationService.IsCustomActive() &&
                    BackgroundPersonalizationService.ShouldShowBackgroundInHeader(element))
                {
                    SetHeaderBackground(element, GetTransparentBrush());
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

        private static void PrepareNavigationHeaders(DependencyObject root)
        {
            // Settings XAML starts transparent; prepare any existing cached children immediately.
            if (root is FrameworkElement element && IsPageHeaderSurface(element))
                ApplyPageHeaderBackground(element);
            int childCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < childCount; index++)
                PrepareNavigationHeaders(VisualTreeHelper.GetChild(root, index));
        }

        /// <summary>固定头栏背景：与页面背景保持同一种亚克力/主题笔刷，不随内容滚动时不会出现色块断层。</summary>
        private static void ApplyPageHeaderBackground(FrameworkElement element)
        {
            var appearance = OriginalHeaderAppearances.GetValue(element, key => new PageAppearance { Background = GetHeaderBackground(key) });
            bool custom = BackgroundPersonalizationService.IsCustomActive();
            if (custom && BackgroundPersonalizationService.ShouldShowBackgroundInHeader(element))
            {
                SetHeaderBackground(element, GetTransparentBrush());
                return;
            }
            var semantic = appearance.Background as SolidColorBrush;
            if (!IsMicaEnabled)
            {
                // Do not resurrect a captured image, material, transparent or stale-theme brush.
                SetHeaderBackground(element, !IsHighContrastActive() && semantic != null && IsAccentSurface(semantic)
                    ? semantic : GetThemePageBrush(element.ActualTheme));
                return;
            }
            Color color = semantic != null && IsAccentSurface(semantic)
                ? semantic.Color : GetPageColor(element.ActualTheme);
            if (custom)
            {
                // Explicit image opt-out regions are separate material islands by design.
                // A settings header moves with the navigation animation; a separate backdrop
                // samples uninitialized/black pixels while the page is being composited.
                SetHeaderBackground(element, IsSettingsHeader(element)
                    ? GetSolidBrush("settings-header:" + color.ToString(), color)
                    : CreatePageAcrylicBrush(element.ActualTheme, color));
            }
            else
            {
                SetHeaderBackground(element, semantic != null && IsAccentSurface(semantic)
                    ? GetSolidBrush("semantic:" + color.ToString(), Color.FromArgb(96, color.R, color.G, color.B))
                    : GetTransparentBrush());
            }
        }

        private static bool IsSettingsHeader(FrameworkElement element)
        {
            for (DependencyObject parent = element; parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is Page page) return page.GetType().Name.StartsWith("Settings", StringComparison.Ordinal);
            return false;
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
                if (!ReferenceEquals(border.Background, brush)) border.Background = brush;
                return;
            }
            var panel = element as Panel;
            if (panel != null && !ReferenceEquals(panel.Background, brush)) panel.Background = brush;
        }

        private static void ApplyRoundedCorner(DependencyObject element)
        {
            if (element is Border markdown && (markdown.Tag as string == "MarkdownFormulaSurface" || markdown.Tag as string == "MarkdownCodeSurface"))
            {
                StyleMarkdownCard(markdown);
                return;
            }
            if (element is FrameworkElement transparent && transparent.Tag as string == "TransparentComposerSurface")
            {
                SetHeaderBackground(transparent, GetTransparentBrush());
                if (element is Control transparentControl) transparentControl.BorderThickness = new Thickness(0);
                if (element is Border transparentBorder) transparentBorder.BorderThickness = new Thickness(0);
                return;
            }
            if (element is Border overlay && overlay.Tag as string == "SidebarOverlaySurface")
            {
                ApplySidebarOverlayBackground(overlay);
                return;
            }
            if (element is FrameworkElement sidebar && BackgroundPersonalizationService.IsSidebarSurface(sidebar))
            {
                BackgroundPersonalizationService.ApplySidebarSurface(sidebar);
                return;
            }
            var avatar = element as Border;
            if (avatar != null && IsRoundAvatarSurface(avatar))
            {
                PreserveAvatarCircle(avatar);
                return;
            }

            // Fixed header surfaces reveal the shared window material, instead of
            // each keeping a separately connected HostBackdrop brush.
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
                ApplyMicaSurface(button);
                ApplyThinOutline(button);
                ObserveTemplateCornerControl(button);
                return;
            }

            var control = element as Control;
            if (control is TextBox || control is PasswordBox || control is ComboBox || control is ListViewItem ||
                control is CheckBox ||
                control is AutoSuggestBox || control is ToggleSwitch || control is MenuFlyoutItem ||
                control is MenuFlyoutSubItem)
            {
                ApplyControlCorner(control, VisualCorner(control));
                if (!(control is ToggleSwitch || control is MenuFlyoutItem || control is MenuFlyoutSubItem))
                    ApplyMicaSurface(control);
                ApplyThinOutline(control);
                ObserveTemplateCornerControl(control);
            }
        }

        private static void ApplySidebarOverlayBackground(Border surface)
        {
            if (surface.Visibility != Visibility.Visible) return;
            if (IsHighContrastActive())
            {
                SetHeaderBackground(surface, GetThemePageBrush(surface.ActualTheme));
                if (surface.Child is Border image) SetHeaderBackground(image, GetTransparentBrush());
                return;
            }

            if (BackgroundPersonalizationService.IsCustomActive() &&
                BackgroundPersonalizationService.ShouldShowBackgroundInSidebar())
            {
                BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface);
                return;
            }

            BackgroundPersonalizationService.ApplySidebarOverlayBackground(surface);
        }

        private static void ObserveTemplateCornerControl(Control control)
        {
            bool shouldSubscribe = TryObserve(ObservedTemplateCornerControls, control);

            if (shouldSubscribe)
            {
                control.Loaded += TemplateCornerControl_Loaded;
                control.RegisterPropertyChangedCallback(Control.BorderThicknessProperty, (sender, property) =>
                {
                    if (UseThinOutline(control)) ApplyThinOutline(control);
                });
            }

            ApplyTemplateCorner(control);
        }

        private static void TemplateCornerControl_Loaded(object sender, RoutedEventArgs e)
        {
            var control = sender as Control;
            if (control == null) return;
            TemplateCornerState previous;
            if (TemplateCornerStates.TryGetValue(control, out previous) && previous.Root != null && previous.HasOutlineCallback)
                previous.Root.UnregisterPropertyChangedCallback(Border.BorderThicknessProperty, previous.OutlineToken);
            TemplateCornerStates.Remove(control);
            ApplyTemplateCorner(control);
        }

        private static void ApplyTemplateCorner(Control control)
        {
            if (control == null || control.Visibility != Visibility.Visible)
                return;

            var templateState = TemplateCornerStates.GetValue(control, key => new TemplateCornerState());
            if (templateState.Root == null || !ReferenceEquals(templateState.Template, control.Template))
            {
                if (templateState.Root != null && templateState.HasOutlineCallback)
                    templateState.Root.UnregisterPropertyChangedCallback(Border.BorderThicknessProperty, templateState.OutlineToken);
                // Observe only template parts already realized by native XAML. Forcing
                // ApplyTemplate here can re-enter layout while a cached Frame navigates.
                // Loaded retries discovery without requiring the newer IsLoaded API.
                templateState.Root = FindTemplateSurfaceBorder(control);
                templateState.Template = control.Template;
                templateState.HasOutlineCallback = false;
                if (templateState.Root != null)
                {
                    Border observed = templateState.Root;
                    templateState.OutlineToken = observed.RegisterPropertyChangedCallback(Border.BorderThicknessProperty, (sender, property) =>
                    {
                        // Keep state backgrounds and native focus visuals, not rectangular outlines.
                        if (UseThinOutline(control) && !SameThickness(observed.BorderThickness, control.BorderThickness))
                            observed.BorderThickness = control.BorderThickness;
                        else if (control.Tag as string == "CompactMenuPresenter" && !IsEmpty(observed.BorderThickness))
                            observed.BorderThickness = new Thickness(0);
                    });
                    templateState.HasOutlineCallback = true;
                }
            }
            Border templateRoot = templateState.Root;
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

            if (control.Tag as string == "CompactMenuPresenter")
            {
                templateRoot.Background = GetTransparentBrush();
                templateRoot.BorderThickness = new Thickness(0);
                templateRoot.CornerRadius = new CornerRadius(8);
                return;
            }

            if (IsEnabled)
                templateRoot.CornerRadius = VisualCorner(control);
            else
            {
                templateRoot.CornerRadius = appearance.CornerRadius;
            }

            if (UseThinOutline(control))
            {
                templateRoot.BorderBrush = control.BorderBrush;
                templateRoot.BorderThickness = control.BorderThickness;
                return;
            }

            templateRoot.BorderBrush = appearance.BorderBrush;
            templateRoot.BorderThickness = appearance.BorderThickness;
        }

        private static CornerRadius VisualCorner(Control control) =>
            new CornerRadius(control is ChatInputTextBox ? 0 : control is AutoSuggestBox ? 10 : control is CheckBox ? 4 : 8);

        private static void ApplyMicaSurface(Control control)
        {
            if (control is Button && control.Name?.StartsWith("AccentSwatch", StringComparison.Ordinal) == true) return;
            // Active/hover backgrounds are owned by the conversation, not the theme.
            if (control is ListViewItem)
                return;
            if (control.Tag as string == "CompactMenuPresenter")
            {
                StyleCompactMenuPresenter(control);
                return;
            }
            var appearance = OriginalControlAppearances.GetValue(control, key => new ControlAppearance
            {
                Background = key.Background,
                Foreground = key.Foreground,
                BorderBrush = key.BorderBrush,
                HadLocalBackground = key.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue,
                HadLocalForeground = key.ReadLocalValue(Control.ForegroundProperty) != DependencyProperty.UnsetValue,
                HadLocalBorderBrush = key.ReadLocalValue(Control.BorderBrushProperty) != DependencyProperty.UnsetValue,
                BorderThickness = key.BorderThickness
            });
            if (!IsMicaEnabled)
            {
                if (appearance.MaterialApplied)
                {
                    RestoreControlBrush(control, Control.BackgroundProperty, appearance.HadLocalBackground, appearance.Background);
                    RestoreControlBrush(control, Control.ForegroundProperty, appearance.HadLocalForeground, appearance.Foreground);
                    RestoreControlBrush(control, Control.BorderBrushProperty, appearance.HadLocalBorderBrush, appearance.BorderBrush);
                    control.BorderThickness = appearance.BorderThickness;
                    appearance.MaterialApplied = false;
                }
                return;
            }

            bool isFlyoutPresenter = string.Equals(control.GetType().Name, "FlyoutPresenter", StringComparison.Ordinal) ||
                string.Equals(control.GetType().Name, "MenuFlyoutPresenter", StringComparison.Ordinal);
            if ((!isFlyoutPresenter && IsTransparent(control.Background)) ||
                (control is Button && IsAccentSurface(control.Background)))
                return;

            appearance.MaterialApplied = true;
            SetBackgroundIfChanged(control, isFlyoutPresenter
                ? CreatePageAcrylicBrush(control.ActualTheme, GetPageColor(control.ActualTheme))
                : CreateSurfaceBrush(control.ActualTheme, false));
            if (control is Button || control is TextBox || control is PasswordBox || control is AutoSuggestBox)
            {
                control.Foreground = CreateSurfaceForegroundBrush(control.ActualTheme);
            }
            if (control is Button)
            {
                control.BorderThickness = new Thickness(0);
            }
        }

        private static bool UseThinOutline(Control control)
        {
            return UiStyleService.IsCurrent && !IsHighContrastActive() && (control is Button || control is Windows.UI.Xaml.Controls.Primitives.ToggleButton || control is TextBox ||
                control is PasswordBox || control is ComboBox || control is AutoSuggestBox);
        }

        private static void ApplyThinOutline(Control control)
        {
            if (UiStyleService.IsMdl2) return;
            if (!(control is Button || control is Windows.UI.Xaml.Controls.Primitives.ToggleButton || control is TextBox || control is PasswordBox || control is ComboBox || control is AutoSuggestBox)) return;
            var appearance = OriginalControlAppearances.GetValue(control, key => new ControlAppearance
            {
                Background = key.Background, Foreground = key.Foreground, BorderBrush = key.BorderBrush,
                HadLocalBackground = key.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue,
                HadLocalForeground = key.ReadLocalValue(Control.ForegroundProperty) != DependencyProperty.UnsetValue,
                HadLocalBorderBrush = key.ReadLocalValue(Control.BorderBrushProperty) != DependencyProperty.UnsetValue,
                BorderThickness = key.BorderThickness
            });
            if (!UseThinOutline(control))
            {
                if (appearance.OutlineApplied)
                {
                    RestoreControlBrush(control, Control.BorderBrushProperty, appearance.HadLocalBorderBrush, appearance.BorderBrush);
                    control.BorderThickness = appearance.BorderThickness;
                    appearance.OutlineApplied = false;
                }
                return;
            }
            appearance.OutlineApplied = true;
            var thickness = new Thickness(0);
            if (!SameThickness(control.BorderThickness, thickness)) control.BorderThickness = thickness;
        }

        private static void RefreshBorderlessTree(DependencyObject root)
        {
            var pending = new Stack<DependencyObject>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                DependencyObject element = pending.Pop();
                if (element is FrameworkElement hidden && hidden.Visibility == Visibility.Collapsed)
                    continue;
                if (element is Control control)
                {
                    ApplyThinOutline(control);
                    if (UseThinOutline(control)) ObserveTemplateCornerControl(control);
                }
                if (element is Border bubble && ObservedUserBubbles.TryGetValue(bubble, out object marker))
                    bubble.Background = CreateUserMessageBrush(ThemeCompatibilityService.GetElementTheme(bubble));
                if (element is Button button && button.Flyout is MenuFlyout menu) StyleMenuFlyout(menu);
                int count = VisualTreeHelper.GetChildrenCount(element);
                for (int index = 0; index < count; index++) pending.Push(VisualTreeHelper.GetChild(element, index));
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

            Brush brush = CreateSurfaceBrush(bubble.ActualTheme, isHighlighted);
            if (!ReferenceEquals(bubble.Background, brush)) bubble.Background = brush;
        }

        private static void ApplyUserMessageCorner(Border bubble)
        {
            bubble.Background = CreateUserMessageBrush(ThemeCompatibilityService.GetElementTheme(bubble));
            if (!IsSupported) return;
            if (IsEnabled)
            {
                bubble.CornerRadius = new CornerRadius(10);
                return;
            }

            ReplyAppearance appearance;
            if (OriginalReplyAppearances.TryGetValue(bubble, out appearance))
                bubble.CornerRadius = appearance.CornerRadius;
        }

        public static Brush CreateUserMessageBrush(ElementTheme theme)
        {
            if (IsHighContrastActive())
                return BackgroundPersonalizationService.GetThemePageBrush();
            Color accent = AccentColorService.GetCurrentAccentColor();
            Color baseColor = GetPageColor(theme);
            const double amount = .34;
            Color tint = Color.FromArgb(255,
                (byte)Math.Round(baseColor.R + (accent.R - baseColor.R) * amount),
                (byte)Math.Round(baseColor.G + (accent.G - baseColor.G) * amount),
                (byte)Math.Round(baseColor.B + (accent.B - baseColor.B) * amount));
            return GetSolidBrush("user-message:" + theme + ":" + accent, tint);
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
                if (IsSupported && control != null)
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
            var window = Window.Current;
            if (window == null) return;
            var state = WindowBackdropStates.GetValue(window, key => new WindowBackdropState());
            if (state.Closed) return;
            if (state.PopupRefreshTimer == null)
            {
                state.PopupRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
                state.PopupRefreshTimer.Tick += (timerSender, timerArgs) =>
                {
                    (timerSender as DispatcherTimer)?.Stop();
                    if (!state.Closed && ReferenceEquals(Window.Current, window)) ApplyOpenMenuCorners();
                };
            }
            state.PopupRefreshTimer.Stop();
            state.PopupRefreshTimer.Start();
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
                HadLocalBackground = key.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue,
                HadLocalForeground = key.ReadLocalValue(Control.ForegroundProperty) != DependencyProperty.UnsetValue,
                HadLocalBorderBrush = key.ReadLocalValue(Control.BorderBrushProperty) != DependencyProperty.UnsetValue,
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

        private static Brush CreateSurfaceBrush(ElementTheme theme, bool isHighlighted)
        {
            string key = "surface:" + theme + ":" + isHighlighted;
            return GetCachedBrush(key, () => CreateUncachedSurfaceBrush(theme, isHighlighted));
        }

        private static Brush CreatePageAcrylicBrush(ElementTheme theme, Color baseColor)
        {
            return MaterialEffectService.CreateWindowBrush(theme, baseColor, GetMicaTintOpacity(false, false));
        }

        private static Brush CreateUncachedSurfaceBrush(ElementTheme theme, bool isHighlighted)
        {
            bool dark = theme == ElementTheme.Dark;
            // Tint layers above the shared window material; no extra compositor backdrops.
            byte alpha = isHighlighted ? (byte)32 : (byte)12;
            return new SolidColorBrush(dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0));
        }

        private static Brush CreateSurfaceForegroundBrush(ElementTheme theme)
        {
            return GetSolidBrush("foreground:" + theme, theme == ElementTheme.Dark
                ? Color.FromArgb(255, 242, 242, 242) : Color.FromArgb(255, 30, 30, 30));
        }

        private static double GetMicaTintOpacity(bool isSurface, bool isHighlighted)
        {
            switch (GetOpacityMode())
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

        private static bool SameThickness(Thickness left, Thickness right)
        {
            return left.Left == right.Left && left.Top == right.Top && left.Right == right.Right && left.Bottom == right.Bottom;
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

            if (icon.FontFamily?.Source != "Segoe Fluent Icons") icon.FontFamily = new FontFamily("Segoe Fluent Icons");
            icon.Glyph = GetSettingsIconGlyph(taggedCategory, icon.Glyph);
            Brush brush = GetSettingsIconBrush(taggedCategory, icon.ActualTheme);
            if (!ReferenceEquals(icon.Foreground, brush)) icon.Foreground = brush;
        }

        private static void RefreshVisibleTree(DependencyObject root, bool refreshMenus = true)
        {
            if (root == null) return;
            if (!IsSupported)
            {
                BackgroundPersonalizationService.RefreshHeaderSurfaces(root);
                return;
            }
            var previous = ActiveRefreshSettings;
            if (previous == null)
            {
                ActiveRefreshSettings = new RefreshSettings
                {
                    Supported = IsSupported,
                    Enabled = IsEnabled,
                    Mica = IsMicaEnabled,
                    HighContrast = IsHighContrastActive(),
                    OpacityMode = GetOpacityMode()
                };
            }
            try
            {
                var elements = new Stack<DependencyObject>();
                elements.Push(root);
                while (elements.Count > 0)
                {
                    DependencyObject element = elements.Pop();
                    if (element is FrameworkElement hidden && hidden.Visibility == Visibility.Collapsed)
                        continue;
                    if (element is Page page) ObservePage(page);
                    if (element is FontIcon icon && IsSettingsCategory(icon.Tag as string)) ApplySettingsFontIcon(icon);
                    var bubble = element as Border;
                    if (bubble != null)
                    {
                        object marker;
                        if (ObservedReplyBubbles.TryGetValue(bubble, out marker)) ApplyAssistantReplySurface(bubble, false);
                        else if (ObservedUserBubbles.TryGetValue(bubble, out marker)) ApplyUserMessageCorner(bubble);
                    }
                    ApplyRoundedCorner(element);
                    if (element is Button button && button.Flyout is MenuFlyout menu) StyleMenuFlyout(menu);
                    if (element is Frame frame) ObserveFrame(frame);
                    int childCount = VisualTreeHelper.GetChildrenCount(element);
                    for (int index = 0; index < childCount; index++) elements.Push(VisualTreeHelper.GetChild(element, index));
                }
                if (refreshMenus) ApplyOpenMenuCorners();
            }
            finally { ActiveRefreshSettings = previous; }
        }

        private static void EnsureWindowBackdrop()
        {
            var window = Window.Current;
            if (!(window?.Content is Frame frame)) return;
            var state = WindowBackdropStates.GetValue(window, key => new WindowBackdropState());
            if (state.Closed) return;
            if (!state.Subscribed)
            {
                state.Subscribed = true;
                window.Activated += Window_Activated;
                window.Closed += Window_Closed;
                if (state.Accessibility == null) state.Accessibility = new AccessibilitySettings();
                state.HighContrastHandler = (settings, args) =>
                {
                    if (!state.Closed) _ = DispatchWindowRefreshRequestAsync(window.Dispatcher, window);
                };
                state.Accessibility.HighContrastChanged += state.HighContrastHandler;
            }
            if (!ReferenceEquals(state.RootFrame, frame))
            {
                // Release the old host surface only while it still carries this service's brush.
                if (state.RootMaterialApplied && state.RootFrame != null &&
                    ReferenceEquals(state.RootFrame.Background, state.AppliedRootBackground))
                    state.RootFrame.Background = state.OriginalRootBackground;
                state.RootMaterialApplied = false;
                state.AppliedRootBackground = null;
                state.RootFrame = frame;
                state.OriginalRootBackground = frame.Background;
            }
            bool useMaterial = IsMicaEnabled && !BackgroundPersonalizationService.IsCustomActive();
            if (useMaterial)
            {
                Brush brush = CreatePageAcrylicBrush(frame.ActualTheme, GetPageColor(frame.ActualTheme));
                if (!ReferenceEquals(frame.Background, brush)) frame.Background = brush;
                state.AppliedRootBackground = brush;
                state.RootMaterialApplied = true;
            }
            else if (state.RootMaterialApplied)
            {
                if (ReferenceEquals(frame.Background, state.AppliedRootBackground))
                    frame.Background = state.OriginalRootBackground;
                state.RootMaterialApplied = false;
            }
        }

        private static void Window_Activated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState != CoreWindowActivationState.Deactivated)
                ScheduleWindowRefresh(sender as Window);
        }

        private static void Window_Closed(object sender, CoreWindowEventArgs e)
        {
            var window = sender as Window;
            if (window == null) return;
            WindowBackdropState state;
            if (WindowBackdropStates.TryGetValue(window, out state))
            {
                state.Closed = true;
                state.PopupRefreshTimer?.Stop();
                if (state.Accessibility != null && state.HighContrastHandler != null)
                    state.Accessibility.HighContrastChanged -= state.HighContrastHandler;
            }
            window.Activated -= Window_Activated;
            window.Closed -= Window_Closed;
            MaterialBrushCaches.Remove(window.Dispatcher);
            // Keep a weak-key tombstone so late settings/navigation work cannot revive this window.
            if (state != null)
            {
                state.RefreshScheduled = false;
                state.RootFrame = null;
                state.OriginalRootBackground = null;
                state.AppliedRootBackground = null;
                state.PopupRefreshTimer = null;
                state.HighContrastHandler = null;
                state.Accessibility = null;
            }
        }

        private static void ScheduleWindowRefresh(Window window)
        {
            if (window?.Content == null) return;
            var state = WindowBackdropStates.GetValue(window, key => new WindowBackdropState());
            if (state.Closed || state.RefreshScheduled) return;
            state.RefreshScheduled = true;
            _ = DispatchWindowRefreshAsync(window, state);
        }

        private static async Task DispatchWindowRefreshAsync(Window window, WindowBackdropState state)
        {
            try
            {
                bool accepted = await window.Dispatcher.TryRunAsync(CoreDispatcherPriority.Low, () =>
                {
                    state.RefreshScheduled = false;
                    if (state.Closed || !ReferenceEquals(Window.Current, window)) return;
                    try
                    {
                        EnsureWindowBackdrop();
                        RefreshVisibleTree(window.Content);
                    }
                    catch (Exception error)
                    {
                        // A disappearing template/window cannot crash navigation. Do not spin
                        // or force-repaint; the next real UI change can request a fresh pass.
                        System.Diagnostics.Debug.WriteLine("[Visual] Refresh skipped: " + error.GetType().Name);
                    }
                });
                // RunAsync can complete successfully without invoking the callback during shutdown.
                if (!accepted) state.RefreshScheduled = false;
            }
            catch (Exception error)
            {
                state.RefreshScheduled = false;
                System.Diagnostics.Debug.WriteLine("[Visual] Dispatcher unavailable: " + error.GetType().Name);
            }
        }

        private static async Task DispatchWindowRefreshRequestAsync(CoreDispatcher dispatcher, Window expectedWindow = null)
        {
            try
            {
                await dispatcher.TryRunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (expectedWindow == null || ReferenceEquals(Window.Current, expectedWindow)) Refresh();
                });
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[Visual] View dispatch unavailable: " + error.GetType().Name);
            }
        }

        private static string GetOpacityMode()
        {
            return ActiveRefreshSettings != null ? ActiveRefreshSettings.OpacityMode : ServerConfig.GetWindows11MicaOpacityMode();
        }

        private static bool IsHighContrastActive()
        {
            if (ActiveRefreshSettings != null) return ActiveRefreshSettings.HighContrast;
            var window = Window.Current;
            if (window == null) return false;
            var state = WindowBackdropStates.GetValue(window, key => new WindowBackdropState());
            if (state.Closed) return false;
            if (state.Accessibility == null) state.Accessibility = new AccessibilitySettings();
            return state.Accessibility.HighContrast;
        }

        private static Color GetPageColor(ElementTheme theme)
        {
            return theme == ElementTheme.Dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243);
        }

        private static Brush GetThemePageBrush(ElementTheme theme)
        {
            // The OS owns high-contrast palette/fallback; do not substitute a hardcoded tint.
            if (IsHighContrastActive())
            {
                Brush systemBrush = BackgroundPersonalizationService.GetThemePageBrush();
                if (systemBrush != null) return systemBrush;
            }
            // Resolve by the current view, not the application-wide theme or a captured brush.
            return GetSolidBrush("page-theme:" + theme, GetPageColor(theme));
        }

        private static Brush GetTransparentBrush()
        {
            return GetSolidBrush("transparent", Colors.Transparent);
        }

        private static Brush GetSolidBrush(string key, Color color)
        {
            return GetCachedBrush("solid:" + key, () => new SolidColorBrush(color));
        }

        private static Brush GetCachedBrush(string key, Func<Brush> factory)
        {
            var dispatcher = Window.Current?.Dispatcher;
            if (dispatcher == null) return factory();
            var cache = MaterialBrushCaches.GetValue(dispatcher, ignored => new Dictionary<string, Brush>());
            Brush brush;
            if (!cache.TryGetValue(key, out brush)) { brush = factory(); cache[key] = brush; }
            return brush;
        }

        private static void RestoreControlBrush(Control control, DependencyProperty property, bool hadLocal, Brush brush)
        {
            // Styles own theme resources unless the caller explicitly supplied a local value.
            if (hadLocal) control.SetValue(property, brush);
            else control.ClearValue(property);
        }

        private static void SetBackgroundIfChanged(Control control, Brush brush)
        {
            if (!ReferenceEquals(control.Background, brush)) control.Background = brush;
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
            return GetCachedBrush("settings-icon:" + category + ":" + theme, () => CreateSettingsIconBrush(category, theme));
        }

        private static Brush CreateSettingsIconBrush(string category, ElementTheme theme)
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
            public bool MaterialApplied;
            public bool OutlineApplied;
            public bool HadLocalBackground;
            public bool HadLocalForeground;
            public bool HadLocalBorderBrush;
            public Brush Background { get; set; }
            public Brush Foreground { get; set; }
            public Brush BorderBrush { get; set; }
            public Thickness BorderThickness { get; set; }
            public CornerRadius CornerRadius { get; set; }
        }

        private sealed class TemplateCornerState
        {
            public Border Root;
            public ControlTemplate Template;
            public long OutlineToken;
            public bool HasOutlineCallback;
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

        private sealed class RefreshSettings
        {
            public bool Supported;
            public bool Enabled;
            public bool Mica;
            public bool HighContrast;
            public string OpacityMode;
        }

        private sealed class WindowBackdropState
        {
            public DispatcherTimer PopupRefreshTimer;
            public AccessibilitySettings Accessibility;
            public TypedEventHandler<AccessibilitySettings, object> HighContrastHandler;
            public bool Subscribed;
            public bool Closed;
            public bool RefreshScheduled;
            public Frame RootFrame;
            public Brush OriginalRootBackground;
            public Brush AppliedRootBackground;
            public bool RootMaterialApplied;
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
