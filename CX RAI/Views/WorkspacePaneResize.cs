using System;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;

namespace CX_RAI.Views
{
    internal static class WorkspacePaneResize
    {
        [ThreadStatic]
        private static ControlTemplate _gripTemplate;

        internal static double ReadWidth(string key, double initial) =>
            ApplicationData.Current.LocalSettings.Values[key] is double width && width >= 220 && width <= 600 ? width : initial;

        internal static void SaveWidth(string key, double width) => ApplicationData.Current.LocalSettings.Values[key] = width;

        internal static Thumb Create(Grid host, string label, bool reverse, Func<double> currentWidth,
            double minimum, Func<double> maximum, Func<double> defaultWidth, Func<bool> isPaneOpen,
            Action<double> applyWidth, Action<double> saveWidth, Thumb edge = null, Action toggle = null)
        {
            if (_gripTemplate == null)
                _gripTemplate = (ControlTemplate)XamlReader.Load(@"
                    <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                                     xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Thumb'>
                        <Grid Background='Transparent'>
                            <VisualStateManager.VisualStateGroups>
                                <VisualStateGroup x:Name='CommonStates'>
                                    <VisualState x:Name='Normal'/>
                                    <VisualState x:Name='PointerOver'>
                                        <Storyboard><DoubleAnimation Storyboard.TargetName='GripMark' Storyboard.TargetProperty='Opacity' To='1' Duration='0'/></Storyboard>
                                    </VisualState>
                                    <VisualState x:Name='Pressed'>
                                        <Storyboard><DoubleAnimation Storyboard.TargetName='GripMark' Storyboard.TargetProperty='Opacity' To='1' Duration='0'/></Storyboard>
                                    </VisualState>
                                </VisualStateGroup>
                            </VisualStateManager.VisualStateGroups>
                            <Border x:Name='GripMark' Width='2' Height='24' HorizontalAlignment='Center'
                                    VerticalAlignment='Center' Opacity='0' IsHitTestVisible='False'
                                    Background='{ThemeResource SystemControlForegroundBaseMediumBrush}'/>
                        </Grid>
                    </ControlTemplate>");
            var grip = edge ?? new Thumb
            {
                Width = 8, MinWidth = 0,
                HorizontalAlignment = reverse ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Template = _gripTemplate, IsTabStop = true, UseSystemFocusVisuals = true
            };
            AutomationProperties.SetName(grip, label);
            ToolTipService.SetToolTip(grip, label);
            double startWidth = 0, targetWidth = 0, origin = 0;
            bool moved = false;
            int direction = reverse ? -1 : 1;
            double Clamp(double width) => Math.Min(maximum(), Math.Max(minimum, width));
            var window = Window.Current.CoreWindow;
            var resizeCursor = new CoreCursor(CoreCursorType.SizeWestEast, 0);
            CoreCursor previousCursor = null;
            bool pointerOver = false;
            var clickTimer = toggle == null ? null : new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(new Windows.UI.ViewManagement.UISettings().DoubleClickTime) };
            if (clickTimer != null) clickTimer.Tick += (sender, args) => { clickTimer.Stop(); toggle(); };
            void ResetWidth()
            {
                if (!isPaneOpen()) return;
                double width = defaultWidth();
                applyWidth(Clamp(width));
                saveWidth(width);
            }
            void RestoreCursor()
            {
                if (ReferenceEquals(window.PointerCursor, resizeCursor)) window.PointerCursor = previousCursor;
            }
            grip.PointerEntered += (sender, args) =>
            {
                pointerOver = true;
                if (ReferenceEquals(window.PointerCursor, resizeCursor)) return;
                previousCursor = window.PointerCursor;
                window.PointerCursor = resizeCursor;
            };
            grip.PointerExited += (sender, args) =>
            {
                pointerOver = false;
                if (!grip.IsDragging) RestoreCursor();
            };
            grip.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((sender, args) =>
            {
                if (!grip.IsDragging) return;
                targetWidth = startWidth = currentWidth();
                origin = args.GetCurrentPoint(host).Position.X;
                moved = false;
            }), true);
            grip.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((sender, args) =>
            {
                if (!grip.IsDragging) return;
                // The grip moves with the pane, so measure against the stationary layout root.
                double offset = args.GetCurrentPoint(host).Position.X - origin;
                if (!moved && Math.Abs(offset) < 3) return;
                if (!moved && edge != null)
                {
                    clickTimer?.Stop();
                    if (!isPaneOpen() && direction * offset > 0) toggle?.Invoke();
                    VisualStateManager.GoToState(grip, "Resizing", true);
                }
                moved = true;
                if (!isPaneOpen()) return;
                double next = Clamp(startWidth + direction * offset);
                if (next == targetWidth) return;
                targetWidth = next;
                applyWidth(targetWidth);
            }), true);
            grip.DragCompleted += (sender, args) =>
            {
                bool open = isPaneOpen();
                if (edge != null) VisualStateManager.GoToState(grip, "Arrow", true);
                if (!pointerOver || !open) RestoreCursor();
                if (!args.Canceled && !moved && clickTimer != null)
                {
                    if (clickTimer.IsEnabled) { clickTimer.Stop(); ResetWidth(); }
                    else if (open) clickTimer.Start();
                    else toggle();
                    return;
                }
                if (!open || !moved || targetWidth == startWidth) return;
                if (args.Canceled) applyWidth(Clamp(startWidth));
                else saveWidth(targetWidth);
            };
            grip.Unloaded += (sender, args) => { clickTimer?.Stop(); RestoreCursor(); };
            if (toggle == null) grip.DoubleTapped += (sender, args) =>
            {
                if (!isPaneOpen()) return;
                if (grip.IsDragging) grip.CancelDrag();
                ResetWidth();
                args.Handled = true;
            };
            grip.KeyDown += (sender, args) =>
            {
                if (toggle != null && (args.Key == VirtualKey.Enter || args.Key == VirtualKey.Space))
                {
                    toggle();
                    args.Handled = true;
                    return;
                }
                if (!isPaneOpen() || (args.Key != VirtualKey.Left && args.Key != VirtualKey.Right)) return;
                double width = currentWidth();
                double next = Clamp(width + direction * (args.Key == VirtualKey.Right ? 12 : -12));
                if (next != width)
                {
                    applyWidth(next);
                    saveWidth(next);
                }
                args.Handled = true;
            };
            return grip;
        }
    }
}
