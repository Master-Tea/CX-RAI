using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Controls;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    public static class UiStyleService
    {
        public static bool IsMdl2;
        public static bool IsCurrent => !IsMdl2;
    }
}

namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static bool PlaceholderAvailable = true;
        public static int Checks;
        public static bool IsPropertyPresent(string type, string property)
        {
            if (type != "Windows.UI.Xaml.Controls.TextBox" || property != "PlaceholderForeground") throw new Exception("Unexpected optional composer API");
            Checks++;
            return PlaceholderAvailable;
        }
    }
}
namespace Windows.UI
{
    public struct Color { public byte A, R, G, B; }
    public static class Colors
    {
        public static Color Transparent => new Color();
        public static Color White => new Color { A = 255, R = 255, G = 255, B = 255 };
        public static Color Black => new Color { A = 255 };
    }
}
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Normal }
    public sealed class CoreDispatcher
    {
        public bool HasThreadAccess = true;
        readonly Queue<Action> pending = new Queue<Action>();
        public Task RunAsync(CoreDispatcherPriority priority, Action action) { pending.Enqueue(action); return Task.CompletedTask; }
        public void Drain() { while (pending.Count > 0) pending.Dequeue()(); }
    }
}
namespace Windows.UI.ViewManagement
{
    public sealed class AccessibilitySettings
    {
        public static bool Enabled;
        public static readonly List<AccessibilitySettings> Instances = new List<AccessibilitySettings>();
        public event Action<AccessibilitySettings, object> HighContrastChanged;
        public bool HighContrast => Enabled;
        public int ListenerCount => HighContrastChanged?.GetInvocationList().Length ?? 0;
        public AccessibilitySettings() { Instances.Add(this); }
        public static void SetHighContrast(bool value)
        {
            Enabled = value;
            foreach (var instance in Instances.ToArray()) instance.HighContrastChanged?.Invoke(instance, null);
        }
    }
}
namespace Windows.UI.Xaml
{
    public sealed class DependencyProperty { public static readonly object UnsetValue = new object(); }
    public class DependencyObject
    {
        public readonly List<DependencyObject> Children = new List<DependencyObject>();
        readonly Dictionary<object, object> localValues = new Dictionary<object, object>();
        public object ReadLocalValue(object property) { object value; return localValues.TryGetValue(property, out value) ? value : DependencyProperty.UnsetValue; }
        public void SetValue(object property, object value) { localValues[property] = value; }
        public void ClearValue(object property) { localValues.Remove(property); }
    }
    public sealed class RoutedEventArgs : EventArgs { }
    public enum VerticalAlignment { Top, Center, Stretch }
    public enum HorizontalAlignment { Stretch, Left }
    public enum TextAlignment { Left }
    public enum TextWrapping { NoWrap }
    public enum TextTrimming { CharacterEllipsis }
    public struct Thickness
    {
        public double Left, Top, Right, Bottom;
        public Thickness(double left, double top, double right, double bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    }
    public sealed class PropertyPath { public readonly string Path; public PropertyPath(string value) { Path = value; } }
    public sealed class ResourceDictionary : Dictionary<string, object>
    {
        public readonly List<ResourceDictionary> MergedDictionaries = new List<ResourceDictionary>();
        public object Resolve(string key)
        {
            object value;
            if (TryGetValue(key, out value)) return value;
            for (int index = MergedDictionaries.Count - 1; index >= 0; index--)
                if ((value = MergedDictionaries[index].Resolve(key)) != null) return value;
            return null;
        }
    }
    public class FrameworkElement : DependencyObject
    {
        public readonly ResourceDictionary Resources = new ResourceDictionary();
        public readonly Windows.UI.Core.CoreDispatcher Dispatcher = new Windows.UI.Core.CoreDispatcher();
        public event EventHandler<RoutedEventArgs> Loaded, Unloaded;
        public VerticalAlignment VerticalAlignment;
        public HorizontalAlignment HorizontalAlignment;
        public void RaiseLoaded() { Loaded?.Invoke(this, new RoutedEventArgs()); }
        public void RaiseUnloaded() { Unloaded?.Invoke(this, new RoutedEventArgs()); }
        public readonly List<VisualStateGroup> Groups = new List<VisualStateGroup>();
    }
    public sealed class VisualState { public string Name; }
    public sealed class VisualStateGroup { public string Name; public VisualState CurrentState; }
    public static class VisualStateManager
    {
        public static IList<VisualStateGroup> GetVisualStateGroups(FrameworkElement element) => element.Groups;
        public static bool GoToState(TextBox input, string state, bool transitions)
        {
            input.StateChanges++;
            input.Root.Groups[0].CurrentState = new VisualState { Name = state };
            return true;
        }
    }
}
namespace Windows.UI.Xaml.Media
{
    public class Brush : DependencyObject { public double Opacity = 1; }
    public sealed class SolidColorBrush : Brush
    {
        public static readonly object ColorProperty = new object();
        Color color;
        internal Func<Color> BoundColor;
        public Color Color { get { return BoundColor == null ? color : BoundColor(); } set { color = value; } }
        public SolidColorBrush() { }
        public SolidColorBrush(Color value) { color = value; }
    }
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(DependencyObject node) => node.Children.Count;
        public static DependencyObject GetChild(DependencyObject node, int index) => node.Children[index];
    }
}
namespace Windows.UI.Xaml.Data
{
    public sealed class Binding { public object Source; public PropertyPath Path; }
    public static class BindingOperations
    {
        public static void SetBinding(SolidColorBrush target, object property, Binding binding)
        {
            if (property != SolidColorBrush.ColorProperty || binding.Path.Path != "Foreground.Color" || !(binding.Source is TextBox))
                throw new Exception("Composer ink must bind to owner Foreground.Color, not the focused Light child or a fixed color");
            target.BoundColor = () => ((SolidColorBrush)((TextBox)binding.Source).Foreground).Color;
        }
    }
}
namespace Windows.UI.Xaml.Controls
{
    public class Control : FrameworkElement { public object DefaultStyleKey; public Brush Foreground = new SolidColorBrush(Colors.White); public Thickness Padding; }
    public sealed class TextBlock : FrameworkElement { public TextAlignment TextAlignment; public TextWrapping TextWrapping; public TextTrimming TextTrimming; public int MaxLines; public Thickness Padding; }
    public sealed class ContentControl : Control { public HorizontalAlignment HorizontalContentAlignment; public VerticalAlignment VerticalContentAlignment; }
    public class TextBox : Control
    {
        static readonly DependencyProperty placeholderForegroundProperty = new DependencyProperty();
        public static int PlaceholderApiTouches;
        static void RequirePlaceholderApi()
        {
            PlaceholderApiTouches++;
            if (!Windows.Foundation.Metadata.ApiInformation.PlaceholderAvailable) throw new Exception("14393 touched unsupported PlaceholderForeground API");
        }
        public static DependencyProperty PlaceholderForegroundProperty { get { RequirePlaceholderApi(); return placeholderForegroundProperty; } }
        public Brush StyledPlaceholderForeground;
        public Brush PlaceholderForeground
        {
            get
            {
                RequirePlaceholderApi();
                object local = ReadLocalValue(placeholderForegroundProperty);
                if (ReferenceEquals(local, DependencyProperty.UnsetValue)) return StyledPlaceholderForeground;
                var binding = local as Windows.UI.Xaml.Data.Binding;
                return binding == null ? local as Brush : binding.Source as Brush;
            }
            set { RequirePlaceholderApi(); SetValue(placeholderForegroundProperty, value); }
        }
        public readonly FrameworkElement Root = new FrameworkElement();
        public readonly TextBlock Placeholder = new TextBlock();
        public string Text = "composition preserved";
        public int SelectionStart = 3, SelectionLength = 7, TemplateApplications, StateChanges;
        public TextBox() { Root.Groups.Add(new VisualStateGroup { Name = "CommonStates", CurrentState = new VisualState { Name = "Focused" } }); Children.Add(Root); }
        protected virtual void OnApplyTemplate() { TemplateApplications++; }
        protected object GetTemplateChild(string name) => name == "PlaceholderTextContentPresenter" ? Placeholder : null;
        public void ApplyTemplate() { OnApplyTemplate(); }
    }
}
class ComposerInputStateHarness
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static SolidColorBrush Resolve(ChatInputTextBox input, string key) => input.Resources.Resolve(key) as SolidColorBrush;
    static void CheckInk(ChatInputTextBox input, Color color)
    {
        foreach (string key in new[] { "TextControlForegroundPointerOver", "TextControlForegroundFocused", "SystemControlForegroundChromeBlackHighBrush" })
        {
            var brush = Resolve(input, key);
            Check(brush != null && brush.Color.A == 255 && brush.Color.R == color.R && brush.Color.G == color.G && brush.Color.B == color.B && brush.Opacity == 1, "Owner theme ink lost: " + key);
        }
        foreach (string key in new[] { "TextControlPlaceholderForegroundFocused", "SystemControlPageTextChromeBlackMediumLowBrush" })
        {
            var brush = Resolve(input, key);
            Check(brush != null && brush.Color.R == color.R && brush.Color.G == color.G && brush.Color.B == color.B && brush.Opacity >= .5 && brush.Opacity <= .75, "Focused placeholder contrast lost: " + key);
        }
    }
    static int Main()
    {
        try
        {
            Windows.Foundation.Metadata.ApiInformation.PlaceholderAvailable = false;
            var legacy = new ChatInputTextBox();
            legacy.RaiseLoaded(); AccessibilitySettings.SetHighContrast(true); AccessibilitySettings.SetHighContrast(false); legacy.RaiseUnloaded();
            Check(TextBox.PlaceholderApiTouches == 0 && Windows.Foundation.Metadata.ApiInformation.Checks > 0, "14393 must never read/get/set the optional placeholder property or DP");
            Windows.Foundation.Metadata.ApiInformation.PlaceholderAvailable = true;
            AccessibilitySettings.Instances.Clear();
            var optional = typeof(ChatInputTextBox).GetMethod("UpdatePlaceholderForeground", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Check(optional != null && (optional.GetMethodImplementationFlags() & System.Reflection.MethodImplAttributes.NoInlining) != 0, "Optional placeholder API must remain isolated from legacy JIT in a NoInlining helper");
            var input = new ChatInputTextBox();
            Check(input.DefaultStyleKey is Type && (Type)input.DefaultStyleKey == typeof(TextBox), "The native TextBox template must remain in use");
            Check(input.Resources.MergedDictionaries.Count == 1, "Overrides must be scoped to the input instance");
            foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled", "TextBoxBackgroundThemeBrush", "TextBoxDisabledBackgroundThemeBrush", "SystemControlBackgroundChromeWhiteBrush", "SystemControlBackgroundAltMediumLowBrush", "SystemControlBackgroundAltMediumBrush", "SystemControlBackgroundBaseLowBrush" })
            {
                var brush = Resolve(input, key);
                Check(brush != null && brush.Color.A * brush.Opacity == 0, "Native state/legacy fill must remain transparent: " + key);
            }
            Check(Resolve(input, "TextControlForeground") == null, "Binding ink must not shadow its own native source");
            var ownerInk = new SolidColorBrush(Colors.White);
            input.Foreground = ownerInk;
            CheckInk(input, Colors.White);
            ownerInk.Color = Colors.Black;
            CheckInk(input, Colors.Black);
            input.Foreground = new SolidColorBrush(Colors.White);
            CheckInk(input, Colors.White);
            var ownedHint = input.PlaceholderForeground as SolidColorBrush;
            Check(ownedHint != null && ReferenceEquals(ownedHint, Resolve(input, "TextControlPlaceholderForegroundFocused")), "Modern native fallback must use the actual owner PlaceholderForeground, not only unresolved state resources");
            Check(ownedHint.Color.R == 255 && ownedHint.Opacity >= .5, "Empty focused hint must not remain native black on a dark owner");
            input.Foreground = new SolidColorBrush(Colors.Black);
            Check(ownedHint.Color.R == 0, "Actual placeholder property must follow a light owner theme");
            input.Foreground = new SolidColorBrush(Colors.White);
            input.Padding = new Thickness(12, 10, 104, 10);
            input.Placeholder.Padding = input.Padding;
            input.ApplyTemplate();
            Check(input.Placeholder.MaxLines == 1 && input.Placeholder.TextTrimming == TextTrimming.CharacterEllipsis && input.Placeholder.TextWrapping == TextWrapping.NoWrap, "Native placeholder must retain single-line clipping");
            Check(input.Placeholder.VerticalAlignment == VerticalAlignment.Stretch, "Hint must share the native editor line box instead of being independently centered");
            Check(input.Placeholder.Padding.Top == 10 && input.Placeholder.Padding.Bottom == 10, "Template application must not zero the native vertical padding and detach it from the caret");
            var foreign = new ResourceDictionary { ["foreign"] = new object() };
            input.Resources.MergedDictionaries.Add(foreign);
            input.RaiseLoaded(); input.RaiseLoaded();
            Check(AccessibilitySettings.Instances[0].ListenerCount == 1, "Repeated load must not duplicate the high-contrast subscription");
            int applied = input.TemplateApplications, stateChanges = input.StateChanges;
            AccessibilitySettings.SetHighContrast(true);
            Check(input.Resources.MergedDictionaries.Count == 1 && input.Resources.MergedDictionaries.Contains(foreign), "High contrast must remove only composer overrides");
            Check(Resolve(input, "TextControlBackgroundFocused") == null && Resolve(input, "TextControlForegroundFocused") == null, "High contrast must restore native focus background and ink lookup");
            Check(ReferenceEquals(input.ReadLocalValue(TextBox.PlaceholderForegroundProperty), DependencyProperty.UnsetValue) && input.PlaceholderForeground == null, "High contrast must clear only the owned placeholder local value and restore unset native behavior");
            Check(input.Root.Groups[0].CurrentState.Name == "Focused" && input.StateChanges == stateChanges + 2, "High contrast must refresh and restore the current native state");
            Check(input.TemplateApplications == applied && input.Text == "composition preserved" && input.SelectionStart == 3 && input.SelectionLength == 7, "Accessibility refresh must not replace editor, text, or selection");
            AccessibilitySettings.SetHighContrast(false);
            Check(input.Resources.MergedDictionaries.Count == 2 && input.Resources.MergedDictionaries.Contains(foreign), "Normal mode must restore owned overrides without replacing foreign resources");
            Check(Resolve(input, "TextControlBackgroundFocused")?.Color.A == 0, "Focused transparency did not restore");
            Check(ReferenceEquals(input.PlaceholderForeground, ownedHint), "Normal palette must restore the owned placeholder after high contrast");
            input.Dispatcher.HasThreadAccess = false;
            AccessibilitySettings.SetHighContrast(true);
            input.RaiseUnloaded();
            input.Dispatcher.Drain();
            Check(AccessibilitySettings.Instances[0].ListenerCount == 0, "Unloaded editor must release its accessibility subscription");
            Check(Resolve(input, "TextControlBackgroundFocused")?.Color.A == 0, "Queued callback touched an unloaded editor");
            input.Dispatcher.HasThreadAccess = true;
            input.RaiseLoaded();
            Check(Resolve(input, "TextControlBackgroundFocused") == null, "Reload in high contrast must restore native lookup");
            input.RaiseUnloaded();
            var highContrastInput = new ChatInputTextBox();
            Check(highContrastInput.Resources.MergedDictionaries.Count == 0, "Initial high-contrast editor must not install transparent state overrides");
            Check(highContrastInput.DefaultStyleKey is Type && (Type)highContrastInput.DefaultStyleKey == typeof(TextBox), "High contrast must preserve the OS template");
            Check(highContrastInput.PlaceholderForeground == null, "Initial high contrast must leave native placeholder unset");
            AccessibilitySettings.SetHighContrast(false);
            var custom = new ChatInputTextBox();
            var explicitHint = new SolidColorBrush(Colors.Black);
            custom.PlaceholderForeground = explicitHint; custom.RaiseLoaded();
            Check(ReferenceEquals(custom.PlaceholderForeground, explicitHint), "Caller-supplied hint brush must not be replaced");
            AccessibilitySettings.SetHighContrast(true);
            Check(ReferenceEquals(custom.PlaceholderForeground, explicitHint), "High contrast must not clear a caller-supplied brush");
            AccessibilitySettings.SetHighContrast(false);
            Check(ReferenceEquals(custom.PlaceholderForeground, explicitHint), "Normal palette must preserve a caller brush changed while overrides were active");
            var binding = new Windows.UI.Xaml.Data.Binding { Source = new SolidColorBrush(Colors.White), Path = new PropertyPath("ignored-test-path") };
            custom.SetValue(TextBox.PlaceholderForegroundProperty, binding);
            AccessibilitySettings.SetHighContrast(true); AccessibilitySettings.SetHighContrast(false);
            Check(ReferenceEquals(custom.ReadLocalValue(TextBox.PlaceholderForegroundProperty), binding), "Caller placeholder binding expression must survive accessibility changes");
            custom.SetValue(TextBox.PlaceholderForegroundProperty, null);
            AccessibilitySettings.SetHighContrast(true); AccessibilitySettings.SetHighContrast(false);
            Check(custom.ReadLocalValue(TextBox.PlaceholderForegroundProperty) == null && custom.PlaceholderForeground == null, "Explicit caller null must not be confused with an unset property");
            custom.ClearValue(TextBox.PlaceholderForegroundProperty); custom.StyledPlaceholderForeground = explicitHint;
            AccessibilitySettings.SetHighContrast(true); AccessibilitySettings.SetHighContrast(false);
            Check(ReferenceEquals(custom.ReadLocalValue(TextBox.PlaceholderForegroundProperty), DependencyProperty.UnsetValue) && ReferenceEquals(custom.PlaceholderForeground, explicitHint), "Style-provided effective hint must not be replaced by a local composer value");
            custom.RaiseUnloaded();
            CX_RAI.Services.UiStyleService.IsMdl2 = true;
            var mdl2 = new ChatInputTextBox();
            mdl2.Text = "native composition";
            mdl2.SelectionStart = 2;
            mdl2.SelectionLength = 4;
            mdl2.RaiseLoaded();
            Check(mdl2.Resources.MergedDictionaries.Count == 1, "MDL2 must share the instance-scoped transparent composer resources");
            foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled", "TextBoxBackgroundThemeBrush", "TextBoxDisabledBackgroundThemeBrush" })
                Check(Resolve(mdl2, key)?.Color.A == 0, "MDL2 composer must not regain a gray state fill: " + key);
            Check(mdl2.PlaceholderForeground != null, "MDL2 focused hint must follow the owner's theme over the transparent editor");
            CheckInk(mdl2, Colors.White);
            mdl2.Foreground = new SolidColorBrush(Colors.Black);
            CheckInk(mdl2, Colors.Black);
            int mdl2TemplateApplications = mdl2.TemplateApplications;
            AccessibilitySettings.SetHighContrast(true);
            Check(mdl2.Resources.MergedDictionaries.Count == 0 && mdl2.PlaceholderForeground == null, "MDL2 high contrast must restore native background and ink lookup");
            AccessibilitySettings.SetHighContrast(false);
            Check(mdl2.Resources.MergedDictionaries.Count == 1 && mdl2.PlaceholderForeground != null, "MDL2 must restore transparent resources after accessibility changes");
            Check(mdl2.Text == "native composition" && mdl2.SelectionStart == 2 && mdl2.SelectionLength == 4 && mdl2.TemplateApplications == mdl2TemplateApplications, "MDL2 accessibility changes must preserve the editor, text and selection");
            mdl2.RaiseUnloaded();
            CX_RAI.Services.UiStyleService.IsMdl2 = false;
            Console.WriteLine("PASS: " + checks + " production input state/binding/accessibility assertions; native template, scoped modern/legacy fills, live owner ink, focus-state refresh, lifecycle and editing-state preservation");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
