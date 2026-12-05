using System;
using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class MainPage
    {
        private readonly Dictionary<string, List<FrameworkElement>> _sidebarRows = new Dictionary<string, List<FrameworkElement>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Tuple<Ellipse, TextBlock>>> _sidebarUnread = new Dictionary<string, List<Tuple<Ellipse, TextBlock>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, FolderVisualState> _folderVisuals = new Dictionary<string, FolderVisualState>(StringComparer.Ordinal);
        private readonly Dictionary<FrameworkElement, object> _sidebarRowOwners = new Dictionary<FrameworkElement, object>();
        private readonly Dictionary<Tuple<Ellipse, TextBlock>, object> _sidebarUnreadOwners = new Dictionary<Tuple<Ellipse, TextBlock>, object>();
        private string _selectedSidebarSessionId;
        private bool _folderCacheSavePending;

        private sealed class FolderVisualState
        {
            internal Border Body;
            internal FontIcon Chevron;
            internal ChatFolder Folder;
            internal IList<SessionInfo> Sessions;
            internal bool Populated;
            internal int PopulationVersion;
        }

        private void RegisterSidebarRow(string sessionId, FrameworkElement row, object owner = null)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            List<FrameworkElement> rows;
            if (!_sidebarRows.TryGetValue(sessionId, out rows)) _sidebarRows[sessionId] = rows = new List<FrameworkElement>();
            rows.Add(row);
            _sidebarRowOwners[row] = owner;
            row.PointerEntered += (sender, args) => PrefetchSidebarSession(sessionId);
            row.AddHandler(UIElement.PointerPressedEvent, new Windows.UI.Xaml.Input.PointerEventHandler(
                (sender, args) => PrefetchSidebarSession(sessionId)), true);
        }

        private void PrefetchSidebarSession(string sessionId)
        {
            if (_isNavigatedAway || sessionId == _activeSessionId) return;
            if (CustomLocalChatService.IsLocalSessionId(sessionId))
            {
                _ = CustomLocalChatService.Instance.PrefetchMessagesAsync(sessionId);
                return;
            }
            SessionInfo session = _sessions.Find(item => item.Id == sessionId);
            _ = ChatService.Instance.PrefetchSessionAsync(sessionId,
                session?.SessionKind == ChatService.ImportedOfficialSessionKind);
        }

        private void RegisterUnreadIndicator(string sessionId, Ellipse indicator, TextBlock title, object owner = null)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            List<Tuple<Ellipse, TextBlock>> rows;
            if (!_sidebarUnread.TryGetValue(sessionId, out rows)) _sidebarUnread[sessionId] = rows = new List<Tuple<Ellipse, TextBlock>>();
            var row = Tuple.Create(indicator, title);
            rows.Add(row);
            _sidebarUnreadOwners[row] = owner;
        }

        private void ClearSidebarIndexesForOwner(object owner)
        {
            var emptyKeys = new List<string>();
            foreach (var entry in _sidebarRows)
            {
                entry.Value.RemoveAll(row =>
                {
                    object rowOwner;
                    if (!_sidebarRowOwners.TryGetValue(row, out rowOwner) || !ReferenceEquals(rowOwner, owner)) return false;
                    _sidebarRowOwners.Remove(row);
                    return true;
                });
                if (entry.Value.Count == 0) emptyKeys.Add(entry.Key);
            }
            foreach (string key in emptyKeys) _sidebarRows.Remove(key);

            emptyKeys.Clear();
            foreach (var entry in _sidebarUnread)
            {
                entry.Value.RemoveAll(row =>
                {
                    object rowOwner;
                    if (!_sidebarUnreadOwners.TryGetValue(row, out rowOwner) || !ReferenceEquals(rowOwner, owner)) return false;
                    _sidebarUnreadOwners.Remove(row);
                    return true;
                });
                if (entry.Value.Count == 0) emptyKeys.Add(entry.Key);
            }
            foreach (string key in emptyKeys) _sidebarUnread.Remove(key);
        }

        private void RefreshUnreadRows(string sessionId)
        {
            if (UiStyleService.IsMdl2)
            {
                RefreshMdl2UnreadSession(sessionId);
                return;
            }
            List<Tuple<Ellipse, TextBlock>> rows;
            if (string.IsNullOrEmpty(sessionId) || !_sidebarUnread.TryGetValue(sessionId, out rows)) return;
            bool unread = ServerConfig.GetReplyUnreadBadgeEnabled() && ReplyNotificationService.IsReplyUnread(sessionId);
            foreach (var pair in rows)
            {
                pair.Item1.Visibility = unread ? Visibility.Visible : Visibility.Collapsed;
                pair.Item2.Margin = unread ? new Thickness(0) : new Thickness(8, 0, 0, 0);
            }
        }

        private void RefreshSelectedSidebarRows(string sessionId)
        {
            List<FrameworkElement> rows;
            if (string.IsNullOrEmpty(sessionId) || !_sidebarRows.TryGetValue(sessionId, out rows)) return;
            foreach (var row in rows)
            {
                var session = row.Tag as SessionInfo;
                if (session == null) continue;
                Brush background = GetSessionBackground(session, false);
                if (row is Border border) border.Background = background;
                else if (row is Control control) control.Background = background;
            }
        }

        private void RegisterFolderVisual(ChatFolder folder, FontIcon chevron, Border body, IList<SessionInfo> sessions)
        {
            var state = new FolderVisualState { Folder = folder, Chevron = chevron, Body = body, Sessions = sessions };
            _folderVisuals[folder.Id] = state;
            UpdateFolderVisual(state, false);
        }

        private void UpdateFolderVisual(FolderVisualState state, bool animate)
        {
            bool expanded = state.Folder.IsExpanded;
            state.Chevron.Glyph = expanded ? "\uE70D" : "\uE76C";
            if (state.Body.Child == null) state.Body.Child = new StackPanel();
            state.Body.Visibility = expanded && state.Sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (expanded && _areFoldersExpanded && !state.Populated)
            {
                int version = ++state.PopulationVersion;
                var panel = state.Body.Child as StackPanel;
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low,
                    () => PopulateFolderVisual(state, panel, panel == null ? 0 : panel.Children.Count, version));
            }
            else if (!expanded)
            {
                state.PopulationVersion++;
            }
            if (animate && state.Body.Visibility == Visibility.Visible) AnimateFolderConversationExpansion(state.Body);
        }

        private void PopulateFolderVisual(FolderVisualState state, StackPanel panel, int nextIndex, int version)
        {
            if (panel == null || state.PopulationVersion != version || !state.Folder.IsExpanded || !_areFoldersExpanded || _isNavigatedAway) return;
            var budget = System.Diagnostics.Stopwatch.StartNew();
            int end = Math.Min(nextIndex + 8, state.Sessions.Count);
            while (nextIndex < end)
            {
                var row = CreateFolderSessionControl(state.Sessions[nextIndex++]);
                panel.Children.Add(row);
                ApplySidebarTextSizes(row, GetSidebarMenuFontScale());
                if (budget.ElapsedMilliseconds >= 8) break;
            }
            if (nextIndex >= state.Sessions.Count)
            {
                state.Populated = true;
                return;
            }
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low,
                () => PopulateFolderVisual(state, panel, nextIndex, version));
        }

        private void UpdateTopLevelSection(UIElement content, FontIcon chevron, bool expanded)
        {
            content.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = expanded ? "\uE70D" : "\uE76C";
            if (expanded) AnimateTopLevelSectionExpansion(content);
        }

        private async void ScheduleFolderCacheSave()
        {
            if (_folderCacheSavePending) return;
            _folderCacheSavePending = true;
            string scope = ServerConfig.GetCacheScope();
            try
            {
                await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
                {
                    if (!_isNavigatedAway && string.Equals(scope, ServerConfig.GetCacheScope(), StringComparison.Ordinal))
                        ChatFolderService.Instance.SaveFoldersToCache(_folders);
                });
            }
            catch (Exception error) { DiagnosticLog.Write("sessions", "folder-cache-save-failed", 0, error.HResult); }
            finally { _folderCacheSavePending = false; }
        }
    }
}
