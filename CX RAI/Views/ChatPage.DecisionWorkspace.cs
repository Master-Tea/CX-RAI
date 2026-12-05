using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private sealed class DecisionVisual
        {
            internal InteractiveVisualPolicy.Block Block;
            internal ChatMessage Source;
            internal JObject State;
            internal FrameworkElement Element;
            internal StackPanel Inline;
            internal Panel Host;
            internal int EditVersion;
            internal bool Pending;
        }

        private readonly List<DecisionVisual> _decisionVisuals = new List<DecisionVisual>();
        private readonly Dictionary<ChatMessage, List<InteractiveVisualPolicy.Block>> _decisionBlocks = new Dictionary<ChatMessage, List<InteractiveVisualPolicy.Block>>();
        private readonly Dictionary<ChatMessage, FrameworkElement> _decisionSources = new Dictionary<ChatMessage, FrameworkElement>();
        private readonly StackPanel _decisionCardHost = new StackPanel();
        private readonly StackPanel _decisionPinHost = new StackPanel();
        private readonly TextBlock _decisionStatus = DecisionText("");
        private bool _decisionOpen;
        private bool _decisionPinsChecked;
        private bool _decisionPinsBusy;
        private Task _decisionSave = Task.CompletedTask;
        private int _decisionContextVersion;
        private const double DefaultDecisionWidth = 360;
        private double _decisionWidth = WorkspacePaneResize.ReadWidth("DecisionWorkspaceWidth", DefaultDecisionWidth);
        private string _decisionTurnModel;
        private string _decisionTurnProfile;
        private bool _decisionTurnThinking;
        private bool _decisionTurnSearch;

        private bool DecisionDesktop => IsDesktopDevice && !_chatFlowEnabled && ActualWidth >= 720;
        private bool CanPinDecisionMessage => !_isCustomLocalChat && !string.IsNullOrWhiteSpace(_sessionId) &&
            (!_isTemporaryChat || _sessionKind == "temporary_saved") && !IsImportedOfficialSession();

        private void InitializeDecisionWorkspace()
        {
            var content = new StackPanel { Padding = new Thickness(8, 4, 8, 12) };
            AddDecisionRow(content, DecisionText(DecisionTitle, true));
            AddDecisionRow(content, _decisionPinHost);
            AddDecisionRow(content, _decisionCardHost);
            AddDecisionRow(content, _decisionStatus);
            DecisionScroll.Content = content;
            WorkspacePaneResize.Create(ChatLayoutRoot,
                UiText.Get("调整固定信息栏宽度", "Resize pinned information", "調整固定資訊欄寬度"), reverse: true,
                currentWidth: () => DecisionColumn.Width.Value, minimum: 260, maximum: () => DecisionMaxWidth,
                defaultWidth: () => DefaultDecisionWidth,
                isPaneOpen: () => DecisionDesktop && _decisionOpen,
                applyWidth: width => DecisionColumn.Width = new GridLength(width),
                saveWidth: width =>
                {
                    _decisionWidth = width;
                    WorkspacePaneResize.SaveWidth("DecisionWorkspaceWidth", width);
                }, edge: DecisionGrip, toggle: ToggleDecisionWorkspace);
        }

        private static string DecisionTitle => UiText.Get("固定信息", "Pinned information", "固定資訊");
        private double DecisionMaxWidth => Math.Max(260, Math.Min(600, ActualWidth * 0.46));

        private void ApplyDecisionTurnMetadata(ChatMessage message)
        {
            message.CreatedAt = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            message.Model = _decisionTurnModel;
            message.ReasoningProfile = _decisionTurnProfile;
            message.ThinkingMode = _decisionTurnThinking;
            message.EnableSearch = _decisionTurnSearch;
        }

        private async void ToggleDecisionWorkspace()
        {
            if (!DecisionDesktop || _decisionPinHost.Children.Count == 0) return;
            _decisionOpen = !_decisionOpen;
            LayoutDecisionWorkspace();
            if (_decisionOpen) await RefreshDecisionPinsAsync();
        }

        private Task RefreshDecisionPinsAsync() => DecisionDesktop
            ? ChangeDecisionPinsAsync(HttpMethod.Get) : Task.CompletedTask;

        private void LayoutDecisionWorkspace()
        {
            bool available = DecisionDesktop && _decisionPinHost.Children.Count > 0;
            bool open = available && _decisionOpen;
            DecisionGrip.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            DecisionGrip.Tag = open ? "\uE76C" : "\uE76B";
            string title = open ? UiText.Get("收起固定信息，拖动调整宽度", "Close pinned information; drag to resize", "收起固定資訊，拖動調整寬度") : UiText.Get("展开固定信息", "Open pinned information", "展開固定資訊");
            AutomationProperties.SetName(DecisionGrip, title);
            ToolTipService.SetToolTip(DecisionGrip, title);
            DecisionPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            DecisionColumn.Width = new GridLength(open ? Math.Min(_decisionWidth, DecisionMaxWidth) : 0);
            foreach (var visual in _decisionVisuals)
            {
                MoveDecisionVisual(visual, open ? _decisionCardHost : visual.Inline);
            }
            if (DecisionDesktop && !_isNavigatedAway && CanPinDecisionMessage && !_decisionPinsChecked)
                _ = ChangeDecisionPinsAsync(HttpMethod.Get);
        }

        private void MoveDecisionVisual(DecisionVisual visual, Panel host)
        {
            if (ReferenceEquals(visual.Host, host)) return;
            visual.Host?.Children.Remove(visual.Element);
            visual.Host = host;
            if (host == null) return;
            if (visual.Element == null) visual.Element = CreateDecisionCard(visual);
            host.Children.Add(visual.Element);
        }

        private void ResetDecisionWorkspace()
        {
            ++_decisionContextVersion;
            _decisionOpen = false;
            _decisionPinsChecked = false;
            _decisionPinsBusy = false;
            _decisionStatus.Text = "";
            _decisionBlocks.Clear();
            _decisionSources.Clear();
            foreach (var visual in _decisionVisuals) MoveDecisionVisual(visual, null);
            _decisionVisuals.Clear();
            _decisionPinHost.Children.Clear();
            LayoutDecisionWorkspace();
        }

        private void RebuildDecisionVisuals(List<ChatMessage> messages)
        {
            var prior = _decisionVisuals.ToArray();
            foreach (var visual in prior) MoveDecisionVisual(visual, null);
            _decisionVisuals.Clear();
            _decisionSources.Clear();
            _decisionBlocks.Clear();
            foreach (var message in messages)
                TrackDecisionVisuals(message);
            foreach (var visual in _decisionVisuals)
            {
                var previous = prior.FirstOrDefault(item => item.Block.Key == visual.Block.Key &&
                    SameDecisionSource(item.Source, visual.Source) && JToken.DeepEquals(item.Block.Spec, visual.Block.Spec));
                if (previous != null && previous.Pending) { visual.State = (JObject)previous.State.DeepClone(); visual.Pending = true; }
            }
            LayoutDecisionWorkspace();
        }

        private static bool SameDecisionSource(ChatMessage previous, ChatMessage current)
        {
            if (ReferenceEquals(previous, current)) return true;
            if (!string.IsNullOrEmpty(previous.Id)) return previous.Id == current.Id;
            if (!string.IsNullOrEmpty(previous.ClientMessageId)) return previous.ClientMessageId == current.ClientMessageId;
            return !string.IsNullOrEmpty(current.Id) && previous.Content == current.Content;
        }

        private bool TrackDecisionVisuals(ChatMessage message)
        {
            if (message?.Role != "assistant" || message.IsInterrupted || message.IsToolHistory || message.IsContextSummary ||
                !InteractiveVisualPolicy.MayContainCard(message.Content)) return false;
            string content = ChatPresentationPolicy.VisibleContent(message.Content);
            string body = content.Substring(SavedFinalAnswerOffset(content, message.ProcessTrace));
            var blocks = InteractiveVisualPolicy.Read(body);
            if (blocks.Count == 0) return false;
            _decisionBlocks[message] = blocks;
            bool added = false;
            foreach (var block in blocks)
            {
                var old = _decisionVisuals.Find(visual => visual.Block.Key == block.Key);
                if (old != null)
                {
                    MoveDecisionVisual(old, null);
                    _decisionVisuals.Remove(old);
                }
                if ((string)block.Spec["type"] == "remove") continue;
                var saved = message.DecisionChoices?[block.Key] as JObject;
                _decisionVisuals.Add(new DecisionVisual { Block = block, Source = message, State = InteractiveVisualPolicy.RestoreChoices(block.Spec, saved?["values"] as JArray), Pending = (int?)saved?["pending"] == 1 });
                if (_decisionVisuals.Count > InteractiveVisualPolicy.MaxCards)
                {
                    MoveDecisionVisual(_decisionVisuals[0], null);
                    _decisionVisuals.RemoveAt(0);
                }
                added = true;
            }
            return added;
        }

        private FrameworkElement RenderDecisionReply(ChatMessage message, string content)
        {
            if (!_decisionBlocks.TryGetValue(message, out var blocks)) return RenderAiMessageContent(content, IsCustomApiConversation());
            var panel = new StackPanel();
            int cursor = 0;
            foreach (var block in blocks)
            {
                if (block.Start > cursor && !string.IsNullOrWhiteSpace(content.Substring(cursor, block.Start - cursor)))
                    panel.Children.Add(RenderAiMessageContent(content.Substring(cursor, block.Start - cursor), IsCustomApiConversation()));
                var visual = _decisionVisuals.Find(item => ReferenceEquals(item.Source, message) && ReferenceEquals(item.Block, block));
                if (visual != null)
                {
                    visual.Inline = new StackPanel { Tag = MarkdownHelper.NonSelectableTag };
                    panel.Children.Add(visual.Inline);
                    MoveDecisionVisual(visual, DecisionPane.Visibility == Visibility.Visible ? _decisionCardHost : visual.Inline);
                }
                cursor = block.End;
            }
            if (!string.IsNullOrWhiteSpace(content.Substring(cursor)))
                panel.Children.Add(RenderAiMessageContent(content.Substring(cursor), IsCustomApiConversation()));
            return panel;
        }

        private void RememberDecisionChoices(DecisionVisual visual, TextBlock status)
        {
            if (_isNavigatedAway || !_decisionVisuals.Contains(visual) || !IsOwnedChatScopeCurrent()) return;
            status.Text = "";
            visual.Pending = true;
            if (_isTemporaryChat && _sessionKind != "temporary_saved") return;
            var values = new JArray(InteractiveVisualPolicy.ChoiceFields(visual.State).Select(field => field.Value.DeepClone()));
            if (values.Count == 0) return;
            string session = _sessionId, scope = ServerConfig.GetCacheScope();
            int version = ++visual.EditVersion;
            var source = visual.Source;
            if (source.DecisionChoices == null) source.DecisionChoices = new JObject();
            source.DecisionChoices[visual.Block.Key] = new JObject { ["values"] = values, ["pending"] = 1 };
            var previous = _decisionSave;
            async Task Persist()
            {
                await Task.Delay(250);
                await previous;
                if (version != visual.EditVersion || scope != ServerConfig.GetCacheScope()) return;
                try
                {
                    await ChatService.Instance.SaveDecisionChoicesAsync(scope, session, source, visual.Block.Key, values);
                }
                catch
                {
                    if (_decisionVisuals.Contains(visual) && version == visual.EditVersion && scope == ServerConfig.GetCacheScope())
                        status.Text = UiText.Get("选择尚未同步。点确认重试。", "Choices not synced. Confirm to retry.", "選擇尚未同步。點確認重試。");
                }
            }
            _decisionSave = Persist();
        }

        private string TakeDecisionSummary()
        {
            var pending = _decisionVisuals.Where(item => item.Pending).ToList();
            string summary = string.Join("\n", pending.Select(item => InteractiveVisualPolicy.ChoiceSummary(item.State,
                UiText.Get("是", "yes", "是"), UiText.Get("否", "no", "否"), UiText.Get("总预算", "Budget", "總預算"))).Where(text => text.Length > 0));
            foreach (var item in pending)
            {
                item.Pending = false;
                if (item.Source.DecisionChoices?[item.Block.Key] is JObject saved) saved["pending"] = 0;
            }
            return summary;
        }

        private async void PinDecisionMessage_Click(object sender, RoutedEventArgs args)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (!DecisionDesktop || !CanPinDecisionMessage || context?.Message == null || !IsOwnedChatScopeCurrent()) return;
            await ChangeDecisionPinsAsync(HttpMethod.Post, context.Message);
        }

        private async Task ChangeDecisionPinsAsync(HttpMethod method, ChatMessage source = null, long pinId = 0)
        {
            if (!CanPinDecisionMessage || !IsOwnedChatScopeCurrent()) return;
            if (_decisionPinsBusy)
            {
                if (method != HttpMethod.Get) ShowModeSwitchHint(UiText.Get("固定信息正在更新，请稍后重试。", "Pinned information is updating. Please try again.", "固定資訊正在更新，請稍後重試。"));
                return;
            }
            string session = _sessionId;
            string scope = ServerConfig.GetCacheScope();
            int version = _decisionContextVersion;
            bool Current() => !_isNavigatedAway && version == _decisionContextVersion && session == _sessionId && scope == ServerConfig.GetCacheScope();
            _decisionPinsBusy = true;
            _decisionPinsChecked = true;
            _decisionStatus.Text = UiText.Get("加载中…", "Loading…", "載入中…");
            try
            {
                long sourceId = 0;
                if (method == HttpMethod.Post && !long.TryParse(source?.Id, NumberStyles.None, CultureInfo.InvariantCulture, out sourceId))
                {
                    var messages = await ChatService.Instance.GetSessionMessagesAsync(session);
                    if (!Current()) return;
                    var candidates = messages?.Where(message => message.Role == source.Role && ChatPresentationPolicy.VisibleContent(message.Content) == source.Content).Take(2).ToList();
                    if (candidates?.Count != 1 || !long.TryParse(candidates[0].Id, NumberStyles.None, CultureInfo.InvariantCulture, out sourceId))
                    {
                        _decisionStatus.Text = UiText.Get("消息尚未同步。请刷新对话后再固定。", "Message not synced. Refresh the conversation before pinning.", "訊息尚未同步。請重新整理對話後再固定。");
                        if (DecisionPane.Visibility != Visibility.Visible) ShowModeSwitchHint(_decisionStatus.Text);
                        return;
                    }
                    source.Id = candidates[0].Id;
                }
                if (method != HttpMethod.Get)
                    await ChatService.Instance.DecisionPinsAsync(session, method, sourceId, pinId);
                if (!Current()) return;
                var result = await ChatService.Instance.DecisionPinsAsync(session, HttpMethod.Get);
                if (!Current()) return;
                RenderDecisionPins(result["pins"] as JArray ?? new JArray());
                if (method == HttpMethod.Post && _decisionPinHost.Children.Count > 0) _decisionOpen = true;
                _decisionStatus.Text = "";
            }
            catch
            {
                if (Current())
                {
                    _decisionStatus.Text = UiText.Get("无法更新固定信息，请重试。", "Could not update pinned information. Try again.", "無法更新固定資訊，請重試。");
                    if (method != HttpMethod.Get && DecisionPane.Visibility != Visibility.Visible) ShowModeSwitchHint(_decisionStatus.Text);
                }
            }
            finally
            {
                if (Current())
                {
                    _decisionPinsBusy = false;
                    LayoutDecisionWorkspace();
                }
            }
        }

        private void RenderDecisionPins(JArray pins)
        {
            bool hadPins = _decisionPinHost.Children.Count > 0;
            _decisionPinHost.Children.Clear();
            foreach (JObject pin in pins.OfType<JObject>())
            {
                string snapshot = (string)pin["content"] ?? "";
                string sourceId = (string)pin["source_message_id"];
                long pinId = (long)pin["id"];
                bool missing = (bool?)pin["source_missing"] == true;
                bool changed = (bool?)pin["source_changed"] == true;
                var card = new StackPanel { Padding = new Thickness(10) };
                AddDecisionRow(card, DecisionText(((string)pin["model"] ?? (string)pin["role"]) + " · " + DecisionDate((string)pin["source_created_at"]), true));
                if (missing || changed) AddDecisionRow(card, DecisionText(missing
                    ? UiText.Get("原消息已删除，快照保留", "Source deleted; snapshot retained", "原訊息已刪除，保留快照")
                    : UiText.Get("原消息已变更，快照保留", "Source changed; snapshot retained", "原訊息已變更，保留快照")));
                AddDecisionRow(card, DecisionText(snapshot));
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var source = DecisionIcon("\uE8A7", UiText.Get("定位原消息", "Go to source", "定位原訊息"), () => LocateDecisionSource(sourceId));
                source.IsEnabled = !missing;
                actions.Children.Add(source);
                actions.Children.Add(DecisionIcon("\uE8AD", UiText.T("引用消息"), () =>
                    QuoteMessage(new ChatMessage { Content = snapshot, Role = (string)pin["role"] }, (string)pin["role"] == "assistant")));
                actions.Children.Add(DecisionIcon("\uE77A", UiText.Get("取消固定", "Unpin", "取消固定"), async () => await ChangeDecisionPinsAsync(HttpMethod.Delete, pinId: pinId)));
                AddDecisionRow(card, actions);
                AddDecisionRow(_decisionPinHost, new Border { Child = card, BorderThickness = new Thickness(1), CornerRadius = MessageCorner(8),
                    BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Windows.UI.Colors.Gray) });
            }
            if (!hadPins || _decisionPinHost.Children.Count == 0) _decisionOpen = _decisionPinHost.Children.Count > 0;
        }

        private void LocateDecisionSource(string sourceId)
        {
            var source = _decisionSources.FirstOrDefault(item => item.Key.Id == sourceId).Value;
            bool inConversation = false;
            for (DependencyObject current = source; current != null; current = VisualTreeHelper.GetParent(current))
                if (ReferenceEquals(current, ConversationSelection)) { inConversation = true; break; }
            if (inConversation && !_isNavigatedAway)
            {
                var offset = source.TransformToVisual(ConversationSelection).TransformPoint(new Windows.Foundation.Point());
                MessageScrollViewer.ChangeView(null, Math.Max(0, offset.Y), null, true);
            }
            else _decisionStatus.Text = UiText.Get("原消息不在当前显示的历史中。", "Source is not in the visible history.", "原訊息不在目前顯示的歷史中。");
        }

        private static string DecisionDate(string raw) => DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : UiText.Get("未知", "Unknown", "未知");

        private void AddDecisionMessageActions(FrameworkElement bubble, FrameworkElement wrapper, ChatMessage message)
        {
            if (!string.IsNullOrEmpty(message.Id) || CanPinDecisionMessage) _decisionSources[message] = wrapper;
            PointerPoint start = null;
            bubble.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((sender, args) =>
            {
                start = null;
                var point = args.GetCurrentPoint(bubble);
                if (point.PointerDevice.PointerDeviceType == Windows.Devices.Input.PointerDeviceType.Mouse) return;
                for (var element = args.OriginalSource as DependencyObject; element != null && element != bubble; element = VisualTreeHelper.GetParent(element))
                    if (element is Control || element is FrameworkElement chrome && Equals(chrome.Tag, MarkdownHelper.NonSelectableTag)) return;
                start = point;
            }), true);
            bubble.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((sender, args) =>
            {
                var point = args.GetCurrentPoint(bubble);
                var origin = start;
                start = null;
                if (origin == null || point.PointerId != origin.PointerId) return;
                double dx = point.Position.X - origin.Position.X;
                if (dx >= 52 && dx > Math.Abs(point.Position.Y - origin.Position.Y) * 1.5)
                {
                    ShowDecisionDetails(bubble, message);
                    args.Handled = true;
                }
            }), true);
            if (message.Role == "assistant" && wrapper is Panel panel)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                if (!(settings["MessageDetailSwipeHintShown"] is bool shown) || !shown)
                {
                    AddDecisionRow(panel, DecisionText(UiText.Get(
                        "向右滑动消息可查看详情，也可从消息菜单打开。",
                        "Swipe a message right for details, or open Message details from its menu.",
                        "向右滑動訊息可查看詳情，也可從訊息選單開啟。")));
                    settings["MessageDetailSwipeHintShown"] = true;
                }
            }
        }

        private void MessageDetails_Click(object sender, RoutedEventArgs args)
        {
            var context = (sender as MenuFlyoutItem)?.Tag as MessageActionContext;
            if (context?.Message == null) return;
            ShowDecisionDetails(_decisionSources.TryGetValue(context.Message, out var source) ? source : MessageArea, context.Message);
        }

        private static void ShowDecisionDetails(FrameworkElement anchor, ChatMessage message)
        {
            var panel = new StackPanel { MaxWidth = 320 };
            string unknown = UiText.Get("未知", "Unknown", "未知");
            JObject trace = ToolActivityState.ReadTrace(message.ProcessTrace);
            string profile = message.ReasoningProfile ?? (trace?["reasoning_profile"]?.Type == JTokenType.String ? (string)trace["reasoning_profile"] : null);
            string on = UiText.Get("已开启", "On", "已開啟");
            string off = UiText.Get("关闭", "Off", "關閉");
            string thinking = message.ThinkingMode == true || !string.IsNullOrWhiteSpace(message.ReasoningContent)
                ? (string.IsNullOrWhiteSpace(profile) ? on : profile) : message.ThinkingMode == false ? off : unknown;
            bool searched = (trace?["tools"] as JArray)?.OfType<JObject>().Any(tool =>
                tool["tool"]?.Type == JTokenType.String && ((string)tool["tool"] == "web_search" || (string)tool["tool"] == "search")) == true;
            string web = searched || message.EnableSearch == true || message.InternetMode == true ? on
                : message.EnableSearch == false || message.InternetMode == false ? off : unknown;
            AddDecisionRow(panel, DecisionText(UiText.Get("消息详情", "Message details", "訊息詳情"), true));
            AddDecisionRow(panel, DecisionText(DecisionDate(message.CreatedAt)));
            AddDecisionRow(panel, DecisionText(UiText.Get("模型", "Model", "模型") + " · " + (message.Model ?? unknown)));
            AddDecisionRow(panel, DecisionText(UiText.Get("思考等级", "Thinking level", "思考等級") + " · " + thinking));
            AddDecisionRow(panel, DecisionText(UiText.Get("联网", "Web", "連網") + " · " + web));
            new Flyout { Content = panel }.ShowAt(anchor);
        }
    }
}
