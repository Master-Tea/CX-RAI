using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private static readonly ConditionalWeakTable<CoreDispatcher, Dictionary<string, WeakReference<ChatPage>>> LiveTurns =
            new ConditionalWeakTable<CoreDispatcher, Dictionary<string, WeakReference<ChatPage>>>();
        private ChatPage _observedStreamOwner;
        private int _observerRefreshPending;
        private TaskCompletionSource<bool> _ownedTurnSaved;
        private Task _observedTurnSaved;
        private Task _observedTurnCompletion;

        private string LiveTurnKey => ServerConfig.GetCacheScope() + "\n" + _sessionId;

        private async Task<bool> TryRestoreLiveTurnAsync()
        {
            if (string.IsNullOrWhiteSpace(_sessionId)) return false;
            var live = LiveTurns.GetValue(Dispatcher, ignored => new Dictionary<string, WeakReference<ChatPage>>(StringComparer.Ordinal));
            if (!live.TryGetValue(LiveTurnKey, out WeakReference<ChatPage> reference) ||
                !reference.TryGetTarget(out ChatPage owner) || ReferenceEquals(owner, this) ||
                !owner.IsOwnedChatScopeCurrent() || owner._ownedTurnSaved == null || owner._ownedTurnSaved.Task.IsCompleted) return false;
            _observedStreamOwner = owner;
            _observedTurnSaved = owner._ownedTurnSaved.Task;
            _observedTurnCompletion = null;
            _streamOriginScope = owner._streamOriginScope;
            DisplaySessionMessages(SessionMessageCache.CloneMessages(owner._messages), deferRendering: true);
            Task<bool> rendering = _conversationRenderCompletion?.Task;
            if (rendering != null) await rendering;
            if (_isNavigatedAway || _observedStreamOwner != owner || !IsOwnedChatScopeCurrent()) return true;
            if (owner._ownedTurnSaved?.Task.IsCompleted == true)
            {
                await FinishObservingTurnAsync(owner);
                return true;
            }
            _activeStreamId = owner._activeStreamId;
            _isStreaming = true;
            NavigationCacheMode = NavigationCacheMode.Disabled;
            InputTextBox.IsEnabled = false;
            SendButton.Content = "\uE71A";
            SendButton.IsEnabled = _activeStreamId != Guid.Empty;
            SetCurrentChatRefreshEnabled(false);
            StartThinkingAnimation();
            SynchronizeObservedTurn(true);
            // Preparation can fail before a stream ID exists. Its owner still completes
            // this task, so returning pages never stay in a permanent sending state.
            _ = FinishObservingTurnAsync(owner);
            return true;
        }

        private void ScheduleObservedTurnRefresh()
        {
            if (_isNavigatedAway || Interlocked.Exchange(ref _observerRefreshPending, 1) != 0) return;
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                Interlocked.Exchange(ref _observerRefreshPending, 0);
                if (!_isNavigatedAway && _observedStreamOwner != null) SynchronizeObservedTurn(false);
            });
        }

        private void SynchronizeObservedTurn(bool restoreReceived)
        {
            ChatPage owner = _observedStreamOwner;
            if (owner == null || !IsOwnedChatScopeCurrent()) return;
            if ((!owner._isStreaming && !owner._isSending) || _observedTurnSaved?.IsCompleted == true) return;
            string content, reasoning;
            IList<ToolActivity> tools;
            int finalAnswerOffset;
            ResearchProgressRecord research;
            lock (owner._streamContentLock)
            {
                content = owner._currentAiContent.ToString();
                reasoning = owner._currentAiReasoning.ToString();
                tools = owner._toolActivities.Snapshot();
                finalAnswerOffset = owner._toolActivities.FinalAnswerOffset;
                research = owner._researchProgress.Capture();
            }
            lock (_streamContentLock)
            {
                _currentAiContent.Clear(); _currentAiContent.Append(content);
                _currentAiReasoning.Clear(); _currentAiReasoning.Append(reasoning);
                _richStreamRenderDirty = true;
                _researchProgress.Restore(research);
                _toolActivities.MarkFinalAnswer(finalAnswerOffset);
                _activeStreamId = owner._activeStreamId;
                _activeTurnDiagnostics = owner._activeTurnDiagnostics;
                if (restoreReceived) _streamTextReveal.RestoreReceivedText(content.Length);
            }
            SendButton.IsEnabled = _activeStreamId != Guid.Empty;
            if (_streamActivityPanel != null)
                foreach (ToolActivity activity in tools)
                {
                    if (!_streamToolRows.TryGetValue(activity.Id, out Tuple<TextBlock, TextBlock> row))
                    {
                        FlushStreamProgress(activity.ContentOffset);
                        row = AppendToolRow(_streamActivityPanel, ref _streamToolGroup, activity, _expandedStreamToolGroups);
                        _streamToolRows[activity.Id] = row;
                    }
                    row.Item1.Text = UiText.T(ChatPresentationPolicy.ToolLabel(activity.Tool)) + " · " + UiText.T(ChatPresentationPolicy.ToolStatus(activity.Status));
                    row.Item2.Text = DescribeToolActivity(activity);
                }
            RenderResearchProgress();
            RenderStreamContent(restoreReceived);
            ScheduleStreamRender();
        }

        private Task FinishObservingTurnAsync(ChatPage owner)
        {
            return _observedTurnCompletion ?? (_observedTurnCompletion = FinishObservedTurnCoreAsync(owner));
        }

        private async Task FinishObservedTurnCoreAsync(ChatPage owner)
        {
            Task saved = _observedTurnSaved ?? owner._ownedTurnSaved?.Task;
            if (saved != null) await saved;
            if (_isNavigatedAway || _observedStreamOwner != owner || !IsOwnedChatScopeCurrent()) return;
            _observedStreamOwner = null;
            _observedTurnSaved = null;
            _isStreaming = false;
            _activeStreamId = Guid.Empty;
            ClearStreamState(true);
            var messages = SessionMessageCache.CloneMessages(owner._messages);
            if (messages.Count > 0) RememberExpandedToolGroups(messages[messages.Count - 1]);
            DisplaySessionMessages(messages, preserveScrollPosition: true);
            InputTextBox.IsEnabled = true;
            SendButton.Content = "\uE724";
            SendButton.IsEnabled = true;
            SetCurrentChatRefreshEnabled(true);
            RestoreStableChatPageCache();
        }

        private void CompleteOwnedChatTurn()
        {
            if (_observedStreamOwner != null) return;
            _ownedTurnSaved?.TrySetResult(true);
            var live = LiveTurns.GetValue(Dispatcher, ignored => new Dictionary<string, WeakReference<ChatPage>>(StringComparer.Ordinal));
            if (live.TryGetValue(LiveTurnKey, out WeakReference<ChatPage> reference) &&
                reference.TryGetTarget(out ChatPage owner) && ReferenceEquals(owner, this)) live.Remove(LiveTurnKey);
        }

        private void DetachObservedTurn()
        {
            if (_observedStreamOwner == null) return;
            _observedStreamOwner = null;
            _observedTurnSaved = null;
            _observedTurnCompletion = null;
            _isStreaming = false;
            _activeStreamId = Guid.Empty;
        }

        partial void RegisterLiveTurn()
        {
            if (_ownedTurnSaved == null || _ownedTurnSaved.Task.IsCompleted)
                _ownedTurnSaved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!string.IsNullOrWhiteSpace(_sessionId))
            {
                var live = LiveTurns.GetValue(Dispatcher, ignored => new Dictionary<string, WeakReference<ChatPage>>(StringComparer.Ordinal));
                var expired = new List<string>();
                foreach (var entry in live)
                    if (!entry.Value.TryGetTarget(out ChatPage page) || page._ownedTurnSaved == null || page._ownedTurnSaved.Task.IsCompleted) expired.Add(entry.Key);
                foreach (string key in expired) live.Remove(key);
                live[LiveTurnKey] = new WeakReference<ChatPage>(this);
            }
        }
    }
}
