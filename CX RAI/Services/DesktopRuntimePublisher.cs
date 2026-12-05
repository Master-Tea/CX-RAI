using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using CXDesktop;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class DesktopRuntimePublisher
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static volatile bool _credentialsChanging;
        private static DesktopRuntimeStore Store => new DesktopRuntimeStore(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "CommandBridge"));

        internal static void Revoke()
        {
            if (!CommandBridgeService.IsSupported) return;
            _credentialsChanging = true;
            Store.Revoke();
        }

        internal static void Changed()
        {
            if (!CommandBridgeService.IsSupported) return;
            Store.Revoke();
            _ = PublishAsync();
        }

        internal static void CredentialsChanged()
        {
            _credentialsChanging = false;
            Changed();
        }

        internal static Task<IDisposable> LockRefreshAsync()
        { return CommandBridgeService.IsSupported ? Store.LockRefreshAsync(CancellationToken.None) : Task.FromResult<IDisposable>(null); }

        internal static async Task<string> ReadRefreshedTokenAsync(string origin, string account, string token)
        {
            if (!CommandBridgeService.IsSupported) return null;
            DesktopRuntimeConfig config;
            try { config = await Store.ReadAsync(); } catch { return null; }
            return config != null && config.Origin == origin && config.Account == account && CXRemote.RemoteCredentialPolicy.SameSession(token, config.Token) ? config.Token : null;
        }

        internal static async Task PublishAsync(bool refreshLockHeld = false)
        {
            if (!CommandBridgeService.IsSupported || _credentialsChanging) return;
            string revision = Store.Revision ?? Store.Revoke();
            using (var identity = new HttpRequestMessage(HttpMethod.Get, ServerConfig.GetServerUrl()))
            {
                ClientIdentity.AddHeaders(identity);
                var config = new DesktopRuntimeConfig
                {
                    Revision = revision, Origin = ServerConfig.GetServerUrl(), Account = ServerConfig.GetEmail(),
                    Token = ServerConfig.GetToken(), Headers = identity.Headers.ToDictionary(header => header.Key, header => string.Join(", ", header.Value)),
                    UiLanguage = UiText.CurrentLanguage == "en" ? "en-US" : UiText.CurrentLanguage == "zh-Hant" ? "zh-TW" : "zh-CN",
                    KeepRunning = ServerConfig.GetKeepRunningAfterMainWindowClose(),
                    Explain = ServerConfig.GetSelectionExplainEnabled(), Translate = ServerConfig.GetSelectionTranslateEnabled(),
                    PetEnabled = ServerConfig.GetPetEnabled(), ChatterFrequency = ServerConfig.GetPetChatterFrequency(),
                    Quotes = PetChatterService.LocalQuotes, TranslationSession = ServerConfig.GetTranslationSessionId()
                };
                using (refreshLockHeld ? null : await Store.LockRefreshAsync(CancellationToken.None))
                {
                    await Gate.WaitAsync();
                    try
                    {
                        // SameSession also requires saved iat/exp not to predate the foreground token.
                        DesktopRuntimeConfig saved = null;
                        try { saved = await Store.ReadAsync(true); } catch { }
                        if (saved != null && config.Origin == saved.Origin && config.Account == saved.Account &&
                            CXRemote.RemoteCredentialPolicy.SameSession(config.Token, saved.Token)) config.Token = saved.Token;
                        if (!_credentialsChanging && Store.IsCurrent(config)) await Store.SaveAsync(config);
                    }
                    catch (Exception ex) { DiagnosticLog.Write("desktop", "settings-publish-failed", status: ex.HResult); }
                    finally { Gate.Release(); }
                }
            }
        }
    }
}
