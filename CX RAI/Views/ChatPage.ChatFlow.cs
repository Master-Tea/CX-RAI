using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CX_RAI.Helpers;
using CX_RAI.Services;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private readonly HashSet<UIElement> _chatFlowQuestions = new HashSet<UIElement>();
        private readonly List<KeyValuePair<FrameworkElement, string>> _chatIndexContents = new List<KeyValuePair<FrameworkElement, string>>();
        private int _activeChatIndex = -1;
        private StackPanel _chatFlowTurn;
        private bool _chatFlowEnabled;
        private bool _changingChatView;
        private bool _revealChatFlowTurn;
        private Storyboard _chatFlowTransition;
        private FrameworkElement _chatNavigationTarget;
        private int _chatNavigationClicks;
        private long _lastChatNavigationClick;

        private double OverviewWidth => Math.Max(1, MessageScrollViewer.ActualWidth - 20);
        private int OverviewColumnCount => Math.Max(1, Math.Min(4, (int)(OverviewWidth / 280)));
        private double ConversationOverviewCardWidth => OverviewWidth / OverviewColumnCount;
        private bool CanUseChatFlow => !_conversationRenderPending && _chatFlowQuestions.Count > 0;
        private StackPanel ConversationRowsHost => _chatFlowEnabled ? EnsureChatFlowTurn() : MessagePanel;

        private UIElement[] ConversationRows() => _chatFlowEnabled
            ? ConversationOverviewTurns.Children.OfType<Border>().SelectMany(turn => ((StackPanel)turn.Child).Children).ToArray()
            : MessagePanel.Children.ToArray();

        private void AddConversationRow(UIElement row, bool question = false, string indexContent = null)
        {
            if (question) _chatFlowQuestions.Add(row);
            PlaceConversationRow(row);
            if (row is FrameworkElement element && indexContent != null)
            {
                _chatIndexContents.Add(new KeyValuePair<FrameworkElement, string>(element, indexContent));
                if (!_conversationRenderPending) UpdateChatTurnNavigation();
            }
        }

        private void PlaceConversationRow(UIElement row)
        {
            if (_chatFlowQuestions.Contains(row)) _chatFlowTurn = null;
            ConversationRowsHost.Children.Add(row);
        }

        private static void RemoveConversationRow(FrameworkElement row)
        {
            if (row?.Parent is Panel parent) parent.Children.Remove(row);
        }

        private void ClearConversationRows()
        {
            MessagePanel.Children.Clear();
            ConversationOverviewTurns.Children.Clear();
            ConversationOverviewTurns.RowDefinitions.Clear();
            _chatFlowQuestions.Clear();
            _chatIndexContents.Clear();
            ChatIndexMarkers.Children.Clear();
            _activeChatIndex = -1;
            _chatFlowTurn = null;
            _revealChatFlowTurn = false;
            _chatNavigationTarget = null;
            _chatNavigationClicks = 0;
            UpdateChatTurnNavigation();
        }

        private StackPanel EnsureChatFlowTurn()
        {
            if (_chatFlowTurn != null) return _chatFlowTurn;
            _chatFlowTurn = new StackPanel();
            var card = Mdl2ThemeResources.Apply(new Border
            {
                Margin = new Thickness(4), Padding = new Thickness(8, 6, 8, 6),
                BorderThickness = new Thickness(1), CornerRadius = MessageCorner(8),
                BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Colors.Gray), Child = _chatFlowTurn
            }, "BorderBrush", "SystemControlForegroundBaseLowBrush");
            int index = ConversationOverviewTurns.Children.Count;
            if (ConversationOverviewTurns.ColumnDefinitions.Count != OverviewColumnCount) UpdateChatFlowLayout();
            PlaceOverviewCard(card, index, OverviewColumnCount);
            ConversationOverviewTurns.Children.Add(card);
            return _chatFlowTurn;
        }

        private void InitializeChatTurnNavigation()
        {
            SetChatNavigationLabel(PreviousChatTurnButton, UiText.Get("上一条消息", "Previous message", "上一則訊息"));
            SetChatNavigationLabel(NextChatTurnButton, UiText.Get("下一条消息", "Next message", "下一則訊息"));
            SetChatNavigationLabel(CloseConversationOverviewButton, UiText.Get("返回聊天", "Return to chat", "返回聊天"));
            AutomationProperties.SetName(ChatIndexNavigator, UiText.Get("对话索引", "Conversation index", "對話索引"));
            MessageArea.SizeChanged += (sender, args) => ChatIndexScroll.MaxHeight = args.NewSize.Height * .60;
        }

        private static void SetChatNavigationLabel(Button button, string label)
        {
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }

        private void UpdateChatIndexMarkers()
        {
            for (int index = ChatIndexMarkers.Children.Count; index < _chatIndexContents.Count; index++)
            {
                var message = _chatIndexContents[index];
                bool question = _chatFlowQuestions.Contains(message.Key);
                string preview = message.Value.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (preview.Length > 50) preview = preview.Substring(0, 50) + "…";
                string role = question ? UiText.Get("提问", "Question", "提問") : UiText.Get("RAI 回复", "RAI response", "RAI 回覆");
                var line = new Border
                {
                    Width = question ? 8 : 16, Height = 2, CornerRadius = new CornerRadius(1),
                    Background = (Brush)Application.Current.Resources["SystemControlForegroundBaseHighBrush"],
                    Opacity = .40
                };
                var marker = new Button
                {
                    Width = 40, Height = 14, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0, 0, 6, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                    Content = line, UseSystemFocusVisuals = true
                };
                int markerIndex = index;
                SetChatNavigationLabel(marker, role + " " + (index + 1) + (preview.Length == 0 ? "" : "\n" + preview));
                marker.PointerEntered += (sender, args) => StyleChatIndexMarker(markerIndex, true);
                marker.PointerExited += (sender, args) => StyleChatIndexMarker(markerIndex, markerIndex == _activeChatIndex);
                marker.Click += (sender, args) =>
                {
                    _chatNavigationClicks = 0;
                    ScrollToChatTurn(message.Key);
                };
                ChatIndexMarkers.Children.Add(marker);
            }
        }

        private void StyleChatIndexMarker(int index, bool emphasized)
        {
            if (index < 0 || index >= ChatIndexMarkers.Children.Count) return;
            var line = (Border)((Button)ChatIndexMarkers.Children[index]).Content;
            line.Width = emphasized ? 28 : _chatFlowQuestions.Contains(_chatIndexContents[index].Key) ? 8 : 16;
            line.Opacity = emphasized ? 1 : .40;
        }

        private double ChatViewportAnchor => Math.Min(Math.Max(120, MessageScrollViewer.ViewportHeight * .36),
            Math.Max(120, MessageScrollViewer.ViewportHeight - 120));

        private double ChatNavigationOffset(FrameworkElement message) => message == null ? 0 :
            Math.Max(0, ChatTurnOffset(message) - (_chatFlowEnabled ? 0 : ChatViewportAnchor));

        private void UpdateChatIndexHighlight()
        {
            if (ChatIndexNavigator.Visibility != Visibility.Visible) return;
            double offset = MessageScrollViewer.VerticalOffset;
            int target = _chatIndexContents.FindIndex(item => item.Key == _chatNavigationTarget);
            if (target >= 0 && Math.Abs(offset - Math.Min(ChatNavigationOffset(_chatNavigationTarget), MessageScrollViewer.ScrollableHeight)) <= 1)
            {
                SetChatIndexActive(target);
                return;
            }
            double bottom = offset + MessageScrollViewer.ViewportHeight;
            double anchor = offset + ChatViewportAnchor;
            int first = 0, last = _chatIndexContents.Count - 1;
            while (first < last)
            {
                int middle = (first + last) / 2;
                FrameworkElement row = _chatIndexContents[middle].Key;
                if (ChatTurnOffset(row) + row.ActualHeight < offset) first = middle + 1;
                else last = middle;
            }
            int closest = first;
            double best = double.NegativeInfinity;
            for (int index = first; index < _chatIndexContents.Count; index++)
            {
                FrameworkElement row = _chatIndexContents[index].Key;
                double start = ChatTurnOffset(row);
                double end = start + row.ActualHeight;
                double visible = Math.Max(0, Math.Min(end, bottom) - Math.Max(start, offset));
                double distance = Math.Max(0, Math.Max(start - anchor, anchor - end));
                double score = (distance == 0 ? 100000 : 0) + visible * 10 - distance;
                if (score > best) { best = score; closest = index; }
                if (start > bottom) break;
            }
            SetChatIndexActive(closest);
        }

        private void SetChatIndexActive(int index)
        {
            if (index < 0 || index == _activeChatIndex) return;
            StyleChatIndexMarker(_activeChatIndex, false);
            _activeChatIndex = index;
            StyleChatIndexMarker(index, true);
            PreviousChatTurnButton.IsEnabled = index > 0;
            NextChatTurnButton.IsEnabled = index < _chatIndexContents.Count - 1;
            if (ChatIndexMarkers.Children[index] is FrameworkElement marker)
            {
                double top = marker.TransformToVisual(ChatIndexMarkers).TransformPoint(new Point()).Y;
                double offset = ChatIndexScroll.VerticalOffset;
                if (top < offset || top + marker.ActualHeight > offset + ChatIndexScroll.ViewportHeight)
                    ChatIndexScroll.ChangeView(null, Math.Max(0, top - (ChatIndexScroll.ViewportHeight - marker.ActualHeight) / 2), null, true);
            }
        }

        private void UpdateChatTurnNavigation()
        {
            bool showIndex = !_isNavigatedAway && !_chatFlowEnabled && _chatIndexContents.Count > 0;
            ChatIndexNavigator.Visibility = showIndex ? Visibility.Visible : Visibility.Collapsed;
            CloseConversationOverviewButton.Visibility = _chatFlowEnabled ? Visibility.Visible : Visibility.Collapsed;
            MessageScrollViewer.ZoomMode = CanUseChatFlow || _chatFlowEnabled ? ZoomMode.Enabled : ZoomMode.Disabled;
            if (showIndex)
            {
                UpdateChatIndexMarkers();
                UpdateChatIndexHighlight();
                NextChatTurnButton.IsEnabled = _activeChatIndex < _chatIndexContents.Count - 1;
            }
        }

        private void PreviousChatTurnButton_Click(object sender, RoutedEventArgs args) => NavigateChatTurn(-1);

        private void NextChatTurnButton_Click(object sender, RoutedEventArgs args) => NavigateChatTurn(1);

        private void NavigateChatTurn(int direction)
        {
            if (_isNavigatedAway || ChatIndexNavigator.Visibility != Visibility.Visible) return;
            _chatFlowTransition?.Stop();
            int next = _activeChatIndex + direction;
            if (next < 0 || next >= _chatIndexContents.Count) return;
            var target = _chatIndexContents[next].Key;
            bool openOverview = RegisterChatNavigationClick(Stopwatch.GetTimestamp());
            if (openOverview && CanUseChatFlow) SetChatFlowMode(true, target);
            else ScrollToChatTurn(target);
        }

        private bool RegisterChatNavigationClick(long timestamp)
        {
            if (timestamp - _lastChatNavigationClick > Stopwatch.Frequency * 3 / 4)
                _chatNavigationClicks = 0;
            _lastChatNavigationClick = timestamp;
            return ++_chatNavigationClicks >= 3;
        }

        private void MessageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs args)
        {
            var viewer = (ScrollViewer)sender;
            double previous = _lastConversationOffset;
            _lastConversationOffset = viewer.VerticalOffset;
            if (_changingChatView || _isNavigatedAway) return;
            if (!_chatFlowEnabled && viewer.ZoomFactor == 1) UpdateConversationFollow(previous, viewer.VerticalOffset);
            if (args.IsIntermediate)
            {
                if (viewer.ZoomFactor == 1) UpdateChatIndexHighlight();
                return;
            }
            if (viewer.ZoomMode == ZoomMode.Enabled)
            {
                float zoom = viewer.ZoomFactor;
                if (_chatFlowEnabled ? zoom >= 1.08f : zoom <= 0.92f)
                {
                    ToggleChatFlow();
                    return;
                }
                if (zoom != 1) viewer.ChangeView(null, null, 1, true);
            }
            UpdateChatIndexHighlight();
        }

        private void CloseConversationOverviewButton_Click(object sender, RoutedEventArgs args) => ToggleChatFlow();

        private void ToggleChatFlow()
        {
            if (_isNavigatedAway || (!CanUseChatFlow && !_chatFlowEnabled)) return;
            _chatFlowTransition?.Stop();
            SetChatFlowMode(!_chatFlowEnabled, CurrentChatTurn());
        }

        private FrameworkElement CurrentChatTurn()
        {
            if (!_chatFlowEnabled && _activeChatIndex >= 0) return _chatIndexContents[_activeChatIndex].Key;
            double y = MessageScrollViewer.VerticalOffset / MessageScrollViewer.ZoomFactor;
            if (_chatNavigationTarget != null &&
                Math.Abs(Math.Min(ChatTurnOffset(_chatNavigationTarget), MessageScrollViewer.ScrollableHeight) - y) < 2)
                return _chatNavigationTarget;
            return _chatIndexContents.LastOrDefault(item => _chatFlowQuestions.Contains(item.Key) && ChatTurnOffset(item.Key) <= y + 1).Key
                ?? _chatIndexContents.FirstOrDefault().Key;
        }

        private double ChatTurnOffset(FrameworkElement question)
        {
            var anchor = _chatFlowEnabled && question.Parent is StackPanel turn && turn.Parent is Border card ? card : question;
            return Math.Max(0, anchor.TransformToVisual(ConversationSelection).TransformPoint(new Point()).Y);
        }

        private void ScrollToChatTurn(FrameworkElement question)
        {
            _chatNavigationTarget = question;
            if (!_chatFlowEnabled) SetChatIndexActive(_chatIndexContents.FindIndex(item => item.Key == question));
            MessageScrollViewer.ChangeView(0, ChatNavigationOffset(question), 1, true);
        }

        private void SetChatFlowMode(bool enabled, FrameworkElement question = null)
        {
            if (_chatFlowEnabled == enabled)
            {
                if (MessageScrollViewer.ZoomFactor != 1) ScrollToChatTurn(question);
                return;
            }

            _changingChatView = true;
            try
            {
                _chatFlowTransition?.Stop();
                ConversationSelection.ResetSelection(retainCopyRange: true);
                var rows = ConversationRows();
                foreach (FrameworkElement row in rows.OfType<FrameworkElement>()) RemoveConversationRow(row);
                ConversationOverviewTurns.Children.Clear();
                ConversationOverviewTurns.RowDefinitions.Clear();
                _chatFlowTurn = null;
                _chatFlowEnabled = enabled;
                foreach (var row in rows) PlaceConversationRow(row);

                MessagePanel.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
                ConversationOverviewTurns.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                // The new view only accepts the gesture that takes it back, even during the same pinch.
                if (enabled)
                {
                    MessageScrollViewer.MaxZoomFactor = 1.2f;
                    MessageScrollViewer.MinZoomFactor = 1;
                }
                else
                {
                    MessageScrollViewer.MinZoomFactor = 0.8f;
                    MessageScrollViewer.MaxZoomFactor = 1;
                }
                _chatNavigationClicks = 0;
                UpdateChatTurnNavigation();
                LayoutDecisionWorkspace();
                MessageScrollViewer.UpdateLayout();
                UpdateAssistantColumnWidths(this, null);
                MessageScrollViewer.UpdateLayout();
                ScrollToChatTurn(question);
                if (question != null) AnimateChatFlowTransition();
            }
            finally { _changingChatView = false; }
        }

        private void AnimateChatFlowTransition()
        {
            _chatFlowTransition?.Stop();
            if (!ToolActivityAnimationsEnabled()) return;
            FrameworkElement target = _chatFlowEnabled ? (FrameworkElement)ConversationOverviewTurns : MessagePanel;
            var offset = new TranslateTransform();
            target.RenderTransform = offset;
            var animation = new Storyboard { FillBehavior = FillBehavior.Stop };
            var move = new DoubleAnimation
            {
                From = 24, To = 0, Duration = TimeSpan.FromMilliseconds(190),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(move, offset);
            Storyboard.SetTargetProperty(move, "Y");
            animation.Children.Add(move);
            _chatFlowTransition = animation;
            animation.Completed += (sender, args) =>
            {
                if (ReferenceEquals(_chatFlowTransition, animation)) _chatFlowTransition = null;
            };
            animation.Begin();
        }

        private void UpdateChatFlowLayout()
        {
            if (!_chatFlowEnabled) return;
            int columns = OverviewColumnCount;
            if (ConversationOverviewTurns.ColumnDefinitions.Count == columns) return;
            ConversationOverviewTurns.ColumnDefinitions.Clear();
            ConversationOverviewTurns.RowDefinitions.Clear();
            for (int column = 0; column < columns; column++)
                ConversationOverviewTurns.ColumnDefinitions.Add(new ColumnDefinition());
            for (int index = 0; index < ConversationOverviewTurns.Children.Count; index++)
                PlaceOverviewCard((FrameworkElement)ConversationOverviewTurns.Children[index], index, columns);
        }

        private void PlaceOverviewCard(FrameworkElement card, int index, int columns)
        {
            int row = index / columns;
            if (row >= ConversationOverviewTurns.RowDefinitions.Count)
                ConversationOverviewTurns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(card, row);
            Grid.SetColumn(card, index % columns);
        }
    }
}
