using System;
using CX_RAI.Models;
using Windows.UI.Xaml.Navigation;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private string _streamOriginScope;
        partial void RegisterLiveTurn();

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            // A running request owns its buffers and cannot enter Frame's type cache.
            if (_isSending || (_isStreaming && _activeStreamId != Guid.Empty))
                NavigationCacheMode = NavigationCacheMode.Disabled;
            base.OnNavigatingFrom(e);
        }

        private void BeginOwnedChatTurn()
        {
            if (_streamOriginScope == null)
                _streamOriginScope = ServerConfig.GetCacheScope();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            RegisterLiveTurn();
        }

        private bool IsOwnedChatScopeCurrent()
        {
            return _streamOriginScope == null || string.Equals(_streamOriginScope,
                ServerConfig.GetCacheScope(), StringComparison.Ordinal);
        }

        private void RestoreStableChatPageCache()
        {
            if (!_isNavigatedAway && !_isSending && !_isStreaming && IsOwnedChatScopeCurrent())
            {
                NavigationCacheMode = NavigationCacheMode.Enabled;
                _streamOriginScope = null;
            }
        }
    }
}