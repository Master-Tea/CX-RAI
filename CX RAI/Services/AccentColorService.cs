using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    /// <summary>
    /// 自定义 CX RAI 强调主题色（不跟随系统）。通过覆盖应用级资源实现，
    /// 设置仅保存在本机；云同步预留 Changed 事件与导入导出接口。
    /// </summary>
    public static class AccentColorService
    {
        private const string AccentKey = "RAI_CustomAccentColor";
        private const string ModeKey = "RAI_AccentMode";
        public const string DefaultAccentHex = "#4285F4";
        public static bool IsUsingSystemAccent => !HasCustomAccent() &&
            string.Equals(ApplicationData.Current.LocalSettings.Values[ModeKey] as string, "system", StringComparison.Ordinal);

        /// <summary>与 Windows 设置类似的常用色块（桌面 8 列、移动端 7 列）。</summary>
        public static readonly string[] Palette =
        {
            DefaultAccentHex, "#FFB900", "#FF8C00", "#F7630C", "#CA5010", "#DA3B01", "#EF6950", "#D13438", "#FF4343",
            "#E74856", "#E81123", "#EA005E", "#C30052", "#E3008C", "#BF0077", "#C239B3", "#9A0089",
            "#744DA9", "#8E8CD8", "#8764B8", "#B146C2", "#0099BC", "#2D7D9A", "#00B7C3", "#038387",
            "#00B294", "#018574", "#00CC6A", "#10893E", "#107C10", "#7A7574", "#5D5A58", "#68768A",
            "#515C6B", "#567C73", "#486860", "#498205", "#767676", "#4C4A48", "#4F6BED"
        };

        private static readonly string[] ColorResourceKeys =
        {
            "SystemAccentColor",
            "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
            "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"
        };

        private static readonly string[] BrushResourceKeys =
        {
            "SystemControlHighlightAccentBrush",
            "SystemControlHighlightAltAccentBrush",
            "SystemControlForegroundAccentBrush",
            "SystemControlBackgroundAccentBrush",
            "SystemControlHighlightListAccentLowBrush",
            "SystemControlHighlightListAccentMediumBrush",
            "SystemControlHighlightListAccentHighBrush"
        };

        // 内置主题里这些键是 StaticResource 别名（如 ToggleSwitchFillOn 指向
        // SystemControlHighlightAccentBrush），仅覆盖基础笔刷不会被重新解析，
        // 因此必须逐个覆盖控件级键，开关/复选框/单选/滑杆等才会跟随自定义强调色。
        private static readonly (string Key, byte Alpha)[] ControlAccentResourceKeys =
        {
            ("AccentButtonBackground", 255),
            ("AccentButtonBackgroundPointerOver", 255),
            ("ToggleButtonBackgroundChecked", 255),
            ("ToggleButtonBackgroundCheckedPointerOver", 255),
            ("ToggleSwitchFillOn", 255),
            ("ToggleSwitchFillOnPointerOver", 255),
            ("ToggleSwitchStrokeOnPointerOver", 255),
            ("CheckBoxCheckBackgroundFillChecked", 255),
            ("CheckBoxCheckBackgroundFillCheckedPointerOver", 255),
            ("CheckBoxCheckBackgroundStrokeIndeterminate", 255),
            ("CheckBoxCheckBackgroundStrokeIndeterminatePointerOver", 255),
            ("RadioButtonOuterEllipseCheckedStroke", 255),
            ("RadioButtonOuterEllipseCheckedStrokePointerOver", 255),
            ("SliderThumbBackground", 255),
            ("SliderTrackValueFill", 255),
            ("SliderTrackValueFillPointerOver", 255),
            ("SliderTrackValueFillPressed", 255),
            ("TextControlBorderBrushFocused", 255),
            ("TextControlSelectionHighlightColor", 255),
            ("TextControlButtonBackgroundPressed", 255),
            ("TextControlButtonForegroundPointerOver", 255),
            ("ContentDialogBorderBrush", 255),
            ("ListViewItemBackgroundSelected", 0x66),
            ("ListViewItemBackgroundSelectedPointerOver", 0x99),
            ("ListViewItemBackgroundSelectedPressed", 0xCC),
            ("GridViewItemBackgroundSelected", 0x66),
            ("GridViewItemBackgroundSelectedPointerOver", 0x99),
            ("GridViewItemBackgroundSelectedPressed", 0xCC),
            ("ComboBoxItemBackgroundSelected", 0x66),
            ("ComboBoxItemBackgroundSelectedPointerOver", 0x99),
            ("ComboBoxItemBackgroundSelectedPressed", 0xCC),
            ("ComboBoxItemBackgroundSelectedUnfocused", 0x66),
            ("MenuFlyoutSubItemBackgroundSubMenuOpened", 0x66),
            ("MenuFlyoutSubItemBackgroundPressed", 0xCC)
        };

        private static bool _initialized;
        private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new Windows.UI.ViewManagement.AccessibilitySettings();

        /// <summary>云同步预留：强调色变化后触发，订阅方可上传。</summary>
        public static event EventHandler Changed;

        /// <summary>启动时调用一次：如果存在自定义强调色则覆盖应用资源。</summary>
        public static void EnsureInitialized()
        {
            if (_initialized)
                return;

            _initialized = true;
            var dispatcher = Window.Current?.Dispatcher;
            Accessibility.HighContrastChanged += (sender, args) =>
            {
                if (dispatcher != null) _ = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    RemoveOverrides();
                    ApplyStoredAccent();
                    RefreshThemeResources();
                    Changed?.Invoke(null, EventArgs.Empty);
                });
            };
            ApplyStoredAccent();
        }

        public static bool HasCustomAccent()
        {
            return !string.IsNullOrWhiteSpace(GetAccentHex());
        }

        /// <summary>自定义强调色 #RRGGBB；未自定义时返回 null（跟随系统）。</summary>
        public static string GetAccentHex()
        {
            try
            {
                return ApplicationData.Current.LocalSettings.Values[AccentKey] as string;
            }
            catch
            {
                return null;
            }
        }

        public static bool SetAccent(string hex)
        {
            if (!TryParseColor(hex, out Color color))
                return false;

            try
            {
                ApplicationData.Current.LocalSettings.Values[AccentKey] = ToHex(color);
                ApplicationData.Current.LocalSettings.Values[ModeKey] = "custom";
            }
            catch
            {
            }

            ApplyAccent(color);
            RefreshThemeResources();
            Changed?.Invoke(null, EventArgs.Empty);
            return true;
        }

        /// <summary>恢复跟随系统强调色。</summary>
        public static void ResetToSystem()
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values[ModeKey] = "system";
                if (ApplicationData.Current.LocalSettings.Values.ContainsKey(AccentKey))
                    ApplicationData.Current.LocalSettings.Values.Remove(AccentKey);
            }
            catch
            {
            }

            RemoveOverrides();
            RefreshThemeResources();
            Changed?.Invoke(null, EventArgs.Empty);
        }

        public static Color GetCurrentAccentColor()
        {
            if (TryParseColor(GetAccentHex(), out Color custom))
                return custom;
            if (!IsUsingSystemAccent && TryParseColor(DefaultAccentHex, out Color appDefault))
                return appDefault;

            try
            {
                if (Application.Current.Resources["SystemAccentColor"] is Color systemAccent)
                    return systemAccent;
            }
            catch
            {
            }

            return Color.FromArgb(255, 0, 120, 215);
        }

        // 云同步预留：序列化本机强调色设置供未来同步服务使用。
        public static string ExportToSyncJson()
        {
            return JsonConvert.SerializeObject(new AccentSyncPayload { Accent = GetAccentHex(), Mode = IsUsingSystemAccent ? "system" : HasCustomAccent() ? "custom" : "default" });
        }

        // 云同步预留：远端拉取后写入本机。
        public static bool TryImportFromSyncJson(string json)
        {
            try
            {
                var payload = JsonConvert.DeserializeObject<AccentSyncPayload>(json);
                if (payload == null)
                    return false;

                if (string.IsNullOrWhiteSpace(payload.Accent))
                {
                    if (payload.Mode == "default") ResetToDefault();
                    else ResetToSystem();
                    return true;
                }

                return SetAccent(payload.Accent);
            }
            catch
            {
                return false;
            }
        }

        public static void ResetToDefault()
        {
            ApplicationData.Current.LocalSettings.Values.Remove(AccentKey);
            ApplicationData.Current.LocalSettings.Values[ModeKey] = "default";
            ApplyStoredAccent();
            RefreshThemeResources();
            Changed?.Invoke(null, EventArgs.Empty);
        }

        private static void ApplyStoredAccent()
        {
            if (IsUsingSystemAccent) return;
            ApplyAccent(GetCurrentAccentColor());
        }

        private static void ApplyAccent(Color accent)
        {
            if (Accessibility.HighContrast) { RemoveOverrides(); return; }
            try
            {
                var resources = Application.Current.Resources;
                var baseColor = Color.FromArgb(255, accent.R, accent.G, accent.B);

                SetResource(resources, "SystemAccentColor", baseColor);
                SetResource(resources, "SystemAccentColorLight1", Blend(baseColor, Colors.White, 0.20));
                SetResource(resources, "SystemAccentColorLight2", Blend(baseColor, Colors.White, 0.40));
                SetResource(resources, "SystemAccentColorLight3", Blend(baseColor, Colors.White, 0.60));
                SetResource(resources, "SystemAccentColorDark1", Blend(baseColor, Colors.Black, 0.20));
                SetResource(resources, "SystemAccentColorDark2", Blend(baseColor, Colors.Black, 0.40));
                SetResource(resources, "SystemAccentColorDark3", Blend(baseColor, Colors.Black, 0.60));

                SetResource(resources, "SystemControlHighlightAccentBrush", new SolidColorBrush(baseColor));
                SetResource(resources, "SystemControlHighlightAltAccentBrush", new SolidColorBrush(baseColor));
                SetResource(resources, "SystemControlForegroundAccentBrush", new SolidColorBrush(baseColor));
                SetResource(resources, "SystemControlBackgroundAccentBrush", new SolidColorBrush(baseColor));
                SetResource(resources, "SystemControlHighlightListAccentLowBrush", new SolidColorBrush(Color.FromArgb(0x66, baseColor.R, baseColor.G, baseColor.B)));
                SetResource(resources, "SystemControlHighlightListAccentMediumBrush", new SolidColorBrush(Color.FromArgb(0x99, baseColor.R, baseColor.G, baseColor.B)));
                SetResource(resources, "SystemControlHighlightListAccentHighBrush", new SolidColorBrush(Color.FromArgb(0xCC, baseColor.R, baseColor.G, baseColor.B)));

                foreach (var entry in ControlAccentResourceKeys)
                    SetResource(resources, entry.Key, new SolidColorBrush(Color.FromArgb(entry.Alpha, baseColor.R, baseColor.G, baseColor.B)));
                Color selectionColor = Blend(baseColor, Colors.Black, 0.32);
                var selection = new SolidColorBrush(selectionColor);
                SetResource(resources, "RAI_SelectionBackgroundBrush", selection);
                SetResource(resources, "RAI_SelectionForegroundBrush", new SolidColorBrush(ContrastForeground(selectionColor)));
                SetResource(resources, "TextControlSelectionHighlightColor", selection);
                var text = new SolidColorBrush(ContrastForeground(baseColor));
                foreach (string key in AccentForegroundKeys) SetResource(resources, key, text);
            }
            catch
            {
            }
        }

        private static void RemoveOverrides()
        {
            try
            {
                var resources = Application.Current.Resources;
                foreach (string key in ColorResourceKeys)
                    resources.Remove(key);
                foreach (string key in BrushResourceKeys)
                    resources.Remove(key);
                foreach (var entry in ControlAccentResourceKeys)
                    resources.Remove(entry.Key);
                foreach (string key in AccentForegroundKeys) resources.Remove(key);
                resources.Remove("RAI_SelectionBackgroundBrush");
                resources.Remove("RAI_SelectionForegroundBrush");
            }
            catch
            {
            }
        }

        /// <summary>刷新已加载页面中的 ThemeResource：瞬时切换主题并还原，强制重新求值。</summary>
        private static void RefreshThemeResources()
        {
            try
            {
                if (!(Window.Current?.Content is FrameworkElement root))
                    return;

                ElementTheme current = root.RequestedTheme;
                root.RequestedTheme = current == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                root.RequestedTheme = current;
            }
            catch
            {
            }
        }

        private static void SetResource(ResourceDictionary resources, string key, object value)
        {
            resources[key] = value;
        }

        private static Color Blend(Color from, Color to, double amount)
        {
            return Color.FromArgb(255,
                (byte)Math.Round(from.R + (to.R - from.R) * amount),
                (byte)Math.Round(from.G + (to.G - from.G) * amount),
                (byte)Math.Round(from.B + (to.B - from.B) * amount));
        }

        public static bool TryParseColor(string value, out Color color)
        {
            color = Colors.Transparent;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string text = value.Trim().TrimStart('#');
            if (text.Length != 6 && text.Length != 8)
                return false;
            if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint raw))
                return false;

            byte a = text.Length == 8 ? (byte)(raw >> 24) : (byte)255;
            byte r = (byte)(raw >> 16);
            byte g = (byte)(raw >> 8);
            byte b = (byte)raw;
            color = Color.FromArgb(a, r, g, b);
            return true;
        }

        public static string ToHex(Color color)
        {
            return "#" + color.R.ToString("X2", CultureInfo.InvariantCulture) +
                color.G.ToString("X2", CultureInfo.InvariantCulture) +
                color.B.ToString("X2", CultureInfo.InvariantCulture);
        }

        private static readonly string[] AccentForegroundKeys = {
            "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed",
            "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed"
        };
        private static double Linear(byte component)
        {
            double value = component / 255.0;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        internal static Color ContrastForeground(Color background)
        {
            double luminance = .2126 * Linear(background.R) + .7152 * Linear(background.G) + .0722 * Linear(background.B);
            return luminance > .179 ? Colors.Black : Colors.White;
        }

        private sealed class AccentSyncPayload
        {
            [JsonProperty("accent")]
            public string Accent { get; set; }
            [JsonProperty("mode")]
            public string Mode { get; set; }
        }
    }
}
