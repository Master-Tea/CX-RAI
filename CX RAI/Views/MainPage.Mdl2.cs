using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Views
{
    public sealed class Mdl2SidebarSession : INotifyPropertyChanged
    {
        private string _detail;
        private string _glyph;
        public SessionInfo Session { get; set; }
        public bool IsLocalConversation { get; set; }
        public string Title { get; set; }
        public string Detail
        {
            get => _detail;
            set
            {
                if (_detail == value) return;
                _detail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
            }
        }
        public string Glyph
        {
            get => _glyph;
            set
            {
                if (_glyph == value) return;
                _glyph = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Glyph)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
            }
        }
        public Visibility GlyphVisibility => string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
        public double TitleFontSize { get; set; }
        public double DetailFontSize => TitleFontSize * 12 / 14;
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed class Mdl2SidebarGroup : INotifyPropertyChanged
    {
        private string _chevron;
        public string Key { get; set; }
        public string Title { get; set; }
        public string Glyph { get; set; }
        public string Chevron
        {
            get => _chevron;
            set
            {
                if (_chevron == value) return;
                _chevron = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Chevron)));
            }
        }
        public bool IsExpanded { get; set; }
        public int Count { get; set; }
        public double TitleFontSize { get; set; } = 14;
        public double CountFontSize => TitleFontSize * 12 / 14;
        public ChatFolder Folder { get; set; }
        public Visibility AddVisibility { get; set; } = Visibility.Collapsed;
        public Visibility MoreVisibility => Folder == null ? Visibility.Collapsed : Visibility.Visible;
        public ObservableCollection<Mdl2SidebarSession> Items { get; } = new ObservableCollection<Mdl2SidebarSession>();
        public List<Mdl2SidebarSession> AllItems { get; } = new List<Mdl2SidebarSession>();
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed partial class MainPage
    {
        private const double Mdl2ProfileInset = 4;
        private const double Mdl2ProfileNameGap = 8;
        private const double Mdl2PrimaryCommandWidth = 40;
        private const double Mdl2ExpandedPrimaryCommandWidth = 68;
        private const double Mdl2MoreButtonWidth = 48;
        private const double Mdl2FooterReadableNameWidth = 32;
        private readonly ConditionalWeakTable<CommandBar, object> _mobileGeometryBars = new ConditionalWeakTable<CommandBar, object>();
        private readonly CollectionViewSource _mdl2SidebarSource = new CollectionViewSource
        {
            IsSourceGrouped = true,
            ItemsPath = new PropertyPath("Items")
        };
        private ObservableCollection<Mdl2SidebarGroup> _mdl2SidebarGroups = new ObservableCollection<Mdl2SidebarGroup>();
        private List<Mdl2SidebarGroup> _mdl2FolderGroups = new List<Mdl2SidebarGroup>();
        private bool _mdl2FolderSavePending;
        private CommandBar _mobilePageCommands;
        private AppBarButton[] _mdl2FooterActions;
        private double _mdl2ProfileNameWidth;
        private bool _mdl2ObservedPaneOpen;
        private bool _mdl2PaneFocusPending;
        private bool _mdl2SearchFocusRequested;
        private int _mdl2PaneFocusVersion;

        private void InitializeMdl2Navigation()
        {
            if (!UiStyleService.IsMdl2) return;

            // Reuse the live navigation/content controls, with SplitView owning layout and light dismissal.
            MainRoot.Children.Remove(MainContent);
            if (!UsesMdl2SwipePane) MainRoot.Children.Remove(SidebarPanel);
            Grid.SetColumn(MainContent, 0);
            Grid.SetColumn(SidebarPanel, 0);
            Grid.SetColumnSpan(SidebarPanel, UsesMdl2SwipePane ? 2 : 1);
            SidebarTransform.TranslateX = UsesMdl2SwipePane ? -_activeSidebarWidth : 0;
            SidebarPanel.Visibility = UsesMdl2SwipePane ? Visibility.Collapsed : Visibility.Visible;
            SidebarPanel.HorizontalAlignment = UsesMdl2SwipePane ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            if (!UsesMdl2SwipePane) Mdl2NavigationView.Pane = SidebarPanel;
            Mdl2NavigationView.Content = MainContent;
            Mdl2NavigationView.Visibility = Visibility.Visible;
            if (UsesMdl2SwipePane)
            {
                // Phone keeps the actual MDL2 controls in a movable overlay. SplitView's
                // discrete IsPaneOpen animation cannot follow a finger continuously.
                Canvas.SetZIndex(SidebarOverlay, 1);
                Canvas.SetZIndex(SidebarPanel, 2);
            }
            SidebarOverlay.Visibility = Visibility.Collapsed;
            SidebarOverlayBackdrop.Visibility = Visibility.Collapsed;
            SidebarScrollViewer.Visibility = Visibility.Collapsed;
            SidebarCreationCommands.Visibility = Visibility.Visible;
            Mdl2SessionList.Visibility = Visibility.Visible;
            Mdl2SessionList.ItemsSource = _mdl2SidebarSource.View;
            SidebarContentArea.Margin = new Thickness(0);
            HamburgerButton.ClearValue(Control.StyleProperty);
            HamburgerButton.UseSystemFocusVisuals = true;
            foreach (Control button in new Control[] { HamburgerButton, SettingsBackButton,
                ScanLoginButton, FileLibraryButton, SettingsButton, UserProfileButton })
                ApplyMdl2NavigationButton(button);
            ApplyMdl2NavigationButton(NewChatButton, false);
            ApplyMdl2NavigationButton(TemporaryChatButton, false);
            foreach (MenuFlyoutItem item in new[] { SavedTemporaryChatMenuItem, ClassicTemporaryChatMenuItem })
            {
                item.ClearValue(Control.BackgroundProperty);
                item.ClearValue(Control.ForegroundProperty);
            }
            SearchBox.ClearValue(AutoSuggestBox.TextBoxStyleProperty);
            SearchBox.FontSize = 14;
            SearchBox.Margin = new Thickness(12, 12, 12, 8);
            Mdl2FolderNameBox.PlaceholderText = UiText.T("文件夹名称");
            Mdl2Presentation.ApplyTextStyle(TopBarTitle, "BodyTextBlockStyle");
            var scanner = new FontIcon { Glyph = "\uE8A7", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 };
            ScanLoginButton.Content = scanner;
            Mdl2NewChatCommand.Label = UiText.T("新建对话");
            Mdl2TemporaryChatCommand.Label = UiText.T("临时对话");
            Mdl2RefreshChatCommand.Label = UiText.T("刷新");
            Mdl2FileLibraryCommand.Label = UiText.T("文件");
            Mdl2SettingsCommand.Label = UiText.T("设置");
            Mdl2MemoryCommand.Label = UiText.T("RAI 记忆");
            Mdl2AppearanceCommand.Label = UiText.T("个性化");
            Mdl2AccountCommand.Label = UiText.T("账户设置");
            Mdl2ExportChatCommand.Label = UiText.T("导出当前对话");
            Mdl2ScanLoginCommand.Label = UiText.T("扫码授权另一台设备登录");
            Mdl2SavedTemporaryChatMenuItem.Text = UiText.T("保存型临时对话");
            Mdl2ClassicTemporaryChatMenuItem.Text = UiText.T("传统临时对话");
            InitializeMdl2SidebarCommands();
            Mdl2NavigationView.RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, (sender, property) => SynchronizeMdl2PaneState());
            if (!DeviceCompatibilityService.UseDesktopWinUi)
            {
                NewChatButton.TabIndex = 0;
                SearchBox.TabIndex = 1;
                TemporaryChatButton.TabIndex = 2;
                SearchBox.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Mdl2SearchBox_PointerPressed), true);
                SearchBox.GotFocus += Mdl2SearchBox_GotFocus;
            }
            ContentFrame.Navigated += (sender, args) => UpdateMdl2ChatCommands();
            SettingsFrameHost.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (sender, property) => UpdateMdl2ChatCommands());
            ContentFrame.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (sender, property) => UpdateMdl2ChatCommands());
            UpdateMdl2ChatCommands();
            UpdateMdl2SidebarLayout(Window.Current.Bounds.Width);
        }

        private void UpdateMdl2ChatCommands()
        {
            bool chatSurface = ContentFrame.Visibility == Visibility.Visible && ContentFrame.Content is ChatPage;
            bool chatCommandsVisible = SettingsFrameHost.Visibility != Visibility.Visible && chatSurface;
            if (DeviceCompatibilityService.UseDesktopWinUi)
            {
                Mdl2ChatCommands.Visibility = Visibility.Visible;
                Mdl2RefreshChatCommand.Visibility = chatCommandsVisible ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            bool pageCommandsVisible = SettingsFrameHost.Visibility != Visibility.Visible && _mobilePageCommands != null &&
                ContentFrame.Visibility == Visibility.Visible;
            Mdl2ChatCommands.Visibility = _mobilePageCommands == null && chatCommandsVisible ? Visibility.Visible : Visibility.Collapsed;
            if (_mobilePageCommands != null)
                _mobilePageCommands.Visibility = pageCommandsVisible ? Visibility.Visible : Visibility.Collapsed;
            TopBarMobileCommandsHost.Visibility = pageCommandsVisible || chatCommandsVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static int SidebarFooterShortcutLimit(double paneWidth) => paneWidth < SidebarWidth - Mdl2PrimaryCommandWidth
            ? 1
            : 2 + (int)(Math.Max(0, paneWidth - SidebarWidth) / Mdl2PrimaryCommandWidth);

        private void InitializeMdl2SidebarCommands()
        {
            if (!DeviceCompatibilityService.UseDesktopWinUi)
            {
                // Keep the phone's compact primary row; useful navigation lives in
                // native overflow, with full labels and the same existing actions.
                Mdl2ChatCommands.PrimaryCommands.Remove(Mdl2FileLibraryCommand);
                Mdl2ChatCommands.PrimaryCommands.Remove(Mdl2SettingsCommand);
                if (!Mdl2ChatCommands.SecondaryCommands.Contains(Mdl2SettingsCommand))
                    Mdl2ChatCommands.SecondaryCommands.Insert(0, Mdl2SettingsCommand);
                if (!Mdl2ChatCommands.SecondaryCommands.Contains(Mdl2FileLibraryCommand))
                    Mdl2ChatCommands.SecondaryCommands.Insert(1, Mdl2FileLibraryCommand);
                Mdl2FileLibraryCommand.Visibility = Mdl2SettingsCommand.Visibility = Mdl2ScanLoginCommand.Visibility = Visibility.Visible;
                UserProfileButton.Padding = new Thickness(4, 0, 4, 0);
                MainContent.Children.Remove(Mdl2ChatCommands);
                Grid.SetRow(Mdl2ChatCommands, 0);
                Mdl2ChatCommands.VerticalAlignment = VerticalAlignment.Top;
                Mdl2ChatCommands.Content = null;
                TopBarMobileCommandsHost.Content = Mdl2ChatCommands;
                InitializeMobileCommandGeometry(Mdl2ChatCommands);
                UpdateMobileTopBarLayout(Window.Current.Bounds.Width);
                return;
            }

            MainContent.Children.Remove(Mdl2ChatCommands);
            Grid.SetRow(Mdl2ChatCommands, 0);
            Mdl2SidebarCommandsHost.Children.Add(Mdl2ChatCommands);
            Mdl2SidebarCommandsHost.Visibility = Visibility.Visible;
            SidebarFooter.Children.Remove(UserProfileButton);
            SidebarFooter.Visibility = Visibility.Collapsed;
            BottomSeparator.Visibility = Visibility.Collapsed;
            Mdl2ChatCommands.IsDynamicOverflowEnabled = false;
            _mdl2FooterActions = Mdl2ChatCommands.PrimaryCommands.OfType<AppBarButton>().ToArray();
            Mdl2FileLibraryCommand.Visibility = Visibility.Visible;
            Mdl2SettingsCommand.Visibility = Visibility.Visible;
            Mdl2ScanLoginCommand.Visibility = Visibility.Visible;
            Grid.SetColumn(UserProfileButton, 0);
            Grid.SetColumnSpan(UserProfileButton, 1);
            UserProfileButton.MinWidth = 0;
            UserProfileButton.Width = double.NaN;
            UserProfileButton.Height = double.NaN;
            var border = UserProfileButton.BorderThickness;
            UserProfileButton.Padding = new Thickness(Mdl2ProfileInset - border.Left, 0, Mdl2ProfileInset - border.Right, 0);
            UserProfileButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            UserProfileContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            UserProfileContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            UsernameTextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            UsernameTextBlock.MaxLines = 1;
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(UserProfileButton, UiText.T("账户设置"));
            Mdl2CompactProfileHost.Content = UserProfileButton;
            Mdl2CompactProfileHost.Visibility = Visibility.Visible;
            Mdl2NavigationView.RegisterPropertyChangedCallback(SplitView.OpenPaneLengthProperty, (sender, property) => UpdateMdl2ProfileWidth());
            Mdl2RefreshChatCommand.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (sender, property) => UpdateMdl2ProfileWidth());
            UsernameTextBlock.RegisterPropertyChangedCallback(TextBlock.TextProperty, (sender, property) => MeasureMdl2ProfileName());
            UsernameTextBlock.RegisterPropertyChangedCallback(TextBlock.FontSizeProperty, (sender, property) => MeasureMdl2ProfileName());
            Mdl2ChatCommands.RegisterPropertyChangedCallback(AppBar.IsOpenProperty, (sender, property) => AnimateSidebarFooterProfile());
            UpdateMdl2ProfilePresentation();
            MeasureMdl2ProfileName();
        }

        private void MeasureMdl2ProfileName()
        {
            var name = UsernameTextBlock;
            var measure = new TextBlock
            {
                Text = name.Text, FontFamily = name.FontFamily, FontSize = name.FontSize, FontWeight = name.FontWeight,
                FontStyle = name.FontStyle, FontStretch = name.FontStretch, CharacterSpacing = name.CharacterSpacing,
                Language = name.Language, FlowDirection = name.FlowDirection, IsTextScaleFactorEnabled = name.IsTextScaleFactorEnabled
            };
            measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _mdl2ProfileNameWidth = Math.Ceiling(measure.DesiredSize.Width);
            UpdateMdl2ProfileWidth();
        }

        private void UpdateMdl2ProfileWidth()
        {
            double avatarSlot = UserAvatarBorder.Width + 2 * Mdl2ProfileInset;
            double nameSpacing = Mdl2ProfileNameGap + Mdl2ProfileInset;
            double nameSlot = _mdl2ProfileNameWidth > 0 ? _mdl2ProfileNameWidth + nameSpacing : 0;
            double paneWidth = Math.Floor(Mdl2NavigationView.OpenPaneLength);
            double available = paneWidth - Mdl2MoreButtonWidth;
            double readableProfile = avatarSlot + Math.Min(nameSlot, nameSpacing + Mdl2FooterReadableNameWidth);
            int fittingCommands = Math.Max(0, (int)Math.Floor((available - readableProfile) / Mdl2PrimaryCommandWidth));
            int visibleCommands = _mdl2FooterActions.Count(command => command.Visibility == Visibility.Visible);
            int compactLimit = Math.Min(visibleCommands, Math.Min(fittingCommands, SidebarFooterShortcutLimit(paneWidth)));
            double profileBudget = Math.Max(avatarSlot, available - compactLimit * Mdl2PrimaryCommandWidth);
            Mdl2CompactProfileHost.Width = Math.Min(avatarSlot + nameSlot, profileBudget);
            int primaryLimit = Mdl2ChatCommands.IsOpen
                ? Math.Min(compactLimit, (int)Math.Floor((available - Mdl2CompactProfileHost.Width) / Mdl2ExpandedPrimaryCommandWidth))
                : compactLimit;
            UpdateMdl2FooterActions(primaryLimit);
        }

        private void UpdateMdl2FooterActions(int limit)
        {
            var primary = Mdl2ChatCommands.PrimaryCommands;
            var overflow = Mdl2ChatCommands.SecondaryCommands;
            bool compact = !Mdl2ChatCommands.IsOpen;
            double width = compact ? Mdl2PrimaryCommandWidth : Mdl2ExpandedPrimaryCommandWidth;
            int visibleCount = 0;
            int overflowIndex = 0;
            foreach (var command in _mdl2FooterActions)
            {
                if (command.Visibility == Visibility.Visible && visibleCount < limit)
                {
                    if (overflow.Remove(command)) primary.Insert(visibleCount, command);
                    command.IsCompact = compact;
                    if (command.Width != width)
                    {
                        command.Width = width;
                        if (compact)
                        {
                            command.Height = Mdl2PrimaryCommandWidth;
                            ToolTipService.SetToolTip(command, command.Label);
                        }
                        else
                        {
                            command.ClearValue(FrameworkElement.HeightProperty);
                            command.ClearValue(ToolTipService.ToolTipProperty);
                        }
                    }
                    visibleCount++;
                }
                else
                {
                    if (primary.Remove(command))
                    {
                        command.ClearValue(FrameworkElement.WidthProperty);
                        command.ClearValue(FrameworkElement.HeightProperty);
                        command.ClearValue(ToolTipService.ToolTipProperty);
                        overflow.Insert(overflowIndex, command);
                    }
                    overflowIndex++;
                }
            }
        }

        private void Mdl2ChatCommands_Opening(object sender, object args)
        {
            Mdl2ExportChatCommand.IsEnabled = SettingsFrameHost.Visibility != Visibility.Visible &&
                ContentFrame.Visibility == Visibility.Visible && ContentFrame.Content is ChatPage chat &&
                chat.GetExportSession(TopBarTitle.Text) != null;
        }

        private void Mdl2ChatCommands_Opened(object sender, object args)
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopups(Window.Current))
                PointerLightService.InitializePopup(popup.Child as FrameworkElement);
        }

        private async void Mdl2ShortcutCommand_Click(object sender, RoutedEventArgs args)
        {
            var command = sender as AppBarButton;
            if (command == null) return;
            Mdl2ChatCommands.IsOpen = false;
            switch (command.Tag as string)
            {
                case "memory": ShowSettingsPage(typeof(SettingsMemoryPage)); break;
                case "personalization": ShowSettingsPage(typeof(SettingsPersonalizationPage)); break;
                case "export":
                    var chat = SettingsFrameHost.Visibility != Visibility.Visible && ContentFrame.Visibility == Visibility.Visible
                        ? ContentFrame.Content as ChatPage : null;
                    var session = chat?.GetExportSession(TopBarTitle.Text);
                    if (session != null && command.IsEnabled) await ExportCrfSessionAsync(session, command);
                    break;
            }
        }

        private void UpdateMdl2ProfilePresentation()
        {
            if (!UiStyleService.IsMdl2 || !DeviceCompatibilityService.UseDesktopWinUi) return;
            bool expanded = Mdl2ChatCommands.IsOpen;
            UserProfileButton.MinHeight = expanded ? 56 : 40;
            Grid.SetColumnSpan(UserAvatarBorder, expanded ? 2 : 1);
            Grid.SetColumn(UsernameTextBlock, expanded ? 0 : 1);
            Grid.SetColumnSpan(UsernameTextBlock, expanded ? 2 : 1);
            Grid.SetRow(UsernameTextBlock, expanded ? 1 : 0);
            UsernameTextBlock.Margin = expanded ? new Thickness(0) : new Thickness(Mdl2ProfileNameGap, 0, Mdl2ProfileInset, 0);
            UsernameTextBlock.HorizontalAlignment = expanded ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            UsernameTextBlock.TextAlignment = expanded ? TextAlignment.Center : TextAlignment.Left;
            UpdateMdl2ProfileWidth();
        }

        private void UpdateMobileTopBarLayout(double width)
        {
            if (DeviceCompatibilityService.UseDesktopWinUi || width <= 0) return;
            // Compact native targets stay right aligned; overflow keeps the title usable on a phone.
            var bar = TopBarMobileCommandsHost.Content as CommandBar;
            double budget = Math.Max(48, Math.Min(160, width * .45));
            double buttonWidth = bar?.IsOpen == true ? 68 : 40;
            int count = bar?.PrimaryCommands.OfType<AppBarButton>().Count(command => command.Visibility == Visibility.Visible) ?? 0;
            int visible = Math.Min(count, Math.Max(0, (int)Math.Floor((budget - 48) / buttonWidth)));
            TopBarMobileCommandsHost.Width = 48 + visible * buttonWidth;
            UpdateMobileCommandGeometry(bar);
            // Bound the desired text width before XAML measures the command bar's Auto column.
            // CharacterEllipsis alone does not constrain a long unbroken title during measure.
            TopBarTitle.MaxWidth = Math.Max(0, width - 14 - 40 - TopBarMobileCommandsHost.Width);
        }

        private void InitializeMobileCommandGeometry(CommandBar bar)
        {
            if (bar == null || _mobileGeometryBars.TryGetValue(bar, out _)) return;
            _mobileGeometryBars.Add(bar, new object());
            // Keep one stable primary action on phones. Dynamic overflow measures menu
            // labels at their native 68px width and can leave an empty compact-button
            // slot in the Content column. All remaining actions use the stock menu.
            int overflowIndex = 0;
            foreach (var command in bar.PrimaryCommands.Skip(1).ToList())
            {
                bar.PrimaryCommands.Remove(command);
                bar.SecondaryCommands.Insert(overflowIndex++, command);
            }
            bar.IsDynamicOverflowEnabled = false;
            bar.RegisterPropertyChangedCallback(AppBar.IsOpenProperty, (sender, property) => UpdateMobileTopBarLayout(ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width));
            bar.Loaded += (sender, args) => UpdateMobileCommandGeometry(bar);
            UpdateMobileCommandGeometry(bar);
        }

        private void UpdateMobileCommandGeometry(CommandBar bar)
        {
            if (DeviceCompatibilityService.UseDesktopWinUi || bar == null) return;
            foreach (AppBarButton command in bar.PrimaryCommands.OfType<AppBarButton>())
            {
                if (command.IsInOverflow)
                {
                    // Overflow rows retain the system's full label width and menu height.
                    command.ClearValue(FrameworkElement.WidthProperty);
                    command.ClearValue(FrameworkElement.MinWidthProperty);
                    command.ClearValue(FrameworkElement.HeightProperty);
                    command.ClearValue(FrameworkElement.MinHeightProperty);
                    continue;
                }
                // Size the real native button, including its pressed background and hit
                // target. A short CommandBar viewport alone leaves expanded button chrome.
                command.IsCompact = !bar.IsOpen;
                command.Width = command.MinWidth = bar.IsOpen ? 68 : 40;
                command.Height = bar.IsOpen ? double.NaN : 40;
                command.MinHeight = bar.IsOpen ? 0 : 40;
            }
        }

        public bool SetMobilePageCommands(CommandBar commands)
        {
            if (!UiStyleService.IsMdl2 || DeviceCompatibilityService.UseDesktopWinUi || commands == null) return false;
            if (ReferenceEquals(_mobilePageCommands, commands)) return true;
            if (commands.Parent is Panel panel) panel.Children.Remove(commands);
            else if (commands.Parent is ContentControl owner && ReferenceEquals(owner.Content, commands)) owner.Content = null;
            else if (commands.Parent != null) return false;

            if (TopBarMobileCommandsHost.Content is CommandBar previous)
            {
                previous.IsOpen = false;
                previous.Visibility = Visibility.Collapsed;
            }
            TopBarMobileCommandsHost.Content = null;
            _mobilePageCommands = commands;
            TopBarMobileCommandsHost.Content = commands;
            InitializeMobileCommandGeometry(commands);
            UpdateMobileTopBarLayout(ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width);
            UpdateMdl2ChatCommands();
            return true;
        }

        public void ClearMobilePageCommands(CommandBar commands)
        {
            if (!ReferenceEquals(_mobilePageCommands, commands) || commands == null) return;
            commands.IsOpen = false;
            commands.Visibility = Visibility.Collapsed;
            TopBarMobileCommandsHost.Content = null;
            _mobilePageCommands = null;
            TopBarMobileCommandsHost.Content = Mdl2ChatCommands;
            UpdateMobileTopBarLayout(ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width);
            UpdateMdl2ChatCommands();
        }

        public bool TryNavigateMobilePageBack(CommandBar commands)
        {
            if (DeviceCompatibilityService.UseDesktopWinUi || !ReferenceEquals(_mobilePageCommands, commands) || commands == null) return false;
            return TryNavigateContentBack();
        }

        private void UpdateMdl2SidebarLayout(double width)
        {
            if (width <= 0) return;
            UpdateMobileTopBarLayout(width);
            if (UsesMdl2SwipePane)
            {
                CancelSidebarSwipe();
                StopSidebarAnimation();
                _activeSidebarWidth = Math.Min(SidebarWidth, Math.Max(1, width - 24));
                SidebarPanel.Width = _activeSidebarWidth;
                _isSidebarPinned = false;
                SidebarColumn.Width = new GridLength(0);
                SidebarTransform.TranslateX = _isSidebarOpen ? 0 : -_activeSidebarWidth;
                SidebarPanel.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
                SidebarOverlay.Visibility = _isSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
                SidebarOverlay.Opacity = _isSidebarOpen ? .35 : 0;
                SidebarOverlayBackdrop.Visibility = Visibility.Visible;
                return;
            }
            _activeSidebarWidth = UsesCompactSidebar
                ? Math.Min(_compactSidebarPreferredWidth, CompactSidebarMaxWidth(width))
                : Math.Min(SidebarWidth, Math.Max(240, width - 24));
            if (!UsesCompactSidebar) SidebarPanel.Width = _activeSidebarWidth;
            Mdl2NavigationView.OpenPaneLength = _activeSidebarWidth;
            bool inline = width >= 1008;
            if (inline != _isSidebarPinned)
                _isSidebarOpen = inline && (!UsesCompactSidebar || DesktopSidebarPreferredOpen);
            _isSidebarPinned = inline;
            Mdl2NavigationView.DisplayMode = UsesCompactSidebar
                ? (inline ? SplitViewDisplayMode.CompactInline : SplitViewDisplayMode.CompactOverlay)
                : (inline ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay);
            Mdl2NavigationView.IsPaneOpen = _isSidebarOpen;
            UpdateCompactSidebarResize();
            SidebarColumn.Width = new GridLength(0);
        }

        private void SetMdl2PaneOpen(bool open)
        {
            if (UsesMdl2SwipePane)
            {
                if (open) ShowSidebar(); else HideSidebar(true);
                return;
            }
            _isSidebarOpen = open;
            if (UsesCompactSidebar && _isSidebarPinned) SaveDesktopSidebarOpen(open);
            Mdl2NavigationView.IsPaneOpen = open;
        }

        private void SynchronizeMdl2PaneState()
        {
            bool open = UsesMdl2SwipePane ? _isSidebarOpen : Mdl2NavigationView.IsPaneOpen;
            _isSidebarOpen = open;
            if (_mdl2ObservedPaneOpen == open) return;
            _mdl2ObservedPaneOpen = open;
            int version = ++_mdl2PaneFocusVersion;
            _mdl2PaneFocusPending = false;
            _mdl2SearchFocusRequested = false;
            if (!open)
            {
                Mdl2ChatCommands.IsOpen = false;
                return;
            }
            if (DeviceCompatibilityService.UseDesktopWinUi) return;

            _mdl2PaneFocusPending = true;
            NewChatButton.Focus(FocusState.Programmatic);
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                if (version != _mdl2PaneFocusVersion || !_isSidebarOpen) return;
                var focused = FocusManager.GetFocusedElement() as Control;
                if (focused != null && ShouldRedirectMdl2SearchFocus(focused.FocusState) && IsMdl2SearchFocus(focused))
                    NewChatButton.Focus(FocusState.Programmatic);
                _mdl2PaneFocusPending = false;
            });
        }

        private static bool IsMdl2SearchFocus(DependencyObject element)
        {
            for (DependencyObject current = element; current != null; current = VisualTreeHelper.GetParent(current))
                if (current is AutoSuggestBox) return true;
            return false;
        }

        private bool ShouldRedirectMdl2SearchFocus(FocusState state)
        {
            return !DeviceCompatibilityService.UseDesktopWinUi && _isSidebarOpen && _mdl2PaneFocusPending &&
                !_mdl2SearchFocusRequested && state == FocusState.Programmatic;
        }

        private void Mdl2SearchBox_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _mdl2SearchFocusRequested = true;
        }

        private void Mdl2SearchBox_GotFocus(object sender, RoutedEventArgs e)
        {
            var focused = FocusManager.GetFocusedElement() as Control;
            if (focused != null && ShouldRedirectMdl2SearchFocus(focused.FocusState))
                NewChatButton.Focus(FocusState.Programmatic);
        }

        private void Mdl2NavigationView_PaneClosed(SplitView sender, object args)
        {
            if (sender.IsPaneOpen) return;
            _isSidebarOpen = false;
            if (DeviceCompatibilityService.UseDesktopWinUi) Mdl2ChatCommands.IsOpen = false;
        }

        private void RefreshMdl2Sidebar(string filter)
        {
            CancelMdl2GroupTransitions();
            bool searching = !string.IsNullOrWhiteSpace(filter);
            Func<SessionInfo, bool> matches = session => !searching ||
                (session.Title ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            var official = _sessions.Where(session => !CustomLocalChatService.IsLocalSession(session)).Where(matches).ToList();
            var groups = new ObservableCollection<Mdl2SidebarGroup>();
            var pinned = official.Where(session => session.IsPinned).ToList();
            if (pinned.Count > 0)
                groups.Add(CreateMdl2Group("pinned", UiText.T("置顶对话"), "\uE718", pinned, _arePinnedSessionsExpanded || searching));

            groups.Add(new Mdl2SidebarGroup
            {
                Key = "folders",
                Title = UiText.T("文件夹"),
                Glyph = "\uE8B7",
                Chevron = _areFoldersExpanded || searching ? "\uE70D" : "\uE76C",
                IsExpanded = _areFoldersExpanded || searching,
                Count = _folders.Count,
                TitleFontSize = 14 * GetSidebarMenuFontScale(),
                AddVisibility = Visibility.Visible
            });
            _mdl2FolderGroups = new List<Mdl2SidebarGroup>();
            foreach (var folder in _folders)
            {
                bool folderNameMatches = searching &&
                    (folder.Name ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
                var sessions = (folder.Sessions ?? new List<SessionInfo>())
                    .Where(session => folderNameMatches || matches(session)).ToList();
                if (searching && sessions.Count == 0 &&
                    (folder.Name ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var group = CreateMdl2Group("folder", folder.Name, "\uE8B7", sessions, folder.IsExpanded || searching);
                group.Folder = folder;
                _mdl2FolderGroups.Add(group);
                if (_areFoldersExpanded || searching) groups.Add(group);
            }

            var regular = official.Where(session => !session.IsPinned && !IsSessionInAnyFolder(session.Id)).ToList();
            groups.Add(CreateMdl2Group("regular", UiText.T("对话"), "\uE8C8", regular, _areUncategorizedSessionsExpanded || searching));
            if (ServerConfig.GetCustomApiLocalChatSavingEnabled())
            {
                var local = _customLocalSessions.Where(CustomLocalChatService.IsLocalSession).Where(matches).ToList();
                if (local.Count > 0)
                    groups.Add(CreateMdl2Group("local", UiText.T("第三方模型对话"), "\uE8F1", local, _areCustomLocalSessionsExpanded || searching));
            }
            _mdl2SidebarGroups = groups;
            _mdl2SidebarSource.Source = groups;
            Mdl2SessionList.ItemsSource = _mdl2SidebarSource.View;
            SelectMdl2Session();
        }

        private Mdl2SidebarGroup CreateMdl2Group(string key, string title, string glyph, IList<SessionInfo> sessions, bool expanded)
        {
            var group = new Mdl2SidebarGroup { Key = key, Title = title, Glyph = glyph, Count = sessions.Count, IsExpanded = expanded,
                TitleFontSize = 14 * GetSidebarMenuFontScale(), Chevron = expanded ? "\uE70D" : "\uE76C" };
            DateTime now = DateTime.Now;
            foreach (var session in sessions.OrderByDescending(item => SessionDateHelper.GetLocalDate(item.UpdatedAt, item.CreatedAt)))
            {
                var row = CreateMdl2SidebarSession(session, now);
                group.AllItems.Add(row);
                if (expanded) group.Items.Add(row);
            }
            return group;
        }

        private Mdl2SidebarSession CreateMdl2SidebarSession(SessionInfo session, DateTime now)
        {
            bool unread = ServerConfig.GetReplyUnreadBadgeEnabled() && ReplyNotificationService.IsReplyUnread(session.Id);
            bool localComputer = LocalComputerService.HasSessionUsedWorkingDirectory(session.Id) || session.LocalComputerUsed;
            DateTime date = SessionDateHelper.GetLocalDate(session.UpdatedAt, session.CreatedAt);
            string detail = SessionDateHelper.GetGroupLabel(date, now, UiText.IsEnglish) + " " + SessionDateHelper.GetTimeLabel(date, now);
            if (unread) detail = UiText.T("未读回复") + " · " + detail;
            if (string.Equals(session.SessionKind, "temporary_saved", StringComparison.OrdinalIgnoreCase))
                detail = UiText.T("保存型临时对话") + " · " + detail;
            if (localComputer) detail += " · " + UiText.T("此对话使用过本地电脑");
            return new Mdl2SidebarSession
            {
                Session = session,
                IsLocalConversation = CustomLocalChatService.IsLocalSession(session),
                Title = session.Title ?? UiText.T("新对话"),
                Detail = detail,
                Glyph = localComputer ? "\uE968" : null,
                TitleFontSize = 14 * GetSidebarMenuFontScale()
            };
        }

        private void RefreshMdl2UnreadSession(string sessionId)
        {
            foreach (var row in _mdl2SidebarGroups.Concat(_mdl2FolderGroups).Distinct().SelectMany(group => group.AllItems)
                .Where(item => item.Session.Id == sessionId))
            {
                var refreshed = CreateMdl2SidebarSession(row.Session, DateTime.Now);
                row.Detail = refreshed.Detail;
                row.Glyph = refreshed.Glyph;
            }
        }

        private void SelectMdl2Session()
        {
            Mdl2SessionList.SelectedItem = string.IsNullOrEmpty(_activeSessionId) ? null :
                _mdl2SidebarGroups.SelectMany(group => group.Items)
                    .FirstOrDefault(item => item.Session.Id == _activeSessionId);
        }

        private void Mdl2SessionList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Mdl2SidebarSession item) OpenSession(item.Session);
        }

        private void Mdl2SessionList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            CompleteMdl2GroupTransitionForContainer(args.ItemContainer);
            if (args.InRecycleQueue) return;
            args.ItemContainer.UseSystemFocusVisuals = true;
            // Keep the platform ListViewItem template, including pointer, selection and keyboard states.
            Mdl2ControlStyles.TryApplyReveal(args.ItemContainer, "ListViewItemRevealStyle");
            args.ItemContainer.Margin = new Thickness(0);
            args.ItemContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.MinHeight = 48;
            args.ItemContainer.Padding = new Thickness(12, 4, 12, 4);
        }

        private static void ApplyMdl2NavigationButton(Control button, bool transparentRestingBackground = true)
        {
            if (button == null) return;
            Mdl2ControlStyles.TryApplyReveal(button, "ButtonRevealStyle");
            if (transparentRestingBackground)
                button.Background = new SolidColorBrush(Windows.UI.Colors.Transparent);
            else
                button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.BorderThicknessProperty);
            button.ClearValue(Control.BorderBrushProperty);
            button.UseSystemFocusVisuals = true;
        }

        private void Mdl2NavigationButton_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyMdl2NavigationButton(sender as Control);
        }

        private void Mdl2SessionMore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is SessionInfo session)
                CreateSessionFlyout(session).ShowAt(button);
        }

        private void Mdl2Session_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (sender is FrameworkElement row && row.Tag is SessionInfo session)
            {
                CreateSessionFlyout(session).ShowAt(row, e.GetPosition(row));
                e.Handled = true;
            }
        }

        private void Mdl2FolderMore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is ChatFolder folder)
                CreateFolderFlyout(folder).ShowAt(button);
        }

        private void Mdl2NewFolder_Click(object sender, RoutedEventArgs e)
        {
            NewFolderButton_Click(sender, e);
        }

        private void ShowMdl2FolderEditor(ChatFolder folder)
        {
            if (_mdl2FolderSavePending) return;
            _isCreatingFolder = folder == null;
            _renamingFolderId = folder?.Id;
            Mdl2FolderNameBox.Text = folder?.Name ?? string.Empty;
            Mdl2FolderEditorStatus.Text = string.Empty;
            Mdl2FolderEditor.Visibility = Visibility.Visible;
            Mdl2FolderNameBox.Focus(FocusState.Programmatic);
            Mdl2FolderNameBox.SelectAll();
        }

        private async System.Threading.Tasks.Task SaveMdl2FolderEditorAsync()
        {
            if (_mdl2FolderSavePending || string.IsNullOrWhiteSpace(Mdl2FolderNameBox.Text)) return;
            _mdl2FolderSavePending = true;
            Mdl2FolderSaveButton.IsEnabled = false;
            try
            {
                if (_isCreatingFolder)
                    await CreateFolderAsync(Mdl2FolderNameBox.Text);
                else
                {
                    var folder = _folders.FirstOrDefault(item => item.Id == _renamingFolderId);
                    if (folder != null) await SaveFolderRenameAsync(folder, Mdl2FolderNameBox.Text);
                }
                if (!_isCreatingFolder && _renamingFolderId == null)
                    Mdl2FolderEditor.Visibility = Visibility.Collapsed;
                else
                    Mdl2FolderEditorStatus.Text = UiText.T("操作未完成，请重试。");
            }
            catch (Exception error)
            {
                DiagnosticLog.Write("sessions", "folder-inline-save-failed", 0, error.HResult);
                Mdl2FolderEditorStatus.Text = UiText.T("操作未完成，请重试。");
            }
            finally
            {
                _mdl2FolderSavePending = false;
                Mdl2FolderSaveButton.IsEnabled = true;
            }
        }

        private async void Mdl2FolderSave_Click(object sender, RoutedEventArgs e)
        {
            await SaveMdl2FolderEditorAsync();
        }

        private async void Mdl2FolderNameBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await SaveMdl2FolderEditorAsync();
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Mdl2FolderCancel_Click(sender, e);
            }
        }

        private void Mdl2FolderCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_mdl2FolderSavePending) return;
            _isCreatingFolder = false;
            _renamingFolderId = null;
            Mdl2FolderEditor.Visibility = Visibility.Collapsed;
        }

        private void Mdl2Group_Click(object sender, RoutedEventArgs e)
        {
            var group = (sender as Button)?.Tag as Mdl2SidebarGroup;
            if (group == null) return;
            CompleteMdl2GroupTransition(group);
            if (group.Key == "folder")
                foreach (var folderGroup in _mdl2FolderGroups) CompleteMdl2GroupTransition(folderGroup);
            bool expanding = !group.IsExpanded;
            RunMdl2GroupTransition(group, sender as FrameworkElement, expanding, () => ApplyMdl2GroupToggle(group, expanding));
        }

        private void ApplyMdl2GroupToggle(Mdl2SidebarGroup group, bool expanding)
        {
            switch (group.Key)
            {
                case "folders":
                    _areFoldersExpanded = expanding;
                    ServerConfig.SetFoldersExpanded(_areFoldersExpanded);
                    int index = _mdl2SidebarGroups.IndexOf(group) + 1;
                    foreach (var folderGroup in _mdl2FolderGroups)
                    {
                        if (expanding && !_mdl2SidebarGroups.Contains(folderGroup)) _mdl2SidebarGroups.Insert(index++, folderGroup);
                        else if (!expanding) _mdl2SidebarGroups.Remove(folderGroup);
                    }
                    break;
                case "folder":
                    foreach (var folderGroup in _mdl2FolderGroups)
                    {
                        bool expanded = ReferenceEquals(folderGroup, group) && expanding;
                        folderGroup.Folder.IsExpanded = expanded;
                        SetMdl2GroupItemsExpanded(folderGroup, expanded);
                    }
                    ScheduleFolderCacheSave();
                    break;
                case "pinned":
                    _arePinnedSessionsExpanded = expanding;
                    ServerConfig.SetPinnedConversationHeightMode(expanding ? ServerConfig.GetPinnedConversationHeightPreviousMode() : "collapsed");
                    break;
                case "regular":
                    _areUncategorizedSessionsExpanded = expanding;
                    ServerConfig.SetUncategorizedConversationHeightMode(expanding ? ServerConfig.GetUncategorizedConversationHeightPreviousMode() : "collapsed");
                    break;
                case "local":
                    _areCustomLocalSessionsExpanded = expanding;
                    break;
            }
            SetMdl2GroupItemsExpanded(group, expanding);
            if (expanding) SelectMdl2Session();
        }

        private static void SetMdl2GroupItemsExpanded(Mdl2SidebarGroup group, bool expanding)
        {
            group.IsExpanded = expanding;
            group.Chevron = expanding ? "\uE70D" : "\uE76C";
            if (expanding)
            {
                if (group.Items.Count == 0)
                    foreach (var row in group.AllItems) group.Items.Add(row);
            }
            else group.Items.Clear();
        }
    }
}
