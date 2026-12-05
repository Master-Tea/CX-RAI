using System;
using System.Collections.Generic;

using DependencyObject = Windows.UI.Xaml.DependencyObject;
using FrameworkElement = Windows.UI.Xaml.FrameworkElement;
using Brush = Windows.UI.Xaml.Media.Brush;
using Counters = MicaSurfaceHarness.Counters;

namespace MicaSurfaceHarness
{
    public static class Counters
    {
        public static int VisualTreeQueries;
        public static int PopupQueries;
        public static int BrushAssignments;
        public static int SolidBrushCreations;

        public static void Reset()
        {
            VisualTreeQueries = 0;
            PopupQueries = 0;
            BrushAssignments = 0;
            SolidBrushCreations = 0;
        }
    }

    public static class TestTree
    {
        public static void AddChild(DependencyObject parent, DependencyObject child)
        {
            var element = parent as FrameworkElement;
            if (element == null) throw new InvalidOperationException("Only FrameworkElement fixtures can own visual children.");
            element.VisualChildren.Add(child);
            child.VisualParent = parent;
        }
    }
}

namespace Windows.Foundation
{
    public delegate void TypedEventHandler<in TSender, in TArgs>(TSender sender, TArgs args);

    public interface IAsyncAction { bool IsCompleted { get; } }
    public interface IAsyncOperation<TResult> { bool IsCompleted { get; } TResult GetResults(); global::System.Runtime.CompilerServices.TaskAwaiter<TResult> GetAwaiter(); }
}

namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static bool CompositionBrushSupported = true;
        public static bool AcrylicSupported = true;
        public static bool ActualThemeSupported = true;
        public static bool ActualThemeEventSupported = true;
        public static bool HostBackdropSupported = true, WallpaperSupported = true, VisualSurfaceSupported = true;
        public static bool IsPropertyPresent(string typeName, string propertyName)
        {
            return typeName != "Windows.UI.Xaml.FrameworkElement" || propertyName != "ActualTheme" || ActualThemeSupported;
        }
        public static bool IsTypePresent(string typeName)
        {
            if (typeName.EndsWith(".XamlCompositionBrushBase")) return CompositionBrushSupported;
            if (typeName.EndsWith(".AcrylicBrush")) return AcrylicSupported;
            return true;
        }
        public static bool IsMethodPresent(string typeName, string methodName)
        {
            if (methodName == "CreateHostBackdropBrush") return HostBackdropSupported;
            if (methodName == "TryCreateBlurredWallpaperBackdropBrush") return WallpaperSupported;
            if (methodName == "CreateVisualSurface") return VisualSurfaceSupported;
            return true;
        }
        public static bool IsEventPresent(string typeName, string eventName)
        {
            return typeName != "Windows.UI.Xaml.FrameworkElement" || eventName != "ActualThemeChanged" || ActualThemeEventSupported;
        }
    }
}

namespace Windows.UI.Composition
{
    public sealed class CompositionCapabilities
    {
        public static bool EffectsSupported = true;
        public static CompositionCapabilities GetForCurrentView() { return new CompositionCapabilities(); }
        public bool AreEffectsSupported() { return EffectsSupported; }
    }
}

namespace Windows.UI.Core
{
    public sealed class CoreWindowEventArgs : EventArgs { }
}

namespace Windows.System.Profile
{
    public static class AnalyticsInfo
    {
        public static class VersionInfo
        {
            public static string DeviceFamily { get { return "Windows.Desktop"; } }
        }
    }
}

namespace Windows.UI
{
    public struct Color
    {
        public byte A; public byte R; public byte G; public byte B;

        public static Color FromArgb(byte a, byte r, byte g, byte b)
        {
            return new Color { A = a, R = r, G = g, B = b };
        }

        public override string ToString()
        {
            return "#" + A.ToString("X2") + R.ToString("X2") + G.ToString("X2") + B.ToString("X2");
        }
    }

    public static class Colors
    {
        public static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);
        public static readonly Color White = Color.FromArgb(255, 255, 255, 255);
        public static readonly Color Black = Color.FromArgb(255, 0, 0, 0);
    }
}

namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low = 0, Normal = 1, High = 2 }
    public enum CoreWindowActivationState { Deactivated = 0, CodeActivated = 1, PointerActivated = 2 }
    public delegate void DispatchedHandler();

    public sealed class CoreDispatcher
    {
        private readonly Queue<DispatchedHandler> _queue = new Queue<DispatchedHandler>();
        public bool HasThreadAccess { get { return true; } }
        public bool ThrowOnDispatch;
        public bool RejectDispatch;
        public bool FaultAsync;
        public int DispatchAttempts { get; private set; }
        public int PendingCount { get { return _queue.Count; } }

        public Windows.Foundation.IAsyncAction RunAsync(CoreDispatcherPriority priority, DispatchedHandler callback)
        {
            DispatchAttempts++;
            if (ThrowOnDispatch) throw new InvalidOperationException("Dispatcher closed");
            if (!RejectDispatch && !FaultAsync) _queue.Enqueue(callback);
            return new FakeAsyncAction();
        }

        public Windows.Foundation.IAsyncOperation<bool> TryRunAsync(CoreDispatcherPriority priority, DispatchedHandler callback)
        {
            DispatchAttempts++;
            if (ThrowOnDispatch) throw new InvalidOperationException("Dispatcher closed");
            if (FaultAsync) return new FakeAsyncOperation<bool>(new InvalidOperationException("Async dispatcher failure"));
            if (RejectDispatch) return new FakeAsyncOperation<bool>(false);
            _queue.Enqueue(callback);
            return new FakeAsyncOperation<bool>(true);
        }

        public void Drain()
        {
            int drained = 0;
            while (_queue.Count > 0)
            {
                if (++drained > 10000) throw new InvalidOperationException("Unbounded dispatcher loop");
                DispatchedHandler callback = _queue.Dequeue();
                callback();
            }
        }

        private sealed class FakeAsyncAction : Windows.Foundation.IAsyncAction
        {
            public bool IsCompleted { get { return true; } }
        }

        private sealed class FakeAsyncOperation<T> : Windows.Foundation.IAsyncOperation<T>
        {
            private readonly T _result;
            private readonly Exception _error;
            public FakeAsyncOperation(T result) { _result = result; }
            public FakeAsyncOperation(Exception error) { _error = error; }
            public bool IsCompleted { get { return true; } }
            public T GetResults() { return _result; }
            public global::System.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter()
            {
                return (_error == null ? global::System.Threading.Tasks.Task.FromResult(_result) : global::System.Threading.Tasks.Task.FromException<T>(_error)).GetAwaiter();
            }
        }
    }
}

namespace Windows.UI.ViewManagement
{
    public sealed class UISettings
    {
        public static bool EffectsEnabled = true;
        public static readonly List<UISettings> Instances = new List<UISettings>();
        public UISettings() { Instances.Add(this); }
        public bool AdvancedEffectsEnabled { get { return EffectsEnabled; } }
        public int HandlerCount { get { return AdvancedEffectsEnabledChanged == null ? 0 : AdvancedEffectsEnabledChanged.GetInvocationList().Length; } }
        public event Windows.Foundation.TypedEventHandler<UISettings, object> AdvancedEffectsEnabledChanged;
        public void RaiseChanged() { AdvancedEffectsEnabledChanged?.Invoke(this, null); }
    }

    public sealed class AccessibilitySettings
    {
        public static readonly List<AccessibilitySettings> Instances = new List<AccessibilitySettings>();
        public AccessibilitySettings() { Instances.Add(this); }
        public bool HighContrast { get; set; }
        public int HandlerCount { get { return HighContrastChanged == null ? 0 : HighContrastChanged.GetInvocationList().Length; } }
        public event Windows.Foundation.TypedEventHandler<AccessibilitySettings, object> HighContrastChanged;
        public void RaiseHighContrastChanged()
        {
            Windows.Foundation.TypedEventHandler<AccessibilitySettings, object> handler = HighContrastChanged;
            if (handler != null) handler(this, null);
        }
    }
}

namespace Windows.ApplicationModel.Core
{
    using SysList = global::System.Collections.Generic.List<CoreApplicationView>;
    using CoreDispatcher = Windows.UI.Core.CoreDispatcher;

    public sealed class CoreApplicationView
    {
        public CoreDispatcher Dispatcher { get; set; }
    }

    public static class CoreApplication
    {
        public static readonly SysList Views = new SysList();
    }
}

namespace Windows.UI.Xaml
{
    using Windows.Foundation;
    using Windows.UI.Core;


    public enum ElementTheme { Default = 0, Light = 1, Dark = 2 }
    public enum ApplicationTheme { Light = 0, Dark = 1 }
    public enum Visibility { Visible = 0, Collapsed = 1 }

    public sealed class Application
    {
        public static Application Current { get; set; } = new Application();
        public ApplicationTheme RequestedTheme { get; set; } = ApplicationTheme.Dark;
    }

    public struct Thickness
    {
        public double Left; public double Top; public double Right; public double Bottom;
        public Thickness(double uniformLength) : this(uniformLength, uniformLength, uniformLength, uniformLength) { }
        public Thickness(double left, double top, double right, double bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    }

    public struct CornerRadius
    {
        public double TopLeft; public double TopRight; public double BottomLeft; public double BottomRight;
        public CornerRadius(double uniformRadius) : this(uniformRadius, uniformRadius, uniformRadius, uniformRadius) { }
        public CornerRadius(double topLeft, double topRight, double bottomLeft, double bottomRight) { TopLeft = topLeft; TopRight = topRight; BottomLeft = bottomLeft; BottomRight = bottomRight; }
    }

    public class DependencyObject
    {
        internal DependencyObject VisualParent;
        private readonly Dictionary<object, object> _localValues = new Dictionary<object, object>();
        private readonly Dictionary<object, object> _styleValues = new Dictionary<object, object>();
        private readonly Dictionary<long, Tuple<DependencyProperty, Action<DependencyObject, DependencyProperty>>> _callbacks = new Dictionary<long, Tuple<DependencyProperty, Action<DependencyObject, DependencyProperty>>>();
        private long _nextToken;

        public object ReadLocalValue(object property)
        {
            object value;
            return _localValues.TryGetValue(property, out value) ? value : DependencyProperty.UnsetValue;
        }

        public object GetValue(object property)
        {
            object value;
            if (_localValues.TryGetValue(property, out value)) return value;
            return _styleValues.TryGetValue(property, out value) ? value : null;
        }

        public virtual void SetValue(object property, object value)
        {
            object previous = GetValue(property);
            _localValues[property] = value;
            if (!object.Equals(previous, value))
                foreach (var callback in new List<Tuple<DependencyProperty, Action<DependencyObject, DependencyProperty>>>(_callbacks.Values))
                    if (ReferenceEquals(callback.Item1, property)) callback.Item2(this, callback.Item1);
        }
        public long RegisterPropertyChangedCallback(DependencyProperty property, Action<DependencyObject, DependencyProperty> callback)
        {
            long token = ++_nextToken;
            _callbacks[token] = Tuple.Create(property, callback);
            return token;
        }
        public void UnregisterPropertyChangedCallback(DependencyProperty property, long token) { _callbacks.Remove(token); }
        public void SetStyleValue(object property, object value) { _styleValues[property] = value; }
        public virtual void ClearValue(object property) { _localValues.Remove(property); }
    }

    public class DependencyProperty
    {
        public static readonly object UnsetValue = new object();
    }

    public class RoutedEventArgs : EventArgs { }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);

    public class FrameworkElement : DependencyObject
    {
        public string Name { get; set; }
        private ElementTheme _actualTheme;
        public static readonly DependencyProperty BackgroundProperty = new DependencyProperty();

        internal readonly List<DependencyObject> VisualChildren = new List<DependencyObject>();

        public Brush Background
        {
            get { return GetValue(BackgroundProperty) as Brush; }
            set { SetValue(BackgroundProperty, value); }
        }

        public override void SetValue(object property, object value)
        {
            base.SetValue(property, value);
            if (property == BackgroundProperty) { BackgroundAssignments++; Counters.BrushAssignments++; }
        }

        public override void ClearValue(object property)
        {
            bool hadLocal = ReadLocalValue(property) != DependencyProperty.UnsetValue;
            base.ClearValue(property);
            if (hadLocal && property == BackgroundProperty) { BackgroundAssignments++; Counters.BrushAssignments++; }
        }

        public int BackgroundAssignments { get; private set; }
        private Brush _styleBackground;
        public Brush StyleBackground { get { return _styleBackground; } set { _styleBackground = value; SetStyleValue(BackgroundProperty, value); } }
        public bool LocalBackground { get { return ReadLocalValue(BackgroundProperty) != DependencyProperty.UnsetValue; } }
        public int ActualThemeReadCount { get; private set; }
        public ElementTheme ActualTheme
        {
            get
            {
                ActualThemeReadCount++;
                if (!Windows.Foundation.Metadata.ApiInformation.ActualThemeSupported)
                    throw new MissingMemberException("FrameworkElement.ActualTheme is unavailable");
                return _actualTheme;
            }
            set { _actualTheme = value; }
        }
        public ElementTheme RequestedTheme { get; set; }
        public DependencyObject Parent { get; set; }
        public object Tag { get; set; }
        public Visibility Visibility { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double ActualWidth { get { return Width; } }
        public double ActualHeight { get { return Height; } }

        public event EventHandler<Windows.UI.Xaml.Input.PointerRoutedEventArgs> PointerEntered;
        public event EventHandler<Windows.UI.Xaml.Input.PointerRoutedEventArgs> PointerExited;
        public void RaisePointerEntered() { PointerEntered?.Invoke(this, new Windows.UI.Xaml.Input.PointerRoutedEventArgs()); }
        public void RaisePointerExited() { PointerExited?.Invoke(this, new Windows.UI.Xaml.Input.PointerRoutedEventArgs()); }
        public event RoutedEventHandler Loaded;
        private event TypedEventHandler<FrameworkElement, object> _actualThemeChanged;
        public int ActualThemeHandlerCount { get { return _actualThemeChanged == null ? 0 : _actualThemeChanged.GetInvocationList().Length; } }
        public event TypedEventHandler<FrameworkElement, object> ActualThemeChanged
        {
            add
            {
                if (!Windows.Foundation.Metadata.ApiInformation.ActualThemeEventSupported)
                    throw new MissingMemberException("FrameworkElement.ActualThemeChanged is unavailable");
                _actualThemeChanged += value;
            }
            remove { _actualThemeChanged -= value; }
        }

        public void RaiseLoaded() { RoutedEventHandler h = Loaded; if (h != null) h(this, new RoutedEventArgs()); }
        public void RaiseActualThemeChanged() { TypedEventHandler<FrameworkElement, object> h = _actualThemeChanged; if (h != null) h(this, null); }

    }

    public class UIElement : FrameworkElement { }

    public delegate void WindowActivatedEventHandler(object sender, WindowActivatedEventArgs e);
    public delegate void ClosedEventHandler(object sender, Windows.UI.Core.CoreWindowEventArgs e);

    public sealed class Window
    {
        [ThreadStatic] private static Window _current;
        public static Window Current { get { return _current; } set { _current = value; } }
        public DependencyObject Content { get; set; }
        public CoreDispatcher Dispatcher { get; set; }
        public List<Windows.UI.Xaml.Controls.Primitives.Popup> OpenPopups { get; private set; }

        public Window()
        {
            Dispatcher = new CoreDispatcher();
            OpenPopups = new List<Windows.UI.Xaml.Controls.Primitives.Popup>();
        }

        public int ActivatedHandlerCount { get { return Activated == null ? 0 : Activated.GetInvocationList().Length; } }
        public int ClosedHandlerCount { get { return Closed == null ? 0 : Closed.GetInvocationList().Length; } }
        public event WindowActivatedEventHandler Activated;
        public event ClosedEventHandler Closed;

        public void RaiseActivated(CoreWindowActivationState state)
        {
            WindowActivatedEventHandler h = Activated;
            if (h != null) h(this, new WindowActivatedEventArgs(state));
        }

        public void RaiseClosed()
        {
            ClosedEventHandler h = Closed;
            if (h != null) h(this, new Windows.UI.Core.CoreWindowEventArgs());
        }
    }

    public sealed class WindowActivatedEventArgs
    {
        public WindowActivatedEventArgs(CoreWindowActivationState state) { WindowActivationState = state; }
        public CoreWindowActivationState WindowActivationState { get; private set; }
    }

    public sealed class DispatcherTimer
    {
        public static readonly List<DispatcherTimer> Instances = new List<DispatcherTimer>();
        public DispatcherTimer() { Instances.Add(this); }
        public bool Running;
        public TimeSpan Interval { get; set; }
        public event EventHandler<object> Tick;
        public void Start() { Running = true; }
        public void Stop() { Running = false; }
        public void RaiseTick() { EventHandler<object> h = Tick; if (h != null) h(this, null); }
    }

    public static class VisualTreeHelper
    {
        public static bool ThrowOnNextQuery;
        private static readonly List<Windows.UI.Xaml.Controls.Primitives.Popup> EmptyPopups = new List<Windows.UI.Xaml.Controls.Primitives.Popup>();

        public static DependencyObject GetParent(DependencyObject reference)
        {
            return reference == null ? null : reference.VisualParent;
        }

        public static int GetChildrenCount(DependencyObject reference)
        {
            Counters.VisualTreeQueries++;
            if (ThrowOnNextQuery) { ThrowOnNextQuery = false; throw new InvalidOperationException("Template disappeared"); }
            var element = reference as FrameworkElement;
            return element == null ? 0 : element.VisualChildren.Count;
        }

        public static DependencyObject GetChild(DependencyObject reference, int childIndex)
        {
            var element = reference as FrameworkElement;
            if (element == null || childIndex < 0 || childIndex >= element.VisualChildren.Count) throw new ArgumentOutOfRangeException("childIndex");
            return element.VisualChildren[childIndex];
        }

        public static IList<Windows.UI.Xaml.Controls.Primitives.Popup> GetOpenPopups(Window window)
        {
            Counters.PopupQueries++;
            return window == null ? EmptyPopups : window.OpenPopups;
        }
    }
}

namespace Windows.UI.Xaml.Media
{
    using Windows.UI;

    public class Brush { public readonly int OwnerThreadId = global::System.Threading.Thread.CurrentThread.ManagedThreadId; }

    public sealed class FontFamily
    {
        public FontFamily(string source) { Source = source; }
        public string Source { get; private set; }
        public override string ToString() { return Source; }
    }

    public sealed class SolidColorBrush : Brush
    {
        public SolidColorBrush(Color color) { Color = color; Counters.SolidBrushCreations++; }
        public Color Color { get; set; }
    }

    public sealed class ImageBrush : Brush { public object ImageSource { get; set; } }

    public enum AcrylicBackgroundSource { Backdrop = 0, HostBackdrop = 1 }

    public sealed class AcrylicBrush : Brush
    {
        public AcrylicBackgroundSource BackgroundSource { get; set; }
        public Color FallbackColor { get; set; }
        public Color TintColor { get; set; }
        public double TintOpacity { get; set; }
        public bool IsHostBackdrop { get { return BackgroundSource == AcrylicBackgroundSource.HostBackdrop; } }
    }
}

namespace Windows.UI.Xaml.Input
{

    public sealed class PointerRoutedEventArgs : EventArgs { }
}

namespace Windows.UI.Xaml.Navigation
{
    public class NavigationEventArgs : EventArgs { public object Content { get; set; } }
    public delegate void NavigatedEventHandler(object sender, NavigationEventArgs e);
}

namespace Windows.UI.Xaml.Controls
{
    using Windows.UI.Xaml.Media;
    using Windows.UI.Xaml.Navigation;

    public class Panel : FrameworkElement { public readonly List<FrameworkElement> Children = new List<FrameworkElement>(); }
    public class Grid : Panel { public CornerRadius CornerRadius { get; set; } }
    public class StackPanel : Panel { }

    public class Border : FrameworkElement
    {
        public static readonly DependencyProperty BorderThicknessProperty = new DependencyProperty();
        public Brush BorderBrush { get; set; }
        public Thickness BorderThickness { get { var value = GetValue(BorderThicknessProperty); return value == null ? new Thickness(0) : (Thickness)value; } set { SetValue(BorderThicknessProperty, value); } }
        public CornerRadius CornerRadius { get; set; }
        public DependencyObject Child { get; set; }
    }

    public class Control : FrameworkElement
    {

        public static readonly DependencyProperty ForegroundProperty = new DependencyProperty();
        public static readonly DependencyProperty BorderBrushProperty = new DependencyProperty();
        public static readonly DependencyProperty BorderThicknessProperty = new DependencyProperty();

        public Brush Foreground { get { return GetValue(ForegroundProperty) as Brush; } set { SetValue(ForegroundProperty, value); } }
        public Brush BorderBrush { get { return GetValue(BorderBrushProperty) as Brush; } set { SetValue(BorderBrushProperty, value); } }
        public Thickness BorderThickness { get { var value = GetValue(BorderThicknessProperty); return value == null ? new Thickness(0) : (Thickness)value; } set { SetValue(BorderThicknessProperty, value); } }
        public CornerRadius CornerRadius { get; set; }
        public Thickness Padding { get; set; }
        public ControlTemplate Template { get; set; }
        public FlyoutBase Flyout { get; set; }

        public int ApplyTemplateCalls { get; private set; }
        public virtual void ApplyTemplate() { ApplyTemplateCalls++; }
    }

    public sealed class ControlTemplate { }

    public class ContentControl : Control { public object Content { get; set; } }

    public sealed class Frame : ContentControl
    {
        public event NavigatedEventHandler Navigated;
        public void RaiseNavigated(object content) { NavigatedEventHandler h = Navigated; if (h != null) h(this, new NavigationEventArgs { Content = content }); }
    }

    public class Page : Control { public object Content { get; set; } }

    public class Button : Control { }
    public class CheckBox : Control { }
    public class TextBox : Control { }
    public class PasswordBox : Control { }
    public class ComboBox : Control { }
    public class ListViewItem : Control { }
    public class AutoSuggestBox : Control { }
    public class ToggleSwitch : Control { }
    public class FlyoutBase { }

    public class MenuFlyout : FlyoutBase
    {
        public MenuFlyout() { Items = new List<MenuFlyoutItemBase>(); }
        public IList<MenuFlyoutItemBase> Items { get; private set; }
        public event EventHandler<object> Opened;
        public void RaiseOpened() { EventHandler<object> h = Opened; if (h != null) h(this, null); }
    }

    public class MenuFlyoutItemBase : Control { }
    public class MenuFlyoutItem : MenuFlyoutItemBase { }
    public class MenuFlyoutSubItem : MenuFlyoutItemBase { public MenuFlyoutSubItem() { Items = new List<MenuFlyoutItemBase>(); } public IList<MenuFlyoutItemBase> Items { get; private set; } }

    public class FontIcon : FrameworkElement
    {
        public FontFamily FontFamily { get; set; }
        public string Glyph { get; set; }
        public Brush Foreground { get; set; }
    }

    public class FlyoutPresenter : ContentControl { }
    public class MenuFlyoutPresenter : Control { }
    public class ContentDialog : ContentControl { }
}

namespace Windows.UI.Xaml.Controls.Primitives
{
    public class ToggleButton : Windows.UI.Xaml.Controls.Control { }
    public class Popup : DependencyObject { public DependencyObject Child { get; set; } }
}

namespace CX_RAI.Controls
{
    internal sealed class ChatInputTextBox : Windows.UI.Xaml.Controls.TextBox { }
}

namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        public static bool Windows11VisualEffectsEnabled = true;
        public static bool Windows11MicaEffectEnabled = true;
        public static string Windows11MicaOpacityMode = "medium";
        public static bool SidebarAcrylicEnabled = true;
        public static double SidebarAcrylicTransparency = 0.5;
        public static string MaterialEffectMode = "system";
        public static string MaterialKind;
        public static string MaterialAppearanceKind;
        public static bool CustomMaterialAppearance;
        public static double MaterialBlurAmount = 100, MaterialTransparency = .32, MaterialDimming;
        public static bool HasCustomMaterialAppearance() { return CustomMaterialAppearance; }
        public static double GetMaterialBlurAmount() { return MaterialBlurAmount; }
        public static double GetMaterialTransparency(double fallback = .32) { return CustomMaterialAppearance ? MaterialTransparency : fallback; }
        public static double GetMaterialDimming() { return MaterialDimming; }
        public static bool IsValidMaterialKind(string kind) { return kind == "acrylic" || kind == "mica" || kind == "native" || kind == "gaussian" || kind == "off"; }
        public static string SidebarMaterialKind;
        public static double SidebarBlur=30, SidebarTransparency=.32, SidebarDimming=0;
        public static bool HasExplicitMaterialKind(bool sidebar) { return sidebar ? IsValidMaterialKind(SidebarMaterialKind) : HasExplicitMaterialKind(); }
        public static string GetMaterialKind(bool sidebar) { return sidebar && HasExplicitMaterialKind(true) ? SidebarMaterialKind : GetMaterialKind(); }
        public static double GetMaterialBlurAmount(string kind,bool sidebar) { return sidebar && HasExplicitMaterialKind(true) ? SidebarBlur : GetMaterialBlurAmount(kind); }
        public static double GetMaterialTransparency(string kind,double fallback,bool sidebar) { return sidebar && HasExplicitMaterialKind(true) ? SidebarTransparency : GetMaterialTransparency(kind,fallback); }
        public static double GetMaterialDimming(string kind,bool sidebar) { return sidebar && HasExplicitMaterialKind(true) ? SidebarDimming : GetMaterialDimming(kind); }
        public static bool HasExplicitMaterialKind() { return IsValidMaterialKind(MaterialKind); }
        public static string GetMaterialKind() { return HasExplicitMaterialKind() ? MaterialKind : MaterialEffectMode == "off" ? "off" : CX_RAI.Services.UiStyleService.IsMdl2 ? "acrylic" : !Windows11MicaEffectEnabled ? "off" : MaterialBlurAmount >= 100 ? "mica" : MaterialBlurAmount >= 30 ? "native" : "gaussian"; }
        public static bool HasCustomMaterialAppearance(string kind) { return CustomMaterialAppearance && kind == (MaterialAppearanceKind ?? MaterialKind ?? (MaterialBlurAmount >= 100 ? "mica" : MaterialBlurAmount >= 30 ? "native" : "gaussian")); }
        public static double GetMaterialBlurAmount(string kind) { return HasCustomMaterialAppearance(kind) ? MaterialBlurAmount : kind == "mica" || kind == "gaussian" ? 24 : 30; }
        public static double GetMaterialTransparency(string kind, double fallback = .32) { return HasCustomMaterialAppearance(kind) ? MaterialTransparency : fallback; }
        public static double GetMaterialDimming(string kind) { return HasCustomMaterialAppearance(kind) ? MaterialDimming : 0; }

        public static bool GetWindows11VisualEffectsEnabled() { return Windows11VisualEffectsEnabled; }
        public static bool GetWindows11MicaEffectEnabled() { return Windows11MicaEffectEnabled; }
        public static string GetWindows11MicaOpacityMode() { return Windows11MicaOpacityMode; }
        public static bool GetSidebarAcrylicEnabled() { return SidebarAcrylicEnabled; }
        public static double GetSidebarAcrylicTransparency() { return SidebarAcrylicTransparency; }
        public static void SetWindows11VisualEffectsEnabled(bool enabled) { Windows11VisualEffectsEnabled = enabled; }
        public static void SetWindows11MicaEffectEnabled(bool enabled) { Windows11MicaEffectEnabled = enabled; }
        public static void SetWindows11MicaOpacityMode(string mode) { Windows11MicaOpacityMode = mode; }
        public static void SetSidebarAcrylicEnabled(bool enabled) { SidebarAcrylicEnabled = enabled; }
        public static void SetSidebarAcrylicTransparency(double value) { SidebarAcrylicTransparency = value; }
        public static string GetMaterialEffectMode() { return MaterialEffectMode; }
        public static void SetMaterialEffectMode(string value) { MaterialEffectMode = value; }
    }
}



namespace CX_RAI.Services
{
    using Windows.UI;
    using Windows.UI.Xaml;
    using Windows.UI.Xaml.Controls;
    using Windows.UI.Xaml.Media;

    public static class PointerLightService
    {
        public static void InitializeWindow(Frame root) { }
        public static void RefreshCurrentWindow() { }
    }

    public static class DiagnosticLog
    {
        public static void Write(string category, string action, long value = 0, long status = 0,
            System.Collections.Generic.Dictionary<string, long> metrics = null) { }
    }

    public sealed class CompatibleTextureBrush : Brush { }
    internal static class CompatibleMaterialRenderer
    {
        internal static Brush Create(Color tint, double opacity, double dimming) { return new CompatibleTextureBrush(); }
        internal static void Update(Brush brush, Color tint, double opacity, double dimming) { }
    }

    public static class UiStyleService
    {
        public static bool IsMdl2;
        public static bool IsCurrent { get { return !IsMdl2; } }
    }

    public static class AccentColorService
    {
        public static Color Accent = Color.FromArgb(255, 0, 120, 215);
        public static Color GetCurrentAccentColor() { return Accent; }
    }

    // The complete visual-style production file is exercised below. Composition policy
    // has its own compiled production regression, rather than pretending these are pixels.
#if !REAL_MATERIAL_POLICY
    public static class MaterialEffectService
    {
        [ThreadStatic] private static Dictionary<string, Brush> _brushes;
        public static bool IsEnabled { get { return true; } }
        public static bool ShouldOverrideNativeSurface { get { return UiStyleService.IsCurrent || CX_RAI.Models.ServerConfig.HasExplicitMaterialKind() || CX_RAI.Models.ServerConfig.HasCustomMaterialAppearance(CX_RAI.Models.ServerConfig.GetMaterialKind()); } }
        public static bool IsKindSupported(string kind) { return true; }
        public static bool IsEnabledFor(bool sidebar) { return CX_RAI.Models.ServerConfig.GetMaterialKind(sidebar) != "off"; }
        public static bool ShouldOverrideNativeSurfaceFor(bool sidebar) { return ShouldOverrideNativeSurface; }
        public static Brush CreateSidebarBrush(ElementTheme theme, double opacity)
        {
            if (_brushes == null) _brushes = new Dictionary<string, Brush>();
            string key = "sidebar:" + theme + ":" + opacity;
            Brush brush;
            if (!_brushes.TryGetValue(key, out brush))
            {
                var color = theme == ElementTheme.Dark ? Color.FromArgb(255,32,32,32) : Color.FromArgb(255,243,243,243);
                _brushes[key] = brush = new AcrylicBrush { BackgroundSource = AcrylicBackgroundSource.HostBackdrop, TintColor = color, TintOpacity = opacity };
            }
            return brush;
        }
        public static void InitializeWindow() { }
        public static Brush CreateMenuBrush(ElementTheme theme) { return CreateWindowBrush(theme,
            theme == ElementTheme.Dark ? Color.FromArgb(255,32,32,32) : Color.FromArgb(255,243,243,243), .72); }
        public static Brush CreateWindowBrush(ElementTheme theme, Color color, double opacity)
        {
            if (_brushes == null) _brushes = new Dictionary<string, Brush>();
            string key = theme + ":" + color + ":" + opacity;
            Brush brush;
            if (!_brushes.TryGetValue(key, out brush))
            {
                brush = new AcrylicBrush { BackgroundSource = AcrylicBackgroundSource.HostBackdrop,
                    FallbackColor = color, TintColor = color, TintOpacity = opacity };
                _brushes[key] = brush;
            }
            return brush;
        }
    }
#endif

    public static class DeviceCompatibilityService
    {
        public static bool UseDesktopWinUi = true;
        public static bool IsWindowsMobile;
        public static int WindowsBuildNumber = 22631;
        public static bool IsWindows11 { get { return WindowsBuildNumber >= 22000; } }
        public static bool IsWindows10OrLaterDesktop { get { return UseDesktopWinUi && !IsWindowsMobile; } }
    }

    public static class BackgroundPersonalizationService
    {
        public static bool CustomActive;
        public static Brush CustomBrush;
        public static Brush ThemePageBrush;
        public static Brush TransparentBrush;
        public static bool HeaderShouldShow;
        public static Page RootPage;
        public static int ApplyWindowBaseBackgroundCalls;
        public static int RefreshHeaderSurfaceCalls;

        static BackgroundPersonalizationService() { Reset(); }

        public static void Reset()
        {
            CustomActive = false;
            CustomBrush = null;
            ThemePageBrush = new SolidColorBrush(Color.FromArgb(255, 32, 32, 32));
            TransparentBrush = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            HeaderShouldShow = false;
            RootPage = null;
            ApplyWindowBaseBackgroundCalls = 0;
            RefreshHeaderSurfaceCalls = 0;
        }

        public static bool TryGetBrush(out Brush brush) { brush = CustomActive ? CustomBrush : null; return brush != null; }
        public static Brush GetThemePageBrush() { return ThemePageBrush; }
        public static bool IsSidebarSurface(FrameworkElement element) { return false; }
        public static void ApplySidebarSurface(FrameworkElement element) { }
        public static bool IsCustomActive() { return CustomActive; }
        public static bool IsRootPage(Page page) { return page != null && (RootPage == null || ReferenceEquals(RootPage, page)); }
        public static bool IsRootPage(FrameworkElement element) { return element is Page && IsRootPage((Page)element); }
        public static bool ShouldShowBackgroundInHeader(FrameworkElement element) { return HeaderShouldShow; }
        public static bool ShouldShowBackgroundInSidebar() { return HeaderShouldShow; }
        public static void ApplySidebarOverlayBackground(Border surface)
        {
            surface.Background = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
            if (surface.Child is Border image) image.Background = CustomBrush;
        }
        public static void RefreshHeaderSurfaces(DependencyObject root) { RefreshHeaderSurfaceCalls++; }
        public static void RefreshAll() { RefreshHeaderSurfaceCalls++; }
        public static void RefreshForSystemEffectsChange() { RefreshAll(); }
        public static void ApplyWindowBaseBackground() { ApplyWindowBaseBackgroundCalls++; }
        public static void HandleWindowMaterialChanged(Window window) { ApplyWindowBaseBackgroundCalls++; }
    }
}
