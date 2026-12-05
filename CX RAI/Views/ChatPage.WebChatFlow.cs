using System;
using CX_RAI.Models;
using CX_RAI.Services;
using Newtonsoft.Json;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.System;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private static bool _openingWebChatFlow;

        private async void OpenWebChatFlow()
        {
            if (_isNavigatedAway || _openingWebChatFlow) return;
            _openingWebChatFlow = true;
            StorageFile request = null;
            try
            {
                bool cloudConversation = string.Equals(ServerConfig.GetServerUrl().TrimEnd('/'), ServerConfig.DefaultServerUrl, StringComparison.OrdinalIgnoreCase) &&
                    !_isCustomLocalChat && !IsImportedOfficialSession() && (!_isTemporaryChat || _sessionKind == "temporary_saved");
                string sessionId = cloudConversation ? _sessionId ?? "" : "";
                string account = cloudConversation ? ServerConfig.GetEmail() ?? "" : "";
                if (!DeviceCompatibilityService.SupportsFullTrustProcess)
                {
                    await Launcher.LaunchUriAsync(new Uri(ServerConfig.DefaultServerUrl));
                    return;
                }

                request = await ApplicationData.Current.LocalCacheFolder.CreateFileAsync("chatflow-request.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(request, JsonConvert.SerializeObject(new[] { sessionId, account }));
                await FullTrustProcessLauncher.LaunchFullTrustProcessForAppAsync("ChatFlow");
            }
            catch (Exception)
            {
                if (request != null) await request.DeleteAsync();
                ShowModeSwitchHint(UiText.Get("无法打开 ChatFlow", "Could not open ChatFlow", "無法開啟 ChatFlow"));
            }
            finally { _openingWebChatFlow = false; }
        }
    }
}
