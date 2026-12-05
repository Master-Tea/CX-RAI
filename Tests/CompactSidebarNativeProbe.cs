using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using CX_RAI.Views;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace CX_RAI
{
    internal static class FullPageCompactSidebarProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static object Field(object page, string name) => page.GetType().GetField(name, Private).GetValue(page);
        private static object Invoke(object page, string name, params object[] args) => page.GetType().GetMethod(name, Private).Invoke(page, args);
        private static FrameworkElement Icon(object page, string name) => (FrameworkElement)page.GetType()
            .GetMethod("FindCompactSidebarIcon", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { Field(page, name) });
        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match) yield return match;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }
        private static bool Within(DependencyObject element, DependencyObject parent)
        {
            while (element != null) { if (ReferenceEquals(element, parent)) return true; element = VisualTreeHelper.GetParent(element); }
            return false;
        }
        private static double VisibleOpacity(FrameworkElement visual, DependencyObject root)
        {
            if (visual == null || visual.ActualWidth <= 0 || visual.ActualHeight <= 0) return 0;
            double opacity = 1;
            for (DependencyObject element = visual; element != null; element = VisualTreeHelper.GetParent(element))
            {
                if (element is UIElement ancestor)
                {
                    if (ancestor.Visibility != Visibility.Visible) return 0;
                    opacity *= ancestor.Opacity;
                }
                if (ReferenceEquals(element, root)) return opacity;
            }
            return 0;
        }
        private static FrameworkElement[] ExpandedIcons(MainPage main) => new[]
        {
            Icon(main, "SearchBox"), Icon(main, "NewChatButton"), Icon(main, "TemporaryChatButton"),
            (FrameworkElement)Field(main, "UserAvatarBorder"),
            Icon(main, UiStyleService.IsMdl2 ? "Mdl2FileLibraryCommand" : "FileLibraryButton"),
            Icon(main, UiStyleService.IsMdl2 ? "Mdl2ScanLoginCommand" : "ScanLoginButton"),
            Icon(main, UiStyleService.IsMdl2 ? "Mdl2SettingsCommand" : "SettingsButton")
        };
        private static Dictionary<int, FrameworkElement> MovingIcons(object motion) =>
            (Dictionary<int, FrameworkElement>)Field(motion, "Icons");

        private static async Task CheckMotionAsync(MainPage main, Grid root, bool pane, bool open, Border cue,
            bool animations, Action<bool, string> check, bool rapid = false)
        {
            var bar = (CommandBar)Field(main, "Mdl2ChatCommands");
            var realName = (TextBlock)Field(main, "UsernameTextBlock");
            var compact = ((List<FrameworkElement>)Field(main, "_compactSidebarIcons")).ToArray();
            var expanded = ExpandedIcons(main);
            string label = rapid ? "pane-reverse" : (pane ? "pane-" : "footer-") + (open ? "open" : "close");
            Canvas layer = null;
            int reverseAfter = 50;
            void Toggle()
            {
                if (pane) Invoke(main, "SetMdl2PaneOpen", open);
                else bar.IsOpen = open;
                root.UpdateLayout();
                if (!pane)
                {
                    check(VisibleOpacity(realName, root) > .01 && VisibleOpacity(expanded[3], root) > .01 &&
                        VisibleOpacity(expanded[4], root) > .01, label + " keeps the live profile and visible file glyph in the native footer");
                    return;
                }
                var motion = Field(main, "_compactSidebarMotion");
                var name = (TextBlock)Field(main, "_sidebarUsernameMotion");
                if (!animations)
                {
                    check(motion == null && name == null, label + " respects disabled system animations");
                    return;
                }
                check(motion != null && name != null, label + " starts icon and name motion");
                if (motion == null || name == null) return;
                if (rapid) reverseAfter = Math.Max(32, (int)(((TimeSpan)Field(motion, "Duration")).TotalMilliseconds / 3));
                layer = (Canvas)Field(motion, "Layer");
                check(ReferenceEquals(layer.Parent, root) && ReferenceEquals(name.Parent, layer) && !layer.IsHitTestVisible,
                    label + " uses a noninteractive motion layer");
                check(VisibleOpacity(realName, root) == 0 && MovingIcons(motion).Keys.All(index =>
                    VisibleOpacity(expanded[index], root) == 0 && (!pane || VisibleOpacity(compact[index], root) == 0)),
                    label + " hides participating live visuals, including through branch opacity");
            }
            void Reverse()
            {
                check(layer != null && layer.Parent != null, label + " reverses before the first motion settles");
                Invoke(main, "SetMdl2PaneOpen", false);
            }

            int stage = rapid ? 30 : pane ? (open ? 10 : 20) : (open ? 40 : 50);
            if (cue != null)
            {
                cue.Background = CaptureCue(stage + 1);
                await Task.Delay(270);
                cue.Background = CaptureCue(stage + 2);
            }
            Toggle();
            if (rapid)
            {
                await Task.Delay(reverseAfter);
                if (cue != null) cue.Background = CaptureCue(stage + 3);
                Reverse();
            }
            await Task.Delay(720);
            if (cue != null)
            {
                cue.Background = CaptureCue(stage + 4);
                await Task.Delay(200);
            }
            root.UpdateLayout();
            bool expandedSettled = !pane || (open && !rapid);
            check(Field(main, "_compactSidebarMotion") == null && Field(main, "_sidebarUsernameMotion") == null &&
                (layer == null || layer.Parent == null) && VisibleOpacity(expandedSettled ? expanded[3] : compact[3], root) > .9 &&
                (expandedSettled ? VisibleOpacity(realName, root) > .9 : VisibleOpacity(realName, root) == 0),
                label + " settles to the correct visible live profile and removes motion artifacts");
        }

        private static SolidColorBrush CaptureCue(int value) => new SolidColorBrush(Color.FromArgb(255, 14, (byte)(4 * value), 248));

        private static async Task CheckMoreThenToggleAsync(MainPage main, Action<bool, string> check)
        {
            var bar = (CommandBar)Field(main, "Mdl2ChatCommands");
            var pane = (SplitView)Field(main, "Mdl2NavigationView");
            var toggle = (Button)Field(main, "HamburgerButton");
            void Click(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            var more = Descendants<Button>(bar).Single(button => button.Name == "MoreButton");
            var states = typeof(PointerLightService).GetField("States", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            object[] lookup = { Window.Current, null };
            check((bool)states.GetType().GetMethod("TryGetValue").Invoke(states, lookup), "Window pointer-light service is attached");
            var renderer = lookup[1];
            main.Width = 1100;
            Invoke(main, "UpdateSidebarLayout", 1100d);
            foreach (int clicks in new[] { 2, 3 })
            {
                Invoke(main, "SetMdl2PaneOpen", true);
                await Task.Delay(550);
                main.UpdateLayout();
                Invoke(renderer, "ResetRenderer");
                check(ElementCompositionPreview.GetElementChildVisual(more) == null, "The More button has no existing hand-in visual");
                var compositor = ElementCompositionPreview.GetElementVisual(more).Compositor;
                var light = compositor.CreateContainerVisual();
                var edge = compositor.CreateSpriteVisual();
                light.Children.InsertAtTop(edge);
                ElementCompositionPreview.SetElementChildVisual(more, light);
                renderer.GetType().GetField("_target", Private).SetValue(renderer, more);
                renderer.GetType().GetField("_border", Private).SetValue(renderer, light);
                Click(more);
                await Task.Delay(clicks == 2 ? 60 : 550);
                check(bar.IsOpen && pane.IsPaneOpen, "More opens the native footer before sidebar clicks");
                Invoke(renderer, "ResetRenderer");
                check(ElementCompositionPreview.GetElementChildVisual(more) == null, "Leaving More detaches its hover visual");
                check(light.Properties != null && edge.Properties != null,
                    "XAML can still inspect the detached hover container and sprite for hit testing");
                for (int index = 0; index < clicks; index++)
                {
                    Click(toggle);
                    await Task.Delay(45);
                }
                await Task.Delay(650);
                bool open = clicks % 2 == 0;
                check(pane.IsPaneOpen == open && !bar.IsOpen && Field(main, "_compactSidebarMotion") == null &&
                    ((Grid)Field(main, "SidebarPanel")).Visibility == (open ? Visibility.Visible : Visibility.Collapsed),
                    $"More followed by {clicks} sidebar clicks settles without a popup or animation");
            }
        }

        private static async Task CheckSidebarMotionAsync(MainPage main, Grid root, bool animations, bool capture,
            Action<bool, string> check, StringBuilder log)
        {
            if (capture) check(animations, "System animations are enabled for capture");
            else log.AppendLine("SKIP VISUAL: desktop capture fixture not enabled for this QA identity");
            var name = (TextBlock)Field(main, "UsernameTextBlock");
            var pane = (Grid)Field(main, "SidebarPanel");
            var icon = UiStyleService.IsMdl2 ? ((AppBarButton)Field(main, "Mdl2FileLibraryCommand")).Icon : null;
            Brush savedName = name.Foreground, savedIcon = icon?.Foreground, savedRow = null;
            TextBlock row = null;
            Border cue = null;
            var failures = new List<string>();
            void MotionCheck(bool value, string message)
            {
                if (value) check(true, message);
                else { failures.Add(message); log.AppendLine("FAIL MOTION " + message); }
            }
            async Task Probe(bool paneTransition, bool open, bool rapid = false)
            {
                try { await CheckMotionAsync(main, root, paneTransition, open, cue, animations, MotionCheck, rapid); }
                catch (Exception error)
                {
                    MotionCheck(false, (paneTransition ? "pane" : "footer") + (rapid ? "-reverse" : open ? "-open" : "-close") + ": " + error);
                }
            }
            try
            {
                if (capture)
                {
                    main.Width = 1100;
                    Invoke(main, "UpdateSidebarLayout", 1100d);
                    cue = new Border { Width = 10, Height = 10, Margin = new Thickness(2, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
                    Grid.SetRowSpan(cue, root.RowDefinitions.Count);
                    Grid.SetColumnSpan(cue, root.ColumnDefinitions.Count);
                    root.Children.Add(cue);
                    Invoke(main, "SetMdl2PaneOpen", true);
                    await Task.Delay(720);
                    root.UpdateLayout();
                    row = Descendants<TextBlock>(pane).First(text => text.Text == "Pinned conversation" && VisibleOpacity(text, root) > 0);
                    savedRow = row.Foreground;
                    row.Foreground = new SolidColorBrush(Colors.Red);
                    name.Foreground = new SolidColorBrush(Colors.Magenta);
                    if (icon != null) icon.Foreground = new SolidColorBrush(Colors.Lime);
                    Invoke(main, "SetMdl2PaneOpen", false);
                    await Task.Delay(720);
                }
                await Probe(true, true);
                await Probe(true, false);
                if (animations) await Probe(true, true, rapid: true);
                Invoke(main, "SetMdl2PaneOpen", true);
                await Task.Delay(720);
                if (UiStyleService.IsMdl2)
                {
                    await Probe(false, true);
                    await Probe(false, false);
                }
                check(failures.Count == 0, "Motion checks failed: " + failures.Count + "; see per-case results");
                if (capture) log.AppendLine("CAPTURE READY: desktop runner must verify the marked pixel sequences");
            }
            finally
            {
                if (row != null) row.Foreground = savedRow;
                name.Foreground = savedName;
                if (icon != null) icon.Foreground = savedIcon;
                if (capture)
                {
                    if (cue != null) root.Children.Remove(cue);
                    main.Width = 480;
                    Invoke(main, "UpdateSidebarLayout", 480d);
                    Invoke(main, "SetMdl2PaneOpen", true);
                    await Task.Delay(550);
                }
            }
        }

        private static async Task CheckUnloadAsync(MainPage main, Frame host, Action<bool, string> check)
        {
            Invoke(main, "SetMdl2PaneOpen", true);
            var motion = Field(main, "_compactSidebarMotion");
            check(motion != null, "A sidebar transition is running before unload");
            var layer = (Canvas)Field(motion, "Layer");
            var root = (Grid)Field(main, "MainRoot");
            var liveAvatar = (Border)Field(main, "UserAvatarBorder");
            var unloaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            RoutedEventHandler onUnload = (sender, args) => unloaded.TrySetResult(true);
            var owner = (Panel)host.Parent;
            int index = owner.Children.IndexOf(host);
            main.Unloaded += onUnload;
            try
            {
                owner.Children.RemoveAt(index);
                check(await Task.WhenAny(unloaded.Task, Task.Delay(1200)) == unloaded.Task, "Detaching the host unloads the real page");
                check(Field(main, "_compactSidebarMotion") == null && Field(main, "_sidebarUsernameMotion") == null &&
                    !root.Children.Contains(layer) && liveAvatar.Opacity > 0,
                    $"Unload clears motion and restores the live avatar (motion={Field(main, "_compactSidebarMotion") != null}; " +
                    $"username={Field(main, "_sidebarUsernameMotion") != null}; layer={root.Children.Contains(layer)}; avatar opacity={liveAvatar.Opacity})");
            }
            finally
            {
                main.Unloaded -= onUnload;
                owner.Children.Insert(index, host);
            }
            await Task.Delay(250);
        }
        // The production title-button content from 58c9f1a, before actions were reordered.
        private const string OriginalHeaderButton = @"<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            Padding='12,8' HorizontalAlignment='Stretch' HorizontalContentAlignment='Stretch' Background='Transparent' BorderThickness='0'>
            <Grid VerticalAlignment='Center'><Grid.ColumnDefinitions>
                <ColumnDefinition Width='24'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='20'/>
            </Grid.ColumnDefinitions>
            <FontIcon Glyph='{Binding Glyph}' FontFamily='Segoe MDL2 Assets' FontSize='16' VerticalAlignment='Center'/>
            <TextBlock Grid.Column='1' Text='{Binding Title}' Style='{StaticResource BodyTextBlockStyle}' FontSize='{Binding TitleFontSize}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>
            <TextBlock Grid.Column='2' Text='{Binding Count}' Style='{StaticResource CaptionTextBlockStyle}' FontSize='{Binding CountFontSize}' Margin='8,0' VerticalAlignment='Center'/>
            <FontIcon Grid.Column='3' Glyph='{Binding Chevron}' FontFamily='Segoe MDL2 Assets' FontSize='12' VerticalAlignment='Center'/>
            </Grid></Button>";
        internal static async Task RunAsync(Frame host, Action<string> report, bool captureFrames = false)
        {
            var log = new StringBuilder("Actual production MainPage, native SplitView, controls and bindings; independent offline QA identity.\n");
            int checks = 0;
            Action<bool, string> check = (value, message) =>
            {
                if (!value) throw new InvalidOperationException(message);
                checks++; log.AppendLine("PASS " + message);
            };
            try
            {
                var main = host.Content as MainPage;
                check(main != null, "Production MainPage is mounted");
                var rail = Field(main, "_compactSidebarRail") as Grid;
                if (!DeviceCompatibilityService.UseDesktopWinUi)
                {
                    check(rail == null, "Mobile/compatibility profile retains its existing full overlay and swipe layout");
                    log.AppendLine("PASS TOTAL " + checks);
                    return;
                }
                var root = (Grid)Field(main, "MainRoot");
                var native = (SplitView)Field(main, "Mdl2NavigationView");
                var expanded = (Grid)Field(main, "SidebarPanel");
                var content = (Grid)Field(main, "MainContent");
                var toggle = (Button)Field(main, "HamburgerButton");
                var resize = (Thumb)Field(main, "_compactSidebarResize");
                var back = (Button)Field(main, "SettingsBackButton");
                root.UpdateLayout();
                double home = toggle.TransformToVisual(root).TransformPoint(new Point()).X;
                Invoke(main, "SetTitleBackVisible", true);
                await Task.Delay(250);
                root.UpdateLayout();
                check(back.IsEnabled && back.ActualWidth == 40 && Math.Abs(home - back.TransformToVisual(root).TransformPoint(new Point()).X) < .5 &&
                    Math.Abs(home + 40 - toggle.TransformToVisual(root).TransformPoint(new Point()).X) < .5, "Back appears before the sidebar toggle on a detail page");
                Invoke(main, "SetTitleBackVisible", false);
                Invoke(main, "SetTitleBackVisible", true);
                Invoke(main, "SetTitleBackVisible", false);
                for (int frame = 0; frame < 50 && back.Visibility != Visibility.Collapsed; frame++) await Task.Delay(20);
                root.UpdateLayout();
                log.AppendLine($"Rapid navigation: visibility={back.Visibility}; enabled={back.IsEnabled}; width={back.ActualWidth}; home={home}; toggle={toggle.TransformToVisual(root).TransformPoint(new Point()).X}");
                check(back.Visibility == Visibility.Collapsed && !back.IsEnabled && Math.Abs(home - toggle.TransformToVisual(root).TransformPoint(new Point()).X) < .5,
                    "Rapid navigation leaves one focusable sidebar toggle with no empty slot");
                var qr = (Windows.UI.Xaml.Shapes.Path)Invoke(main, "CreateSidebarQrScannerIcon");
                var qrCopy = (Windows.UI.Xaml.Shapes.Path)Invoke(main, "CloneCompactSidebarIcon", qr, 6);
                var qrContainer = new Grid();
                qrContainer.Children.Add(qr);
                qrContainer.Children.Add(qrCopy);
                check(!ReferenceEquals(qr.Data, qrCopy.Data), "QR icons and animation snapshots have independent native Geometry owners");
                qrContainer.Children.Clear();
                check(rail != null && native.Pane is Grid && ReferenceEquals(native.Content, content), "Desktop styles share one native SplitView without duplicating chat content");
                check(native.CompactPaneLength == 48, "The closed rail reserves only 48 DIPs for the icon targets and their insets");
                check(native.ReadLocalValue(Control.TemplateProperty) == DependencyProperty.UnsetValue, "Native SplitView template and transitions remain owned by Windows");
                var motionService = ConnectedAnimationService.GetForCurrentView();
                var originalDuration = motionService.DefaultDuration;
                var originalEasing = motionService.DefaultEasingFunction;
                foreach (double width in new[] { 1100d, 760d, 480d })
                {
                    main.Width = width;
                    Invoke(main, "UpdateSidebarLayout", width);
                    foreach (bool open in new[] { false, true, false })
                    {
                        Invoke(main, "SetMdl2PaneOpen", open);
                        check(motionService.DefaultDuration == originalDuration && ReferenceEquals(motionService.DefaultEasingFunction, originalEasing),
                            "Sidebar motion restores view-wide connected-animation defaults");
                        await Task.Delay(550);
                        root.UpdateLayout();
                        check(native.IsPaneOpen == open && (bool)Field(main, "_isSidebarOpen") == open,
                            "Native and application pane state agree at " + width + "; open=" + open);
                        check(native.DisplayMode == (width >= 1008 ? SplitViewDisplayMode.CompactInline : SplitViewDisplayMode.CompactOverlay),
                            "Native compact inline/overlay breakpoint at " + width);
                        check(expanded.Visibility == (open ? Visibility.Visible : Visibility.Collapsed) && rail.Visibility == (open ? Visibility.Collapsed : Visibility.Visible),
                            "Exactly the expanded pane or compact rail is exposed at " + width + "; open=" + open);
                        if (open)
                        {
                            var footer = (Grid)Field(main, UiStyleService.IsMdl2 ? "Mdl2SidebarCommandsHost" : "SidebarFooter");
                            var profile = (Button)Field(main, "UserProfileButton");
                            var profileName = (TextBlock)Field(main, "UsernameTextBlock");
                            check(footer.Visibility == Visibility.Visible && Grid.GetRow(footer) == 4 &&
                                Within(profile, footer) && Within(profileName, profile),
                                "The expanded sidebar keeps the profile name inside its bottom footer");
                        }
                        bool canResize = open;
                        check(resize.Visibility == (canResize ? Visibility.Visible : Visibility.Collapsed), "Resize edge is exposed whenever the conversation pane is open");
                        if (canResize)
                        {
                            var list = (FrameworkElement)Field(main, UiStyleService.IsMdl2 ? "Mdl2SessionList" : "SidebarScrollViewer");
                            double listLeft = list.TransformToVisual(root).TransformPoint(new Point()).X;
                            double listRight = list.TransformToVisual(root).TransformPoint(new Point(list.ActualWidth, 0)).X;
                            double paneLeft = expanded.TransformToVisual(root).TransformPoint(new Point()).X;
                            double gripLeft = resize.TransformToVisual(root).TransformPoint(new Point()).X;
                            check(Math.Abs(listLeft - paneLeft - (paneLeft + expanded.ActualWidth - listRight)) < 1 &&
                                listRight <= gripLeft + .5 && Math.Abs(resize.ActualWidth - 8) < .5 &&
                                Math.Abs(gripLeft + resize.ActualWidth - paneLeft - expanded.ActualWidth) < 1,
                                "The centered list has equal insets and the resize target sits over the outer edge");
                            var mark = Descendants<Border>(resize).Single(border => border.Name == "GripMark");
                            VisualStateManager.GoToState(resize, "Normal", false);
                            check(mark.Opacity == 0 && mark.ActualHeight == 24, "The resize mark is hidden at rest");
                            VisualStateManager.GoToState(resize, "PointerOver", false);
                            check(mark.Opacity == 1 && ToolTipService.GetToolTip(resize) != null, "The grip appears on hover and has a tooltip");
                            VisualStateManager.GoToState(resize, "Pressed", false);
                            check(mark.Opacity == 1, "The grip remains visible during a drag");
                            VisualStateManager.GoToState(resize, "Normal", false);
                        }
                        double contentLeft = content.TransformToVisual(root).TransformPoint(new Point()).X;
                        double expected = open && width >= 1008 ? native.OpenPaneLength : native.CompactPaneLength;
                        check(Math.Abs(contentLeft - expected) < 1,
                            "Actual native content geometry at " + width + "; open=" + open + "; left=" + contentLeft + "; expected=" + expected);
                        check(Field(main, "_activeSidebarStoryboard") == null, "Desktop uses no manual holding sidebar storyboard");
                        if (!open)
                        {
                            var buttons = Descendants<Button>(rail).ToArray();
                            var profile = buttons.Single(button => AutomationProperties.GetName(button) == UiText.T("账户设置"));
                            check(Math.Abs(rail.ActualWidth - native.CompactPaneLength) < 1 && buttons.Length == 8,
                                "The compact rail exposes all eight existing shortcuts within the native pane");
                            check(buttons.All(button => Math.Abs(button.ActualWidth - 40) < 1 &&
                                Math.Abs(button.ActualHeight - 40) < 1 && button.UseSystemFocusVisuals),
                                "All compact shortcuts keep their 40-DIP targets and focus visuals");
                            check(buttons.All(button => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && ToolTipService.GetToolTip(button) != null),
                                "Every compact shortcut has an accessible name and tooltip");
                            check(profile.Content is Border avatar && object.Equals(avatar.Tag, "UserAvatarSurface") &&
                                Math.Abs(avatar.ActualWidth - 32) < 1,
                                "The collapsed account shortcut contains only the avatar");
                            var temporary = buttons.Single(button => AutomationProperties.GetName(button) == UiText.T("临时对话"));
                            check(ReferenceEquals(temporary.Flyout, ((Button)Field(main, "TemporaryChatButton")).Flyout), "Temporary chat reuses the existing native flyout and actions");
                            double iconCenter = buttons[0].TransformToVisual(root).TransformPoint(new Point(20, 20)).X;
                            double toggleCenter = toggle.TransformToVisual(root).TransformPoint(new Point(toggle.ActualWidth / 2, 20)).X;
                            check(Math.Abs(iconCenter - toggleCenter) < 1, "Compact icons align with the existing sidebar toggle");
                        }
                    }
                }

                bool animations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
                await CheckSidebarMotionAsync(main, root, animations, captureFrames, check, log);
                if (UiStyleService.IsMdl2)
                {
                    var sessionList = (ListView)Field(main, "Mdl2SessionList");
                    foreach (string key in new[] { "pinned", "folders", "regular" })
                        foreach (double fontSize in new[] { 10d, 14d, 22d })
                        {
                            var group = new Mdl2SidebarGroup { Key = key, Title = "Native header baseline", Glyph = "\uE8B7", Chevron = "\uE70D", Count = 123,
                                TitleFontSize = fontSize, AddVisibility = key == "folders" ? Visibility.Visible : Visibility.Collapsed };
                            var row = (Grid)sessionList.GroupStyle[0].HeaderTemplate.LoadContent();
                            row.DataContext = group;
                            var actualHeader = row.Children.OfType<Button>().Single();
                            var baseline = (Button)XamlReader.Load(OriginalHeaderButton);
                            baseline.DataContext = group;
                            var applyStyle = typeof(MainPage).GetMethod("ApplyMdl2NavigationButton", BindingFlags.Static | BindingFlags.NonPublic);
                            applyStyle.Invoke(null, new object[] { actualHeader, true });
                            applyStyle.Invoke(null, new object[] { baseline, true });
                            foreach (var fixture in new FrameworkElement[] { row, baseline })
                            {
                                fixture.Width = ReferenceEquals(fixture, baseline) && key == "folders" ? 240 : 280;
                                fixture.HorizontalAlignment = HorizontalAlignment.Left; fixture.VerticalAlignment = VerticalAlignment.Top;
                                fixture.Opacity = 0; AutomationProperties.SetAccessibilityView(fixture, Windows.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                                Grid.SetRowSpan(fixture, root.RowDefinitions.Count); root.Children.Add(fixture);
                            }
                            try
                            {
                                root.UpdateLayout();
                                check(Math.Abs(actualHeader.ActualHeight - baseline.ActualHeight) < .5 &&
                                    Math.Abs(actualHeader.DesiredSize.Height - baseline.DesiredSize.Height) < .5 && actualHeader.Padding == baseline.Padding,
                                    "Actual native header height, desired height and padding match 58c9f1a: " + key + "; font=" + fontSize +
                                    "; current=" + actualHeader.ActualHeight + "; baseline=" + baseline.ActualHeight);
                            }
                            finally { root.Children.Remove(row); root.Children.Remove(baseline); }
                        }
                    var headers = Descendants<Button>(sessionList)
                        .Where(button => button.Tag is Mdl2SidebarGroup).ToArray();
                    check(headers.Any(button => ((Mdl2SidebarGroup)button.Tag).Key == "folders"), "The native list realizes its folder section header");
                    foreach (var header in headers)
                    {
                        var group = (Mdl2SidebarGroup)header.Tag;
                        var row = (Grid)header.Parent;
                        var arrow = Descendants<FontIcon>(row).Single(icon => icon.Glyph == group.Chevron);
                        var bounds = arrow.TransformToVisual(row).TransformBounds(new Rect(0, 0, arrow.ActualWidth, arrow.ActualHeight));
                        check(Math.Abs(bounds.Right - (row.ActualWidth - 14)) < 1 && Math.Abs(header.ActualWidth - row.ActualWidth) < 1 &&
                            AutomationProperties.GetName(header) == group.Title, "Every native group keeps an accessible full-row toggle and rightmost arrow: " + group.Key);
                        foreach (var action in Descendants<Button>(row).Where(button => !ReferenceEquals(button, header) && button.Visibility == Visibility.Visible))
                        {
                            var actionBounds = action.TransformToVisual(row).TransformBounds(new Rect(0, 0, action.ActualWidth, action.ActualHeight));
                            check(actionBounds.Right <= bounds.Left && action.ActualWidth >= 40 && action.ActualHeight >= 40,
                                "Folder actions remain independent full-size targets to the left of the arrow: " + group.Key);
                        }
                    }
                }
                ((Control)Field(main, "SearchBox")).Focus(FocusState.Programmatic);
                Invoke(main, "SetMdl2PaneOpen", false);
                await Task.Delay(550);
                if (animations)
                    check((int)Field(main, "_compactSidebarLastMotionCount") >= 3, "Matching icons move on collapse");
                check(!Within(FocusManager.GetFocusedElement() as DependencyObject, expanded), "Closing the pane leaves no keyboard focus inside hidden controls");
                if (animations) await CheckUnloadAsync(main, host, check);
                for (int index = 0; index < 12; index++)
                {
                    Invoke(main, "SetMdl2PaneOpen", index % 2 == 0);
                    await Task.Delay(25);
                }
                Invoke(main, "SetMdl2PaneOpen", true);
                await Task.Delay(650);
                check(native.IsPaneOpen && (bool)Field(main, "_isSidebarOpen") && expanded.Visibility == Visibility.Visible && rail.Visibility == Visibility.Collapsed,
                    "Interrupted native transitions settle to the latest explicit open request");
                check(Field(main, "_compactSidebarMotion") == null && Field(main, "_sidebarUsernameMotion") == null,
                    "Rapid toggles leave no stale avatar or username overlay");

                var originalPhoto = (Border)Field(main, "UserAvatarImageBorder");
                var originalInitials = (TextBlock)Field(main, "AvatarTextBlock");
                Brush savedPhoto = originalPhoto.Background;
                string savedInitials = originalInitials.Text;
                try
                {
                    originalPhoto.Background = new SolidColorBrush(Colors.CornflowerBlue);
                    originalInitials.Text = "Q";
                    await Task.Delay(80);
                    check(Descendants<Border>(rail).Any(border => ReferenceEquals(border.Background, originalPhoto.Background)), "Compact avatar shares the existing decoded photo brush");
                    check(Descendants<TextBlock>(rail).Any(text => text.Text == "Q"), "Compact avatar tracks the existing initials without another avatar request");
                }
                finally { originalPhoto.Background = savedPhoto; originalInitials.Text = savedInitials; }
                if (UiStyleService.IsMdl2) await CheckMoreThenToggleAsync(main, check);
                main.Width = double.NaN;
                Invoke(main, "UpdateSidebarLayout", host.ActualWidth > 0 ? host.ActualWidth : 1100d);
                Invoke(main, "SetMdl2PaneOpen", false);
                await Task.Delay(550);
                log.AppendLine("PASS TOTAL " + checks);
                report("Compact sidebar: " + checks + " native assertions passed; " + (UiStyleService.IsMdl2 ? "MDL2" : "current"));
            }
            catch (Exception error) { log.AppendLine("FAIL " + error); report("Compact sidebar FAIL: " + error.Message); }
            finally
            {
                File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-compact-sidebar-results.txt"), log.ToString());
            }
        }
    }
}
