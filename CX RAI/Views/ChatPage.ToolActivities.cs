using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Automation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CX_RAI.Helpers;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private sealed class ToolActivityGroup
        {
            internal Border Root;
            internal StackPanel Rows;
            internal TextBlock Title;
            internal FontIcon Chevron;
            internal Button Toggle;
            internal bool Expanded;
            internal readonly List<string> Labels = new List<string>();
        }

        private ToolActivityGroup _streamToolGroup;
        private readonly HashSet<string> _expandedStreamToolGroups = new HashSet<string>();
        private readonly ConditionalWeakTable<ChatMessage, HashSet<string>> _expandedSavedToolGroups = new ConditionalWeakTable<ChatMessage, HashSet<string>>();
        private int _streamExecutionStart;
        private bool _streamFinalStarted;

        private void FlushStreamProgress(int offset)
        {
            string content;
            lock (_streamContentLock) content = _currentAiContent.ToString();
            offset = ChatPresentationPolicy.StreamingOffset(content, offset, UiText.T("\n（问题选项将在生成结束后显示）\n"));
            content = ChatPresentationPolicy.StreamingText(content, UiText.T("\n（问题选项将在生成结束后显示）\n"));
            offset = Math.Min(content.Length, Math.Max(_streamExecutionStart, offset));
            string report = content.Substring(_streamExecutionStart, offset - _streamExecutionStart);
            if (AppendToolReport(_streamActivityPanel, report)) _streamToolGroup = null;
            _streamExecutionStart = offset;
            _streamTextReveal.RestoreReceivedText(offset);
            if (_currentStreamContent?.Parent is Panel parent) parent.Children.Remove(_currentStreamContent);
            _currentStreamContent = null;
            _richStreamRenderDirty = true;
        }

        private void BeginFinalAnswer(string receivedContent)
        {
            int offset, visibleOffset;
            lock (_streamContentLock)
            {
                visibleOffset = _toolActivities.FinalAnswerOffset;
                if (_streamFinalStarted || visibleOffset < 0) return;
                offset = ChatPresentationPolicy.StreamingOffset(_currentAiContent.ToString(), visibleOffset, UiText.T("\n（问题选项将在生成结束后显示）\n"));
            }
            if (receivedContent.Length <= offset ||
                string.IsNullOrWhiteSpace(receivedContent.Substring(offset))) return;
            _streamFinalStarted = true;
            if (_streamToolRows.Count == 0) return;
            FlushStreamProgress(visibleOffset);
            int firstCharacter = offset;
            while (firstCharacter < receivedContent.Length && char.IsWhiteSpace(receivedContent[firstCharacter])) firstCharacter++;
            _streamTextReveal.RestoreReceivedText(firstCharacter);
        }

        private static int SavedFinalAnswerOffset(string content, JToken trace)
        {
            if (trace?.Type == JTokenType.String)
                try { trace = JToken.Parse((string)trace); } catch (JsonException) { return 0; }
            if (!(trace is JObject)) return 0;
            int offset = ToolActivityState.ReadOffset(trace["finalAnswerOffset"]);
            if (offset < 0)
                foreach (var tool in ToolActivityState.FromTrace(trace)) offset = Math.Max(offset, tool.ContentOffset);
            return Math.Max(0, Math.Min((content ?? string.Empty).Length, offset));
        }

        private sealed class ToolDisclosure
        {
            internal bool Expanded;
            internal Storyboard Animation;
        }

        private readonly ConditionalWeakTable<FrameworkElement, ToolDisclosure> _toolDisclosures =
            new ConditionalWeakTable<FrameworkElement, ToolDisclosure>();
        private sealed class ActivityEntrance
        {
            internal RoutedEventHandler Loaded, Unloaded;
            internal Storyboard Animation;
        }

        private readonly ConditionalWeakTable<FrameworkElement, ActivityEntrance> _activityEntrances =
            new ConditionalWeakTable<FrameworkElement, ActivityEntrance>();

        private static bool ToolActivityAnimationsEnabled()
        {
            try
            {
                return !ApiInformation.IsPropertyPresent("Windows.UI.ViewManagement.UISettings", "AnimationsEnabled") ||
                    new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
            }
            catch { return false; }
        }

        private void BeginActivityEntrance(FrameworkElement element)
        {
            if (!ToolActivityAnimationsEnabled()) return;
            CompleteActivityEntrance(element);
            if (UiStyleService.IsMdl2)
            {
                element.Transitions = new TransitionCollection { new EntranceThemeTransition() };
                return;
            }
            var state = new ActivityEntrance();
            state.Loaded = (sender, args) =>
            {
                element.Loaded -= state.Loaded;
                if (!_activityEntrances.TryGetValue(element, out ActivityEntrance current) || !ReferenceEquals(current, state)) return;
                var offset = new TranslateTransform { Y = 8 };
                element.RenderTransform = offset;
                var animation = new Storyboard();
                var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(1500) };
                Storyboard.SetTarget(fade, element); Storyboard.SetTargetProperty(fade, "Opacity");
                animation.Children.Add(fade);
                var slide = new DoubleAnimation { From = 8, To = 0, Duration = TimeSpan.FromMilliseconds(1500),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                Storyboard.SetTarget(slide, offset); Storyboard.SetTargetProperty(slide, "Y");
                animation.Children.Add(slide);
                state.Animation = animation;
                animation.Completed += (s, e) => CompleteActivityEntrance(element);
                animation.Begin(); // Presentation only: no task, timer or completion wait in the execution path.
            };
            state.Unloaded = (sender, args) => CompleteActivityEntrance(element);
            _activityEntrances.Add(element, state);
            element.Loaded += state.Loaded;
            element.Unloaded += state.Unloaded;
        }

        private void CompleteActivityEntrance(FrameworkElement element)
        {
            if (element == null) return;
            if (UiStyleService.IsMdl2) element.Transitions = null;
            if (_activityEntrances.TryGetValue(element, out ActivityEntrance state))
            {
                _activityEntrances.Remove(element);
                element.Loaded -= state.Loaded;
                element.Unloaded -= state.Unloaded;
                state.Animation?.Stop();
            }
            element.Opacity = 1;
            if (element.RenderTransform is TranslateTransform offset) offset.Y = 0;
        }

        private ToolDisclosure ToolDisclosureFor(FrameworkElement content)
        {
            return _toolDisclosures.GetValue(content, element =>
            {
                element.Clip = new RectangleGeometry { Rect = new Rect(0, 0, element.ActualWidth, element.ActualHeight) };
                element.SizeChanged += (sender, args) =>
                {
                    if (element.Clip is RectangleGeometry clip) clip.Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height);
                };
                return new ToolDisclosure { Expanded = element.Visibility == Visibility.Visible };
            });
        }

        private void ToggleToolActivityDetails(FrameworkElement content)
        {
            CompleteActivityEntrance(content.Parent as FrameworkElement);
            SetToolActivityExpanded(content, !ToolDisclosureFor(content).Expanded);
        }

        private void SetToolActivityExpanded(FrameworkElement content, bool expanded)
        {
            var state = ToolDisclosureFor(content);
            double from = content.Visibility == Visibility.Visible ? content.ActualHeight : 0;
            double opacity = content.Visibility == Visibility.Visible ? content.Opacity : 0;
            state.Animation?.Stop();
            state.Animation = null;
            state.Expanded = expanded;
            if (!ToolActivityAnimationsEnabled() || (!expanded && from <= 0))
            {
                content.Height = double.NaN;
                content.Opacity = 1;
                content.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            content.Visibility = Visibility.Visible;
            content.Height = double.NaN;
            double width = (content.Parent as FrameworkElement)?.ActualWidth ?? MessagePanel.ActualWidth;
            content.Measure(new Size(Math.Max(0, width), double.PositiveInfinity));
            double target = expanded ? Math.Max(0, content.DesiredSize.Height - content.Margin.Top - content.Margin.Bottom) : 0;
            content.Height = from;
            content.Opacity = opacity;
            var animation = new Storyboard();
            var height = new DoubleAnimation
            {
                From = from, To = target, Duration = TimeSpan.FromMilliseconds(180),
                EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(height, content); Storyboard.SetTargetProperty(height, "Height");
            animation.Children.Add(height);
            var fade = new DoubleAnimation { From = opacity, To = expanded ? 1 : 0, Duration = TimeSpan.FromMilliseconds(140) };
            Storyboard.SetTarget(fade, content); Storyboard.SetTargetProperty(fade, "Opacity");
            animation.Children.Add(fade);
            state.Animation = animation;
            animation.Completed += (sender, args) =>
            {
                // A rapid reverse click must not let the previous completion hide the new state.
                if (!ReferenceEquals(state.Animation, animation)) return;
                animation.Stop(); state.Animation = null;
                content.Height = double.NaN; content.Opacity = 1;
                content.Visibility = state.Expanded ? Visibility.Visible : Visibility.Collapsed;
            };
            animation.Begin();
        }

        private ToolActivityGroup CreateToolActivityGroup(StackPanel parent, string firstId, HashSet<string> expandedGroups)
        {
            bool expanded = expandedGroups.Contains(firstId);
            var group = new ToolActivityGroup
            {
                Title = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                Chevron = new FontIcon { FontSize = 12, Margin = new Thickness(8, 0, 0, 0) },
                Rows = new StackPanel { Margin = new Thickness(16, 0, 0, 0), Visibility = expanded ? Visibility.Visible : Visibility.Collapsed }, Expanded = expanded
            };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new FontIcon { Glyph = "\uE713", FontSize = 16, Margin = new Thickness(0, 0, 10, 0) });
            Grid.SetColumn(group.Title, 1); header.Children.Add(group.Title);
            Grid.SetColumn(group.Chevron, 2); header.Children.Add(group.Chevron);
            var toggle = new Button
            {
                Tag = "TransparentComposerSurface", Style = Resources["ToolActivityButtonStyle"] as Style,
                Content = header, MinHeight = IsMobileDevice ? 44 : 32, Padding = new Thickness(6, 4, 6, 4),
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            if (UiStyleService.IsMdl2) RestoreMdl2Control(toggle);
            group.Toggle = toggle;
            toggle.Click += (sender, args) =>
            {
                CompleteActivityEntrance(group.Root);
                group.Expanded = !group.Expanded;
                if (group.Expanded) expandedGroups.Add(firstId); else expandedGroups.Remove(firstId);
                SetToolActivityExpanded(group.Rows, group.Expanded);
                UpdateToolActivityGroupTitle(group);
            };
            var content = new StackPanel();
            content.Children.Add(toggle);
            content.Children.Add(group.Rows);
            group.Root = new Border { Child = content, Tag = "ToolActivityGroup", Margin = new Thickness(0, 2, 0, 2) };
            SetAssistantColumnWidth(group.Root);
            BeginActivityEntrance(group.Root);
            parent.Children.Add(group.Root);
            return group;
        }

        private static void UpdateToolActivityGroupTitle(ToolActivityGroup group)
        {
            bool expanded = group.Expanded;
            group.Title.Text = string.Join(UiText.Get("、", ", ", "、"), group.Labels) + " · " +
                UiText.FormatLanguages("{0} 次工具调用", "Tool calls: {0}", "{0} 次工具呼叫", group.Rows.Children.Count);
            group.Chevron.Glyph = expanded ? "\uE70E" : "\uE70D";
            AutomationProperties.SetName(group.Toggle, group.Title.Text + " " + (expanded ? UiText.T("收起") : UiText.T("展开")));
        }

        private bool AppendToolReport(StackPanel parent, string report)
        {
            if (string.IsNullOrWhiteSpace(report)) return false;
            var rendered = RenderAiMessageContent(report, IsCustomApiConversation());
            rendered.Margin = new Thickness(0, 6, 0, 6);
            rendered.MaxWidth = 600;
            rendered.HorizontalAlignment = HorizontalAlignment.Left;
            parent.Children.Add(rendered);
            return true;
        }

        private Tuple<TextBlock, TextBlock> AppendToolRow(StackPanel parent, ref ToolActivityGroup group, ToolActivity activity, HashSet<string> expandedGroups)
        {
            if (group == null) group = CreateToolActivityGroup(parent, activity.Id, expandedGroups);
            group.Rows.Children.Add(CreateToolActivityCard(out var row));
            string label = UiText.T(ChatPresentationPolicy.ToolLabel(activity.Tool));
            if (!group.Labels.Contains(label)) group.Labels.Add(label);
            UpdateToolActivityGroupTitle(group);
            return row;
        }

        private void RememberExpandedToolGroups(ChatMessage message)
        {
            if (_expandedStreamToolGroups.Count > 0 && message?.Role == "assistant")
                _expandedSavedToolGroups.GetOrCreateValue(message).UnionWith(_expandedStreamToolGroups);
        }

        private string DescribeToolActivity(ToolActivity activity)
        {
            var text = new StringBuilder();
            text.Append(UiText.T("工具")).Append(": ").Append(activity.Tool).AppendLine();
            text.Append(UiText.T("状态")).Append(": ").Append(UiText.T(ChatPresentationPolicy.ToolStatus(activity.Status))).AppendLine();
            if (string.Equals(activity.Tool, "read_skill", StringComparison.OrdinalIgnoreCase))
                try
                {
                    var args = JObject.Parse(activity.Arguments ?? "{}");
                    string key = args.Value<string>("key") ?? args.Value<string>("name") ?? args.Value<string>("skill");
                    if (!string.IsNullOrWhiteSpace(key)) text.Append(UiText.T("技能")).Append(": ").Append(GetSkillDisplayNameCached(key)).AppendLine();
                }
                catch (JsonException) { }
                catch (InvalidCastException) { }
            if (!string.IsNullOrWhiteSpace(activity.Arguments))
                text.Append(UiText.T("参数")).Append(":\n").Append(activity.Arguments).AppendLine();
            if (!string.IsNullOrWhiteSpace(activity.Detail)) text.AppendLine(activity.Detail);
            if (!string.IsNullOrWhiteSpace(activity.Result))
                text.Append(UiText.T("结果")).Append(":\n").Append(activity.Result);
            return text.ToString();
        }

        private void SetAssistantColumnWidth(FrameworkElement column)
        {
            column.HorizontalAlignment = HorizontalAlignment.Left;
            column.MaxWidth = 600;
            double available = _chatFlowEnabled ? ConversationOverviewCardWidth - 26 : MessagePanel.ActualWidth;
            if (available > 0) column.Width = Math.Min(600, available);
        }

        private void UpdateAssistantColumnWidths(object sender, SizeChangedEventArgs args)
        {
            foreach (var child in ConversationRows())
            {
                if (child is FrameworkElement column && (ReferenceEquals(child, _currentAiContainer) ||
                    ReferenceEquals(child, _streamActivityPanel) || column.Tag is ReplyDecorationState ||
                    column.Tag as string == "ToolActivityGroup")) SetAssistantColumnWidth(column);
                if (ReferenceEquals(child, _streamActivityPanel) && child is StackPanel panel)
                    foreach (var item in panel.Children)
                        if (item is FrameworkElement group && group.Tag as string == "ToolActivityGroup") SetAssistantColumnWidth(group);
            }
        }
    }
}
