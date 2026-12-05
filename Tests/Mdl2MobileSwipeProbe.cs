using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace CX_RAI
{
    internal static class FullPageMobileSwipeProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static object Field(object page, string name) => page.GetType().GetField(name, Private).GetValue(page);
        private static object Invoke(object page, string name, params object[] args) => page.GetType().GetMethod(name, Private).Invoke(page, args);
        internal static async Task RunTitleAsync(Frame host, Action<string> report)
        {
            var log = new StringBuilder("Actual production XAML on this Windows host with the Windows.Mobile profile.\n");
            int count = 0;
            Action<bool, string> check = (value, message) => { if (!value) throw new InvalidOperationException(message); count++; log.AppendLine("PASS " + message); };
            try
            {
                var main = host.Content as MainPage;
                check(main != null && DeviceCompatibilityService.IsWindowsMobile, "Mobile production page");
                ServerConfig.SetAppThemeMode("light"); AppThemeService.ApplyToAllWindows();
                var root = (Grid)Field(main, "MainRoot");
                Invoke(main, "StopSidebarAnimation");
                Invoke(main, "HideSidebar", false);
                ((Panel)Field(main, "SettingsFrameHost")).Visibility = Visibility.Collapsed;
                var chatFrame = (Frame)Field(main, "ContentFrame");
                chatFrame.Content = new ChatPage();
                chatFrame.Visibility = Visibility.Visible;
                Invoke(main, "UpdateMdl2ChatCommands");
                var title = (TextBlock)Field(main, "TopBarTitle");
                var topBar = (Grid)Field(main, "TopBar");
                var commandsHost = (ContentControl)Field(main, "TopBarMobileCommandsHost");
                double originalWidth = main.Width;
                string originalTitle = title.Text;
                try
                {
                    foreach (double viewport in new[] { 320d, 360d, 480d })
                    {
                        main.Width = viewport;
                        main.SetTopBarTitle(new string('W', 500) + " 很长的对话标题");
                        Invoke(main, "UpdateMobileTopBarLayout", viewport);
                        root.UpdateLayout();
                        await Task.Delay(60);
                        Rect commandsBounds = commandsHost.TransformToVisual(root).TransformBounds(new Rect(0, 0, commandsHost.ActualWidth, commandsHost.ActualHeight));
                        check(commandsHost.Visibility == Visibility.Visible && commandsHost.ActualWidth > 0, "Actual mobile command host is visible at " + viewport + "px");
                        check(topBar.ActualWidth <= viewport + .5 && title.ActualWidth <= title.MaxWidth + .5 && commandsBounds.Right <= viewport + .5,
                            "Long title fits actual native " + viewport + "px viewport; bar=" + topBar.ActualWidth + "; title=" + title.ActualWidth + "; commandsRight=" + commandsBounds.Right);
                        check(title.MaxLines == 1 && title.TextWrapping == TextWrapping.NoWrap && title.TextTrimming == TextTrimming.CharacterEllipsis,
                            "Native title remains one line with ellipsis at " + viewport + "px");
                        check(title.MaxWidth >= 120 && commandsHost.ActualWidth <= 160.5,
                            "Compact native commands leave at least 120px for the title at " + viewport + "px");
                        var bar = (CommandBar)Field(main, "Mdl2ChatCommands");
                        foreach (bool expanded in new[] { false, true, false })
                        {
                            bar.IsOpen = expanded;
                            root.UpdateLayout();
                            await Task.Delay(550);
                            root.UpdateLayout();
                            log.AppendLine("STATE requested=" + expanded + "; actual=" + bar.IsOpen + "; viewport=" + viewport);
                            check(bar.IsOpen == expanded, "Native command bar preserves the requested state during its geometry checks; viewport=" + viewport + "; open=" + expanded);
                            foreach (var button in bar.PrimaryCommands.OfType<AppBarButton>().Where(b => !b.IsInOverflow && b.Visibility == Visibility.Visible))
                            {
                                check(button.IsCompact == !expanded && (expanded || Math.Abs(button.ActualHeight - 40) < .5),
                                    "Native button owns correct compact/expanded geometry at " + viewport + "; open=" + expanded + "; " + button.Name + "=" + button.ActualWidth + "x" + button.ActualHeight);
                                check(VisualStateManager.GoToState(button, "Pressed", false), "Native pressed state exists for " + button.Name);
                                root.UpdateLayout();
                                var chrome = FindNamed(button, "Root") ?? FindNamed(button, "LayoutRoot");
                                check(chrome != null && Math.Abs(chrome.ActualHeight - button.ActualHeight) < .5 && chrome.ActualWidth <= button.ActualWidth + .5,
                                    "Pressed native chrome matches actual button bounds; open=" + expanded + "; " + button.Name);
                                VisualStateManager.GoToState(button, "Normal", false);
                            }
                            foreach (var button in bar.PrimaryCommands.Concat(bar.SecondaryCommands).OfType<AppBarButton>().Where(b => b.IsInOverflow))
                                check(button.Height != 40 && button.MinWidth != 40, "Overflow retains native menu sizing for " + button.Name + "; width=" + button.Width + "; height=" + button.Height + "; min=" + button.MinWidth);
                            var more = FindNamed(bar, "MoreButton") as Button;
                            check(more != null && Math.Abs(more.ActualWidth - 48) < .5 && (expanded || Math.Abs(more.ActualHeight - 40) < .5),
                                "Native More button keeps the correct target size; open=" + expanded + "; viewport=" + viewport);
                            check(VisualStateManager.GoToState(more, "Pressed", false), "Native More button retains its pressed state; open=" + expanded);
                            root.UpdateLayout();
                            var moreChrome = FindNamed(more, "Root") ?? FindNamed(more, "RootGrid") ??
                                (VisualTreeHelper.GetChildrenCount(more) > 0 ? VisualTreeHelper.GetChild(more, 0) as FrameworkElement : null);
                            log.AppendLine("MORE button=" + more.ActualWidth + "x" + more.ActualHeight + "; chrome=" + moreChrome?.ActualWidth + "x" + moreChrome?.ActualHeight
                                + "; nativeMargin=" + moreChrome?.Margin);
                            // Stock EllipsisButtonRevealStyle has a one-pixel leading
                            // separator margin. Its painted rectangle must fit the button
                            // exactly after that native margin, with no expanded-height hit area.
                            check(moreChrome != null && Math.Abs(moreChrome.ActualHeight + moreChrome.Margin.Top + moreChrome.Margin.Bottom - more.ActualHeight) < .5
                                && Math.Abs(moreChrome.ActualWidth + moreChrome.Margin.Left + moreChrome.Margin.Right - more.ActualWidth) < .5,
                                "Native More pressed chrome matches its hit bounds; open=" + expanded + "; viewport=" + viewport);
                            VisualStateManager.GoToState(more, "Normal", false);
                            var first = bar.PrimaryCommands.OfType<AppBarButton>().FirstOrDefault(b => !b.IsInOverflow && b.Visibility == Visibility.Visible);
                            if (first != null)
                            {
                                double firstX = first.TransformToVisual(commandsHost).TransformPoint(new Point()).X;
                                log.AppendLine("GEOMETRY open=" + expanded + "; viewport=" + viewport + "; host=" + commandsHost.ActualWidth
                                    + "; bar=" + bar.ActualWidth + "; firstX=" + firstX);
                                foreach (string part in new[] { "ContentRoot", "ContentControl", "PrimaryItemsControl", "MoreButton", "LayoutRoot" })
                                {
                                    var element = FindNamed(bar, part);
                                    if (element != null) log.AppendLine("PART " + part + "; bounds="
                                        + element.TransformToVisual(commandsHost).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight))
                                        + "; margin=" + element.Margin + "; min=" + element.MinWidth + "; width=" + element.Width);
                                }
                                check(firstX <= 2,
                                    "No empty half-button slot before the first command; open=" + expanded + "; viewport=" + viewport);
                            }
                        }
                    }
                    main.Width = 320;
                    var filePage = new FileLibraryPage();
                    var fileBar = (CommandBar)filePage.FindName("Mdl2FileCommands");
                    // Match FileLibraryPage.AttachMobilePageCommands: compiled XAML
                    // owns the command child even before its Parent is populated.
                    ((Grid)filePage.FindName("FileLibraryRoot")).Children.Remove(fileBar);
                    int fileActions = fileBar.PrimaryCommands.Count + fileBar.SecondaryCommands.Count;
                    check(main.SetMobilePageCommands(fileBar) && ReferenceEquals(commandsHost.Content, fileBar), "The actual file page mounts its native return commands in the shared top bar");
                    check(fileBar.PrimaryCommands.Count == 1 && fileBar.PrimaryCommands.Count + fileBar.SecondaryCommands.Count == fileActions,
                        "The file page retains every action while only return occupies the primary row");
                    foreach (bool expanded in new[] { false, true, false })
                    {
                        fileBar.IsOpen = expanded;
                        root.UpdateLayout(); await Task.Delay(550); root.UpdateLayout();
                        log.AppendLine("FILE-STATE requested=" + expanded + "; actual=" + fileBar.IsOpen);
                        check(fileBar.IsOpen == expanded, "Native file command bar preserves the requested state during its geometry checks; open=" + expanded);
                        var back = (AppBarButton)fileBar.PrimaryCommands[0];
                        check(back.IsCompact == !expanded && Math.Abs(back.ActualWidth - (expanded ? 68 : 40)) < .5 &&
                            (expanded || Math.Abs(back.ActualHeight - 40) < .5), "File return uses matching compact/expanded bounds; open=" + expanded);
                        check(Math.Abs(commandsHost.ActualWidth - (expanded ? 116 : 88)) < .5 &&
                            Math.Abs(back.TransformToVisual(commandsHost).TransformPoint(new Point()).X) <= 2,
                            "File return has no leading empty slot; open=" + expanded);
                        check(VisualStateManager.GoToState(back, "Pressed", false), "File return retains its native pressed state; open=" + expanded);
                        root.UpdateLayout();
                        var chrome = FindNamed(back, "Root") ?? FindNamed(back, "LayoutRoot");
                        check(chrome != null && Math.Abs(chrome.ActualHeight - back.ActualHeight) < .5 && Math.Abs(chrome.ActualWidth - back.ActualWidth) < .5,
                            "File return pressed chrome matches its hit bounds; open=" + expanded);
                        VisualStateManager.GoToState(back, "Normal", false);
                    }
                    main.ClearMobilePageCommands(fileBar);
                    log.AppendLine("PASS assertions=" + count + "; physical WP10 acceptance remains separate.");
                    File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-mobile-title-results.txt"), log.ToString());
                    report("PASS native mobile title geometry: " + count);
                    try
                    {
                        main.SetTopBarTitle("一段很长的对话标题，用于检查可用空间");
                        Invoke(main, "UpdateMobileTopBarLayout", 320d);
                        var screenshotBar = (CommandBar)Field(main, "Mdl2ChatCommands");
                        foreach (string state in new[] { "closed", "open", "reclosed" })
                        {
                            screenshotBar.IsOpen = state == "open";
                            root.UpdateLayout();
                            await Task.Delay(550);
                            await FullPageSkillProbe.CaptureAsync(topBar, "qa-mobile-topbar-320-" + state + ".png");
                            await FullPageSkillProbe.CaptureAsync(root, "qa-mobile-page-320-" + state + ".png");
                            if (state == "open")
                            {
                                int popupIndex = 0;
                                foreach (var popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                                    if (popup.Child is FrameworkElement child && child.ActualWidth > 0 && child.ActualHeight > 0)
                                        await FullPageSkillProbe.CaptureAsync(child, "qa-mobile-menu-320-" + popupIndex++ + ".png");
                            }
                        }
                        log.AppendLine("SCREENSHOTS captured actual production top bar and native overflow.");
                    }
                    catch (Exception screenshotError) { log.AppendLine("SCREENSHOT unavailable: " + screenshotError); }
                }
                finally
                {
                    main.Width = originalWidth;
                    main.SetTopBarTitle(originalTitle);
                    Invoke(main, "UpdateSidebarLayout", Window.Current.Bounds.Width);
                    root.UpdateLayout();
                }
            }
            catch (Exception error) { log.AppendLine("FAIL " + error); report("FAIL title geometry: " + error.Message); }
            File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-mobile-title-results.txt"), log.ToString());
        }
        private static FrameworkElement FindNamed(DependencyObject root, string name)
        {
            if (root is FrameworkElement element && element.Name == name) return element;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var found = FindNamed(VisualTreeHelper.GetChild(root, index), name);
                if (found != null) return found;
            }
            return null;
        }
        internal static async Task RunAsync(Frame host, Action<string> report)
        {
            var log = new StringBuilder("Actual MainPage + MDL2 Windows.Mobile profile on the current Windows host.\nProgrammatic production gesture/presentation calls; no native touch injection or phone-device certification.\n");
            int count = 0;
            Action<bool, string> check = (value, message) => { if (!value) throw new InvalidOperationException(message); count++; log.AppendLine("PASS " + message); };
            try
            {
                var main = host.Content as MainPage;
                check(main != null && UiStyleService.IsMdl2 && DeviceCompatibilityService.IsWindowsMobile, "Mobile MDL2 production branch");
                var panel = (Grid)Field(main, "SidebarPanel");
                var root = (Grid)Field(main, "MainRoot");
                var overlay = (Border)Field(main, "SidebarOverlay");
                var native = (SplitView)Field(main, "Mdl2NavigationView");
                var transform = (CompositeTransform)Field(main, "SidebarTransform");
                var gesture = (SidebarSwipeGesture)Field(main, "_sidebarSwipe");
                double width = (double)Field(main, "_activeSidebarWidth");
                check(native.Pane == null && ReferenceEquals(panel.Parent, root) && Canvas.GetZIndex(panel) > Canvas.GetZIndex(native), "Actual MDL2 sidebar is above content in a movable phone overlay");
                // The QA shell deliberately opens the pane while seeding its rows.
                // Stop that startup animation before testing a deterministic closed baseline.
                Invoke(main, "StopSidebarAnimation");
                Invoke(main, "HideSidebar", false);
                check(!(bool)Field(main, "_isSidebarOpen") && panel.Visibility == Visibility.Collapsed, "Initially closed");
                check(gesture.Begin(8, 180, width, false, 0), "Opening starts at left edge");
                panel.Visibility = overlay.Visibility = Visibility.Visible;
                Invoke(main, "PrepareSidebarSurface");
                foreach (double distance in new[] { 40d, 90d, 160d })
                {
                    gesture.Move(8 + distance, 182, (long)(distance * 10));
                    Invoke(main, "ApplySidebarSwipePresentation");
                    root.UpdateLayout();
                    await Task.Delay(25);
                    double visualX = panel.TransformToVisual(root).TransformPoint(new Point()).X;
                    check(Math.Abs(transform.TranslateX - (distance - width)) < .01 && Math.Abs(visualX - transform.TranslateX) < .5,
                        "Visible panel follows finger at " + distance + "px; actual X=" + visualX);
                    check(Math.Abs(overlay.Opacity - .35 * distance / width) < .001, "Scrim follows opening fraction at " + distance);
                }
                Invoke(main, "SettleSidebarSwipe", true);
                await Task.Delay(400);
                check((bool)Field(main, "_isSidebarOpen") && transform.TranslateX == 0 && overlay.Visibility == Visibility.Visible, "Opening settles without native SplitView replay");
                check(gesture.Begin(width - 8, 180, width, true, 2000), "Closing starts at pane edge");
                gesture.Move(10, 182, 3000);
                Invoke(main, "ApplySidebarSwipePresentation");
                Invoke(main, "SettleSidebarSwipe", gesture.ShouldOpen(3200));
                await Task.Delay(400);
                check(!(bool)Field(main, "_isSidebarOpen") && panel.Visibility == Visibility.Collapsed && overlay.Visibility == Visibility.Collapsed,
                    "Closing settles and removes the input-blocking scrim");
                gesture.Begin(8, 180, width, false, 4000);
                gesture.Move(70, 180, 4500);
                panel.Visibility = overlay.Visibility = Visibility.Visible;
                Invoke(main, "ApplySidebarSwipePresentation");
                main.GetType().GetField("_sidebarSwipeCaptured", Private).SetValue(main, true);
                Invoke(main, "CancelSidebarSwipe");
                await Task.Delay(400);
                check(!(bool)Field(main, "_isSidebarOpen") && panel.Visibility == Visibility.Collapsed && transform.TranslateX == -width,
                    "Canceled drag restores the closed state");
                Invoke(main, "UpdateSidebarLayout", 320d);
                check(!(bool)Field(main, "_isSidebarPinned") && panel.Width <= 296, "Mobile width change remains an overlay");
                check(main.ShowSettingsPage(typeof(SettingsGeneralPage)), "Production settings child opens");
                root.UpdateLayout();
                await Task.Delay(150);
                check(((Button)Field(main, "SettingsBackButton")).Visibility == Visibility.Collapsed, "Phone shared title bar has no settings back button");
                var cache = (SettingsFrameCache)Field(main, "_settingsCache");
                var child = cache.Frame.Content as SettingsGeneralPage;
                check(child != null, "Settings frame contains the actual secondary XAML page");
                int headers = 0;
                Action<DependencyObject> inspect = null;
                inspect = item => {
                    var element = item as FrameworkElement;
                    if (element != null && SettingsBackHeader.GetIsMobileOnly(element)) {
                        headers++; check(element.Visibility == Visibility.Collapsed, "Secondary settings return row is collapsed on Windows.Mobile");
                    }
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++) inspect(VisualTreeHelper.GetChild(item, i));
                };
                inspect(child);
                check(headers == 1, "Located the actual page return row");
                check((bool)Invoke(main, "TryNavigateSettingsBack") && cache.Frame.Content is SettingsPage, "Production back route returns from child to settings root");
                check(((Button)Field(main, "SettingsBackButton")).Visibility == Visibility.Collapsed, "Phone settings root keeps shared return button hidden");
                Invoke(main, "ShowEmptyNewChat");
                root.UpdateLayout();
                await Task.Delay(100);
                var commands = (CommandBar)Field(main, "Mdl2ChatCommands");
                check(commands.SecondaryCommands.Contains((AppBarButton)Field(main, "Mdl2SettingsCommand")) &&
                    commands.SecondaryCommands.Contains((AppBarButton)Field(main, "Mdl2FileLibraryCommand")), "Phone native overflow contains settings and file shortcuts");
                foreach (string name in new[] { "Mdl2MemoryCommand", "Mdl2AppearanceCommand", "Mdl2AccountCommand", "Mdl2ExportChatCommand", "Mdl2ScanLoginCommand" })
                    check(commands.SecondaryCommands.Contains((AppBarButton)Field(main, name)), "Phone native overflow contains " + name);
                commands.IsOpen = true;
                await Task.Delay(300);
                check(!((AppBarButton)Field(main, "Mdl2ExportChatCommand")).IsEnabled, "Blank chat export is disabled when native overflow opens");
                log.AppendLine("PASS assertions=" + count);
                report("PASS: actual mobile-profile MDL2 sidebar, " + count + " visual/presentation assertions; native touch and WP hardware remain separate.");
            }
            catch (Exception error) { log.AppendLine("FAIL " + error); report("FAIL mobile swipe: " + error.Message); }
            File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-mobile-swipe-results.txt"), log.ToString());
        }
    }
}
