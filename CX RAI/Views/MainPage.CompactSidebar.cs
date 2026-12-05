using System;
using System.Collections.Generic;
using CX_RAI.Services;
using Windows.Storage;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace CX_RAI.Views
{
    public sealed partial class MainPage
    {
        // A 40-DIP button plus the same 4-DIP inset as the title-bar toggle.
        private const double CompactSidebarWidth = 48;
        private const int SidebarAvatarIndex = 3;
        private bool UsesCompactSidebar => DeviceCompatibilityService.UseDesktopWinUi;
        private Grid _compactSidebarRail;
        private FrameworkElement _compactSidebarResize;
        private double _compactSidebarPreferredWidth = WorkspacePaneResize.ReadWidth("ConversationSidebarWidth", SidebarWidth);
        private static double CompactSidebarMaxWidth(double width) => Math.Max(220, Math.Min(480, width * 0.35));
        private bool DesktopSidebarPreferredOpen => !(ApplicationData.Current.LocalSettings.Values["ConversationSidebarOpen"] is bool open) || open;
        private int _compactSidebarFocusVersion;
        private bool _compactSidebarLoaded;
        private bool? _compactSidebarPresentedOpen;
        private readonly List<FrameworkElement> _compactSidebarIcons = new List<FrameworkElement>();
        private CompactSidebarMotion _compactSidebarMotion;
        private TextBlock _sidebarUsernameMotion;
        private SidebarMotionOrigin _sidebarFooterOrigin;
        private int _compactSidebarLastMotionCount;

        private sealed class CompactSidebarMotion
        {
            internal readonly Canvas Layer = new Canvas { IsHitTestVisible = false };
            internal readonly Dictionary<int, FrameworkElement> Icons = new Dictionary<int, FrameworkElement>();
            internal readonly Dictionary<FrameworkElement, object> HiddenTargets = new Dictionary<FrameworkElement, object>();
            internal readonly Dictionary<FrameworkElement, object> LiveTransforms = new Dictionary<FrameworkElement, object>();
            internal readonly Storyboard Animation = new Storyboard();
            internal TimeSpan Duration = TimeSpan.FromMilliseconds(320);
            internal Point First = new Point(.32, .05), Second = new Point(.24, 1);
        }

        private sealed class SidebarMotionOrigin
        {
            internal readonly Dictionary<int, Rect> Icons = new Dictionary<int, Rect>();
            internal Rect Username = Rect.Empty;
            internal double UsernameOpacity;
            internal double ExpandedOpacity;
        }

        private void InitializeCompactSidebar()
        {
            if (!UsesCompactSidebar) return;

            StopSidebarAnimation();
            MainRoot.Children.Remove(MainContent);
            MainRoot.Children.Remove(SidebarPanel);
            Mdl2NavigationView.Pane = null;
            Grid.SetColumn(MainContent, 0);
            SidebarColumn.Width = new GridLength(0);
            SidebarTransform.TranslateX = 0;
            SidebarPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            SidebarPanel.Width = double.NaN;
            SidebarOverlay.Visibility = SidebarOverlayBackdrop.Visibility = Visibility.Collapsed;
            SidebarContentArea.Margin = new Thickness(8, 0, 8, 0);

            _compactSidebarRail = CreateCompactSidebarRail();
            var pane = new Grid();
            BindCompactSidebarProperty(pane, Panel.BackgroundProperty, SidebarPanel, "Background");
            pane.Children.Add(SidebarPanel);
            pane.Children.Add(_compactSidebarRail);
            _compactSidebarResize = WorkspacePaneResize.Create(MainRoot,
                UiText.Get("调整对话栏宽度", "Resize conversations", "調整對話欄寬度"), reverse: false,
                currentWidth: () => _activeSidebarWidth, defaultWidth: () => SidebarWidth,
                minimum: 220, maximum: () => CompactSidebarMaxWidth(ActualWidth),
                isPaneOpen: () => Mdl2NavigationView.IsPaneOpen,
                applyWidth: width => Mdl2NavigationView.OpenPaneLength = _activeSidebarWidth = width,
                saveWidth: width =>
                {
                    _compactSidebarPreferredWidth = width;
                    WorkspacePaneResize.SaveWidth("ConversationSidebarWidth", width);
                });
            _compactSidebarResize.Visibility = Visibility.Collapsed;
            pane.Children.Add(_compactSidebarResize);
            Mdl2NavigationView.Pane = pane;
            Mdl2NavigationView.Content = MainContent;
            Mdl2NavigationView.CompactPaneLength = CompactSidebarWidth;
            Mdl2NavigationView.Visibility = Visibility.Visible;
            Loaded += (sender, args) => _compactSidebarLoaded = true;
            Unloaded += (sender, args) =>
            {
                _compactSidebarLoaded = false;
                ++_compactSidebarFocusVersion;
                CancelCompactSidebarMotion();
            };
            if (UiStyleService.IsMdl2)
            {
                Mdl2ChatCommands.Opening += CaptureSidebarFooterOrigin;
                Mdl2ChatCommands.Closing += CaptureSidebarFooterOrigin;
            }
            Mdl2NavigationView.RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, (sender, property) =>
            {
                ++_compactSidebarFocusVersion;
                _isSidebarOpen = Mdl2NavigationView.IsPaneOpen;
                if (!_isSidebarOpen)
                {
                    _activeSidebarWidth = Math.Min(_compactSidebarPreferredWidth, CompactSidebarMaxWidth(ActualWidth));
                    Mdl2NavigationView.OpenPaneLength = _activeSidebarWidth;
                }
                UpdateCompactSidebarResize();
                UpdateCompactSidebarPresentation();
            });

            // SplitView owns width, clipping, light dismissal and its native
            // transitions in both desktop appearances. Phone keeps its swipe pane.
            HamburgerButton.ClearValue(Control.StyleProperty);
            HamburgerButton.MinWidth = 0;
            HamburgerButton.UseSystemFocusVisuals = true;
            UpdateMdl2SidebarLayout(Window.Current.Bounds.Width);
            UpdateCompactSidebarPresentation();
        }

        private void UpdateCompactSidebarResize()
        {
            if (_compactSidebarResize != null) _compactSidebarResize.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SaveDesktopSidebarOpen(bool open) => ApplicationData.Current.LocalSettings.Values["ConversationSidebarOpen"] = open;

        private Grid CreateCompactSidebarRail()
        {
            var rail = new Grid { Width = CompactSidebarWidth, HorizontalAlignment = HorizontalAlignment.Left };
            rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var navigation = new StackPanel { Margin = new Thickness(4, 4, 4, 0) };
            var search = CreateCompactSidebarButton("\uE721", "搜索对话");
            search.Click += (sender, args) => OpenCompactSidebarAndFocus(SearchBox);
            navigation.Children.Add(search);
            _compactSidebarIcons.Add(search.Content as FrameworkElement);
            var create = CreateCompactSidebarButton("\uE710", "新建对话");
            create.Click += NewChatButton_Click;
            navigation.Children.Add(create);
            _compactSidebarIcons.Add(create.Content as FrameworkElement);
            var temporary = CreateCompactSidebarButton("\uE823", "临时对话");
            temporary.Flyout = TemporaryChatButton.Flyout;
            navigation.Children.Add(temporary);
            _compactSidebarIcons.Add(temporary.Content as FrameworkElement);
            var conversations = CreateCompactSidebarButton("\uE8F2", "对话导航");
            conversations.Click += (sender, args) => OpenCompactSidebarAndFocus(UiStyleService.IsMdl2 ? (Control)Mdl2SessionList : SessionListView);
            navigation.Children.Add(conversations);
            rail.Children.Add(new ScrollViewer
            {
                Content = navigation,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                IsTabStop = false
            });

            var footer = new StackPanel { Margin = new Thickness(4, 0, 4, 4) };
            Grid.SetRow(footer, 1);
            footer.Children.Add(new Border
            {
                Height = 1, Margin = new Thickness(0, 4, 0, 4), Opacity = .3,
                Background = Application.Current.Resources["SystemControlForegroundBaseLowBrush"] as Brush
            });
            var account = CreateCompactSidebarButton(null, "账户设置");
            var avatar = CreateCompactSidebarAvatar();
            account.Content = avatar;
            account.Click += UserProfileButton_Click;
            footer.Children.Add(account);
            _compactSidebarIcons.Add(avatar);
            var files = CreateCompactSidebarButton("\uE8B7", "文件",
                UiStyleService.IsMdl2 ? 16 : FileLibraryButton.FontSize);
            files.Click += FileLibraryButton_Click;
            footer.Children.Add(files);
            _compactSidebarIcons.Add(files.Content as FrameworkElement);
            var scanner = CreateCompactSidebarButton("\uE8A7", "扫码授权另一台设备登录", 16);
            if (!UiStyleService.IsMdl2)
            {
                scanner.Content = CreateSidebarQrScannerIcon();
            }
            scanner.Click += ScanLoginButton_Click;
            footer.Children.Add(scanner);
            _compactSidebarIcons.Add(scanner.Content as FrameworkElement);
            var settings = CreateCompactSidebarButton("\uE713", "设置",
                UiStyleService.IsMdl2 ? 16 : SettingsButton.FontSize);
            settings.Click += SettingsButton_Click;
            footer.Children.Add(settings);
            _compactSidebarIcons.Add(settings.Content as FrameworkElement);
            rail.Children.Add(footer);
            return rail;
        }

        private Button CreateCompactSidebarButton(string glyph, string label, double fontSize = 18)
        {
            var button = new Button
            {
                Width = 40, Height = 40, MinWidth = 0, MinHeight = 40,
                Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0), UseSystemFocusVisuals = true,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            if (glyph != null) button.Content = new FontIcon
            {
                Glyph = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = fontSize
            };
            if (UiStyleService.IsMdl2) ApplyMdl2NavigationButton(button);
            ToolTipService.SetToolTip(button, UiText.T(label));
            AutomationProperties.SetName(button, UiText.T(label));
            return button;
        }

        private Border CreateCompactSidebarAvatar()
        {
            var initials = new TextBlock
            {
                FontSize = 14, FontWeight = Windows.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            BindCompactSidebarProperty(initials, TextBlock.TextProperty, AvatarTextBlock, "Text");
            BindCompactSidebarProperty(initials, UIElement.VisibilityProperty, AvatarTextBlock, "Visibility");
            var photo = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Tag = "UserAvatarSurface" };
            BindCompactSidebarProperty(photo, Border.BackgroundProperty, UserAvatarImageBorder, "Background");
            var layers = new Grid();
            layers.Children.Add(photo);
            layers.Children.Add(initials);
            var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Tag = "UserAvatarSurface", Child = layers };
            BindCompactSidebarProperty(avatar, Border.BackgroundProperty, UserAvatarBorder, "Background");
            return avatar;
        }

        private static void BindCompactSidebarProperty(FrameworkElement target, DependencyProperty property, object source, string path)
        {
            target.SetBinding(property, new Binding { Source = source, Path = new PropertyPath(path), Mode = BindingMode.OneWay });
        }

        private void UpdateCompactSidebarPresentation()
        {
            if (_compactSidebarRail == null) return;
            bool open = Mdl2NavigationView.IsPaneOpen;
            if (_compactSidebarPresentedOpen == open) return;
            var source = _compactSidebarPresentedOpen.HasValue && CanAnimateCompactSidebar()
                ? (!open ? _sidebarFooterOrigin : null) ?? CaptureSidebarMotionOrigin(!open)
                : null;
            CancelCompactSidebarMotion();
            _compactSidebarPresentedOpen = open;
            if (!open)
            {
                for (DependencyObject focused = FocusManager.GetFocusedElement() as DependencyObject; focused != null; focused = VisualTreeHelper.GetParent(focused))
                    if (ReferenceEquals(focused, SidebarPanel)) { HamburgerButton.Focus(FocusState.Programmatic); break; }
            }
            SetCompactSidebarBranches(open, transitioning: source != null);
            if (!open) UpdateMdl2ProfilePresentation();
            _compactSidebarLastMotionCount = 0;
            if (source != null) StartCompactSidebarMotion(source, open);
        }

        private void SetCompactSidebarBranches(bool open, bool transitioning)
        {
            SidebarPanel.Visibility = open || transitioning ? Visibility.Visible : Visibility.Collapsed;
            _compactSidebarRail.Visibility = !open || transitioning ? Visibility.Visible : Visibility.Collapsed;
            SidebarPanel.IsHitTestVisible = open;
            _compactSidebarRail.IsHitTestVisible = !open;
        }

        private bool CanAnimateCompactSidebar() => _compactSidebarLoaded && !_isNavigatedAway &&
            ActualWidth > 0 && Mdl2GroupAnimationsEnabled();

        private IReadOnlyList<FrameworkElement> GetSidebarIcons(bool expanded) => !expanded ? _compactSidebarIcons :
            (IReadOnlyList<FrameworkElement>)new FrameworkElement[]
            {
                FindCompactSidebarIcon(SearchBox), FindCompactSidebarIcon(NewChatButton),
                FindCompactSidebarIcon(TemporaryChatButton), UserAvatarBorder,
                FindCompactSidebarIcon(UiStyleService.IsMdl2 ? (DependencyObject)Mdl2FileLibraryCommand : FileLibraryButton),
                FindCompactSidebarIcon(UiStyleService.IsMdl2 ? (DependencyObject)Mdl2ScanLoginCommand : ScanLoginButton),
                FindCompactSidebarIcon(UiStyleService.IsMdl2 ? (DependencyObject)Mdl2SettingsCommand : SettingsButton)
            };

        private SidebarMotionOrigin CaptureSidebarMotionOrigin(bool expanded)
        {
            var origin = new SidebarMotionOrigin
            {
                ExpandedOpacity = SidebarPanel.Visibility == Visibility.Visible ? SidebarPanel.Opacity : 0
            };
            var pane = (UIElement)Mdl2NavigationView.Pane;
            var icons = GetSidebarIcons(expanded);
            for (int index = 0; index < icons.Count; index++)
            {
                var bounds = _compactSidebarMotion != null && _compactSidebarMotion.Icons.TryGetValue(index, out var moving)
                    ? GetSidebarVisualBounds(moving, MainRoot, MainRoot)
                    : GetSidebarVisualBounds(icons[index], pane, MainRoot);
                if (!bounds.IsEmpty) origin.Icons.Add(index, bounds);
            }
            if (_sidebarUsernameMotion != null)
            {
                origin.Username = GetSidebarVisualBounds(_sidebarUsernameMotion, MainRoot, MainRoot);
                origin.UsernameOpacity = _sidebarUsernameMotion.Opacity;
            }
            else if (expanded)
            {
                origin.Username = GetSidebarVisualBounds(UsernameTextBlock, pane, MainRoot);
                origin.UsernameOpacity = UsernameTextBlock.Opacity;
            }
            return origin;
        }

        private static Rect GetSidebarVisualBounds(FrameworkElement visual, UIElement owner, UIElement relativeTo)
        {
            if (visual == null || visual.ActualWidth <= 0 || visual.ActualHeight <= 0) return Rect.Empty;
            for (DependencyObject element = visual; element != null; element = VisualTreeHelper.GetParent(element))
            {
                if (element is UIElement ancestor && ancestor.Visibility != Visibility.Visible) break;
                if (ReferenceEquals(element, owner))
                    return visual.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, visual.ActualWidth, visual.ActualHeight));
            }
            return Rect.Empty;
        }

        private Rect GetSidebarPaneDestination(FrameworkElement target)
        {
            var pane = (UIElement)Mdl2NavigationView.Pane;
            var bounds = GetSidebarVisualBounds(target, pane, pane);
            if (bounds.IsEmpty) return bounds;
            var origin = Mdl2NavigationView.TransformToVisual(MainRoot).TransformPoint(new Point());
            if (UiStyleService.IsMdl2 && VisualTreeHelper.GetChildrenCount(Mdl2ChatCommands) > 0)
            {
                var layoutRoot = VisualTreeHelper.GetChild(Mdl2ChatCommands, 0);
                for (DependencyObject element = target; element != null && element != pane; element = VisualTreeHelper.GetParent(element))
                    if (element is Grid grid && grid.Name == "ContentRoot" && grid.RenderTransform is TranslateTransform offset &&
                        ReferenceEquals(VisualTreeHelper.GetParent(grid), layoutRoot))
                    {
                        double settled = Mdl2ChatCommands.IsOpen && SidebarFooterOpenState() == "CompactOpenUp"
                            ? Mdl2ChatCommands.TemplateSettings.CompactVerticalDelta : 0;
                        origin.Y += settled - offset.Y;
                        break;
                    }
            }
            return new Rect(origin.X + bounds.X, origin.Y + bounds.Y, bounds.Width, bounds.Height);
        }

        private void CaptureSidebarFooterOrigin(object sender, object args)
        {
            if (_compactSidebarPresentedOpen == true && CanAnimateCompactSidebar())
                _sidebarFooterOrigin = CaptureSidebarMotionOrigin(true);
        }

        private void AnimateSidebarFooterProfile()
        {
            if (_compactSidebarPresentedOpen != true)
            {
                _sidebarFooterOrigin = null;
                UpdateMdl2ProfilePresentation();
                return;
            }
            if (!Mdl2NavigationView.IsPaneOpen) return;

            var source = CanAnimateCompactSidebar() ? _sidebarFooterOrigin ?? CaptureSidebarMotionOrigin(true) : null;
            CancelCompactSidebarMotion();
            UpdateMdl2ProfilePresentation();
            if (source == null) return;
            MainRoot.UpdateLayout();
            if (!Mdl2NavigationView.IsPaneOpen || !_compactSidebarLoaded) return;
            var motion = new CompactSidebarMotion();
            ApplyNativeSidebarTiming(motion, paneTransition: false, open: true);
            var icons = GetSidebarIcons(true);
            foreach (var pair in source.Icons)
                if (pair.Key >= SidebarAvatarIndex) MoveLiveFooterElement(motion, icons[pair.Key], pair.Value);
            MoveLiveFooterElement(motion, UsernameTextBlock, source.Username);
            if (motion.Animation.Children.Count != 0) BeginSidebarMotion(motion);
        }

        private void MoveLiveFooterElement(CompactSidebarMotion motion, FrameworkElement target, Rect source)
        {
            if (source.IsEmpty) return;
            var bounds = GetSidebarVisualBounds(target, Mdl2ChatCommands, MainRoot);
            if (bounds.IsEmpty) return;
            double dx = source.X - bounds.X, dy = Mdl2ChatCommands.IsOpen ? source.Y - bounds.Y : 0;
            for (DependencyObject parent = target; parent != null && parent != Mdl2ChatCommands; parent = VisualTreeHelper.GetParent(parent))
                if (parent is AppBarButton command) { target = command; dy = 0; break; }
            if (Math.Abs(dx) < .01 && Math.Abs(dy) < .01) return;
            var offset = new TranslateTransform { X = dx, Y = dy };
            var existing = target.RenderTransform;
            motion.LiveTransforms.Add(target, target.GetBindingExpression(UIElement.RenderTransformProperty)?.ParentBinding ??
                target.ReadLocalValue(UIElement.RenderTransformProperty));
            target.RenderTransform = existing == null ? (Transform)offset :
                new TransformGroup { Children = { existing, offset } };
            AnimateSidebarValue(motion, offset, "X", dx, 0);
            AnimateSidebarValue(motion, offset, "Y", dy, 0);
        }

        private void StartCompactSidebarMotion(SidebarMotionOrigin source, bool open)
        {
            MainRoot.UpdateLayout();
            if (_compactSidebarPresentedOpen != open || Mdl2NavigationView.IsPaneOpen != open || !_compactSidebarLoaded) return;
            var targets = GetSidebarIcons(open);
            var motion = new CompactSidebarMotion();
            ApplyNativeSidebarTiming(motion, paneTransition: true, open: open);
            var outgoing = GetSidebarIcons(!open);
            AnimateSidebarValue(motion, SidebarPanel, "Opacity", source.ExpandedOpacity, open ? 1 : 0);
            AnimateSidebarValue(motion, _compactSidebarRail, "Opacity", 1 - source.ExpandedOpacity, open ? 0 : 1);
            foreach (var pair in source.Icons)
            {
                var target = targets[pair.Key];
                var destination = GetSidebarPaneDestination(target);
                if (destination.IsEmpty) continue;
                var icon = CloneCompactSidebarIcon(target, pair.Key);
                if (icon == null) continue;
                var visual = new Viewbox { Width = destination.Width, Height = destination.Height, Child = icon };
                AddSidebarMotionVisual(motion, visual, target, pair.Value, destination, center: true);
                HideSidebarMotionTarget(motion, outgoing[pair.Key]);
                motion.Icons.Add(pair.Key, visual);
                if (pair.Key == SidebarAvatarIndex)
                    AddSidebarUsernameMotion(motion, source, open, pair.Value, destination);
            }
            _compactSidebarLastMotionCount = motion.Icons.Count;
            if (motion.Animation.Children.Count == 0) return;
            Grid.SetRowSpan(motion.Layer, MainRoot.RowDefinitions.Count);
            Grid.SetColumnSpan(motion.Layer, MainRoot.ColumnDefinitions.Count);
            AutomationProperties.SetAccessibilityView(motion.Layer, Windows.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            MainRoot.Children.Add(motion.Layer);
            motion.Layer.UpdateLayout();
            BeginSidebarMotion(motion);
        }

        private void BeginSidebarMotion(CompactSidebarMotion motion)
        {
            _compactSidebarMotion = motion;
            motion.Animation.Completed += (sender, args) =>
            {
                if (ReferenceEquals(_compactSidebarMotion, motion)) CancelCompactSidebarMotion();
            };
            motion.Animation.Begin();
        }

        private void AddSidebarUsernameMotion(CompactSidebarMotion motion, SidebarMotionOrigin origin, bool open,
            Rect avatarSource, Rect avatarDestination)
        {
            var name = UsernameTextBlock;
            if (string.IsNullOrWhiteSpace(name.Text)) return;
            double dx = avatarDestination.X - avatarSource.X;
            double dy = avatarDestination.Y - avatarSource.Y;
            var source = origin.Username;
            Rect destination;
            if (open)
            {
                destination = GetSidebarPaneDestination(name);
                if (destination.IsEmpty) return;
                if (source.IsEmpty)
                    source = new Rect(destination.X - dx, destination.Y - dy, destination.Width, destination.Height);
            }
            else
            {
                if (source.IsEmpty) return;
                destination = new Rect(source.X + dx, source.Y + dy, source.Width, source.Height);
            }
            var visual = new TextBlock
            {
                Text = name.Text, FontFamily = name.FontFamily, FontSize = name.FontSize, FontWeight = name.FontWeight,
                Foreground = name.Foreground, IsTextScaleFactorEnabled = name.IsTextScaleFactorEnabled,
                TextAlignment = name.TextAlignment, TextTrimming = name.TextTrimming, MaxLines = name.MaxLines,
                TextLineBounds = name.TextLineBounds, OpticalMarginAlignment = name.OpticalMarginAlignment,
                Width = destination.Width
            };
            _sidebarUsernameMotion = visual;
            AddSidebarMotionVisual(motion, visual, name, source, destination, center: false,
                fromOpacity: origin.UsernameOpacity, toOpacity: open ? 1 : 0);
        }

        private static void AddSidebarMotionVisual(CompactSidebarMotion motion, FrameworkElement visual, FrameworkElement target,
            Rect source, Rect destination, bool center, double fromOpacity = 1, double toOpacity = 1)
        {
            double offsetX = source.X - destination.X + (center ? (source.Width - destination.Width) / 2 : 0);
            double offsetY = source.Y - destination.Y + (center ? (source.Height - destination.Height) / 2 : 0);
            var offset = new TranslateTransform { X = offsetX, Y = offsetY };
            visual.RenderTransform = offset;
            visual.Opacity = fromOpacity;
            Canvas.SetLeft(visual, destination.X);
            Canvas.SetTop(visual, destination.Y);
            AutomationProperties.SetAccessibilityView(visual, Windows.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            motion.Layer.Children.Add(visual);
            AnimateSidebarValue(motion, offset, "X", offsetX, 0);
            AnimateSidebarValue(motion, offset, "Y", offsetY, 0);
            AnimateSidebarValue(motion, visual, "Opacity", fromOpacity, toOpacity);
            HideSidebarMotionTarget(motion, target);
        }

        private static void HideSidebarMotionTarget(CompactSidebarMotion motion, FrameworkElement target)
        {
            if (target == null || motion.HiddenTargets.ContainsKey(target)) return;
            motion.HiddenTargets.Add(target, target.GetBindingExpression(UIElement.OpacityProperty)?.ParentBinding ??
                target.ReadLocalValue(UIElement.OpacityProperty));
            target.Opacity = 0;
        }

        private static void AnimateSidebarValue(CompactSidebarMotion motion, DependencyObject target, string property, double start, double end)
        {
            if (start == end) return;
            var timeline = new DoubleAnimationUsingKeyFrames();
            timeline.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = start });
            timeline.KeyFrames.Add(new SplineDoubleKeyFrame
            {
                KeyTime = motion.Duration, Value = end,
                KeySpline = new KeySpline { ControlPoint1 = motion.First, ControlPoint2 = motion.Second }
            });
            Storyboard.SetTarget(timeline, target);
            Storyboard.SetTargetProperty(timeline, property);
            motion.Animation.Children.Add(timeline);
        }

        private FrameworkElement CloneCompactSidebarIcon(FrameworkElement icon, int index)
        {
            if (index == SidebarAvatarIndex) return CreateCompactSidebarAvatar();
            if (icon is FontIcon font) return new FontIcon { Glyph = font.Glyph, FontFamily = font.FontFamily, FontSize = font.FontSize, FontWeight = font.FontWeight, Foreground = font.Foreground, IsTextScaleFactorEnabled = font.IsTextScaleFactorEnabled };
            if (icon is SymbolIcon)
            {
                for (DependencyObject child = icon; VisualTreeHelper.GetChildrenCount(child) != 0;)
                {
                    child = VisualTreeHelper.GetChild(child, 0);
                    if (child is TextBlock) return CloneCompactSidebarIcon((FrameworkElement)child, index);
                }
                return null;
            }
            if (icon is TextBlock text) return new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, Foreground = text.Foreground, IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled, TextLineBounds = text.TextLineBounds, OpticalMarginAlignment = text.OpticalMarginAlignment };
            if (icon is Windows.UI.Xaml.Shapes.Path) return CreateSidebarQrScannerIcon();
            return null;
        }

        private FrameworkElement CreateSidebarQrScannerIcon()
        {
            // UWP Geometry has one owner; templates give each icon/animation its own instance.
            return (FrameworkElement)((DataTemplate)Resources["SidebarQrScannerIconTemplate"]).LoadContent();
        }

        private static IList<VisualStateGroup> GetSidebarVisualStates(Control control)
        {
            var root = VisualTreeHelper.GetChildrenCount(control) == 0 ? null : VisualTreeHelper.GetChild(control, 0) as FrameworkElement;
            return root == null ? Array.Empty<VisualStateGroup>() : VisualStateManager.GetVisualStateGroups(root);
        }

        private string SidebarFooterOpenState()
        {
            foreach (var group in GetSidebarVisualStates(Mdl2ChatCommands))
                if (group.CurrentState?.Name == "CompactOpenDown") return "CompactOpenDown";
            return "CompactOpenUp";
        }

        private void ApplyNativeSidebarTiming(CompactSidebarMotion motion, bool paneTransition, bool open)
        {
            Control control = paneTransition ? (Control)Mdl2NavigationView : Mdl2ChatCommands;
            string closed = paneTransition ? "ClosedCompactLeft" : "CompactClosed";
            string opened = paneTransition
                ? (Mdl2NavigationView.DisplayMode == SplitViewDisplayMode.CompactOverlay ? "OpenCompactOverlayLeft" : "OpenInlineLeft")
                : SidebarFooterOpenState();
            string target = paneTransition ? "PaneClipRectangleTransform" :
                (opened == "CompactOpenUp" ? "ContentTransform" : "ClipGeometryTransform");
            if (!paneTransition) open = Mdl2ChatCommands.IsOpen;
            foreach (var group in GetSidebarVisualStates(control))
            {
                foreach (var transition in group.Transitions)
                {
                    if (transition.From != (open ? closed : opened) || transition.To != (open ? opened : closed) || transition.Storyboard == null) continue;
                    foreach (var timeline in transition.Storyboard.Children)
                    {
                        if (Storyboard.GetTargetName(timeline) != target || !(timeline is DoubleAnimationUsingKeyFrames frames)) continue;
                        foreach (var frame in frames.KeyFrames)
                        {
                            if (!(frame is SplineDoubleKeyFrame spline) || spline.KeyTime.TimeSpan <= TimeSpan.Zero) continue;
                            motion.Duration = spline.KeyTime.TimeSpan;
                            motion.First = spline.KeySpline.ControlPoint1;
                            motion.Second = spline.KeySpline.ControlPoint2;
                            return;
                        }
                    }
                }
            }
        }

        private static FrameworkElement FindCompactSidebarIcon(DependencyObject root)
        {
            if (root == null) return null;
            if (root is IconElement || root is Windows.UI.Xaml.Shapes.Path) return root as FrameworkElement;
            if (root is TextBlock text && text.FontFamily?.Source == "Segoe MDL2 Assets") return text;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var found = FindCompactSidebarIcon(VisualTreeHelper.GetChild(root, index));
                if (found != null) return found;
            }
            return null;
        }

        private void CancelCompactSidebarMotion()
        {
            var motion = _compactSidebarMotion;
            _compactSidebarMotion = null;
            _sidebarUsernameMotion = null;
            _sidebarFooterOrigin = null;
            if (motion == null) return;
            if (MainRoot.Children.Contains(motion.Layer)) MainRoot.Children.Remove(motion.Layer);
            foreach (var pair in motion.LiveTransforms)
                if (pair.Value == DependencyProperty.UnsetValue) pair.Key.ClearValue(UIElement.RenderTransformProperty);
                else if (pair.Value is Binding binding) pair.Key.SetBinding(UIElement.RenderTransformProperty, binding);
                else pair.Key.SetValue(UIElement.RenderTransformProperty, pair.Value);
            foreach (var pair in motion.HiddenTargets)
                if (pair.Value == DependencyProperty.UnsetValue) pair.Key.ClearValue(UIElement.OpacityProperty);
                else if (pair.Value is Binding binding) pair.Key.SetBinding(UIElement.OpacityProperty, binding);
                else pair.Key.SetValue(UIElement.OpacityProperty, pair.Value);
            SetCompactSidebarBranches(_compactSidebarPresentedOpen == true, transitioning: false);
            motion.Animation.Stop();
        }

        private void OpenCompactSidebarAndFocus(Control target)
        {
            SetMdl2PaneOpen(true);
            int version = _compactSidebarFocusVersion;
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (version == _compactSidebarFocusVersion && Mdl2NavigationView.IsPaneOpen && !_isNavigatedAway)
                    if (!target.Focus(FocusState.Programmatic)) NewChatButton.Focus(FocusState.Programmatic);
            });
        }
    }
}
