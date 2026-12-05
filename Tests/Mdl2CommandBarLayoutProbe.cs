using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using CX_RAI.Services;
using CX_RAI.Views;

namespace CX_RAI
{
    internal static class FullPageCommandBarProbe
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const double LayoutTolerance = 1;

        internal static async Task RunAsync(Grid surface, Frame host, Action<Type> showPage, Action<string> report)
        {
            var log = new StringBuilder();
            var fixture = new Grid { Width = 280, Height = 72, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Background = Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] as Brush };
            Grid.SetRow(fixture, 1);
            CommandBar actual = null;
            AppBarButton actualRefresh = null;
            Visibility originalRefreshVisibility = Visibility.Collapsed;
            bool passed = false;
            ExtendedExecutionSession lease = null;
            log.AppendLine("Native CommandBar label diagnostics " + DateTimeOffset.Now.ToString("o"));
            log.AppendLine("No templates, style setters, popup widths or text widths are changed by this probe.");
            try
            {
                lease = new ExtendedExecutionSession { Reason = ExtendedExecutionReason.Unspecified, Description = "Offline native profile and command label layout verification" };
                lease.Revoked += (sender, args) => App.Stage("commandbar-probe-lease-revoked: " + args.Reason);
                var leaseResult = await lease.RequestExtensionAsync();
                log.AppendLine("QA bounded extended execution lease=" + leaseResult);
                App.Stage("commandbar-probe-lease: " + leaseResult);
                if (!UiStyleService.IsMdl2) throw new InvalidOperationException("Run this probe in the MDL2 QA identity.");
                if (!(host.Content is MainPage)) showPage(typeof(MainPage));
                var main = (MainPage)host.Content;
                typeof(MainPage).GetMethod("SetMdl2PaneOpen", Private).Invoke(main, new object[] { true });
                actual = (CommandBar)main.FindName("Mdl2ChatCommands");
                if (actual == null) throw new InvalidOperationException("Actual production command bar was not found.");
                var footerActions = new[] { "Mdl2FileLibraryCommand", "Mdl2SettingsCommand", "Mdl2NewChatCommand",
                    "Mdl2TemporaryChatCommand", "Mdl2RefreshChatCommand" }
                    .Select(command => (AppBarButton)typeof(MainPage).GetField(command, Private).GetValue(main)).ToArray();
                actualRefresh = footerActions.Last();
                originalRefreshVisibility = actualRefresh.Visibility;
                actualRefresh.Visibility = Visibility.Visible;
                log.AppendLine("QA enables the actual refresh command to exercise the normal active-chat command set without network navigation.");
                surface.UpdateLayout();
                await Task.Delay(180);
                DescribeCreationButtons(main, log);
                await InspectProfileStates(main, actual, surface, footerActions, log);
                await CaptureElement("production-main-closed", main, log);
                await Inspect("production-main", actual, surface, false, log, footerActions);

                surface.Children.Add(fixture);
                await InspectLegacyProfileClipping(fixture, surface, log);
                await InspectMobileFooterGeometry(fixture, surface, log);
                foreach (bool explicitBaseStyle in new[] { false, true })
                {
                    var bar = MakeStock(explicitBaseStyle);
                    fixture.Children.Add(bar);
                    await Inspect(explicitBaseStyle ? "explicit-base-style-negative-control" : "stock-contextual", bar,
                        surface, explicitBaseStyle, log);
                    fixture.Children.Remove(bar);
                }

                var filePage = new FileLibraryPage();
                var fileBar = (CommandBar)filePage.FindName("Mdl2FileCommands");
                ((Grid)filePage.FindName("FileLibraryRoot")).Children.Remove(fileBar);
                fileBar.Visibility = Visibility.Visible;
                fixture.Width = 160;
                fixture.Children.Add(fileBar);
                await Inspect("production-file-commands", fileBar, surface, false, log);
                fixture.Children.Remove(fileBar);
                passed = true;
                log.AppendLine("PASS: actual Main footer adapts its profile and ordered actions; expanded primary labels and native overflow fit; legacy profile padding and explicit base-style clipping are detected.");
            }
            catch (Exception error) { log.AppendLine("FAIL: " + error); }
            finally
            {
                try
                {
                    foreach (CommandBar bar in fixture.Children.OfType<CommandBar>()) bar.IsOpen = false;
                    surface.Children.Remove(fixture);
                    if (actualRefresh != null) actualRefresh.Visibility = originalRefreshVisibility;
                    if (actual != null) actual.IsOpen = true;
                    log.AppendLine("LIMIT: native XAML on the current installed QA device; this does not prove physical Windows 10 Mobile or all OS builds.");
                    var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-commandbar-labels.txt", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(file, log.ToString());
                    App.Stage("commandbar-probe-evidence-written: " + (passed ? "PASS" : "FAIL"));
                    report((passed ? "PASS" : "FAIL") + " CommandBar labels: " + file.Path);
                }
                finally
                {
                    lease?.Dispose();
                    App.Stage("commandbar-probe-lease-disposed");
                }
            }
        }

        private static CommandBar MakeStock(bool explicitBaseStyle)
        {
            var bar = new CommandBar { Width = 280, ClosedDisplayMode = AppBarClosedDisplayMode.Compact,
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Bottom, IsDynamicOverflowEnabled = true,
                Content = new ContentControl { Width = 48 } };
            var labels = new[] { "\u6587\u4ef6", "\u8bbe\u7f6e", "\u65b0\u5efa\u5bf9\u8bdd", "\u4e34\u65f6\u5bf9\u8bdd", "\u5237\u65b0", "\u626b\u7801\u6388\u6743\u53e6\u4e00\u53f0\u8bbe\u5907\u767b\u5f55" };
            for (int index = 0; index < labels.Length; index++)
            {
                var button = new AppBarButton { Label = labels[index], Icon = new FontIcon { Glyph = "\uE710", FontFamily = new FontFamily("Segoe MDL2 Assets") } };
                if (explicitBaseStyle) Mdl2ControlStyles.TryApplyReveal(button, "AppBarButtonRevealStyle");
                if (index == labels.Length - 1) bar.SecondaryCommands.Add(button);
                else bar.PrimaryCommands.Add(button);
            }
            return bar;
        }

        private static async Task InspectProfileStates(MainPage main, CommandBar bar, Grid surface, AppBarButton[] actions, StringBuilder log)
        {
            var pane = (SplitView)main.FindName("Mdl2NavigationView");
            var button = (Button)main.FindName("UserProfileButton");
            var avatar = (Border)main.FindName("UserAvatarBorder");
            var image = (Border)main.FindName("UserAvatarImageBorder");
            var name = (TextBlock)main.FindName("UsernameTextBlock");
            var content = (Grid)main.FindName("UserProfileContent");
            var profileHost = (ContentControl)main.FindName("Mdl2CompactProfileHost");
            string originalName = name.Text;
            double originalFont = name.FontSize;
            double originalWidth = pane.OpenPaneLength;

            void VerifyProfile(bool expanded, bool expectTrim)
            {
                string state = expanded ? "open" : "closed";
                log.AppendLine("PROFILE pane=" + pane.OpenPaneLength + "; state=" + state + "; name=" + name.Text + "; font=" + name.FontSize);
                if (!ReferenceEquals(profileHost.Content, button) || !double.IsNaN(button.Height)
                    || avatar.ActualWidth != 32 || avatar.ActualHeight != 32 || image.ActualWidth != 32 || image.ActualHeight != 32
                    || avatar.CornerRadius.TopLeft != 16 || image.CornerRadius.TopLeft != 16)
                    throw new InvalidOperationException("Profile must retain its original single live 32-DIP circle with automatic button height.");
                if (!AvatarFits(avatar, button, profileHost, log))
                    throw new InvalidOperationException("Actual profile circle is cropped in the " + state + " state.");
                if (!expanded)
                {
                    Rect circle = Bounds(avatar, bar);
                    double bottomInset = bar.ActualHeight - circle.Bottom;
                    log.AppendLine("PROFILE shutBar=" + bar.ActualWidth + "x" + bar.ActualHeight + "; circle=" + circle + "; bottomInset=" + bottomInset);
                    if (!Near(circle.Left, 4) || !Near(circle.Top, 4) || !Near(bottomInset, 4))
                        throw new InvalidOperationException("The native shut bar must inset the avatar 4 DIPs on the left, top and bottom.");
                }
                AssertProfileName(avatar, name, content, button, expanded, expectTrim, log);
                log.AppendLine("PROFILE nativeBorder=" + Brush(button.BorderBrush) + "; template=" + button.Template?.GetType().FullName);
                if (!(button.Background is SolidColorBrush idle) || idle.Color.A != 0
                    || !(button.BorderBrush is RevealBorderBrush) || button.Template == null)
                    throw new InvalidOperationException("Profile must keep its transparent idle background and native Reveal border template.");
                log.AppendLine("PROFILE result=PASS; state=" + state + "; fullCircle=True; transparentIdle=True; nativeRevealTemplate=True");
                App.Stage("profile-state-pass: " + state + "; button=" + button.ActualWidth + "x" + button.ActualHeight
                    + "; avatar=" + avatar.ActualWidth + "x" + avatar.ActualHeight + "; username=" + name.Visibility);
            }

            try
            {
                name.FontSize = 14;
                name.Text = "Rick";
                pane.OpenPaneLength = 280;
                Rect shutProfile = Rect.Empty;
                foreach (bool expanded in new[] { false, true, false })
                {
                    bar.IsOpen = expanded;
                    surface.UpdateLayout();
                    await Task.Delay(550);
                    surface.UpdateLayout();
                    VerifyProfile(expanded, expectTrim: false);
                    AssertFooterRow(bar, profileHost, actions, 280, 2, log);
                    Rect profile = Bounds(profileHost, bar);
                    if (shutProfile.IsEmpty) shutProfile = profile;
                    if (!Near(profile.Left, shutProfile.Left) || !Near(profile.Width, shutProfile.Width))
                        throw new InvalidOperationException("Expanding and closing must not move or resize the horizontal profile slot.");
                    await CaptureElement("profile-" + (expanded ? "open" : "closed"), main, log);
                }

                if (!Near(shutProfile.Width, 52 + Math.Ceiling(UnconstrainedTextWidth(name))))
                    throw new InvalidOperationException("At 280 DIPs Rick should reserve only its measured width and the avatar spacing.");
                name.FontSize = 20;
                surface.UpdateLayout();
                VerifyProfile(expanded: false, expectTrim: false);
                if (profileHost.ActualWidth <= shutProfile.Width + LayoutTolerance)
                    throw new InvalidOperationException("Changing only the live font size must also resize the profile slot.");
                AssertFooterRow(bar, profileHost, actions, 280, 2, log);
                name.FontSize = 14;

                foreach (var layout in new[] { new[] { 220, 1 }, new[] { 240, 2 }, new[] { 320, 3 }, new[] { 360, 4 }, new[] { 400, 5 }, new[] { 280, 2 } })
                {
                    int width = layout[0];
                    pane.OpenPaneLength = width;
                    surface.UpdateLayout();
                    VerifyProfile(expanded: false, expectTrim: false);
                    AssertFooterRow(bar, profileHost, actions, width, layout[1], log);
                }

                name.Text = "QA_This_is_a_very_long_account_name_that_must_stay_inside_the_native_column";
                name.FontSize = 16.1;
                surface.UpdateLayout();
                VerifyProfile(expanded: false, expectTrim: true);
                AssertFooterRow(bar, profileHost, actions, 280, 2, log);
                if (!Near(profileHost.ActualWidth, 152))
                    throw new InvalidOperationException("The long username must receive the space left by two shortcuts and native More.");
                bar.IsOpen = true;
                surface.UpdateLayout();
                await Task.Delay(550);
                surface.UpdateLayout();
                VerifyProfile(expanded: true, expectTrim: true);
                AssertFooterRow(bar, profileHost, actions, 280, 1, log);
                if (!Near(profileHost.ActualWidth, 152))
                    throw new InvalidOperationException("Opening More must preserve the long-name profile width.");
                await CaptureElement("profile-open-long-large-name", main, log);
            }
            finally
            {
                name.Text = originalName;
                name.FontSize = originalFont;
                pane.OpenPaneLength = originalWidth;
                bar.IsOpen = false;
                surface.UpdateLayout();
                await Task.Delay(200);
            }
        }

        private static void AssertProfileName(Border avatar, TextBlock name, Grid content, Button button, bool expanded, bool expectTrim, StringBuilder log)
        {
            Rect circle = Bounds(avatar, content);
            Rect label = Bounds(name, content);
            Rect container = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            Rect inButton = Bounds(name, button);
            Rect nativeContent = ContentBounds(button);
            double requiredWidth = UnconstrainedTextWidth(name);
            bool positioned = expanded ? label.Top + LayoutTolerance >= circle.Bottom
                : label.Left + LayoutTolerance >= circle.Right + 8 && label.Top + LayoutTolerance >= circle.Top
                    && label.Bottom <= circle.Bottom + LayoutTolerance && inButton.Right <= button.ActualWidth - 8 + LayoutTolerance;
            bool inContainer = Inside(label, container);
            bool inChrome = Inside(inButton, nativeContent);
            bool visible = name.Visibility == Visibility.Visible && name.Opacity > 0 && label.Width > 0 && label.Height > 0;
            bool trimmed = label.Width + LayoutTolerance < requiredWidth;
            log.AppendLine("PROFILE label=" + label + "; circle=" + circle + "; container=" + container + "; labelInButton=" + inButton
                + "; nativeContent=" + nativeContent + "; requiredWidth=" + requiredWidth + "; positioned=" + positioned
                + "; inContainer=" + inContainer + "; inChrome=" + inChrome + "; visible=" + visible + "; measuredTrim=" + trimmed
                + "; nativeTrim=" + name.IsTextTrimmed + "; expectedTrim=" + expectTrim);
            if (!visible || !positioned || !inContainer || !inChrome || name.MaxLines != 1
                || name.TextTrimming != TextTrimming.CharacterEllipsis || trimmed != expectTrim || name.IsTextTrimmed != expectTrim)
                throw new InvalidOperationException("Username failed the placement, containment or measured text fit checks: see PROFILE bounds.");
        }

        private static void AssertFooterRow(CommandBar bar, ContentControl profileHost, AppBarButton[] actions, int width, int expectedCount, StringBuilder log)
        {
            var primary = bar.PrimaryCommands.OfType<AppBarButton>().Where(command => command.Visibility == Visibility.Visible).ToArray();
            var overflow = bar.SecondaryCommands.OfType<AppBarButton>().Where(command => actions.Contains(command)).ToArray();
            var more = Descendants(bar).OfType<Button>().FirstOrDefault(button => button.Name == "MoreButton");
            Rect profile = Bounds(profileHost, bar);
            log.AppendLine("FOOTER pane=" + width + "; open=" + bar.IsOpen + "; barWidth=" + bar.ActualWidth + "; profile=" + profile
                + "; primary=" + string.Join(",", primary.Select(command => command.Name))
                + "; overflow=" + string.Join(",", overflow.Select(command => command.Name)));
            if (!Near(bar.ActualWidth, width) || !Near(profile.Left, 0) || !primary.SequenceEqual(actions.Take(expectedCount))
                || !overflow.SequenceEqual(actions.Skip(expectedCount)))
                throw new InvalidOperationException("Unexpected mounted footer width, profile origin or ordered primary/overflow allocation.");

            double right = profile.Right;
            foreach (var command in primary)
            {
                Rect target = Bounds(command, bar);
                var label = Descendants(command).OfType<TextBlock>().FirstOrDefault(text => text.Name == "TextLabel");
                log.AppendLine("FOOTER target=" + command.Name + "; bounds=" + target + "; label=" + label?.Text + "; visibility=" + label?.Visibility);
                if (target.Left + LayoutTolerance < right || command.IsInOverflow || !command.IsHitTestVisible
                    || !Near(target.Width, bar.IsOpen ? 68 : 40) || (!bar.IsOpen && !Near(target.Height, 40)))
                    throw new InvalidOperationException("Incorrect or overlapping native primary target: " + command.Name);
                if (bar.IsOpen && (label == null || label.Visibility != Visibility.Visible || label.Opacity <= 0 || label.Text != command.Label
                    || label.ActualWidth <= 0 || label.ActualHeight <= 0 || label.IsTextTrimmed
                    || !Inside(Bounds(label, command), new Rect(0, 0, target.Width, target.Height))))
                    throw new InvalidOperationException("Expanded primary target has no visible, fitting native label: " + command.Name);
                right = target.Right;
            }
            if (more == null || more.Visibility != Visibility.Visible || !more.IsEnabled || !more.IsHitTestVisible)
                throw new InvalidOperationException("The native More button is not accessible.");
            Rect moreBounds = Bounds(more, bar);
            log.AppendLine("FOOTER more=" + moreBounds);
            if (!Near(moreBounds.Width, 48) || moreBounds.Height <= 0 || moreBounds.Left + LayoutTolerance < right
                || moreBounds.Right > bar.ActualWidth + LayoutTolerance)
                throw new InvalidOperationException("The native More button overlaps its neighbor or is clipped by the pane.");
        }

        private static async Task InspectLegacyProfileClipping(Grid fixture, Grid surface, StringBuilder log)
        {
            var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16),
                Background = Application.Current.Resources["SystemControlHighlightAccentBrush"] as Brush };
            var button = new Button { Width = 48, Height = 48, Padding = new Thickness(8), Content = avatar,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            Mdl2ControlStyles.TryApplyReveal(button, "ButtonRevealStyle");
            var host = new ContentControl { Width = 48, Content = button, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var bar = new CommandBar { ClosedDisplayMode = AppBarClosedDisplayMode.Compact, Content = host };
            fixture.Children.Add(bar);
            surface.UpdateLayout();
            await Task.Delay(150);
            log.AppendLine("PROFILE negative=legacy-48-padding8");
            Describe(button, "legacy profile button", log);
            bool fits = AvatarFits(avatar, button, host, log);
            fixture.Children.Remove(bar);
            if (fits) throw new InvalidOperationException("Profile clipping negative control was not detected.");
            log.AppendLine("PROFILE result=PASS; state=legacy-48-padding8-negative; expectedClipping=True; detected=True");
        }

        private static async Task InspectMobileFooterGeometry(Grid fixture, Grid surface, StringBuilder log)
        {
            // Native geometry fixture for the original WP footer: same 56px row, 8px vertical padding and horizontal name.
            var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16),
                Background = Application.Current.Resources["SystemControlHighlightAccentBrush"] as Brush };
            var name = new TextBlock { Text = "QA User", FontSize = 14, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(name, 1);
            content.Children.Add(avatar); content.Children.Add(name);
            var button = new Button { Content = content, Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
            Mdl2ControlStyles.TryApplyReveal(button, "ButtonRevealStyle");
            var footer = new Grid { Height = 56, Padding = new Thickness(10, 8, 10, 8) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            footer.Children.Add(button);
            var host = new ContentControl { Content = footer, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            fixture.Children.Add(host);
            foreach (bool legacy in new[] { true, false })
            {
                button.Padding = legacy ? new Thickness(4) : new Thickness(4, 0, 4, 0);
                surface.UpdateLayout();
                await Task.Delay(100);
                log.AppendLine("PROFILE mobileFixture=" + (legacy ? "legacy-padding4-negative" : "padding4-0-4-0-positive")
                    + "; horizontalNameColumn=" + Grid.GetColumn(name) + "; button=" + button.ActualWidth + "x" + button.ActualHeight);
                bool fits = AvatarFits(avatar, button, host, log);
                if (legacy ? fits : !fits) throw new InvalidOperationException("Unexpected mobile native footer geometry result.");
                log.AppendLine("PROFILE result=PASS; state=mobile-" + (legacy ? "padding4-negative; expectedClipping=True; detected=True" : "padding4-0-4-0-positive; fullCircle=True; horizontalName=True"));
            }
            fixture.Children.Remove(host);
            log.AppendLine("LIMIT: mobile footer is a native layout fixture on this desktop device, not physical WP acceptance.");
        }

        private static Rect ContentBounds(Control control)
        {
            Thickness padding = control.Padding, border = control.BorderThickness;
            double left = padding.Left + border.Left, top = padding.Top + border.Top;
            return new Rect(left, top, Math.Max(0, control.ActualWidth - left - padding.Right - border.Right),
                Math.Max(0, control.ActualHeight - top - padding.Bottom - border.Bottom));
        }

        private static bool AvatarFits(Border avatar, Button button, ContentControl host, StringBuilder log)
        {
            var local = new Rect(0, 0, avatar.ActualWidth, avatar.ActualHeight);
            Rect inButton = Bounds(avatar, button);
            Rect inHost = Bounds(avatar, host);
            Rect available = ContentBounds(button);
            bool fits = Inside(inButton, available) && Inside(inHost, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            log.AppendLine("PROFILE circleInButton=" + inButton + "; nativeContentBounds=" + available + "; circleInHost=" + inHost
                + "; hostSize=" + host.ActualWidth + "x" + host.ActualHeight + "; fits=" + fits);
            DependencyObject parent = avatar;
            while ((parent = VisualTreeHelper.GetParent(parent)) != null)
            {
                if (!(parent is FrameworkElement element) || !(element.Clip is RectangleGeometry clip)) continue;
                Rect inAncestor = avatar.TransformToVisual(element).TransformBounds(local);
                Rect clipBounds = clip.Transform == null ? clip.Rect : clip.Transform.TransformBounds(clip.Rect);
                bool insideClip = Inside(inAncestor, clipBounds);
                log.AppendLine("PROFILE ancestorClip=" + element.GetType().Name + "/" + element.Name + "; clip=" + clipBounds
                    + "; circle=" + inAncestor + "; fits=" + insideClip);
                fits &= insideClip;
            }
            return fits;
        }

        private static Rect Bounds(FrameworkElement element, UIElement relativeTo)
        { return element.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight)); }

        private static bool Near(double actual, double expected) => Math.Abs(actual - expected) <= LayoutTolerance;

        private static bool Inside(Rect inner, Rect outer)
        {
            return inner.Left + LayoutTolerance >= outer.Left && inner.Top + LayoutTolerance >= outer.Top
                && inner.Right <= outer.Right + LayoutTolerance && inner.Bottom <= outer.Bottom + LayoutTolerance;
        }

        private static double UnconstrainedTextWidth(TextBlock label)
        {
            var measure = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize,
                FontWeight = label.FontWeight, FontStyle = label.FontStyle, FontStretch = label.FontStretch,
                CharacterSpacing = label.CharacterSpacing, Padding = label.Padding, FlowDirection = label.FlowDirection,
                Language = label.Language, IsTextScaleFactorEnabled = label.IsTextScaleFactorEnabled, TextWrapping = TextWrapping.NoWrap };
            measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return measure.DesiredSize.Width;
        }

        private static async Task Inspect(string name, CommandBar bar, Grid surface, bool expectClipping, StringBuilder log,
            AppBarButton[] footerActions = null)
        {
            log.AppendLine("CASE " + name);
            bar.IsOpen = false;
            surface.UpdateLayout();
            await Task.Delay(100);
            Describe(bar, "normal bar", log);
            foreach (AppBarButton button in Commands(bar)) Describe(button, "normal command " + button.Label, log);
            bar.IsOpen = true;
            surface.UpdateLayout();
            await Task.Delay(300);
            surface.UpdateLayout();
            int visibleLabels = 0, clippedLabels = 0, measuredPrimaryOverflow = 0;
            foreach (AppBarButton button in Commands(bar))
            {
                Describe(button, "open command " + button.Label + "; IsInOverflow=" + button.IsInOverflow, log);
                foreach (FrameworkElement part in Descendants(button).OfType<FrameworkElement>().Where(element =>
                    element.Name == "Root" || element.Name == "ContentRoot" || element.Name == "OverflowTextLabel"))
                    Describe(part, "template part " + part.Name, log);
                var label = Descendants(button).OfType<TextBlock>().FirstOrDefault(text => text.Name == "OverflowTextLabel");
                if (!button.IsInOverflow || button.Visibility != Visibility.Visible) continue;
                if (label == null || label.Visibility != Visibility.Visible || label.Text != button.Label)
                    throw new InvalidOperationException(name + ": missing or shortened actual overflow label for " + button.Label);
                if (bar.PrimaryCommands.Contains(button) || footerActions?.Contains(button) == true) measuredPrimaryOverflow++;
                if (footerActions != null && (!double.IsNaN(button.Width) || !double.IsNaN(button.Height)))
                    throw new InvalidOperationException(name + ": compact sizing leaked into the native overflow row for " + button.Name);
                double required = UnconstrainedTextWidth(label);
                bool clipped = label.ActualWidth + LayoutTolerance < required;
                visibleLabels++; if (clipped) clippedLabels++;
                log.AppendLine("LABEL text=" + label.Text + "; actual=" + label.ActualWidth + "; unconstrained=" + required + "; clipped=" + clipped);
            }
            log.AppendLine("RESULT visible overflow labels=" + visibleLabels + "; measured primary overflow=" + measuredPrimaryOverflow + "; clipped=" + clippedLabels);
            await CapturePopups(name, log);
            bar.IsOpen = false;
            await Task.Delay(100);
            if (visibleLabels == 0 || measuredPrimaryOverflow == 0)
                throw new InvalidOperationException(name + ": no native overflow label for a primary action was measured.");
            if (expectClipping ? clippedLabels == 0 : clippedLabels != 0)
                throw new InvalidOperationException(name + ": unexpected clipping result; visible=" + visibleLabels + ", clipped=" + clippedLabels);
        }

        private static IEnumerable<AppBarButton> Commands(CommandBar bar)
        { return bar.PrimaryCommands.Concat(bar.SecondaryCommands).OfType<AppBarButton>(); }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject descendant in Descendants(child)) yield return descendant;
            }
        }

        private static void Describe(FrameworkElement element, string label, StringBuilder log)
        {
            log.AppendLine(label + "; type=" + element.GetType().Name + "; actual=" + element.ActualWidth + "x" + element.ActualHeight
                + "; desired=" + element.DesiredSize + "; width=" + element.Width + "; min=" + element.MinWidth + "; max=" + element.MaxWidth
                + "; align=" + element.HorizontalAlignment + "; localWidth=" + Local(element, FrameworkElement.WidthProperty)
                + "; localStyle=" + Local(element, FrameworkElement.StyleProperty) + "; clip=" + Clip(element.Clip));
            if (element is Control control)
                log.AppendLine("  native Template=" + (control.Template?.GetType().FullName ?? "null") + "; Background=" + Brush(control.Background));
            foreach (Border border in Descendants(element).OfType<Border>().Where(border =>
                border.Background?.GetType().Name.IndexOf("Reveal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                border.BorderBrush?.GetType().Name.IndexOf("Reveal", StringComparison.OrdinalIgnoreCase) >= 0))
                log.AppendLine("  native Reveal part=" + border.Name + "; background=" + Brush(border.Background) + "; border=" + Brush(border.BorderBrush));
        }

        private static string Local(DependencyObject element, DependencyProperty property)
        {
            object value = element.ReadLocalValue(property);
            return ReferenceEquals(value, DependencyProperty.UnsetValue) ? "unset" : value?.ToString() ?? "null";
        }
        private static string Clip(Geometry geometry)
        { return geometry is RectangleGeometry rectangle ? rectangle.Rect.ToString() : geometry?.GetType().Name ?? "none"; }
        private static string Brush(Brush brush)
        {
            if (brush is SolidColorBrush solid) return "Solid/" + solid.Color;
            if (brush is RevealBackgroundBrush reveal) return "RevealBackground/" + reveal.Color;
            return brush?.GetType().FullName ?? "null";
        }

        private static void DescribeCreationButtons(MainPage main, StringBuilder log)
        {
            foreach (string name in new[] { "NewChatButton", "TemporaryChatButton" })
            {
                var button = (Button)main.FindName(name);
                Describe(button, "native grey creation action " + name, log);
                if (!ReferenceEquals(button.ReadLocalValue(Control.BackgroundProperty), DependencyProperty.UnsetValue))
                    throw new InvalidOperationException(name + " retains a local Background override.");
            }
        }

        private static async Task CapturePopups(string name, StringBuilder log)
        {
            int index = 0;
            foreach (var popup in VisualTreeHelper.GetOpenPopups(Window.Current))
            {
                if (!(popup.Child is FrameworkElement child) || child.ActualWidth <= 0 || child.ActualHeight <= 0) continue;
                await CaptureElement(name + "-" + index++, child, log);
            }
        }

        private static async Task CaptureElement(string name, FrameworkElement element, StringBuilder log)
        {
            try
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(element);
                var pixels = await bitmap.GetPixelsAsync();
                long expected = 4L * bitmap.PixelWidth * bitmap.PixelHeight;
                log.AppendLine("Native render " + name + "; pixels=" + bitmap.PixelWidth + "x" + bitmap.PixelHeight
                    + "; buffer=" + pixels.Length + "; capacity=" + pixels.Capacity);
                if (expected <= 0 || pixels.Length < expected || pixels.Capacity < expected)
                {
                    log.AppendLine("SKIP screenshot " + name + ": native RenderTargetBitmap exposed no complete pixel buffer; native label measurements remain recorded.");
                    return;
                }
                byte[] bytes = pixels.ToArray();
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-commandbar-" + name + ".png", CreationCollisionOption.ReplaceExisting);
                using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                        (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
                    await encoder.FlushAsync();
                }
                log.AppendLine("Native popup screenshot=" + file.Path);
            }
            catch (Exception error)
            {
                log.AppendLine("SKIP screenshot " + name + ": " + error.GetType().Name + ": " + error.Message);
            }
        }
    }
}
