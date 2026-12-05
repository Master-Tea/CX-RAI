using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using CX_RAI.Services;

namespace CX_RAI.Services { internal static class UiStyleService { internal static bool IsMdl2; } }

namespace Windows.Foundation
{
    public struct Size { public double Width, Height; public Size(double width, double height) { Width = width; Height = height; } }
    public struct Rect { public double Width, Height; public Rect(double x, double y, double width, double height) { Width = width; Height = height; } }
}
namespace Windows.Foundation.Metadata { public static class ApiInformation { public static bool IsPropertyPresent(string type, string name) { return true; } } }
namespace Windows.UI.ViewManagement { public sealed class UISettings { public static bool Enabled = true; public bool AnimationsEnabled { get { return Enabled; } } } }
namespace Windows.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public delegate void RoutedEventHandler(object sender, object args);
    public struct Thickness { public double Top, Bottom; }
    public sealed class SizeChangedEventArgs { public Size NewSize; }
    public class FrameworkElement
    {
        public event RoutedEventHandler Loaded, Unloaded;
        public event EventHandler<SizeChangedEventArgs> SizeChanged;
        public object Parent, Clip, RenderTransform;
        public double ActualWidth = 320, ActualHeight = 100, Height = double.NaN, Opacity = 1;
        public Thickness Margin;
        public Visibility Visibility;
        public Size DesiredSize;
        public TransitionCollection Transitions;
        public void Measure(Size available) { DesiredSize = new Size(available.Width, 100 + Margin.Top + Margin.Bottom); }
        public void Load() { Loaded?.Invoke(this, null); }
        public void Unload() { Unloaded?.Invoke(this, null); }
        public void Resize(double height) { ActualHeight = height; SizeChanged?.Invoke(this, new SizeChangedEventArgs { NewSize = new Size(ActualWidth, height) }); }
    }
}
namespace Windows.UI.Xaml.Media
{
    public sealed class TranslateTransform { public double Y; }
    public sealed class RectangleGeometry { public Rect Rect; }
}
namespace Windows.UI.Xaml.Media.Animation
{
    public sealed class TransitionCollection : List<EntranceThemeTransition> { }
    public sealed class EntranceThemeTransition { }
    public enum EasingMode { EaseOut }
    public sealed class CubicEase { public EasingMode EasingMode; }
    public sealed class DoubleAnimation { public double From, To; public TimeSpan Duration; public bool EnableDependentAnimation; public object EasingFunction; }
    public sealed class Storyboard
    {
        public static readonly List<Storyboard> Started = new List<Storyboard>();
        public readonly List<DoubleAnimation> Children = new List<DoubleAnimation>();
        public event EventHandler Completed;
        public int Stops;
        public static void SetTarget(DoubleAnimation animation, object target) { }
        public static void SetTargetProperty(DoubleAnimation animation, string property) { }
        public void Begin() { Started.Add(this); }
        public void Stop() { Stops++; }
        public void Finish() { Completed?.Invoke(this, EventArgs.Empty); }
    }
}
internal sealed class ActivityAnimationHarness
{
    readonly FrameworkElement MessagePanel = new FrameworkElement();
    /*PRODUCTION_ANIMATION_METHODS*/
    static void Check(bool passed, string message) { if (!passed) throw new Exception(message); }
    static void Main()
    {
        var page = new ActivityAnimationHarness();
        var element = new FrameworkElement();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        page.BeginActivityEntrance(element); element.Load();
        Check(timer.ElapsedMilliseconds < 500, "Starting an appearance animation waited for its duration");
        var entrance = Storyboard.Started.Last();
        Check(entrance.Children.Count == 2 && entrance.Children.All(a => a.Duration.TotalMilliseconds == 1500), "Thinking/tool appearance must last 1.5 seconds");
        page.CompleteActivityEntrance(element);
        Check(entrance.Stops == 1 && element.Opacity == 1 && ((TranslateTransform)element.RenderTransform).Y == 0, "Fast answer failed to reveal immediately");
        int count = Storyboard.Started.Count;
        element = new FrameworkElement(); page.BeginActivityEntrance(element); page.CompleteActivityEntrance(element); element.Load();
        Check(Storyboard.Started.Count == count, "A late Loaded event faded a fast answer after its placeholder finished");
        element = new FrameworkElement(); page.BeginActivityEntrance(element); element.Load(); element.Unload();
        Check(Storyboard.Started.Last().Stops == 1, "Leaving the page retained the entrance animation");
        Windows.UI.ViewManagement.UISettings.Enabled = false;
        count = Storyboard.Started.Count; element = new FrameworkElement(); page.BeginActivityEntrance(element); element.Load();
        page.SetToolActivityExpanded(element, false);
        Check(Storyboard.Started.Count == count && element.Visibility == Visibility.Collapsed, "System reduced-animation preference was ignored");
        Windows.UI.ViewManagement.UISettings.Enabled = true;
        element = new FrameworkElement(); page.SetToolActivityExpanded(element, false);
        var first = Storyboard.Started.Last();
        Check(first.Children.First().Duration.TotalMilliseconds == 180, "Disclosure must remain a short interaction");
        page.SetToolActivityExpanded(element, true);
        var reversed = Storyboard.Started.Last();
        first.Finish();
        Check(first.Stops == 1 && reversed.Stops == 0 && page.ToolDisclosureFor(element).Animation == reversed, "A stale completion overwrote the reversed disclosure");
        reversed.Finish();
        Check(element.Visibility == Visibility.Visible && double.IsNaN(element.Height) && element.Opacity == 1, "Expansion left a fixed height or hidden text");
        page.SetToolActivityExpanded(element, false); Storyboard.Started.Last().Finish();
        Check(element.Visibility == Visibility.Collapsed, "Closing details did not finish collapsed");
        UiStyleService.IsMdl2 = true;
        count = Storyboard.Started.Count;
        element = new FrameworkElement(); page.BeginActivityEntrance(element); element.Load();
        Check(element.Transitions != null && element.Transitions.Single() is EntranceThemeTransition,
            "MDL2 activity appearance must use the native system entrance");
        Check(Storyboard.Started.Count == count && element.Opacity == 1 && element.RenderTransform == null,
            "MDL2 entrance must not queue the Current custom opacity or translation animation");
        page.CompleteActivityEntrance(element); element.Load();
        Check(element.Transitions == null && Storyboard.Started.Count == count,
            "A fast MDL2 answer must cancel the placeholder's entrance without replaying it");
        Windows.UI.ViewManagement.UISettings.Enabled = false;
        element = new FrameworkElement(); page.BeginActivityEntrance(element); element.Load();
        Check(element.Transitions == null && Storyboard.Started.Count == count,
            "MDL2 native entrance must respect reduced motion");
        Console.WriteLine("PASS: production Current animation timing/reversal and MDL2 native entrance/cancellation/reduced motion (platform stubs, not pixel/frame-rate proof)");
    }
}
