using System;
using System.Collections.Generic;
using System.Linq;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.UI.Xaml;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private sealed class RenderedConversation
        {
            internal string SessionId;
            internal string Appearance;
            internal List<ChatMessage> Messages;
            internal List<ChatMessage> Snapshot;
            internal UIElement[] Children;
            internal UIElement[] Questions;
            internal KeyValuePair<FrameworkElement, string>[] IndexEntries;
            internal string[] ArtifactIds;
            internal KeyValuePair<ChatMessage, FrameworkElement>[] DecisionSources;
            internal double ScrollOffset;
        }

        // Retained message actions and selection handlers belong to this page instance.
        private readonly LinkedList<RenderedConversation> _renderedConversations = new LinkedList<RenderedConversation>();
        private string _presentationScope;
        private string _renderedSessionId;
        private int _messageRenderVersion;
        private int _decorationCacheVersion;
        private readonly LinkedList<string> _decorationCacheOrder = new LinkedList<string>();
        private bool _restoringPresentation;
        private bool _conversationRenderPending;

        internal void ReleaseInactivePresentationCache()
        {
            // Keep the current message tree and animations; release only off-screen views.
            _renderedConversations.Clear();
        }

        private void EnsurePresentationCacheScope()
        {
            string scope = ServerConfig.GetCacheScope();
            if (string.Equals(scope, _presentationScope, StringComparison.Ordinal)) return;
            CancelConversationRender();
            _renderedConversations.Clear();
            _artifactDecorationCache.Clear();
            _settingChangeDecorationCache.Clear();
            _decorationCacheOrder.Clear();
            ++_decorationCacheVersion;
            _messageFeedback.Clear();
            _renderedSessionId = null;
            _presentationScope = scope;
        }

        private string GetPresentationAppearance()
        {
            object accent = null;
            if (Application.Current.Resources.ContainsKey("SystemAccentColor"))
                accent = Application.Current.Resources["SystemAccentColor"];
            return ThemeCompatibilityService.GetElementTheme(this) + "|" + accent + "|" + AccentColorService.GetAccentHex() + "|" + ChatFontSize + "|" +
                ServerConfig.GetChatHistoryLimit() + "|" + ServerConfig.Get14393CompatibilityModeEnabled() + "|" +
                ServerConfig.GetWindows11VisualEffectsEnabled() + "|" + ServerConfig.GetMaterialEffectMode() + "|" +
                UiStyleService.IsMdl2 + "|mdl2-chat-1";
        }

        private void SaveRenderedConversation()
        {
            EnsurePresentationCacheScope();
            if (_chatFlowEnabled || _restoringPresentation || _conversationRenderPending || _isSending || _isStreaming || _pendingDecorationBuilds > 0 || string.IsNullOrWhiteSpace(_renderedSessionId) ||
                !string.Equals(_renderedSessionId, _sessionId, StringComparison.Ordinal) || MessagePanel.Children.Count == 0 || _decisionBlocks.Count > 0)
                return;
            RemoveRenderedConversation(_renderedSessionId);
            _renderedConversations.AddFirst(new RenderedConversation
            {
                SessionId = _renderedSessionId,
                Appearance = GetPresentationAppearance(),
                Messages = new List<ChatMessage>(_messages),
                Snapshot = SessionMessageCache.CloneMessages(_messages),
                Children = MessagePanel.Children.ToArray(),
                Questions = _chatFlowQuestions.ToArray(),
                IndexEntries = _chatIndexContents.ToArray(),
                ArtifactIds = _renderedArtifactFileIds.ToArray(),
                DecisionSources = _decisionSources.ToArray(),
                ScrollOffset = MessageScrollViewer.VerticalOffset
            });
            int capacity = IsMobileDevice ? 3 : 10;
            while (_renderedConversations.Count > capacity) _renderedConversations.RemoveLast();
            // A retained tree must be detached before another page instance can restore it.
            ClearConversationRows();
        }

        private void RemoveRenderedConversation(string sessionId)
        {
            for (var node = _renderedConversations.First; node != null;)
            {
                var next = node.Next;
                if (string.Equals(node.Value.SessionId, sessionId, StringComparison.Ordinal)) _renderedConversations.Remove(node);
                node = next;
            }
        }

        private bool IsCurrentPresentationRender(string sessionId, int renderVersion, string originScope)
        {
            return !_isNavigatedAway && renderVersion == _messageRenderVersion &&
                string.Equals(sessionId, _sessionId, StringComparison.Ordinal) &&
                string.Equals(originScope, ServerConfig.GetCacheScope(), StringComparison.Ordinal);
        }

        private bool TryRestoreRenderedConversation(string sessionId, List<ChatMessage> messages)
        {
            EnsurePresentationCacheScope();
            if (_chatFlowEnabled) return false;
            var node = _renderedConversations.First;
            while (node != null && !string.Equals(node.Value.SessionId, sessionId, StringComparison.Ordinal)) node = node.Next;
            if (node == null) return false;
            var cached = node.Value;
            _renderedConversations.Remove(node);
            var comparable = messages;
            int limit = GetMessageLimit();
            if (IsMobileDevice && limit > 0 && messages.Count > limit * 2)
                comparable = messages.GetRange(messages.Count - limit, limit);
            if (cached.Appearance != GetPresentationAppearance() || !SessionMessageCache.AreEquivalent(cached.Snapshot, comparable))
                return false;
            _restoringPresentation = true;
            try
            {
                CancelConversationRender();
                ++_messageRenderVersion;
                ConversationSelection.ResetSelection();
                ClearConversationRows();
                foreach (UIElement child in cached.Children) MessagePanel.Children.Add(child);
                _chatFlowQuestions.UnionWith(cached.Questions);
                _chatIndexContents.AddRange(cached.IndexEntries);
                _messages = new List<ChatMessage>(cached.Messages);
                _renderedSessionId = sessionId;
                _renderedArtifactFileIds.Clear();
                foreach (string id in cached.ArtifactIds) _renderedArtifactFileIds.Add(id);
                _decisionSources.Clear();
                foreach (var source in cached.DecisionSources) _decisionSources.Add(source.Key, source.Value);
                LayoutDecisionWorkspace();
                TryApplyCachedDecorations(sessionId);
                RefreshEmptyState();
                int version = _messageRenderVersion;
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (!_isNavigatedAway && version == _messageRenderVersion && _sessionId == sessionId)
                        MessageScrollViewer.ChangeView(null, cached.ScrollOffset, null, true);
                });
                return true;
            }
            finally { _restoringPresentation = false; }
        }
    }
}
