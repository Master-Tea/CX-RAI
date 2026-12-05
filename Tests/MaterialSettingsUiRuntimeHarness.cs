using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Windows.Storage
{
    public static class ApplicationData
    {
        public static readonly State Current = new State();
        public sealed class State { public readonly Settings LocalSettings = new Settings(); }
        public sealed class Settings { public readonly ValueStore Values = new ValueStore(); }
        public sealed class ValueStore : Dictionary<string, object>
        {
            public readonly List<string> Writes = new List<string>();
            public new object this[string key]
            {
                get { object value; return TryGetValue(key, out value) ? value : null; }
                set { Writes.Add(key); base[key] = value; }
            }
            public new bool Remove(string key) { Writes.Add("remove:" + key); return base.Remove(key); }
        }
    }
}
namespace Windows.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public class RoutedEventArgs : EventArgs { }
    public class FrameworkElement
    {
        public bool IsEnabled = true;
        public Visibility Visibility;
        public string AutomationName;
    }
    public sealed class DispatcherTimer
    {
        public TimeSpan Interval;
        public bool IsEnabled;
        public int Starts, Stops, Fires;
        public event EventHandler<object> Tick;
        public void Start() { IsEnabled = true; Starts++; }
        public void Stop() { IsEnabled = false; Stops++; }
        public void Fire() { if (!IsEnabled) return; Fires++; Tick?.Invoke(this, null); }
    }
}
namespace Windows.UI.Xaml.Controls.Primitives
{
    public class RangeBaseValueChangedEventArgs : EventArgs { public double NewValue, OldValue; }
}
namespace Windows.UI.Xaml.Controls
{
    public class SelectionChangedEventArgs : EventArgs { }
    public sealed class ComboBoxItem : FrameworkElement { public object Tag; }
    public sealed class ComboBox : FrameworkElement
    {
        public readonly List<object> Items = new List<object>();
        private object _selected;
        public event EventHandler<SelectionChangedEventArgs> SelectionChanged;
        public object SelectedItem
        {
            get { return _selected; }
            set { if (ReferenceEquals(value, _selected)) return; _selected = value; SelectionChanged?.Invoke(this, new SelectionChangedEventArgs()); }
        }
        public bool UserSelect(ComboBoxItem item)
        { if (!IsEnabled || !item.IsEnabled) return false; SelectedItem = item; return true; }
    }
    public sealed class Slider : FrameworkElement
    {
        private double _value;
        public event EventHandler<RangeBaseValueChangedEventArgs> ValueChanged;
        public double Value
        {
            get { return _value; }
            set { if (value == _value) return; double old = _value; _value = value; ValueChanged?.Invoke(this, new RangeBaseValueChangedEventArgs { OldValue = old, NewValue = value }); }
        }
        public bool UserSet(double value) { if (!IsEnabled) return false; Value = value; return true; }
    }
    public sealed class Button : FrameworkElement { }
    public sealed class StackPanel : FrameworkElement { }
    public sealed class TextBlock : FrameworkElement { public string Text = ""; }
}
namespace Windows.UI.Xaml.Automation
{
    public static class AutomationProperties
    { public static void SetName(FrameworkElement element, string name) { element.AutomationName = name; } }
}
namespace CX_RAI.Services
{
    public static class DeviceCompatibilityService { public static bool IsWindowsMobile; }
    public static class UiStyleService { public static bool IsMdl2 = true; }
    public static class UiText { public static string Get(string chinese, string english, string traditional) { return english; } }
    public static class MaterialEffectService
    {
        public static readonly HashSet<string> Supported = new HashSet<string>();
        public static bool HighContrast, IsEnabled = true, UsesCompatibilityTexture;
        public static int Previews, Completes;
        public static string PreviewKind;
        public static double PreviewBlur, PreviewTransparency, PreviewDimming;
        public static bool IsEnabledFor(bool sidebar) { return IsEnabled; }
        public static bool UsesCompatibilityTextureFor(bool sidebar) { return UsesCompatibilityTexture; }
        public static bool IsKindSupported(string kind) { return Supported.Contains(kind); }
        public static bool IsBlurAdjustable(string kind) { return !UsesCompatibilityTexture && kind != "acrylic" && kind != "off" && Supported.Contains(kind); }
        public static bool IsHighContrastActive() { return HighContrast; }
        public static void PreviewAppearance(string kind, double blur, double transparency, double dimming, bool sidebar = false)
        { Previews++; PreviewKind = kind; PreviewBlur = blur; PreviewTransparency = transparency; PreviewDimming = dimming; }
        public static void CompleteAppearancePreview() { Completes++; PreviewKind = null; }
        public static void Reset()
        {
            Supported.Clear(); foreach (string kind in new[] { "acrylic", "mica", "native", "gaussian", "off" }) Supported.Add(kind);
            HighContrast = false; IsEnabled = true; UsesCompatibilityTexture = false; Previews = 0; Completes = 0; PreviewKind = null;
        }
    }
    public static class BackgroundPersonalizationService
    {
        public static int AcrylicWrites, BlurWrites;
        public static void SetSidebarAcrylicTransparency(double value) { AcrylicWrites++; }
        public static Task SetBackgroundBlurRadiusAsync(int value) { BlurWrites++; return Task.CompletedTask; }
        public static int GetBackgroundBlurRadius() { return 0; }
    }
}
namespace CX_RAI.Views
{
    public sealed partial class SettingsPersonalizationPage
    {
        internal readonly ComboBox MaterialEffectModeComboBox = new ComboBox(), MaterialAreaComboBox = new ComboBox();
        internal readonly StackPanel DesktopVisualEffectsPanel = new StackPanel(), Windows11VisualEffectsPanel = new StackPanel(),
            SidebarAcrylicPanel = new StackPanel(), MaterialAppearancePanel = new StackPanel();
        internal readonly Slider MaterialBlurSlider = new Slider(), MaterialTransparencySlider = new Slider(),
            MaterialDimmingSlider = new Slider(), BackgroundBlurSlider = new Slider();
        internal readonly Button ResetMaterialAppearanceButton = new Button();
        internal readonly TextBlock MaterialEffectDescription = new TextBlock(), MaterialAppearanceDescription = new TextBlock(),
            MaterialBlurValueText = new TextBlock(), MaterialLiveBlurLabel = new TextBlock(), MaterialWallpaperBlurLabel = new TextBlock(),
            MaterialLiveBlurStatus = new TextBlock(), MaterialTransparencyValueText = new TextBlock(), MaterialDimmingValueText = new TextBlock(),
            MaterialBlurHeading = new TextBlock { Text = "Blur" }, MaterialTransparencyHeading = new TextBlock { Text = "Transparency" },
            MaterialDimmingHeading = new TextBlock { Text = "Dimming" }, BackgroundBlurValueText = new TextBlock(), BackgroundImageStatusText = new TextBlock();
        internal SettingsPersonalizationPage()
        {
            InitializeMaterialXamlForTest();
            _isAccentControlsReady = true;
            _materialSidebar = false; _pendingMaterialSidebar = false;
            MaterialAreaComboBox.SelectionChanged += MaterialAreaComboBox_SelectionChanged;
            MaterialEffectModeComboBox.SelectionChanged += MaterialEffectModeComboBox_SelectionChanged;
            MaterialBlurSlider.ValueChanged += MaterialAppearanceSlider_ValueChanged;
            MaterialTransparencySlider.ValueChanged += MaterialAppearanceSlider_ValueChanged;
            MaterialDimmingSlider.ValueChanged += MaterialAppearanceSlider_ValueChanged;
            _pendingAcrylicTransparency = 0; _pendingBackgroundBlurRadius = 0;
            _isNavigatedAway = false;
        }
        internal void Area(bool sidebar) { MaterialAreaComboBox.SelectedItem = new ComboBoxItem { Tag = sidebar ? "sidebar" : "content" }; }
        internal void Load() { LoadDesktopVisualEffectsSettings(); }
        internal bool HasPending => _hasPendingMaterialAppearance;
        internal bool BackgroundLoading => _isLoadingBackground;
        internal string PendingKind => _pendingMaterialKind;
        internal DispatcherTimer Timer => _visualSettingsDebounceTimer;
        internal string SelectedKind => (MaterialEffectModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        internal ComboBoxItem Item(string kind) => MaterialEffectModeComboBox.Items.Cast<ComboBoxItem>().Single(item => item.Tag as string == kind);
        internal bool Select(string kind) { return MaterialEffectModeComboBox.UserSelect(Item(kind)); }
        internal void ForceSelect(string kind) { MaterialEffectModeComboBox.SelectedItem = Item(kind); }
        internal void Drag(double blur, double transparency, double dimming)
        { MaterialBlurSlider.UserSet(blur); MaterialTransparencySlider.UserSet(transparency); MaterialDimmingSlider.UserSet(dimming); }
        internal void Fire() { _visualSettingsDebounceTimer?.Fire(); }
        internal void Commit() { CommitPendingMaterialAppearance(); }
        internal void Reset() { ResetMaterialAppearanceButton_Click(null, new RoutedEventArgs()); }
        internal Task Leave()
        { _isNavigatedAway = true; _visualSettingsDebounceTimer?.Stop(); return CommitPendingVisualSettingsAsync(); }
    }
}
internal static class MaterialSettingsUiRunner
{
    private static int assertions;
    private static Windows.Storage.ApplicationData.ValueStore Values => Windows.Storage.ApplicationData.Current.LocalSettings.Values;
    private static void Assert(bool condition, string message)
    { assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static bool Near(double a, double b) => Math.Abs(a - b) < .000001;
    private static SettingsPersonalizationPage Fresh(string kind = "native", bool mobile = false)
    {
        Values.Clear(); DeviceCompatibilityService.IsWindowsMobile = mobile; UiStyleService.IsMdl2 = true;
        MaterialEffectService.Reset();
        if (kind != null) ServerConfig.SetMaterialKind(kind);
        ServerConfig.GetMaterialDimming("native");
        var page = new SettingsPersonalizationPage();
        Values.Writes.Clear(); page.Load();
        Assert(!page.HasPending && page.Timer == null && MaterialEffectService.Previews == 0 && MaterialEffectService.Completes == 0 && Values.Writes.Count == 0,
            "Load generated pending writes or material preview");
        Assert(page.MaterialEffectModeComboBox.IsEnabled && page.DesktopVisualEffectsPanel.Visibility == Visibility.Visible &&
            page.Windows11VisualEffectsPanel.Visibility == Visibility.Collapsed && page.SidebarAcrylicPanel.Visibility == Visibility.Collapsed,
            "Load hid the selector or retained conflicting legacy switches");
        return page;
    }
    public static int Main()
    {
        try { return Run(); }
        catch (Exception error) { Console.WriteLine("FAIL after " + assertions + " UI assertions: " + error.Message); return 1; }
    }
    private static int Run()
    {
        var page = Fresh();
        Assert(page.SelectedKind == "native" && page.MaterialBlurSlider.IsEnabled && page.MaterialTransparencySlider.IsEnabled && page.MaterialDimmingSlider.IsEnabled,
            "Native controls were not loaded from the selected kind");
        ServerConfig.SetMaterialAppearance("native", 47.8, .62, .19);
        Values.Writes.Clear(); page.Load();
        Assert(!page.HasPending && page.Timer == null && MaterialEffectService.Previews == 0 && Values.Writes.Count == 0,
            "Load generated pending writes or material preview");
        double old = ServerConfig.GetMaterialBlurAmount("native");
        Values.Writes.Clear();
        page.Drag(65.2, 81.2, 12.1);
        Assert(page.HasPending && page.PendingKind == "native" && Values.Writes.Count == 0 && ServerConfig.GetMaterialBlurAmount("native") == old,
            "Dragging did not defer and capture the original kind");
        Assert(MaterialEffectService.PreviewKind == "native" && Near(MaterialEffectService.PreviewBlur, 65.2) &&
            Near(MaterialEffectService.PreviewTransparency, .812) && Near(MaterialEffectService.PreviewDimming, .121), "Preview lost fractional slider values");
        Assert(page.Timer.Interval == TimeSpan.FromMilliseconds(220) && page.Timer.Starts == 3 && page.Timer.IsEnabled,
            "Slider events did not restart the actual debounce timer");
        page.Fire();
        Assert(!page.HasPending && !page.Timer.IsEnabled && ServerConfig.GetMaterialBlurAmount("native") == 65.2 &&
            Near(ServerConfig.GetMaterialTransparency("native"), .812) && Near(ServerConfig.GetMaterialDimming("native"), .121), "Debounce did not commit the captured values");
        Values.Writes.Clear(); page.Fire(); page.Commit();
        Assert(Values.Writes.Count == 0, "A completed debounce committed twice");

        page = Fresh();
        ServerConfig.SetMaterialAppearance("mica", 7, .4, .2);
        page.Drag(52.4, 73.6, 18.2);
        Values.Writes.Clear();
        Assert(page.Select("mica"), "Supported Mica selection was disabled");
        Assert(ServerConfig.GetMaterialBlurAmount("native") == 52.4 && Near(ServerConfig.GetMaterialTransparency("native"), .736),
            "Switching kind failed to commit the old kind first");
        int parameterWrite = Values.Writes.IndexOf("RAI_Material_native_Blur"), kindWrite = Values.Writes.IndexOf("RAI_MaterialKind");
        Assert(parameterWrite >= 0 && kindWrite > parameterWrite && !page.HasPending && page.SelectedKind == "mica",
            "The kind changed before its pending parameters were committed");
        Assert(ServerConfig.GetMaterialBlurAmount("mica") == 7 && page.MaterialBlurSlider.Value == 7 && Near(page.MaterialTransparencySlider.Value, 40),
            "Switch loaded the old kind's pending values over the new kind");
        Values.Writes.Clear(); page.Fire();
        Assert(Values.Writes.Count == 0, "Late switch debounce wrote another kind's parameters");

        page = Fresh();
        ServerConfig.SetMaterialAppearance("mica", 8, .42, .24);
        page.Drag(43.8, 64.2, 15.9);
        ServerConfig.SetMaterialKind("mica");
        page.Fire();
        Assert(ServerConfig.GetMaterialBlurAmount("native") == 43.8 && ServerConfig.GetMaterialBlurAmount("mica") == 8,
            "Deferred commit used the new global kind instead of its captured kind");

        page = Fresh();
        ServerConfig.SetMaterialAppearance("native", 66, .8, .4);
        ServerConfig.SetMaterialAppearance("mica", 9, .43, .21);
        page.Load(); page.Drag(74.3, 91.4, 32.5); page.Reset(); page.Fire();
        Assert(!page.HasPending && ServerConfig.GetMaterialKind() == "native" && !ServerConfig.HasCustomMaterialAppearance("native") &&
            ServerConfig.GetMaterialBlurAmount("native") == 30 && ServerConfig.GetMaterialTransparency("native") == .32,
            "Reset resurrected pending parameters or changed the selected kind");
        Assert(ServerConfig.GetMaterialBlurAmount("mica") == 9 && Near(ServerConfig.GetMaterialTransparency("mica"), .43),
            "Reset changed another kind's saved parameters");
        Assert(page.MaterialBlurSlider.Value == 30 && page.MaterialTransparencySlider.Value == 32, "Reset did not reload the current kind's defaults");

        page = Fresh("off");
        ServerConfig.SetMaterialAppearance("native", 77, .9, .5);
        page.Reset(); page.Drag(10, 50, 20); page.Fire();
        Assert(ServerConfig.GetMaterialKind() == "off" && ServerConfig.GetMaterialEffectMode() == "off" && !page.HasPending &&
            ServerConfig.GetMaterialBlurAmount("native") == 77 && page.MaterialAppearancePanel.Visibility == Visibility.Collapsed,
            "Reset or hidden sliders enabled off or changed another kind");

        page = Fresh("acrylic");
        Assert(!page.MaterialBlurSlider.IsEnabled && page.MaterialTransparencySlider.IsEnabled && page.MaterialDimmingSlider.IsEnabled &&
            page.MaterialBlurValueText.Text == "System controlled" && page.MaterialWallpaperBlurLabel.Visibility == Visibility.Collapsed,
            "Native Acrylic blur is adjustable or its transparency/dimming were disabled");
        Assert(!page.MaterialBlurSlider.UserSet(100) && page.MaterialBlurSlider.Value == 30, "Disabled Acrylic radius accepted a user drag");
        page.Drag(100, 79.6, 24.3); page.Fire();
        Assert(ServerConfig.GetMaterialBlurAmount("acrylic") == 30 && Near(ServerConfig.GetMaterialTransparency("acrylic"), .796) &&
            Near(ServerConfig.GetMaterialDimming("acrylic"), .243), "Acrylic editable controls lost their own parameters");
        Assert(!string.IsNullOrEmpty(page.MaterialBlurSlider.AutomationName) && page.MaterialTransparencySlider.AutomationName == "Transparency",
            "Material settings lost their accessible control names");

        page = Fresh(null);
        Values["RAI_SidebarAcrylicEnabled"] = false;
        Assert(!ServerConfig.HasExplicitMaterialKind() && !ServerConfig.HasCustomMaterialAppearance("acrylic"),
            "Default MDL2 was already marked as a new material choice");
        page.Drag(100, 82.4, 17.2);
        Assert(page.HasPending && page.PendingKind == "acrylic" && MaterialEffectService.PreviewKind == "acrylic",
            "Default MDL2 Acrylic controls failed to preview their own parameters");
        page.Fire();
        Assert(!ServerConfig.HasExplicitMaterialKind() && ServerConfig.HasCustomMaterialAppearance("acrylic") &&
            Near(ServerConfig.GetMaterialTransparency("acrylic"), .824) && !(bool)Values["RAI_SidebarAcrylicEnabled"],
            "Acrylic commit lost its new parameters or rewrote the old sidebar preference");
        page.Reset();
        Assert(!ServerConfig.HasExplicitMaterialKind() && !ServerConfig.HasCustomMaterialAppearance("acrylic") &&
            ServerConfig.GetMaterialKind() == "acrylic" && !(bool)Values["RAI_SidebarAcrylicEnabled"],
            "Reset could not return the default MDL2 sidebar to legacy policy");

        page = Fresh();
        MaterialEffectService.Supported.Remove("mica"); MaterialEffectService.Supported.Remove("gaussian"); page.Load();
        Assert(!page.Item("mica").IsEnabled && !page.Item("gaussian").IsEnabled && page.Item("native").IsEnabled && page.Item("off").IsEnabled,
            "Unsupported choices were removed or left enabled");
        Values.Writes.Clear(); int previewBefore = MaterialEffectService.Previews;
        Assert(!page.Select("mica") && ServerConfig.GetMaterialKind() == "native", "Disabled choice changed persisted kind");
        page.ForceSelect("mica");
        Assert(ServerConfig.GetMaterialKind() == "native" && Values.Writes.Count == 0 && MaterialEffectService.Previews == previewBefore,
            "Unsupported selection handler changed material settings");
        ServerConfig.SetMaterialKind("mica"); page.Load();
        Assert(page.SelectedKind == "mica" && !page.Item("mica").IsEnabled && !page.MaterialBlurSlider.IsEnabled &&
            !page.MaterialTransparencySlider.IsEnabled && !page.MaterialDimmingSlider.IsEnabled &&
            page.MaterialLiveBlurStatus.Visibility == Visibility.Visible && page.MaterialLiveBlurStatus.Text.Contains("solid"),
            "Restored unsupported selection hid its fallback or enabled unusable sliders");

        page = Fresh("native");
        MaterialEffectService.UsesCompatibilityTexture = true; page.Load();
        Assert(!page.MaterialBlurSlider.IsEnabled && page.MaterialTransparencySlider.IsEnabled && page.MaterialDimmingSlider.IsEnabled,
            "Compatibility texture exposed live blur or disabled its editable tint controls");
        Assert(page.MaterialBlurValueText.Text == "Compatible texture" && page.MaterialLiveBlurLabel.Text == "Compatible texture" &&
            page.MaterialWallpaperBlurLabel.Visibility == Visibility.Collapsed && page.MaterialLiveBlurStatus.Visibility == Visibility.Visible &&
            page.MaterialLiveBlurStatus.Text.Contains("App-local compatibility effects are active") &&
            page.MaterialAppearanceDescription.Text.Contains("does not sample the desktop or provide live backdrop blur"),
            "Compatibility texture did not explain its app-local appearance and live blur limit");
        Assert(!page.MaterialBlurSlider.UserSet(100), "Compatibility texture accepted a disabled blur drag");
        page.Drag(100, 76.4, 23.7); page.Fire();
        Assert(ServerConfig.GetMaterialBlurAmount("native") == 30 && Near(ServerConfig.GetMaterialTransparency("native"), .764) &&
            Near(ServerConfig.GetMaterialDimming("native"), .237), "Compatibility texture lost its editable tint parameters");

        page = Fresh(null, true);
        MaterialEffectService.Supported.Clear(); MaterialEffectService.Supported.Add("off"); page.Load();
        Assert(ServerConfig.GetMaterialKind() == "off" && page.SelectedKind == "off" && page.MaterialEffectModeComboBox.IsEnabled && page.Item("off").IsEnabled,
            "WP default off hid the usable selector or enabled material");
        Assert(!page.ResetMaterialAppearanceButton.IsEnabled && page.MaterialAppearancePanel.Visibility == Visibility.Collapsed,
            "WP default displayed active blur controls");

        page = Fresh("native");
        MaterialEffectService.HighContrast = true; page.Load();
        Assert(page.MaterialLiveBlurStatus.Text.Contains("High contrast"), "High contrast fallback was not explained");
        MaterialEffectService.HighContrast = false; MaterialEffectService.IsEnabled = false; page.Load();
        Assert(page.MaterialLiveBlurStatus.Text.Contains("System transparency"), "System transparency fallback was not explained");

        page = Fresh("native");
        page.Drag(58.7, 67.5, 11.3); page.Leave().GetAwaiter().GetResult();
        Assert(!page.HasPending && !page.Timer.IsEnabled && ServerConfig.GetMaterialBlurAmount("native") == 58.7,
            "Leaving settings dropped pending material values");

        Values.Clear(); UiStyleService.IsMdl2 = false; DeviceCompatibilityService.IsWindowsMobile = false;
        MaterialEffectService.Reset(); ServerConfig.SetLegacyMicaForTest(false);
        Values["RAI_MaterialEffectMode"] = "on"; Values["RAI_MaterialBlurAmount"] = 63.5;
        Values["RAI_MaterialTransparency"] = .72; Values["RAI_MaterialDimming"] = .16;
        page = new SettingsPersonalizationPage(); page.Load();
        Assert(page.SelectedKind == "off" && page.MaterialAppearancePanel.Visibility == Visibility.Collapsed && !page.HasPending,
            "Upgrade with legacy Current Mica off exposed dead sliders instead of off");
        page.Select("native");
        Assert(ServerConfig.HasExplicitMaterialKind() && page.MaterialBlurSlider.IsEnabled && page.MaterialBlurSlider.Value == 63.5 &&
            Near(page.MaterialTransparencySlider.Value, 72), "Reselecting after legacy Current off lost the old independent parameters");
        page.Drag(37.6, 83.2, 21.4); page.Fire();
        Assert(ServerConfig.GetMaterialKind() == "native" && ServerConfig.GetMaterialBlurAmount("native") == 37.6,
            "Sliders did not remain enabled and persisted after legacy Current off was replaced");
        page.Reset();
        Assert(ServerConfig.GetMaterialKind() == "native" && page.MaterialBlurSlider.IsEnabled && !ServerConfig.HasCustomMaterialAppearance("native"),
            "Reset let the hidden Current switch disable the explicit new kind");

        page = Fresh("native");
        for (int i = 0; i < 120; i++)
        {
            string kind = new[] { "native", "mica", "gaussian" }[i % 3];
            Assert(page.Select(kind), "Stress selection failed");
            double radius = 1 + i % 99, transparency = 20 + i % 70, dimming = i % 45;
            page.Drag(radius, transparency, dimming);
            string nextKind = new[] { "native", "mica", "gaussian" }[(i + 1) % 3];
            page.Select(nextKind); page.Fire();
            Assert(ServerConfig.GetMaterialBlurAmount(kind) == radius && Near(ServerConfig.GetMaterialTransparency(kind), transparency / 100) &&
                Near(ServerConfig.GetMaterialDimming(kind), dimming / 100), "Rapid switch cross-wrote type parameters");
            Assert(!page.HasPending, "Rapid switch retained a stale pending write");
        }
        var scoped = Fresh();
        ServerConfig.SetMaterialAppearance("native", 41, .57, .1);
        scoped.Area(true); scoped.Select("gaussian"); scoped.Drag(65, 73, 24); scoped.Fire();
        Assert(ServerConfig.GetMaterialKind() == "native" && Near(ServerConfig.GetMaterialBlurAmount("native"),41), "Sidebar edit changed content kind or appearance");
        Assert(ServerConfig.GetMaterialKind(true) == "gaussian" && Near(ServerConfig.GetMaterialBlurAmount("gaussian",true),65), "Sidebar parameters were not independently persisted");
        scoped.Drag(72, 64, 13); scoped.Area(false);
        Assert(Near(ServerConfig.GetMaterialBlurAmount("gaussian",true),72), "Region switch lost deferred sidebar edits");
        scoped.Select("off"); scoped.Area(true);
        Assert(scoped.SelectedKind == "gaussian" && Near(scoped.MaterialBlurSlider.Value,72), "Content off erased the sidebar selection");
        Console.WriteLine("PASS: compiled production material settings methods and production preferences; assertions=" + assertions);
        Console.WriteLine("LIMIT: event/timer doubles model reentrancy and persistence; no native XAML pixels or installed settings are used");
        return 0;
    }
}
