using System;
using System.Collections.Generic;
using System.Globalization;
using Windows.Foundation.Metadata;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class SettingsPersonalizationPage : Page
    {
        private bool _isNavigatedAway;
        private bool _isLoadingBackground = true;
        private bool _isLoadingThemeMode = true;
        private bool _isLoadingUiStyle = true;
        private bool _isLoadingDesktopVisualEffects = true;
        private bool _isLoadingPointerLight = true;
        private bool _isAccentControlsReady;
        private DispatcherTimer _visualSettingsDebounceTimer;
        private bool _hasPendingAcrylicTransparency;
        private double _pendingAcrylicTransparency;
        private bool _hasPendingBackgroundBlurRadius;
        private int _pendingBackgroundBlurRadius;
        private bool _hasPendingMaterialAppearance;
        private bool _materialSidebar, _pendingMaterialSidebar;
        private string _pendingMaterialKind;
        private double _pendingMaterialBlur, _pendingMaterialTransparency, _pendingMaterialDimming;
        private readonly List<(Button Button, string Hex)> _accentSwatches = new List<(Button, string)>();

        public SettingsPersonalizationPage()
        {
            InitializeComponent();
            Mdl2Presentation.ApplyTextStyle(BrightnessHeading, "BodyTextBlockStyle");
            Mdl2Presentation.ApplyTextStyle(BackgroundBlurHeading, "BodyTextBlockStyle");
            Mdl2Presentation.ApplyTextStyle(BackgroundAreasHeading, "BodyTextBlockStyle");
            Mdl2Presentation.ApplyTextStyle(AcrylicTransparencyHeading, "BodyTextBlockStyle");
            NavigationCacheMode = NavigationCacheMode.Enabled;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = false;
            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
                mainPage.SetTopBarTitle(UiText.T("个性化"));
            LocalizeColorControls();
            InitializeAccentControls();
            LoadAccentSettings();
            LoadMobileStatusBarColorSettings();
            LoadThemeModeSetting();
            LoadUiStyleSetting();
            LoadDesktopVisualEffectsSettings();
            _isLoadingPointerLight = true;
            PointerLightToggleSwitch.Header = UiText.Get("触摸与悬停光晕", "Touch and hover glow", "觸控與懸停光暈");
            PointerLightDescription.Text = UiText.Get("仅在按钮和可选列表项的细边框显示触摸与悬停高光；控件内部和空白处不显示光斑。旧系统或显卡不支持时使用兼容边框，高对比度下关闭。", "Touch and hover highlights appear only along the thin borders of buttons and selectable items. Control interiors and empty space show no light spot. Uses a compatible border on older systems or GPUs; disabled in high contrast.", "僅在按鈕和可選清單項目的細邊框顯示觸控與懸停高光；控制項內部和空白處不顯示光斑。舊系統或顯示卡不支援時使用相容邊框，高對比度下關閉。");
            PointerLightToggleSwitch.IsOn = ServerConfig.GetPointerLightEnabled();
            _isLoadingPointerLight = false;
            LoadBackgroundSettings();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (SettingsPageNavigation.IsPreloading) return;
            _isNavigatedAway = true;
            if (_visualSettingsDebounceTimer != null)
            {
                _visualSettingsDebounceTimer.Stop();
                _ = CommitPendingVisualSettingsAsync();
            }
        }

        private void PointerLightToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingPointerLight) return;
            ServerConfig.SetPointerLightEnabled(PointerLightToggleSwitch.IsOn);
            foreach (var view in Windows.ApplicationModel.Core.CoreApplication.Views)
            {
                if (view.Dispatcher.HasThreadAccess) PointerLightService.RefreshCurrentWindow();
                else _ = view.Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, PointerLightService.RefreshCurrentWindow);
            }
        }

        private void LocalizeColorControls()
        {
            AccentHeading.Text = UiText.Get("强调色", "Accent color", "強調色");
            AccentDescription.Text = UiText.Get("自定义 CX RAI 内按钮、选中项等强调主题色，不再跟随系统。", "Choose an accent color for buttons and selected controls instead of following the system.", "自訂 CX RAI 內按鈕、選取項目等強調色，不再跟隨系統。");
            DesktopVisualEffectsHeading.Text = UiText.Get("视觉效果", "Visual effects", "視覺效果");
            DesktopVisualEffectsDescription.Text = UiText.Get("每种材质分别保存参数。Windows Phone 默认关闭模糊，可手动开启应用内模糊；不采集其他应用。", "Each material saves its own settings. Blur is off by default on Windows Phone; you can enable in-app blur manually. Other apps are not captured.", "每種材質分別儲存參數。Windows Phone 預設關閉模糊，可手動開啟應用程式內模糊；不擷取其他應用程式。");
            MaterialAreaComboBox.Header = UiText.Get("应用区域", "Apply to", "套用區域");
            SetComboBoxItemText(MaterialAreaComboBox, 0, UiText.Get("内容区、顶栏与菜单", "Content, top bar and menus", "內容區、頂欄與選單"));
            SetComboBoxItemText(MaterialAreaComboBox, 1, UiText.Get("侧边栏", "Sidebar", "側邊欄"));
            MaterialEffectModeComboBox.Header = UiText.Get("材质", "Material", "材質");
            SetComboBoxItemText(MaterialEffectModeComboBox, 0, UiText.Get("亚克力", "Acrylic", "壓克力"));
            SetComboBoxItemText(MaterialEffectModeComboBox, 1, UiText.Get("云母", "Mica", "雲母"));
            SetComboBoxItemText(MaterialEffectModeComboBox, 2, UiText.Get("原生模糊", "Native blur", "原生模糊"));
            SetComboBoxItemText(MaterialEffectModeComboBox, 3, UiText.Get("高斯模糊", "Gaussian blur", "高斯模糊"));
            SetComboBoxItemText(MaterialEffectModeComboBox, 4, UiText.Get("关闭", "Off", "關閉"));
            MaterialBlurHeading.Text = UiText.Get("模糊程度", "Blur amount", "模糊程度");
            MaterialTransparencyHeading.Text = UiText.Get("透明度", "Transparency", "透明度");
            MaterialDimmingHeading.Text = UiText.Get("压暗度", "Dimming", "壓暗度");
            ResetMaterialAppearanceButton.Content = UiText.Get("恢复此材质默认参数", "Reset this material", "恢復此材質預設參數");
            Windows11VisualEffectsToggleSwitch.Header = UiText.Get("启用 Windows 11 视觉效果", "Enable Windows 11 visual effects", "啟用 Windows 11 視覺效果");
            Windows11MicaEffectToggleSwitch.Header = UiText.Get("启用 Windows 11 云母效果", "Enable Windows 11 Mica", "啟用 Windows 11 雲母效果");
            Windows11MicaOpacityHeading.Text = UiText.Get("云母透明度", "Mica opacity", "雲母透明度");
            SidebarAcrylicToggleSwitch.Header = UiText.Get("侧边栏透明效果", "Sidebar transparency", "側邊欄透明效果");
            MobileStatusBarColorHeading.Text = UiText.Get("状态栏颜色", "Status bar color", "狀態列顏色");
            MobileStatusBarColorDescription.Text = UiText.Get("仅 Windows Phone 显示；未设置时跟随应用顶栏颜色。", "Windows Phone only. When unset, the status bar follows the app's top bar.", "僅 Windows Phone 顯示；未設定時跟隨應用程式頂欄顏色。");
            ChooseMobileStatusBarColorButton.Content = UiText.Get("自定义状态栏颜色…", "Choose status bar color…", "自訂狀態列顏色…");
            ResetMobileStatusBarColorButton.Content = UiText.Get("跟随顶栏", "Follow top bar", "跟隨頂欄");
            BackgroundHeading.Text = UiText.Get("界面背景", "Background", "介面背景");
            BackgroundDescription.Text = UiText.Get("为所有页面设置统一的图片背景，设置仅保存在本机。", "Use an image background on all pages. The image and settings stay on this device.", "為所有頁面設定統一的圖片背景，設定僅儲存在本機。");
            BrightnessHeading.Text = UiText.Get("亮度调节", "Brightness", "亮度調節");
            BrightnessDescription.Text = UiText.Get("调节图片背景亮度；100% 为原图，数值越低越暗。", "Adjust the image background brightness; 100% is the original image, and lower values are darker.", "調整圖片背景亮度；100% 為原圖，數值越低越暗。");
            BackgroundBlurHeading.Text = UiText.Get("背景图片模糊度", "Background image blur", "背景圖片模糊度");
            BackgroundBlurDescription.Text = UiText.Get("0 为原图；数值越大，背景图片越模糊。", "0 keeps the original image; higher values blur the background more.", "0 為原圖；數值越大，背景圖片越模糊。");
            AcrylicTransparencyHeading.Text = UiText.Get("亚克力透明度调节", "Acrylic transparency", "壓克力透明度調節");
            AcrylicTransparencyDescription.Text = UiText.Get("适用于 Windows 10 MDL2 风格和支持亚克力的桌面系统；需开启侧边栏透明效果并关闭侧边栏图片背景。数值越高越透明。", "Available with the Windows 10 MDL2 style on desktops that support Acrylic. Enable sidebar transparency and turn off the sidebar image background. Higher values are more transparent.", "適用於 Windows 10 MDL2 風格和支援壓克力的桌面系統；需開啟側邊欄透明效果並關閉側邊欄圖片背景。數值越高越透明。");
            ChooseCustomAccentButton.Content = UiText.Get("自定义颜色…", "Custom color…", "自訂顏色…");
            ResetAccentButton.Content = UiText.Get("恢复系统强调色", "Use system accent", "恢復系統強調色");
            BackgroundImageToggleSwitch.Header = UiText.Get("使用图片背景", "Use image background", "使用圖片背景");
            ChooseBackgroundImageButton.Content = UiText.Get("选择图片", "Choose image", "選擇圖片");
            RemoveBackgroundImageButton.Content = UiText.Get("移除图片", "Remove image", "移除圖片");
            ThemeModeHeading.Text = UiText.Get("显示模式", "Display mode", "顯示模式");
            ThemeModeDescription.Text = UiText.Get("默认跟随系统；也可以强制 CX RAI 使用浅色或深色显示。", "Follow the system by default, or force CX RAI to use light or dark.", "預設跟隨系統；也可以強制 CX RAI 使用淺色或深色顯示。");
            AppThemeModeComboBox.Header = UiText.Get("界面颜色", "App color", "介面顏色");
            UiStyleHeading.Text = UiText.Get("界面风格", "Interface style", "介面風格");
            UiStyleDescription.Text = UiText.Get("默认匹配 Windows 版本；Windows 11 也可以使用 Windows 10 MDL2 外观。界面颜色单独设置。", "Match your Windows version by default. Windows 11 can also use the Windows 10 MDL2 appearance. App color is set separately.", "預設符合 Windows 版本；Windows 11 也可以使用 Windows 10 MDL2 外觀。介面顏色另外設定。");
            UiStyleComboBox.Header = UiText.Get("下次启动使用", "Use on next launch", "下次啟動使用");
            SetComboBoxItemText(AppThemeModeComboBox, 0, UiText.Get("跟随系统", "Follow system", "跟隨系統"));
            SetComboBoxItemText(AppThemeModeComboBox, 1, UiText.Get("浅色", "Light", "淺色"));
            SetComboBoxItemText(AppThemeModeComboBox, 2, UiText.Get("深色", "Dark", "深色"));
            SetComboBoxItemText(Windows11MicaOpacityComboBox, 0, UiText.Get("低（更透明）", "Low (more transparent)", "低（更透明）"));
            SetComboBoxItemText(Windows11MicaOpacityComboBox, 1, UiText.Get("标准", "Standard", "標準"));
            SetComboBoxItemText(Windows11MicaOpacityComboBox, 2, UiText.Get("高（更不透明）", "High (more opaque)", "高（更不透明）"));
            BackgroundAreasHeading.Text = UiText.Get("在以下区域显示背景图片", "Show the background image in", "在以下區域顯示背景圖片");
            ShowBackgroundInSidebarCheckBox.Content = UiText.Get("侧边栏", "Sidebar", "側邊欄");
            ShowBackgroundInTitleBarCheckBox.Content = UiText.Get("标题栏", "Title bar", "標題列");
        }

        private static void SetComboBoxItemText(ComboBox comboBox, int index, string text)
        {
            if (index >= 0 && index < comboBox.Items.Count && comboBox.Items[index] is ComboBoxItem item)
                item.Content = text;
        }

        private void InitializeAccentControls()
        {
            if (_isAccentControlsReady)
                return;

            _isAccentControlsReady = true;

            int columns = DeviceCompatibilityService.IsWindowsMobile ? 7 : 8;
            for (int index = 0; index < columns; index++)
                AccentPaletteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            int rows = (AccentColorService.Palette.Length + columns - 1) / columns;
            for (int index = 0; index < rows; index++)
                AccentPaletteGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int index = 0; index < AccentColorService.Palette.Length; index++)
            {
                string hex = AccentColorService.Palette[index];
                Color color = ParseAccentColor(hex);
                var check = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 14,
                    Foreground = new SolidColorBrush(GetContrastColor(color)),
                    Visibility = Visibility.Collapsed
                };
                var swatch = new Button
                {
                    Width = 32,
                    Height = 32,
                    MinWidth = 32,
                    MinHeight = 32,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 8, 8),
                    BorderThickness = new Thickness(0),
                    Name = "AccentSwatch" + index,
                    Background = new SolidColorBrush(color),
                    Content = check,
                    Tag = hex
                };
                ToolTipService.SetToolTip(swatch, hex);
                Windows.UI.Xaml.Automation.AutomationProperties.SetName(swatch, UiText.T("强调色 ") + hex);
                swatch.Click += AccentSwatch_Click;
                Grid.SetRow(swatch, index / columns);
                Grid.SetColumn(swatch, index % columns);
                AccentPaletteGrid.Children.Add(swatch);
                _accentSwatches.Add((swatch, hex));
            }
        }

        private void LoadAccentSettings()
        {
            string custom = AccentColorService.GetAccentHex();
            UpdateAccentSelection(custom);
            ResetAccentButton.IsEnabled = !AccentColorService.IsUsingSystemAccent;
        }

        private void LoadMobileStatusBarColorSettings()
        {
            MobileStatusBarColorPanel.Visibility = DeviceCompatibilityService.IsWindowsMobile
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (DeviceCompatibilityService.IsWindowsMobile)
                UpdateMobileStatusBarColorPreview();
        }

        private void UpdateMobileStatusBarColorPreview()
        {
            bool hasCustomColor = AccentColorService.TryParseColor(
                ServerConfig.GetMobileStatusBarColor(), out Color color);
            MobileStatusBarColorPreview.Background = hasCustomColor
                ? new SolidColorBrush(Color.FromArgb(255, color.R, color.G, color.B))
                : new SolidColorBrush(Colors.Transparent);
            MobileStatusBarColorValueText.Text = hasCustomColor
                ? AccentColorService.ToHex(color)
                : UiText.Get("跟随顶栏", "Following top bar", "跟隨頂欄");
            ResetMobileStatusBarColorButton.IsEnabled = hasCustomColor;
        }

        private async void ChooseMobileStatusBarColorButton_Click(object sender, RoutedEventArgs e)
        {
            Color initial = AccentColorService.TryParseColor(
                ServerConfig.GetMobileStatusBarColor(), out Color savedColor)
                ? savedColor
                : AppThemeService.IsDarkThemeActive()
                    ? Color.FromArgb(255, 32, 32, 32)
                    : Color.FromArgb(255, 243, 243, 243);

            var panel = new StackPanel();
            ColorPicker picker = null;
            TextBox hexBox = null;
            if (ApiInformation.IsTypePresent("Windows.UI.Xaml.Controls.ColorPicker"))
            {
                picker = new ColorPicker
                {
                    IsAlphaEnabled = false,
                    IsAlphaSliderVisible = false,
                    IsAlphaTextInputVisible = false,
                    IsColorSliderVisible = true,
                    IsColorChannelTextInputVisible = true,
                    IsHexInputVisible = true,
                    IsMoreButtonVisible = false,
                    ColorSpectrumShape = ColorSpectrumShape.Box,
                    Color = initial,
                    MinWidth = 280,
                    MinHeight = 300
                };
                panel.Children.Add(picker);
            }
            else
            {
                hexBox = new TextBox
                {
                    Header = UiText.Get("十六进制颜色", "Hex color", "十六進位顏色"),
                    PlaceholderText = "#RRGGBB",
                    MaxLength = 9,
                    Text = AccentColorService.ToHex(initial)
                };
                panel.Children.Add(hexBox);
            }

            var dialog = new ContentDialog
            {
                Title = UiText.Get("状态栏颜色", "Status bar color", "狀態列顏色"),
                Content = panel,
                PrimaryButtonText = UiText.Get("应用", "Apply", "套用"),
                SecondaryButtonText = UiText.Get("取消", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _isNavigatedAway)
                return;

            string hex = picker != null ? AccentColorService.ToHex(picker.Color) : hexBox.Text?.Trim();
            if (!ServerConfig.SetMobileStatusBarColor(hex))
            {
                await ShowMessageAsync(
                    UiText.Get("颜色无效", "Invalid color", "顏色無效"),
                    UiText.Get("请输入 #RRGGBB 格式的十六进制颜色。", "Enter a hex color in #RRGGBB format.", "請輸入 #RRGGBB 格式的十六進位顏色。"));
                return;
            }

            UpdateMobileStatusBarColorPreview();
            RefreshMobileStatusBarTint();
        }

        private void ResetMobileStatusBarColorButton_Click(object sender, RoutedEventArgs e)
        {
            ServerConfig.ResetMobileStatusBarColor();
            UpdateMobileStatusBarColorPreview();
            RefreshMobileStatusBarTint();
        }

        private static void RefreshMobileStatusBarTint()
        {
            var rootFrame = Window.Current?.Content as Frame;
            if (rootFrame?.Content is MainPage mainPage)
                mainPage.RefreshMobileStatusBarTint();
        }

        private void UpdateAccentSelection(string customHex)
        {
            foreach (var swatch in _accentSwatches)
            {
                bool selected = !string.IsNullOrEmpty(customHex) &&
                    string.Equals(swatch.Hex, customHex, StringComparison.OrdinalIgnoreCase);
                if (swatch.Button.Content is FontIcon check)
                    check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void AccentSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is string hex))
                return;
            if (!AccentColorService.SetAccent(hex))
                return;

            UpdateAccentSelection(AccentColorService.GetAccentHex());
            ResetAccentButton.IsEnabled = true;
        }

        private void ResetAccentButton_Click(object sender, RoutedEventArgs e)
        {
            AccentColorService.ResetToSystem();
            UpdateAccentSelection(null);
            ResetAccentButton.IsEnabled = false;
        }

        private async void ChooseCustomAccentButton_Click(object sender, RoutedEventArgs e)
        {
            Color initial = AccentColorService.GetCurrentAccentColor();
            var panel = new StackPanel();
            ColorPicker picker = null;
            TextBox hexBox = null;

            if (ApiInformation.IsTypePresent("Windows.UI.Xaml.Controls.ColorPicker"))
            {
                picker = new ColorPicker
                {
                    IsAlphaEnabled = false,
                    IsAlphaSliderVisible = false,
                    IsAlphaTextInputVisible = false,
                    IsColorSliderVisible = true,
                    IsColorChannelTextInputVisible = true,
                    IsHexInputVisible = true,
                    IsMoreButtonVisible = false,
                    ColorSpectrumShape = ColorSpectrumShape.Box,
                    Color = initial,
                    MinWidth = 280,
                    MinHeight = 300
                };
                panel.Children.Add(picker);
            }
            else
            {
                // 14393 等旧系统没有系统取色器：退回十六进制输入。
                hexBox = new TextBox
                {
                    Header = UiText.Get("十六进制颜色", "Hex color", "十六進位顏色"),
                    PlaceholderText = "#RRGGBB",
                    MaxLength = 9,
                    Text = AccentColorService.ToHex(initial)
                };
                panel.Children.Add(hexBox);
            }

            var dialog = new ContentDialog
            {
                Title = UiText.Get("自定义强调色", "Custom accent color", "自訂強調色"),
                Content = panel,
                PrimaryButtonText = UiText.Get("应用", "Apply", "套用"),
                SecondaryButtonText = UiText.Get("取消", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _isNavigatedAway)
                return;

            string hex = picker != null ? AccentColorService.ToHex(picker.Color) : hexBox.Text?.Trim();
            if (!AccentColorService.SetAccent(hex))
            {
                await ShowMessageAsync(UiText.Get("颜色无效", "Invalid color", "顏色無效"), UiText.Get("请输入 #RRGGBB 格式的十六进制颜色。", "Enter a hex color in #RRGGBB format.", "請輸入 #RRGGBB 格式的十六進位顏色。"));
                return;
            }

            UpdateAccentSelection(AccentColorService.GetAccentHex());
            ResetAccentButton.IsEnabled = true;
        }

        private static Color ParseAccentColor(string hex)
        {
            return AccentColorService.TryParseColor(hex, out Color color)
                ? color
                : Color.FromArgb(255, 0, 120, 215);
        }

        private static Color GetContrastColor(Color background)
        {
            double luminance = 0.299 * background.R + 0.587 * background.G + 0.114 * background.B;
            return luminance > 160 ? Colors.Black : Colors.White;
        }

        private void LoadThemeModeSetting()
        {
            _isLoadingThemeMode = true;
            try
            {
                string mode = ServerConfig.GetAppThemeMode();
                AppThemeModeComboBox.SelectedIndex = 0;
                for (int index = 0; index < AppThemeModeComboBox.Items.Count; index++)
                {
                    if (string.Equals((AppThemeModeComboBox.Items[index] as ComboBoxItem)?.Tag as string, mode, StringComparison.Ordinal))
                    {
                        AppThemeModeComboBox.SelectedIndex = index;
                        break;
                    }
                }
            }
            finally
            {
                _isLoadingThemeMode = false;
            }
        }

        private void LoadUiStyleSetting()
        {
            _isLoadingUiStyle = true;
            try
            {
                UiStyleComboBox.Items.Clear();
                UiStyleComboBox.Items.Add(new ComboBoxItem { Tag = "system", Content = UiText.Get("跟随系统", "Follow system", "跟隨系統") });
                UiStyleComboBox.Items.Add(new ComboBoxItem { Tag = "mdl2", Content = "Windows 10 (MDL2)" });
                if (DeviceCompatibilityService.IsWindows11)
                    UiStyleComboBox.Items.Add(new ComboBoxItem { Tag = "current", Content = UiText.Get("Windows 11（当前界面）", "Windows 11 (current interface)", "Windows 11（目前介面）") });
                string preference = UiStyleService.GetPreference();
                foreach (ComboBoxItem item in UiStyleComboBox.Items)
                    if ((string)item.Tag == preference) UiStyleComboBox.SelectedItem = item;
                UpdateUiStyleStatus();
            }
            finally { _isLoadingUiStyle = false; }
        }

        private void UiStyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUiStyle || !(UiStyleComboBox.SelectedItem is ComboBoxItem item)) return;
            UiStyleService.SetPreference(item.Tag as string);
            UpdateUiStyleStatus();
        }

        private void UpdateUiStyleStatus()
        {
            string current = UiStyleService.IsMdl2 ? "Windows 10 (MDL2)" : "Windows 11";
            UiStyleCurrentText.Text = UiText.Get("当前使用：", "Currently using: ", "目前使用：") + current;
            UiStyleRestartText.Text = UiStyleService.PreferenceRequiresRestart
                ? UiText.Get("已保存。完全退出 CX RAI（包括托盘）后重新打开，所有窗口将使用新风格。", "Saved. Fully exit CX RAI, including the tray, and reopen it to apply the style to every window.", "已儲存。完全結束 CX RAI（包括系統匣）後重新開啟，所有視窗將使用新風格。")
                : UiText.Get("界面风格在启动时应用。更改不会中断当前对话或输入。", "Interface style is applied at launch. Changes leave your current conversation and typing session running.", "介面風格在啟動時套用。變更不會中斷目前對話或輸入。");
        }

        private void AppThemeModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingThemeMode || !(AppThemeModeComboBox.SelectedItem is ComboBoxItem item))
                return;

            ServerConfig.SetAppThemeMode(item.Tag?.ToString());
            AppThemeService.ApplyToAllWindows();
        }

        private void LoadDesktopVisualEffectsSettings()
        {
            _isLoadingDesktopVisualEffects = true;
            try
            {
                string kind = ServerConfig.GetMaterialKind(_materialSidebar);
                foreach (var entry in MaterialEffectModeComboBox.Items)
                {
                    var item = entry as ComboBoxItem;
                    if (item == null) continue;
                    string itemKind = item.Tag as string;
                    item.IsEnabled = MaterialEffectService.IsKindSupported(itemKind);
                    if (itemKind == kind) MaterialEffectModeComboBox.SelectedItem = item;
                }
                MaterialEffectModeComboBox.IsEnabled = true;
                DesktopVisualEffectsPanel.Visibility = Visibility.Visible;
                // One material selector owns these surfaces; legacy switches stay hidden.
                Windows11VisualEffectsPanel.Visibility = Visibility.Collapsed;
                SidebarAcrylicPanel.Visibility = Visibility.Collapsed;
                MaterialAppearancePanel.Visibility = kind == "off" ? Visibility.Collapsed : Visibility.Visible;
                MaterialBlurSlider.Value = ServerConfig.GetMaterialBlurAmount(kind, _materialSidebar);
                MaterialTransparencySlider.Value = ServerConfig.GetMaterialTransparency(kind, .32, _materialSidebar) * 100;
                MaterialDimmingSlider.Value = ServerConfig.GetMaterialDimming(kind, _materialSidebar) * 100;
                bool supported = kind != "off" && MaterialEffectService.IsKindSupported(kind);
                MaterialBlurSlider.IsEnabled = MaterialEffectService.IsBlurAdjustable(kind);
                MaterialTransparencySlider.IsEnabled = supported;
                MaterialDimmingSlider.IsEnabled = supported;
                ResetMaterialAppearanceButton.IsEnabled = kind != "off";
                UpdateMaterialAppearanceValues();
            }
            finally
            {
                _isLoadingDesktopVisualEffects = false;
            }
        }

        private void Windows11MicaEffectToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects || !Windows11VisualStyleService.IsSupported)
                return;

            ServerConfig.SetWindows11MicaEffectEnabled(Windows11MicaEffectToggleSwitch.IsOn);
            Windows11MicaOpacityComboBox.IsEnabled = Windows11MicaEffectToggleSwitch.IsOn;
            Windows11VisualStyleService.RefreshAllWindows();
        }

        private void MaterialAreaComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects || !_isAccentControlsReady) return;
            CommitPendingMaterialAppearance();
            _materialSidebar = (MaterialAreaComboBox.SelectedItem as ComboBoxItem)?.Tag as string == "sidebar";
            MaterialEffectService.CompleteAppearancePreview();
            LoadDesktopVisualEffectsSettings();
        }

        private void MaterialEffectModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects || !(MaterialEffectModeComboBox.SelectedItem is ComboBoxItem item)) return;
            string kind = item.Tag as string;
            if (!MaterialEffectService.IsKindSupported(kind)) return;
            CommitPendingMaterialAppearance();
            ServerConfig.SetMaterialKind(kind, _materialSidebar);
            MaterialEffectService.CompleteAppearancePreview();
            LoadDesktopVisualEffectsSettings();
        }

        private void Windows11VisualEffectsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            // Kept for existing localized XAML; the interface-style selector replaces this switch.
        }

        private void Windows11MicaOpacityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects || !(Windows11MicaOpacityComboBox.SelectedItem is ComboBoxItem item))
                return;

            ServerConfig.SetWindows11MicaOpacityMode(item.Tag?.ToString());
            Windows11VisualStyleService.RefreshAllWindows();
        }

        private void SidebarAcrylicToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects || !BackgroundPersonalizationService.IsSidebarAcrylicSupported)
                return;

            ServerConfig.SetSidebarAcrylicEnabled(SidebarAcrylicToggleSwitch.IsOn);
            BackgroundPersonalizationService.RefreshAll();
        }

        private void SelectWindows11MicaOpacity(string mode)
        {
            foreach (var item in Windows11MicaOpacityComboBox.Items)
                if (item is ComboBoxItem choice && choice.Tag?.ToString() == mode)
                {
                    Windows11MicaOpacityComboBox.SelectedItem = choice;
                    return;
                }
            Windows11MicaOpacityComboBox.SelectedIndex = 1;
        }

        private void LoadBackgroundSettings()
        {
            _isLoadingBackground = true;
            try
            {
                BackgroundImageToggleSwitch.IsOn = BackgroundPersonalizationService.GetMode() == BackgroundPersonalizationService.ModeImage;

                double brightnessPercent = Math.Round(BackgroundPersonalizationService.GetBrightness() * 100);
                BackgroundBrightnessSlider.Value = brightnessPercent;
                BackgroundBrightnessValueText.Text = brightnessPercent.ToString("0", CultureInfo.InvariantCulture) + "%";

                int blurRadius = BackgroundPersonalizationService.GetBackgroundBlurRadius();
                BackgroundBlurSlider.Value = blurRadius;
                BackgroundBlurValueText.Text = blurRadius.ToString(CultureInfo.InvariantCulture);

                AcrylicTransparencyPanel.Visibility = Visibility.Collapsed;
                double acrylicTransparencyPercent = Math.Round(ServerConfig.GetSidebarAcrylicTransparency() * 100);
                AcrylicTransparencySlider.Value = acrylicTransparencyPercent;
                AcrylicTransparencyValueText.Text = acrylicTransparencyPercent.ToString("0", CultureInfo.InvariantCulture) + "%";

                ShowBackgroundInSidebarCheckBox.IsChecked = ServerConfig.GetBackgroundShowInSidebar();
                ShowBackgroundInTitleBarCheckBox.IsChecked = ServerConfig.GetBackgroundShowInTitleBar();

                UpdateBackgroundImagePreview();
                UpdateBackgroundPanels();
            }
            finally
            {
                _isLoadingBackground = false;
            }
        }

        private void UpdateBackgroundPanels()
        {
            ImageBackgroundPanel.Visibility = BackgroundImageToggleSwitch.IsOn
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BackgroundImageToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingBackground)
                return;

            BackgroundPersonalizationService.SetMode(BackgroundImageToggleSwitch.IsOn
                ? BackgroundPersonalizationService.ModeImage
                : BackgroundPersonalizationService.ModeDefault);
            UpdateBackgroundPanels();
        }

        private void UpdateBackgroundImagePreview()
        {
            Uri uri = BackgroundPersonalizationService.GetImageUri();
            if (uri == null)
            {
                bool hasSavedImage = BackgroundPersonalizationService.HasImage();
                BackgroundImagePreview.Source = null;
                BackgroundImagePreview.Visibility = Visibility.Collapsed;
                BackgroundImageStatusText.Text = hasSavedImage
                    ? UiText.Get("已保存的背景图片文件不存在，请移除后重新选择；当前沿用系统背景。", "The saved background image is missing. Remove it and choose another; using the system background.", "已儲存的背景圖片檔案不存在，請移除後重新選擇；目前沿用系統背景。")
                    : UiText.Get("尚未选择图片，当前沿用系统背景。", "No image selected; using the system background.", "尚未選擇圖片，目前沿用系統背景。");
                RemoveBackgroundImageButton.IsEnabled = hasSavedImage;
                return;
            }

            BackgroundImagePreview.Source = new BitmapImage(uri);
            BackgroundImagePreview.Visibility = Visibility.Visible;
            BackgroundImageStatusText.Text = UiText.Get("背景图片仅保存在本机。", "The background image stays on this device.", "背景圖片僅儲存在本機。");
            RemoveBackgroundImageButton.IsEnabled = true;
        }

        private void BackgroundBrightnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoadingBackground)
                return;

            double percent = Math.Round(e.NewValue);
            BackgroundBrightnessValueText.Text = percent.ToString("0", CultureInfo.InvariantCulture) + "%";

            BackgroundPersonalizationService.SetBrightness(percent / 100d);
        }

        private void AcrylicTransparencySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoadingBackground || !BackgroundPersonalizationService.IsSidebarAcrylicSupported)
                return;

            double percent = Math.Round(e.NewValue);
            AcrylicTransparencyValueText.Text = percent.ToString("0", CultureInfo.InvariantCulture) + "%";
            _pendingAcrylicTransparency = percent / 100d;
            _hasPendingAcrylicTransparency = true;
            ScheduleVisualSettingsCommit();
        }

        private void BackgroundBlurSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoadingBackground)
                return;

            int blurRadius = (int)Math.Round(e.NewValue);
            BackgroundBlurValueText.Text = blurRadius.ToString(CultureInfo.InvariantCulture);
            _pendingBackgroundBlurRadius = blurRadius;
            _hasPendingBackgroundBlurRadius = true;
            ScheduleVisualSettingsCommit();
        }

        private void ScheduleVisualSettingsCommit()
        {
            if (_visualSettingsDebounceTimer == null)
            {
                _visualSettingsDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(220)
                };
                _visualSettingsDebounceTimer.Tick += VisualSettingsDebounceTimer_Tick;
            }

            _visualSettingsDebounceTimer.Stop();
            _visualSettingsDebounceTimer.Start();
        }

        private async void VisualSettingsDebounceTimer_Tick(object sender, object e)
        {
            _visualSettingsDebounceTimer.Stop();
            await CommitPendingVisualSettingsAsync();
        }

        private async System.Threading.Tasks.Task CommitPendingVisualSettingsAsync()
        {
            CommitPendingMaterialAppearance();
            if (_hasPendingAcrylicTransparency)
            {
                double transparency = _pendingAcrylicTransparency;
                _hasPendingAcrylicTransparency = false;
                BackgroundPersonalizationService.SetSidebarAcrylicTransparency(transparency);
            }

            if (!_hasPendingBackgroundBlurRadius)
                return;

            int blurRadius = _pendingBackgroundBlurRadius;
            _hasPendingBackgroundBlurRadius = false;
            try
            {
                await BackgroundPersonalizationService.SetBackgroundBlurRadiusAsync(blurRadius);
            }
            catch
            {
                if (!_isNavigatedAway)
                {
                    _isLoadingBackground = true;
                    int savedRadius = BackgroundPersonalizationService.GetBackgroundBlurRadius();
                    BackgroundBlurSlider.Value = savedRadius;
                    BackgroundBlurValueText.Text = savedRadius.ToString(CultureInfo.InvariantCulture);
                    _isLoadingBackground = false;
                    BackgroundImageStatusText.Text = UiText.Get("无法应用图片模糊效果，已保留原背景。", "Could not apply image blur; the original background is unchanged.", "無法套用圖片模糊效果，已保留原背景。");
                }
            }
        }

        private void CommitPendingMaterialAppearance()
        {
            if (!_hasPendingMaterialAppearance) return;
            _hasPendingMaterialAppearance = false;
            ServerConfig.SetMaterialAppearance(_pendingMaterialKind, _pendingMaterialBlur,
                _pendingMaterialTransparency, _pendingMaterialDimming, _pendingMaterialSidebar);
            MaterialEffectService.CompleteAppearancePreview();
        }

        private void MaterialAppearanceSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoadingDesktopVisualEffects) return;
            string kind = ServerConfig.GetMaterialKind(_materialSidebar);
            if (kind == "off" || !MaterialEffectService.IsKindSupported(kind)) return;
            _pendingMaterialKind = kind;
            _pendingMaterialSidebar = _materialSidebar;
            _pendingMaterialBlur = MaterialBlurSlider.Value;
            _pendingMaterialTransparency = MaterialTransparencySlider.Value / 100;
            _pendingMaterialDimming = MaterialDimmingSlider.Value / 100;
            _hasPendingMaterialAppearance = true;
            UpdateMaterialAppearanceValues();
            MaterialEffectService.PreviewAppearance(kind, _pendingMaterialBlur, _pendingMaterialTransparency, _pendingMaterialDimming, _materialSidebar);
            ScheduleVisualSettingsCommit();
        }

        private void UpdateMaterialAppearanceValues()
        {
            string kind = ServerConfig.GetMaterialKind(_materialSidebar);
            bool acrylic = kind == "acrylic";
            bool supported = MaterialEffectService.IsKindSupported(kind);
            MaterialEffectDescription.Text = _materialSidebar
                ? UiText.Get("仅调整侧边栏；与内容区分别保存。图片背景优先。", "Adjusts only the sidebar, independently of the content area. Images take priority.", "僅調整側邊欄；與內容區分別儲存。圖片背景優先。")
                : UiText.Get("调整内容区、顶栏与菜单；与侧边栏分别保存。图片背景优先。", "Adjusts content, the top bar and menus, independently of the sidebar. Images take priority.", "調整內容區、頂欄與選單；與側邊欄分別儲存。圖片背景優先。");
            MaterialAppearanceDescription.Text = acrylic
                ? UiText.Get("原生亚克力的模糊程度由系统固定；可调整透明度，压暗度作用于染色层，完全透明时不产生压暗。窗口失去焦点或系统关闭透明效果时可能回退为实色。", "Native Acrylic uses a fixed system blur. Transparency is adjustable; dimming affects its tint and has no effect at full transparency. It can become solid when the window is inactive or system transparency is off.", "原生壓克力的模糊程度由系統固定；可調整透明度，壓暗度作用於染色層，完全透明時不產生壓暗。視窗失去焦點或系統關閉透明效果時可能回退為實色。")
                : kind == "mica"
                    ? UiText.Get("从桌面壁纸取色。模糊程度在系统基础模糊之上调节。", "Uses the desktop wallpaper. Blur is added to the system's base blur.", "從桌面桌布取色。模糊程度在系統基礎模糊之上調節。")
                    : kind == "native"
                        ? UiText.Get("模糊窗口后方的内容。模糊程度在系统基础模糊之上调节。", "Blurs the content behind this window. Blur is added to the system's base blur.", "模糊視窗後方的內容。模糊程度在系統基礎模糊之上調節。")
                        : UiText.Get("实时模糊窗口后方的内容；0 保留清晰背景。", "Blurs the live content behind this window; 0 keeps it clear.", "即時模糊視窗後方的內容；0 保留清晰背景。");
            if (MaterialEffectService.UsesCompatibilityTextureFor(_materialSidebar))
                MaterialAppearanceDescription.Text = UiText.Get("当前使用应用内兼容纹理，保留柔光、颗粒与层次；不采样桌面，不提供实时背景模糊。可调整透明度与压暗度。", "Uses an app-local texture with soft lighting and grain. It does not sample the desktop or provide live backdrop blur. Transparency and dimming remain adjustable.", "目前使用應用內相容紋理，保留柔光、顆粒與層次；不取樣桌面，不提供即時背景模糊。可調整透明度與壓暗度。");
            MaterialBlurValueText.Text = acrylic
                ? UiText.Get("系统固定", "System controlled", "系統固定")
                : MaterialBlurSlider.Value.ToString("0.#", CultureInfo.InvariantCulture) + " / 100";
            MaterialLiveBlurLabel.Text = acrylic ? UiText.Get("系统固定", "System controlled", "系統固定") : "0";
            MaterialWallpaperBlurLabel.Visibility = acrylic ? Visibility.Collapsed : Visibility.Visible;
            string status = null;
            if (kind != "off" && !supported)
                status = UiText.Get("此设备不支持该材质，当前使用实色背景。", "This device does not support this material. A solid background is used.", "此裝置不支援此材質，目前使用實色背景。");
            else if (kind != "off" && MaterialEffectService.IsHighContrastActive())
                status = UiText.Get("高对比度模式下使用系统背景色。", "High contrast uses the system background color.", "高對比度模式下使用系統背景色。");
            else if (kind != "off" && !MaterialEffectService.IsEnabledFor(_materialSidebar))
                status = UiText.Get("系统透明效果已关闭，当前使用实色背景。", "System transparency is off. A solid background is used.", "系統透明效果已關閉，目前使用實色背景。");
            else if (kind != "off" && MaterialEffectService.UsesCompatibilityTextureFor(_materialSidebar))
                status = UiText.Get("系统或显卡未提供实时材质，已启用应用内兼容效果。", "Live materials are unavailable from this system or GPU. App-local compatibility effects are active.", "系統或顯示卡未提供即時材質，已啟用應用內相容效果。");
            if (MaterialEffectService.UsesCompatibilityTextureFor(_materialSidebar))
            {
                MaterialBlurValueText.Text = UiText.Get("兼容纹理", "Compatible texture", "相容紋理");
                MaterialLiveBlurLabel.Text = MaterialBlurValueText.Text;
                MaterialWallpaperBlurLabel.Visibility = Visibility.Collapsed;
            }
            MaterialLiveBlurStatus.Text = status ?? "";
            MaterialLiveBlurStatus.Visibility = status == null ? Visibility.Collapsed : Visibility.Visible;
            MaterialTransparencyValueText.Text = MaterialTransparencySlider.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            MaterialDimmingValueText.Text = MaterialDimmingSlider.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(MaterialBlurSlider, MaterialBlurHeading.Text + " " + MaterialBlurValueText.Text);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(MaterialTransparencySlider, MaterialTransparencyHeading.Text);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(MaterialDimmingSlider, MaterialDimmingHeading.Text);
        }

        private void ResetMaterialAppearanceButton_Click(object sender, RoutedEventArgs e)
        {
            _hasPendingMaterialAppearance = false;
            ServerConfig.ResetMaterialAppearance(ServerConfig.GetMaterialKind(_materialSidebar), _materialSidebar);
            MaterialEffectService.CompleteAppearancePreview();
            LoadDesktopVisualEffectsSettings();
        }

        private void BackgroundAreasCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingBackground)
                return;

            ServerConfig.SetBackgroundShowInSidebar(ShowBackgroundInSidebarCheckBox.IsChecked == true);
            ServerConfig.SetBackgroundShowInTitleBar(ShowBackgroundInTitleBarCheckBox.IsChecked == true);
            BackgroundPersonalizationService.RefreshAll();
        }

        private async void ChooseBackgroundImageButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (string extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" })
                picker.FileTypeFilter.Add(extension);

            var file = await picker.PickSingleFileAsync();
            if (file == null || _isNavigatedAway)
                return;

            ChooseBackgroundImageButton.IsEnabled = false;
            try
            {
                await BackgroundPersonalizationService.SetImageAsync(file);
                if (_isNavigatedAway)
                    return;
                LoadBackgroundSettings();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync(UiText.Get("无法使用该图片", "Cannot use this image", "無法使用此圖片"), ex.Message);
            }
            finally
            {
                ChooseBackgroundImageButton.IsEnabled = true;
            }
        }

        private async void RemoveBackgroundImageButton_Click(object sender, RoutedEventArgs e)
        {
            RemoveBackgroundImageButton.IsEnabled = false;
            try
            {
                await BackgroundPersonalizationService.ClearImageAsync();
                if (_isNavigatedAway)
                    return;
                UpdateBackgroundImagePreview();
                BackgroundImageStatusText.Text = UiText.Get("已移除背景图片，当前沿用系统背景。", "Image removed; using the system background.", "已移除背景圖片，目前沿用系統背景。");
            }
            finally
            {
                RemoveBackgroundImageButton.IsEnabled = BackgroundPersonalizationService.HasImage();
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
