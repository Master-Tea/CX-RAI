using System.Collections.Generic;
using System;
using CX_RAI.Helpers;
using CX_RAI.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Input;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private ListView _mdl2SkillList;
        private readonly Dictionary<Button, ListViewItem> _mdl2SkillRows = new Dictionary<Button, ListViewItem>();

        private void ConfigureMdl2Presentation()
        {
            if (!UiStyleService.IsMdl2) return;

            ComposerInputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(ComposerActions, 2);
            ComposerActions.Margin = new Thickness(0);
            VoiceInputButton.Margin = SendButton.Margin = new Thickness(8, 0, 0, 0);
            ComposerInputSurface.Visibility = Visibility.Collapsed;
            ComposerSurface.Tag = "Mdl2ComposerSurface";

            foreach (Control control in new Control[] { InputTextBox, AttachButton, VoiceInputButton, SendButton,
                PreviousChatTurnButton, NextChatTurnButton, CloseConversationOverviewButton })
            {
                RestoreMdl2Control(control);
                control.Background = new SolidColorBrush(Windows.UI.Colors.Transparent);
            }
            // Keep native hover/focus borders, with no outline around an idle editor.
            InputTextBox.BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent);
            AttachButton.MinWidth = VoiceInputButton.MinWidth = SendButton.MinWidth = 44;
            AttachButton.MinHeight = VoiceInputButton.MinHeight = SendButton.MinHeight = 44;
            AttachButton.FontFamily = VoiceInputButton.FontFamily = SendButton.FontFamily = new FontFamily("Segoe MDL2 Assets");
            AttachButton.Padding = VoiceInputButton.Padding = SendButton.Padding = new Thickness(0);
            foreach (var button in new[] { PreviousChatTurnButton, NextChatTurnButton, CloseConversationOverviewButton })
            {
                button.FontFamily = AttachButton.FontFamily;
                button.Padding = new Thickness(0);
                button.MinWidth = 0;
            }
            ModeSwitchHint.CornerRadius = new CornerRadius(0);
            ClipboardImageSuggestionSurface.CornerRadius = new CornerRadius(0);
            SkillSuggestionSurface.CornerRadius = new CornerRadius(0);
            SkillSuggestionSurface.Tag = "Mdl2MenuSurface";
        }

        private static void RestoreMdl2Control(Control control)
        {
            control.ClearValue(FrameworkElement.StyleProperty);
            control.ClearValue(Control.BackgroundProperty);
            control.ClearValue(Control.BorderBrushProperty);
            control.ClearValue(Control.BorderThicknessProperty);
            control.UseSystemFocusVisuals = true;
            if (control is Button) Mdl2ControlStyles.TryApplyReveal(control, "ButtonRevealStyle");
        }

        private static void RestoreMdl2Command(Button command)
        {
            if (!UiStyleService.IsMdl2) return;
            RestoreMdl2Control(command);
            command.ClearValue(Control.PaddingProperty);
            command.ClearValue(FrameworkElement.HeightProperty);
            command.MinHeight = 32;
        }

        private void AddSkillMenuRow(Button command)
        {
            if (!UiStyleService.IsMdl2)
            {
                _desktopSkillListPanel.Children.Add(command);
                return;
            }

            var content = command.Content;
            command.Content = null;
            var item = new ListViewItem
            {
                Content = content,
                Tag = command,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = command.Padding,
                MinHeight = command.MinHeight
            };
            item.ClearValue(Control.BackgroundProperty);
            item.ClearValue(Control.BorderBrushProperty);
            item.ClearValue(Control.BorderThicknessProperty);
            item.UseSystemFocusVisuals = true;
            Mdl2ControlStyles.TryApplyReveal(item, "ListViewItemRevealStyle");
            _mdl2SkillRows[command] = item;
            _mdl2SkillList.Items.Add(item);
        }

        private void ClearSkillMenuRows()
        {
            if (UiStyleService.IsMdl2)
            {
                _mdl2SkillList.Items.Clear();
                _mdl2SkillRows.Clear();
            }
            else _desktopSkillListPanel.Children.Clear();
        }

        private void ConfigureMdl2SkillList()
        {
            if (!UiStyleService.IsMdl2) return;
            _mdl2SkillList = new ListView
            {
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = true,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0)
            };
            _mdl2SkillList.ItemClick += (sender, args) =>
            {
                Button command = ResolveMdl2SkillCommand(args.ClickedItem);
                if (command != null && command.IsEnabled) LegacyMenuButton_Click(command, new RoutedEventArgs());
            };
            _desktopSkillListPanel.Children.Add(_mdl2SkillList);
        }

        private Button ResolveMdl2SkillCommand(object clickedItem)
        {
            // UWP may report the item's Content rather than the explicit ListViewItem.
            // Both forms must dispatch the same registered skill command.
            if (clickedItem is ListViewItem item) return item.Tag as Button;
            foreach (var pair in _mdl2SkillRows)
                if (ReferenceEquals(pair.Value.Content, clickedItem)) return pair.Key;
            return null;
        }

        private void UpdateComposerContextVisibility()
        {
            if (ComposerContextBar == null) return;
            bool hasSkills = _selectedSkills.Count > 0;
            ClearSelectedSkillButton.Visibility = hasSkills ? Visibility.Visible : Visibility.Collapsed;
            ComposerContextBar.Visibility = hasSkills || WorkingDirectoryPreview.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateWorkingDirectoryPreview(Windows.Storage.StorageFolder folder)
        {
            WorkingDirectoryPathText.Text = folder.Name;
            string path = string.IsNullOrEmpty(folder.Path) ? folder.Name : folder.Path;
            ToolTipService.SetToolTip(WorkingDirectoryButton, path);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(WorkingDirectoryButton, UiText.T("Agent 工作目录") + " " + path);
            WorkingDirectoryFullPathItem.Text = path;
            WorkingDirectoryPreview.Visibility = Visibility.Visible;
            UpdateComposerContextVisibility();
        }

        private void SetSkillMenuRowVisible(Button command, bool visible)
        {
            command.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (_mdl2SkillRows.TryGetValue(command, out ListViewItem row)) row.Visibility = command.Visibility;
        }

        private bool FocusMdl2SkillRow(Button command)
        {
            if (!UiStyleService.IsMdl2 || command == null) return false;
            if (!_mdl2SkillRows.TryGetValue(command, out ListViewItem row)) return false;
            return row.Focus(FocusState.Keyboard);
        }

        private static CornerRadius MessageCorner(double current)
        {
            return new CornerRadius(UiStyleService.IsMdl2 ? 0 : current);
        }

        private void StyleMdl2UserMessage(Border bubble)
        {
            if (!UiStyleService.IsMdl2) return;
            // Keep the resource expressions alive when the window theme changes.
            bubble.Style = Resources["Mdl2UserMessageSurfaceStyle"] as Style;
            bubble.ClearValue(Border.BackgroundProperty);
            bubble.ClearValue(Border.BorderBrushProperty);
            bubble.ClearValue(Border.BorderThicknessProperty);
            bubble.ClearValue(Border.CornerRadiusProperty);
        }

        private void StyleMdl2MessageText(FrameworkElement text)
        {
            if (!UiStyleService.IsMdl2) return;
            if (text is TextBlock plain)
            {
                plain.Style = Resources["Mdl2MessageTextStyle"] as Style;
                plain.ClearValue(TextBlock.ForegroundProperty);
            }
            else if (text is RichTextBlock rich)
            {
                rich.Style = Resources["Mdl2MessageRichTextStyle"] as Style;
                rich.ClearValue(RichTextBlock.ForegroundProperty);
            }
        }

        private void UpdateSkillSuggestionFrame(bool inFlyout)
        {
            // A popup gets its one surface from the same native presenter as the model menu.
            SkillSuggestionSurface.Tag = inFlyout ? "SkillSuggestionContent" : "InlineSkillSuggestionSurface";
            SkillSuggestionSurface.Padding = new Thickness(inFlyout ? 0 : 4);
            SkillSuggestionSurface.CornerRadius = MessageCorner(inFlyout ? 0 : 8);
            SkillSuggestionSurface.Background = inFlyout
                ? new SolidColorBrush(Windows.UI.Colors.Transparent)
                : MaterialEffectService.CreateMenuBrush(ThemeCompatibilityService.GetElementTheme(this));
            SkillSuggestionSurface.BorderThickness = new Thickness(!inFlyout && UiStyleService.IsMdl2 ? 1 : 0);
            if (!inFlyout && UiStyleService.IsMdl2)
                Mdl2ThemeResources.Apply(SkillSuggestionSurface, "BorderBrush", "SystemControlForegroundBaseLowBrush");
            else
                SkillSuggestionSurface.BorderBrush = new SolidColorBrush(Windows.UI.Colors.Transparent);
        }

        private Control FindSkillSuggestionPresenter()
        {
            for (DependencyObject node = SkillSuggestionSurface; node != null; node = VisualTreeHelper.GetParent(node))
                if (node is FlyoutPresenter presenter) return presenter;
            return null;
        }
    }
}
