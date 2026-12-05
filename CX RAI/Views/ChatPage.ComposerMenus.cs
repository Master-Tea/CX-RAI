using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using CX_RAI.Services;
using CX_RAI.Models;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private Flyout _composerAttachFlyout;
        private MenuFlyout _composerModelFlyout;
        private Border _composerAttachSurface;
        private Button _desktopSkillBackButton;
        private Button _composerAgentAction;
        private Button _composerOverviewAction;
        private readonly StackPanel _skillChatActions = new StackPanel();
        private Button _editSelectionAction;
        private MenuFlyout _composerApprovalFlyout;
        private DispatcherTimer _composerMenuHoverTimer;
        private Action _composerHoverAction;
        private bool _composerApprovalMenuOpen;

        private void ConfigureComposerMenus()
        {
            // Models use the system MenuFlyout so nested reasoning menus retain
            // native arrows, checks, focus and submenu animation on every OS.
            AttachButton.Flyout = null;
            var actions = new StackPanel();
            _editSelectionAction = CreateComposerAction("edit_selection", UiText.Get("整理并替换选区", "Edit selected text", "整理並取代選取範圍"), "\uE70F", EditComposerSelection);
            actions.Children.Add(_editSelectionAction);
            actions.Children.Add(CreateComposerAction("upload_file", UiText.T("上传文件"), "\uE8A5", () => AttachMenuItem_Click(new Button { Tag = "file" }, null)));
            actions.Children.Add(CreateComposerAction("upload_image", UiText.T("上传图片"), "\uEB9F", () => AttachMenuItem_Click(new Button { Tag = "image" }, null)));
            _composerAgentAction = CreateComposerAction("agent_mode", UiText.T("Agent 模式") + (CommandBridgeService.IsSupported ? "  \u203a" : string.Empty), "\uE7F8",
                CommandBridgeService.IsSupported ? (Action)null : ToggleAgentMode, true);
            actions.Children.Add(_composerAgentAction);
            if (CommandBridgeService.IsSupported)
            {
                _composerAgentAction.Click += (sender, args) => OpenCommandApprovalMenu();
                ConfigureComposerMenuHover(_composerAgentAction, OpenCommandApprovalMenu);
            }
            actions.Children.Add(CreateComposerAction("skills", UiText.T("技能") + "  \u203a", "\uEA86", () => SkillsMenuItem_Click(null, null), openOnHover: true));
            actions.Children.Add(CreateComposerAction("models", UiText.T("模型") + "  \u203a", "\uE8F2", OpenComposerModelMenu, openOnHover: true));
            _composerAttachFlyout = CreateComposerFlyout(actions, out _composerAttachSurface);
            _composerAttachFlyout.Closed += (sender, args) => StopComposerMenuHover();
            _composerModelFlyout = new MenuFlyout
            {
                Placement = ApiInformation.IsEnumNamedValuePresent("Windows.UI.Xaml.Controls.Primitives.FlyoutPlacementMode", "TopEdgeAlignedLeft")
                    ? FlyoutPlacementMode.TopEdgeAlignedLeft : FlyoutPlacementMode.Top
            };
            UserActivityUi.TrackMenu(_composerModelFlyout, this);
            Windows11VisualStyleService.StyleMenuFlyout(_composerModelFlyout);
            _composerModelFlyout.Opened += AttachFlyout_Opened;
        }

        private Button CreateComposerAction(string actionId, string text, string glyph, Action action, bool showCheck = false, bool openOnHover = false)
        {
            var button = CreateDesktopMenuButton(actionId, text, glyph, showCheck);
            button.Name = actionId;
            button.Click -= LegacyMenuButton_Click;
            if (action != null)
            {
                Action open = () => { CloseSkillSuggestions(); CloseAttachMenu(); action(); };
                button.Click += (sender, args) => open();
                if (openOnHover) ConfigureComposerMenuHover(button, open);
            }
            return button;
        }

        private void ConfigureSkillChatActions()
        {
            _skillChatActions.Children.Add(CreateComposerAction("quick_ask", UiText.Get("材料篮", "Quick ask", "材料籃"), "\uE8B7", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("cxrai://quick-ask"), new Windows.System.LauncherOptions { TargetApplicationPackageFamilyName = Windows.ApplicationModel.Package.Current.Id.FamilyName })));
            _skillChatActions.Children.Add(CreateComposerAction("chat_flow", "ChatFlow", "\uE81E", OpenWebChatFlow));
            _composerOverviewAction = CreateComposerAction("conversation_overview",
                UiText.Get("对话概览", "Conversation overview", "對話概覽"), "\uE8A9", ToggleChatFlow, showCheck: true);
            _skillChatActions.Children.Add(_composerOverviewAction);
        }

        private void UpdateSkillChatActions(bool fromMenu)
        {
            _skillChatActions.Visibility = fromMenu ? Visibility.Visible : Visibility.Collapsed;
            if (!fromMenu) return;
            _composerOverviewAction.IsEnabled = CanUseChatFlow || _chatFlowEnabled;
            SetDesktopMenuSelected(_composerOverviewAction, _chatFlowEnabled);
        }

        private void ConfigureComposerMenuHover(Button button, Action open)
        {
            if (_composerMenuHoverTimer == null)
            {
                _composerMenuHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _composerMenuHoverTimer.Tick += (sender, args) =>
                {
                    Action pending = _composerHoverAction;
                    StopComposerMenuHover();
                    if (!_isNavigatedAway) pending?.Invoke();
                };
            }
            button.PointerEntered += (sender, args) =>
            {
                if (args.Pointer.PointerDeviceType != Windows.Devices.Input.PointerDeviceType.Mouse) return;
                StopComposerMenuHover();
                _composerHoverAction = open;
                _composerMenuHoverTimer.Start();
            };
            button.PointerExited += (sender, args) => StopComposerMenuHover();
        }

        private void StopComposerMenuHover()
        {
            _composerMenuHoverTimer?.Stop();
            _composerHoverAction = null;
        }

        private Button CreateComposerBackAction() => CreateComposerAction("composer_back", UiText.T("更多功能"), "\uE72B", () =>
        {
            CloseSkillSuggestions();
            OpenComposerAttachMenu();
        });

        private void ToggleAgentMode()
        {
            SetLocalComputerToggle(!LocalComputerToggleSwitch.IsOn);
            _ = HandleLocalComputerToggleAsync();
        }

        private Flyout CreateComposerFlyout(StackPanel rows, out Border surface)
        {
            surface = new Border
            {
                Tag = UiStyleService.IsMdl2 ? "Mdl2ComposerMenuContent" : "CompactMenuSurface",
                Padding = new Thickness(UiStyleService.IsMdl2 ? 0 : 4),
                CornerRadius = MessageCorner(DeviceCompatibilityService.IsWindows11 ? 8 : 0),
                Child = new ScrollViewer
                {
                    Content = rows, HorizontalScrollMode = ScrollMode.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                }
            };
            var presenter = UiStyleService.IsMdl2
                ? Resources["Mdl2SkillSuggestionPresenterStyle"] as Style
                : new Style(typeof(FlyoutPresenter));
            if (UiStyleService.IsCurrent)
            {
                presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
                presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
                presenter.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Colors.Transparent)));
                presenter.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            }
            var flyout = new Flyout
            {
                Content = surface, FlyoutPresenterStyle = presenter,
                Placement = ApiInformation.IsEnumNamedValuePresent("Windows.UI.Xaml.Controls.Primitives.FlyoutPlacementMode", "TopEdgeAlignedLeft")
                    ? FlyoutPlacementMode.TopEdgeAlignedLeft : FlyoutPlacementMode.Top
            };
            UserActivityUi.TrackFlyout(flyout, this);
            flyout.Opened += AttachFlyout_Opened;
            return flyout;
        }

        private void UpdateComposerMenuBounds()
        {
            UpdateComposerMenuBounds(_composerAttachSurface);
        }

        private void UpdateComposerMenuBounds(Border surface)
        {
            if (surface == null) return;
            surface.Width = AttachMenuAnchor.Width;
            surface.MaxHeight = Math.Max(0, Math.Min(520, MessageArea.ActualHeight - 16));
            surface.Background = UiStyleService.IsMdl2
                ? new SolidColorBrush(Colors.Transparent)
                : MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(this));
            if (surface.Child is ScrollViewer scroll) scroll.MaxHeight = Math.Max(0, surface.MaxHeight - 8);
        }

        private void OpenComposerAttachMenu()
        {
            if (_isNavigatedAway || AttachMenuAnchor.Width <= 0) return;
            _editSelectionAction.Visibility = InputTextBox.SelectionLength > 0 && !_isSending && !_isStreaming ? Visibility.Visible : Visibility.Collapsed;
            SetDesktopMenuSelected(_composerAgentAction, _workingDirectoryEnabled);
            // Approval settings remain reachable while the Agent switch is busy.
            _composerAgentAction.IsEnabled = CommandBridgeService.IsSupported || (LocalComputerService.IsSupported && !_isSending && !_isStreaming);
            _composerAttachFlyout.ShowAt(AttachMenuAnchor);
        }

        private async void EditComposerSelection()
        {
            string original = InputTextBox.Text, session = _sessionId;
            int start = InputTextBox.SelectionStart, length = InputTextBox.SelectionLength;
            if (length == 0) return;
            var preview = new TextBox { Text = System.Text.RegularExpressions.Regex.Replace(InputTextBox.SelectedText, @"(?<=\S)\r?\n(?=\S)", " "), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            var dialog = new ContentDialog { Title = UiText.Get("编辑选中文字", "Edit selected text", "編輯選取文字"), Content = preview, PrimaryButtonText = UiText.Get("替换选区", "Replace selection", "取代選取範圍"), SecondaryButtonText = UiText.T("取消") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (_isNavigatedAway || session != _sessionId || _isSending || _isStreaming) return;
            if (!QuickAskDialog.ReplaceSelection(InputTextBox, original, start, length, preview.Text))
                await new Windows.UI.Popups.MessageDialog(UiText.Get("选区已经变化，请重新选择。", "The selection changed. Select it again.", "選取範圍已變更，請重新選取。")).ShowAsync();
        }

        private static string CommandApprovalLabel(string mode) => mode == "manual"
            ? UiText.Get("手动审批", "Manual approval", "手動審批") : mode == "full"
            ? UiText.Get("完全访问", "Full access", "完全存取")
            : UiText.Get("自动审批 · 1 点/次", "Automatic review · 1 point", "自動審批 · 1 點/次");

        private void OpenCommandApprovalMenu()
        {
            StopComposerMenuHover();
            if (_isNavigatedAway || _composerApprovalMenuOpen || !CommandBridgeService.IsSupported) return;
            if (_composerApprovalFlyout == null)
            {
                _composerApprovalFlyout = new MenuFlyout { Placement = FlyoutPlacementMode.Right };
                _composerApprovalFlyout.Opened += (sender, args) => { _composerApprovalMenuOpen = true; AttachFlyout_Opened(sender, args); };
                _composerApprovalFlyout.Closed += (sender, args) => _composerApprovalMenuOpen = false;
                UserActivityUi.TrackMenu(_composerApprovalFlyout, this);
                Windows11VisualStyleService.StyleMenuFlyout(_composerApprovalFlyout);
            }
            _composerApprovalFlyout.Items.Clear();
            var agent = new MenuFlyoutItem
            {
                Text = UiText.T("Agent 模式") + (_workingDirectoryEnabled ? " ✓" : string.Empty),
                IsEnabled = LocalComputerService.IsSupported && !_isSending && !_isStreaming
            };
            agent.Click += (sender, args) => { CloseAttachMenu(); ToggleAgentMode(); };
            _composerApprovalFlyout.Items.Add(agent);
            _composerApprovalFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (string mode in new[] { "manual", "auto", "full" })
            {
                var item = new MenuFlyoutItem { Text = CommandApprovalLabel(mode) + (mode == ServerConfig.GetCommandApprovalMode() ? " ✓" : string.Empty), Tag = mode };
                item.Click += CommandApprovalMode_Click;
                _composerApprovalFlyout.Items.Add(item);
            }
            _composerApprovalFlyout.ShowAt(_composerAgentAction);
        }

        private void OpenComposerModelMenu()
        {
            _composerModelFlyout.Items.Clear();
            var back = new MenuFlyoutItem { Text = UiText.T("更多功能") };
            if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.MenuFlyoutItem", "Icon"))
                back.Icon = new SymbolIcon(Symbol.Back);
            back.Click += (sender, args) => { CloseAttachMenu(); OpenComposerAttachMenu(); };
            _composerModelFlyout.Items.Add(back);
            _composerModelFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var item in ModelSelectorFlyout.Items.OfType<MenuFlyoutItemBase>())
            {
                string model = item.Tag?.ToString();
                if (string.IsNullOrWhiteSpace(model)) continue;
                if (item is MenuFlyoutSubItem)
                {
                    var menu = CreateModelReasoningMenu(model, GetModelDisplayName(model));
                    menu.IsEnabled = item.IsEnabled;
                    _composerModelFlyout.Items.Add(menu);
                }
                else
                {
                    var command = new MenuFlyoutItem { Text = GetModelDisplayName(model), Tag = model, IsEnabled = item.IsEnabled };
                    command.Click += ModelItem_Click;
                    _composerModelFlyout.Items.Add(command);
                }
            }
            UpdateComposerModelSelection();
            UpdateDesktopMenuBounds();
            _composerModelFlyout.ShowAt(AttachMenuAnchor);
        }

        private void UpdateComposerModelSelection()
        {
            if (_composerModelFlyout == null) return;
            foreach (var menu in _composerModelFlyout.Items.OfType<MenuFlyoutSubItem>()) UpdateModelReasoningChecks(menu);
        }
    }
}
