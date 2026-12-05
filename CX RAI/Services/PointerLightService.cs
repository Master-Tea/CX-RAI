using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CX_RAI.Models;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Effects;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace CX_RAI.Services
{
    // A light field is visible only through a control's one-DIP border mask.
    // No page/panel background or filled pointer disk is ever a rendering target.
    public static class PointerLightService
    {
        private const double Radius = 60;
        private static readonly ConditionalWeakTable<Window, State> States = new ConditionalWeakTable<Window, State>();
        private static readonly ConditionalWeakTable<FrameworkElement, State> PopupStates = new ConditionalWeakTable<FrameworkElement, State>();
        public static void InitializeWindow(Frame root)
        {
            var window = Window.Current;
            if (window != null && root != null) States.GetValue(window, ignored => new State(window)).Attach(root);
        }
        public static void RefreshCurrentWindow()
        {
            State state;
            if (Window.Current != null && States.TryGetValue(Window.Current, out state)) state.ResetRenderer();
            if (Window.Current != null)
                foreach (var popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                    if (popup.Child is FrameworkElement root && PopupStates.TryGetValue(root, out state)) state.ResetRenderer();
        }
        public static void InitializePopup(FrameworkElement root)
        {
            var window = Window.Current;
            if (window == null || root == null) return;
            State main;
            if (States.TryGetValue(window, out main)) main.HideForPopup();
            PopupStates.GetValue(root, ignored => new State(window, true)).Attach(root);
        }
        private sealed class State : IDisposable
        {
            private readonly Window _window;
            private readonly bool _popup;
            private readonly AccessibilitySettings _accessibility = new AccessibilitySettings();
            private readonly PointerLightInteraction _interaction = new PointerLightInteraction();
            private readonly PointerEventHandler _move, _release, _exit, _cancel, _captureLost;
            private FrameworkElement _root;
            private Control _target;
            private ContainerVisual _border;
            private PointLight _point;
            private CompositionPropertySet _properties;
            private Image _softwareEdge;
            private Grid _softwareParent;
            private WriteableBitmap _bitmap;
            private byte[] _pixels;
            private bool _software, _closed, _rendererAttempted;

            internal State(Window window, bool popup = false)
            {
                _window = window;
                _popup = popup;
                _move = Move;
                _release = (sender, args) => End(args, true, false);
                _captureLost = (sender, args) => End(args, true, false);
                _exit = (sender, args) => End(args, false, true);
                _cancel = (sender, args) => End(args, false, false);
                window.Closed += Closed;
                window.Activated += Activated;
                window.VisibilityChanged += VisibilityChanged;
                _accessibility.HighContrastChanged += HighContrastChanged;
            }
            internal void Attach(FrameworkElement root)
            {
                if (_closed || ReferenceEquals(_root, root)) return;
                DetachRoot();
                _root = root;
                root.AddHandler(UIElement.PointerEnteredEvent, _move, true);
                root.AddHandler(UIElement.PointerMovedEvent, _move, true);
                root.AddHandler(UIElement.PointerPressedEvent, _move, true);
                root.AddHandler(UIElement.PointerReleasedEvent, _release, true);
                root.AddHandler(UIElement.PointerCanceledEvent, _cancel, true);
                root.AddHandler(UIElement.PointerCaptureLostEvent, _captureLost, true);
                root.AddHandler(UIElement.PointerExitedEvent, _exit, true);
                root.AddHandler(UIElement.PointerWheelChangedEvent, _cancel, true);
                if (root is Frame frame) frame.Navigated += Navigated;
                root.Unloaded += Unloaded;
                root.LayoutUpdated += LayoutUpdated;
            }
            private static bool IsTarget(Control control) => control != null &&
                (control is ButtonBase || control is SelectorItem) && control.IsEnabled &&
                control.IsHitTestVisible && control.Visibility == Visibility.Visible &&
                control.ActualWidth > 1 && control.ActualHeight > 1;

            private Control FindTarget(PointerRoutedEventArgs args)
            {
                for (var current = args.OriginalSource as DependencyObject; current != null && !ReferenceEquals(current, _root); current = VisualTreeHelper.GetParent(current))
                {
                    var control = current as Control;
                    if (IsTarget(control) && InsideEdge(control, args)) return control;
                }
                return null;
            }
            private static bool InsideEdge(FrameworkElement target, PointerRoutedEventArgs args)
            {
                var position = args.GetCurrentPoint(target).Position;
                return PointerLightInteraction.InsideEdge(position.X, position.Y, target.ActualWidth, target.ActualHeight, Radius);
            }
            private void Move(object sender, PointerRoutedEventArgs args)
            {
                if (_closed || _accessibility.HighContrast || !ServerConfig.GetPointerLightEnabled()) { Hide(); return; }
                var p = args.GetCurrentPoint(_root);
                bool mouse = args.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
                if (!_interaction.Move(args.Pointer.PointerId, mouse, p.IsInContact, p.Position.X, p.Position.Y)) return;
                var target = FindTarget(args);
                if (target == null) { Hide(false); return; }
                if (!ReferenceEquals(_target, target))
                {
                    DisposeRenderer();
                    _target = target;
                    target.SizeChanged += TargetSizeChanged;
                    target.Unloaded += TargetUnloaded;
                }
                if (!_rendererAttempted) CreateRenderer();
                Point local = args.GetCurrentPoint(target).Position;
                if (_software) ShowSoftwareEdge(local);
                else if (_point != null && _border != null)
                {
                    _properties.InsertScalar("X", (float)local.X);
                    _properties.InsertScalar("Y", (float)local.Y);
                    _border.Opacity = .85f;
                }
                // Feedback does not consume/capture input; scrolling and buttons retain it.
            }
            private void End(PointerRoutedEventArgs args, bool released, bool exited)
            {
                var p = args.GetCurrentPoint(_root).Position;
                bool inside = p.X >= 0 && p.Y >= 0 && p.X < _root.ActualWidth && p.Y < _root.ActualHeight;
                bool near = inside && _target != null && InsideEdge(_target, args);
                if (exited && near && !ReferenceEquals(args.OriginalSource, _root) && !ReferenceEquals(args.OriginalSource, _target)) return;
                _interaction.End(args.Pointer.PointerId, released && near && args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
                if (!_interaction.Visible) HideVisual();
            }
            [MethodImpl(MethodImplOptions.NoInlining)]
            private void CreateRenderer()
            {
                _rendererAttempted = true;
                try
                {
                    bool effects = !ApiInformation.IsTypePresent("Windows.UI.Composition.CompositionCapabilities") || CompositionCapabilities.GetForCurrentView().AreEffectsSupported();
                    // Cutoff is contract v6/17134. WP (14393-15254) uses the exact CPU
                    // border mask instead of an infinite PointLight tail or unsupported API.
                    if (!effects || !ApiInformation.IsPropertyPresent("Windows.UI.Composition.PointLight", "MaxAttenuationCutoff") ||
                        ElementCompositionPreview.GetElementChildVisual(_target) != null) { CreateSoftwareRenderer(); return; }
                    var targetVisual = ElementCompositionPreview.GetElementVisual(_target);
                    var compositor = targetVisual.Compositor;
                    var lighting = new SceneLightingEffect { AmbientAmount = 0, DiffuseAmount = 1, SpecularAmount = 0 };
                    var glow = new AlphaMaskEffect { Source = new ColorSourceEffect { Color = Colors.White }, AlphaMask = new LuminanceToAlphaEffect { Source = lighting } };
                    CompositionEffectBrush brush;
                    using (var factory = compositor.CreateEffectFactory(glow)) brush = factory.CreateBrush();
                    _properties = compositor.CreatePropertySet();
                    _properties.InsertScalar("Width", (float)_target.ActualWidth);
                    _properties.InsertScalar("Height", (float)_target.ActualHeight);
                    _properties.InsertScalar("X", 0); _properties.InsertScalar("Y", 0);
                    _border = compositor.CreateContainerVisual();
                    _border.Clip = compositor.CreateInsetClip();
                    _border.Opacity = 0;
                    Animate(_border, "Size", "Vector2(State.Width, State.Height)");
                    _point = compositor.CreatePointLight();
                    _point.Color = Colors.White;
                    _point.CoordinateSpace = targetVisual;
                    Animate(_point, "Offset", "Vector3(State.X, State.Y, 30)");
                    _point.ConstantAttenuation = .5f;
                    _point.LinearAttenuation = 0;
                    _point.QuadraticAttenuation = .0005f;
                    SetCutoff(_point);
                    // Four strips form one continuous one-DIP optical mask. All use the
                    // same radial light field; an entire edge never switches to a flat color.
                    string[] sizes = { "Vector2(State.Width, 1)", "Vector2(State.Width, 1)", "Vector2(1, Max(State.Height - 2, 0))", "Vector2(1, Max(State.Height - 2, 0))" };
                    string[] offsets = { "Vector3(0,0,0)", "Vector3(0,State.Height - 1,0)", "Vector3(0,1,0)", "Vector3(State.Width - 1,1,0)" };
                    for (int i = 0; i < 4; i++)
                    {
                        var edge = compositor.CreateSpriteVisual();
                        edge.Brush = brush;
                        Animate(edge, "Size", sizes[i]); Animate(edge, "Offset", offsets[i]);
                        _border.Children.InsertAtTop(edge);
                        _point.Targets.Add(edge);
                    }
                    ElementCompositionPreview.SetElementChildVisual(_target, _border);
                    DiagnosticLog.Write("pointer-light", "control-border-pointlight-connected");
                }
                catch (Exception error)
                {
                    DisposeVisuals();
                    DiagnosticLog.Write("pointer-light", "border-software-fallback", 0, error.HResult);
                    CreateSoftwareRenderer();
                }
            }
            private void Animate(CompositionObject target, string property, string expression)
            {
                // Expressions also avoid CoreRuntime 1.1's Numerics projection mismatch.
                using (var animation = _properties.Compositor.CreateExpressionAnimation(expression))
                { animation.SetReferenceParameter("State", _properties); target.StartAnimation(property, animation); }
            }
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void SetCutoff(PointLight light)
            {
                light.MinAttenuationCutoff = 30;
                light.MaxAttenuationCutoff = (float)Math.Sqrt(Radius * Radius + 30 * 30);
            }
            private void CreateSoftwareRenderer()
            {
                _rendererAttempted = true; _software = true;
                // Flyouts have a separate visual/input root. Use an existing template
                // grid above the row, keeping its ScrollViewer clipping and layout.
                for (DependencyObject node = VisualTreeHelper.GetParent(_target); node != null; node = VisualTreeHelper.GetParent(node))
                {
                    if (node is Grid grid) _softwareParent = grid;
                    if (ReferenceEquals(node, _root)) break;
                }
                if (_softwareParent == null) return;
                _softwareEdge = new Image { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false, Opacity = 0, Stretch = Stretch.Fill, Tag = "PointerLightBorderMask" };
                Grid.SetRowSpan(_softwareEdge, Math.Max(1, _softwareParent.RowDefinitions.Count));
                Grid.SetColumnSpan(_softwareEdge, Math.Max(1, _softwareParent.ColumnDefinitions.Count));
                Canvas.SetZIndex(_softwareEdge, 32767);
                _softwareParent.Children.Add(_softwareEdge);
                DiagnosticLog.Write("pointer-light", "control-border-software-connected");
            }
            private void ShowSoftwareEdge(Point local)
            {
                if (_softwareEdge == null || _target == null) return;
                int width = Math.Max(2, Math.Min(1024, (int)Math.Ceiling(_target.ActualWidth)));
                int height = Math.Max(2, Math.Min(1024, (int)Math.Ceiling(_target.ActualHeight)));
                if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
                { _bitmap = new WriteableBitmap(width, height); _pixels = new byte[width * height * 4]; _softwareEdge.Source = _bitmap; }
                CompatibleEffectPixels.Border(_pixels, width, height, local.X, local.Y, _target.ActualWidth, _target.ActualHeight, Radius);
                using (var stream = _bitmap.PixelBuffer.AsStream()) stream.Write(_pixels, 0, _pixels.Length);
                _bitmap.Invalidate();
                Rect bounds = _target.TransformToVisual(_softwareParent).TransformBounds(new Rect(0, 0, _target.ActualWidth, _target.ActualHeight));
                var origin = new Point(bounds.X, bounds.Y);
                _softwareEdge.Width = bounds.Width; _softwareEdge.Height = bounds.Height;
                _softwareEdge.Margin = new Thickness(origin.X, origin.Y, 0, 0);
                bounds = Intersect(bounds, new Rect(0, 0, _softwareParent.ActualWidth, _softwareParent.ActualHeight));
                for (DependencyObject parent = VisualTreeHelper.GetParent(_target); parent != null && !ReferenceEquals(parent, _softwareParent); parent = VisualTreeHelper.GetParent(parent))
                {
                    var viewport = parent as ScrollViewer;
                    if (viewport != null) bounds = Intersect(bounds, viewport.TransformToVisual(_softwareParent).TransformBounds(new Rect(0, 0, viewport.ActualWidth, viewport.ActualHeight)));
                }
                _softwareEdge.Clip = new RectangleGeometry { Rect = new Rect(bounds.X - origin.X, bounds.Y - origin.Y, bounds.Width, bounds.Height) };
                _softwareEdge.Opacity = 1;
            }
            private static Rect Intersect(Rect a, Rect b)
            {
                double x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
                return new Rect(x, y, Math.Max(0, Math.Min(a.Right, b.Right) - x), Math.Max(0, Math.Min(a.Bottom, b.Bottom) - y));
            }
            private void Hide(bool clearInteraction = true)
            { if (clearInteraction) _interaction.Hide(); else _interaction.Suspend(); HideVisual(); }
            private void HideVisual()
            { if (_border != null) _border.Opacity = 0; if (_softwareEdge != null) _softwareEdge.Opacity = 0; }
            internal void ResetRenderer() { Hide(); DisposeRenderer(); }
            internal void HideForPopup() { Hide(); }
            private void Navigated(object sender, NavigationEventArgs args) { ResetRenderer(); }
            private void Unloaded(object sender, RoutedEventArgs args) { if (_popup) Dispose(); else ResetRenderer(); }
            private void TargetUnloaded(object sender, RoutedEventArgs args) { ResetRenderer(); }
            private void LayoutUpdated(object sender, object args)
            {
                if (_target == null || !_interaction.Visible) return;
                if (!IsTarget(_target)) { Hide(); return; }
                if (!_software || _softwareEdge == null || _softwareEdge.Opacity == 0) return;
                var bounds = _target.TransformToVisual(_softwareParent).TransformBounds(new Rect(0, 0, _target.ActualWidth, _target.ActualHeight));
                if (Math.Abs(bounds.X - _softwareEdge.Margin.Left) > .5 || Math.Abs(bounds.Y - _softwareEdge.Margin.Top) > .5)
                    HideVisual(); // Scrolling/reflow must never leave a detached edge floating above content.
            }
            private void TargetSizeChanged(object sender, SizeChangedEventArgs args)
            { _properties?.InsertScalar("Width", (float)args.NewSize.Width); _properties?.InsertScalar("Height", (float)args.NewSize.Height); Hide(); }
            private void Activated(object sender, WindowActivatedEventArgs args)
            { if (args.WindowActivationState == CoreWindowActivationState.Deactivated) Hide(); }
            private void VisibilityChanged(object sender, VisibilityChangedEventArgs args) { if (!args.Visible) Hide(); }
            private void HighContrastChanged(AccessibilitySettings sender, object args)
            { _ = _window.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (!_closed) ResetRenderer(); }); }
            private void Closed(object sender, CoreWindowEventArgs args) { Dispose(); }
            private void DisposeRenderer()
            {
                DisposeVisuals();
                if (_target != null) { _target.SizeChanged -= TargetSizeChanged; _target.Unloaded -= TargetUnloaded; _target = null; }
            }
            private void DisposeVisuals()
            {
                HideVisual();
                _border?.Children.RemoveAll();
                if (_border != null && _target != null && ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(_target), _border)) ElementCompositionPreview.SetElementChildVisual(_target, null);
                _point?.Targets.RemoveAll(); _point?.Dispose(); _point = null;
                // XAML may still hit-test the detached visuals until its next composition commit.
                _border = null;
                _properties = null;
                if (_softwareEdge != null) _softwareParent?.Children.Remove(_softwareEdge);
                _softwareEdge = null; _softwareParent = null; _bitmap = null; _pixels = null; _software = false; _rendererAttempted = false;
            }
            private void DetachRoot()
            {
                ResetRenderer();
                if (_root == null) return;
                _root.RemoveHandler(UIElement.PointerEnteredEvent, _move); _root.RemoveHandler(UIElement.PointerMovedEvent, _move);
                _root.RemoveHandler(UIElement.PointerPressedEvent, _move); _root.RemoveHandler(UIElement.PointerReleasedEvent, _release);
                _root.RemoveHandler(UIElement.PointerCanceledEvent, _cancel); _root.RemoveHandler(UIElement.PointerCaptureLostEvent, _captureLost);
                _root.RemoveHandler(UIElement.PointerExitedEvent, _exit); _root.RemoveHandler(UIElement.PointerWheelChangedEvent, _cancel);
                if (_root is Frame frame) frame.Navigated -= Navigated;
                _root.Unloaded -= Unloaded; _root.LayoutUpdated -= LayoutUpdated; _root = null;
            }
            public void Dispose()
            {
                if (_closed) return; _closed = true;
                if (_popup && _root != null) PopupStates.Remove(_root);
                DetachRoot();
                _window.Closed -= Closed; _window.Activated -= Activated; _window.VisibilityChanged -= VisibilityChanged;
                _accessibility.HighContrastChanged -= HighContrastChanged;
                if (!_popup) States.Remove(_window);
            }
        }
    }
}
