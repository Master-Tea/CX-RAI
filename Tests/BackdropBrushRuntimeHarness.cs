using System;
using CX_RAI.Services;
using Windows.UI;
using Windows.UI.Composition;
using Microsoft.Graphics.Canvas.Effects;

namespace Windows.UI
{
    public struct Color { public byte A, R, G, B; }
    public static class Colors { public static Color Black = new Color { A = 255 }; }
}
namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static bool HostSupported = true;
        public static bool IsTypePresent(string type) { return true; }
        public static bool IsMethodPresent(string type, string method) { return HostSupported; }
    }
}
namespace Windows.UI.Xaml
{
    public class FrameworkElement { }
    public class Window { public static Window Current = new Window(); public object Content = new FrameworkElement(); public Windows.UI.Core.CoreDispatcher Dispatcher = new Windows.UI.Core.CoreDispatcher(); }
}
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low }
    public class CoreDispatcher { public System.Threading.Tasks.Task RunAsync(CoreDispatcherPriority p, Action action) { action(); return System.Threading.Tasks.Task.CompletedTask; } }
}
namespace Windows.UI.Xaml.Hosting
{
    public static class ElementCompositionPreview
    {
        public static Visual GetElementVisual(object element) { return new Visual(); }
    }
}
namespace Windows.UI.Xaml.Media
{
    public abstract class XamlCompositionBrushBase
    {
        public Color FallbackColor;
        public object CompositionBrush;
        protected abstract void OnConnected();
        protected abstract void OnDisconnected();
        public void Connect() { OnConnected(); }
        public void DisconnectForTest() { OnDisconnected(); }
    }
}
namespace Windows.UI.Composition
{
    public class Visual { public Compositor Compositor = new Compositor(); }
    public class CompositionCapabilities
    {
        public static bool EffectsSupported = true;
        public static CompositionCapabilities GetForCurrentView() { return new CompositionCapabilities(); }
        public bool AreEffectsSupported() { return EffectsSupported; }
    }
    public class CompositionBrush : IDisposable
    {
        public string Kind;
        public bool Disposed;
        public void Dispose() { Disposed = true; }
    }
    public class CompositionBackdropBrush : CompositionBrush { }
    public class CompositionEffectSourceParameter
    {
        public CompositionEffectSourceParameter(string name) { }
    }
    public class CompositionEffectBrush : IDisposable
    {
        public CompositionBrush Source;
        public bool Disposed;
        public CompositionPropertySet Properties = new CompositionPropertySet();
        public void SetSourceParameter(string name, CompositionBrush source) { Source = source; }
        public void Dispose() { Disposed = true; }
    }
    public class CompositionPropertySet
    {
        public System.Collections.Generic.Dictionary<string, float> Scalars = new System.Collections.Generic.Dictionary<string, float>();
        public void InsertScalar(string name, float value) { Scalars[name] = value; }
    }
    public class EffectFactory : IDisposable
    {
        public CompositionEffectBrush CreateBrush() { return new CompositionEffectBrush(); }
        public void Dispose() { }
    }
    public class Compositor
    {
        public static ArithmeticCompositeEffect LastEffect;
        public static CompositionBackdropBrush LastBackdrop;
        public static bool FailFactory;
        public CompositionBackdropBrush CreateHostBackdropBrush() { return LastBackdrop = new CompositionBackdropBrush { Kind = "host" }; }
        public CompositionBackdropBrush CreateBackdropBrush() { return LastBackdrop = new CompositionBackdropBrush { Kind = "app" }; }
        public EffectFactory CreateEffectFactory(ArithmeticCompositeEffect effect, string[] properties)
        {
            if (FailFactory) throw new InvalidOperationException("Test GPU failure");
            if (properties.Length != 5) throw new Exception("Missing live effect parameters");
            LastEffect = effect;
            return new EffectFactory();
        }
    }
}
namespace Microsoft.Graphics.Canvas.Effects
{
    public enum EffectBorderMode { Hard }
    public enum EffectOptimization { Balanced }
    public class ColorSourceEffect { public Color Color; }
    public class GaussianBlurEffect
    {
        public string Name;
        public float BlurAmount;
        public EffectBorderMode BorderMode;
        public EffectOptimization Optimization;
        public object Source;
    }
    public class ArithmeticCompositeEffect
    {
        public string Name;
        public object Source1, Source2;
        public float Source1Amount, Source2Amount, MultiplyAmount, Offset;
    }
}
namespace CX_RAI.Services
{
    public static class NativeHostBackdrop
    {
        public static System.Threading.Tasks.Task<bool> Pending = System.Threading.Tasks.Task.FromResult(true);
        public static System.Threading.Tasks.Task<bool> EnsureEnabledAsync(bool refresh = false) { return Pending; }
    }
    public sealed class LiveDesktopBackdrop : IDisposable
    {
        public static bool IsSupported = true;
        public CompositionBrush Brush;
        public LiveDesktopBackdrop(Compositor compositor, Windows.UI.Xaml.FrameworkElement element)
        { Brush = Compositor.LastBackdrop = new CompositionBackdropBrush { Kind = "custom" }; }
        public void Dispose() { Brush.Dispose(); }
    }
    public static class MaterialEffectService
    {
        public static bool HighContrast;
        public static bool IsHighContrastActive() { return HighContrast; }
    }
    public static class DiagnosticLog { public static void Write(string a, string b, long c = 0, long d = 0, System.Collections.Generic.Dictionary<string, long> metrics = null) { } }
    public static class WallpaperBackdropInterop
    {
        public static int Attempts;
        public static bool Available = true;
        public static CompositionBackdropBrush TryCreate(Compositor compositor)
        {
            Attempts++;
            return Available ? Compositor.LastBackdrop = new CompositionBackdropBrush { Kind = "wallpaper" } : null;
        }
    }
}
public static class BackdropBrushRuntimeRunner
{
    static int assertions;
    static void Assert(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
    static void Check(bool host, int level, string source, int radius, string kind = "native")
    {
        int attempts = WallpaperBackdropInterop.Attempts;
        var brush = new ForcedBackdropBrush(Colors.Black, .23, host, level, .31, kind);
        brush.Connect();
        var effect = (CompositionEffectBrush)brush.CompositionBrush;
        Assert(effect != null && effect.Source.Kind == source, "Wrong backdrop source at " + level);
        Assert(WallpaperBackdropInterop.Attempts - attempts == (kind == "mica" ? 1 : 0), "Radius changed whether the wallpaper API was called");
        var dim = Compositor.LastEffect;
        var tint = (ArithmeticCompositeEffect)dim.Source2;
        var blur = (GaussianBlurEffect)tint.Source2;
        Assert(blur.BlurAmount == radius, "Wrong Gaussian radius at " + level);
        Assert(Math.Abs(tint.Source1Amount - .23) < .00001 && Math.Abs(dim.Source1Amount - .31) < .00001, "Transparency/dimming changed across source switch");
        var backdrop = effect.Source;
        brush.Connect();
        Assert(ReferenceEquals(effect, brush.CompositionBrush), "Second connection leaked the live brush");
        brush.DisconnectForTest();
        Assert(effect.Disposed && backdrop.Disposed && brush.CompositionBrush == null, "Disconnected brush retained compositor resources");
    }
    public static int Main()
    {
        foreach (int level in new[] { 0, 1, 24, 29, 30, 99, 100 }) Check(true, level, "custom", level, "gaussian");
        foreach (int level in new[] { 0, 29, 30, 31, 60, 98, 99, 100 }) Check(true, level, "host", level);
        foreach (int level in new[] { 0, 24, 29, 30, 99, 100 }) Check(true, level, "wallpaper", level, "mica");
        var live = new ForcedBackdropBrush(Colors.Black, .23, true, 0, .31, "gaussian");
        live.Connect();
        var graph = (CompositionEffectBrush)live.CompositionBrush;
        var source = graph.Source;
        Assert(live.UpdateAppearance(.125, 18.7, .268), "Live update rejected fractional Gaussian parameters");
        Assert(ReferenceEquals(graph, live.CompositionBrush) && ReferenceEquals(source, graph.Source) && !source.Disposed, "Live preview recreated or disposed the source graph");
        Assert(Math.Abs(graph.Properties.Scalars["Blur.BlurAmount"] - 18.7) < .00001 && graph.Properties.Scalars["Tint.Source1Amount"] == .125f && Math.Abs(graph.Properties.Scalars["Shade.Source1Amount"] - .268) < .00001, "GPU parameters did not receive slider values");
        Assert(live.UpdateAppearance(.125, 30, .268), "Gaussian rejected the old native boundary");
        Assert(live.UpdateAppearance(.1, 100, .2), "Gaussian rejected the old wallpaper boundary");
        Assert(ReferenceEquals(graph, live.CompositionBrush) && ReferenceEquals(source, graph.Source) && graph.Source.Kind == "custom" &&
            graph.Properties.Scalars["Blur.BlurAmount"] == 100, "Radius 100 switched the Gaussian source to Mica");
        live.DisconnectForTest();
        var delayedEnable = new System.Threading.Tasks.TaskCompletionSource<bool>();
        NativeHostBackdrop.Pending = delayedEnable.Task;
        var delayed = new ForcedBackdropBrush(Colors.Black, .2, true, 60, 0);
        delayed.Connect();
        Assert(delayed.CompositionBrush != null, "Native graph must connect before the Helper enables its frame policy");
        delayed.DisconnectForTest();
        delayedEnable.SetResult(true);
        Assert(delayed.CompositionBrush == null, "Late Helper completion resurrected a disconnected native brush");
        NativeHostBackdrop.Pending = System.Threading.Tasks.Task.FromResult(false);
        delayed.Connect();
        Assert(delayed.CompositionBrush == null, "Failed Helper activation connected a black native source");
        delayed.DisconnectForTest();
        NativeHostBackdrop.Pending = System.Threading.Tasks.Task.FromResult(true);
        foreach (int level in new[] { 0, 99, 100 }) Check(false, level, "app", level);
        WallpaperBackdropInterop.Available = false;
        var noWallpaper = new ForcedBackdropBrush(Colors.Black, .2, true, 24, 0, "mica");
        noWallpaper.Connect();
        Assert(noWallpaper.CompositionBrush == null && noWallpaper.NeedsReconnect, "Unavailable Mica silently substituted a HostBackdrop or lost its rebuild state");
        noWallpaper.DisconnectForTest();
        Assert(noWallpaper.NeedsReconnect, "XAML cleanup erased a source failure that still needs rebuilding");
        WallpaperBackdropInterop.Available = true;
        noWallpaper.Connect();
        Assert(noWallpaper.CompositionBrush != null && !noWallpaper.NeedsReconnect, "A recovered wallpaper source could not rebuild its brush");
        noWallpaper.DisconnectForTest();
        Windows.Foundation.Metadata.ApiInformation.HostSupported = false;
        LiveDesktopBackdrop.IsSupported = false;
        var unsupported = new ForcedBackdropBrush(Colors.Black, .2, true, 0, 0, "gaussian");
        unsupported.Connect();
        Assert(unsupported.CompositionBrush == null, "Unavailable Gaussian silently sampled another source");
        Windows.Foundation.Metadata.ApiInformation.HostSupported = true;
        LiveDesktopBackdrop.IsSupported = true;
        Compositor.FailFactory = true;
        var failure = new ForcedBackdropBrush(Colors.Black, .2, true, 99, 0);
        failure.Connect();
        Assert(failure.CompositionBrush == null && Compositor.LastBackdrop.Disposed && failure.NeedsReconnect, "GPU failure leaked the host backdrop or lost its rebuild state");
        Compositor.FailFactory = false;
        var supplied = new CompositionBrush { Kind = "provided" };
        var owned = new ForcedBackdropBrush(Colors.Black, .2, true, 100, 0, "native", supplied);
        owned.Connect();
        var ownedGraph = (CompositionEffectBrush)owned.CompositionBrush;
        Assert(ReferenceEquals(ownedGraph.Source, supplied), "Provided source was replaced by kind or radius");
        owned.DisconnectForTest();
        Assert(ownedGraph.Disposed && !supplied.Disposed, "Brush disposed its externally owned source");
        MaterialEffectService.HighContrast = true;
        unsupported.Connect();
        Assert(unsupported.CompositionBrush == null, "High contrast activated a transparent brush");
        MaterialEffectService.HighContrast = false;
        CompositionCapabilities.EffectsSupported = false;
        unsupported.Connect();
        Assert(unsupported.CompositionBrush == null, "Unsupported GPU activated backdrop effects");
        Console.WriteLine("PASS: production explicit backdrop sources, independent radius, no material substitution, host order and disposal; assertions=" + assertions);
        return 0;
    }
}
