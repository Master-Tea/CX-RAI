using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CXDesktop;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Models
{
    static class ServerConfig
    {
        internal static string Origin = "https://publisher.invalid", Account = "fixture@publisher.invalid", Token;
        public static string GetServerUrl() => Origin;
        public static string GetEmail() => Account;
        public static string GetToken() => Token;
        public static bool GetKeepRunningAfterMainWindowClose() => true;
        public static bool GetSelectionExplainEnabled() => true;
        public static bool GetSelectionTranslateEnabled() => true;
        public static bool GetPetEnabled() => true;
        public static string GetPetChatterFrequency() => "local";
        public static string GetTranslationSessionId() => null;
    }
}
namespace CX_RAI.Services
{
    static class CommandBridgeService { public static bool IsSupported => true; }
    static class ClientIdentity { public static void AddHeaders(HttpRequestMessage request) { request.Headers.TryAddWithoutValidation("X-RAI-Client-Key", "SYNTHETIC_CLIENT"); } }
    static class UiText { public static string CurrentLanguage => "en"; }
    static class PetChatterService { public static string[] LocalQuotes => new[] { "LOCAL_FIXTURE" }; }
    static class DiagnosticLog { public static void Write(string area, string action, int status) { } }
}

static class DesktopPublisherFixture
{
    internal static string DirectoryPath;
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    internal static async Task Run(string directory)
    {
        DirectoryPath = directory;
        var store = new DesktopRuntimeStore(directory);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string old = DesktopRuntimeHarness.Token("publisher_session_1234", now - 800, now + 30);
        string helperNew = DesktopRuntimeHarness.Token("publisher_session_1234", now, now + 900);
        string uwpNew = DesktopRuntimeHarness.Token("publisher_session_1234", now + 10, now + 910);
        ServerConfig.Token = old;
        await DesktopRuntimePublisher.PublishAsync();
        var config = await store.ReadAsync(); config.Token = helperNew; await store.SaveAsync(config);
        await DesktopRuntimePublisher.PublishAsync();
        Check((await store.ReadAsync()).Token == helperNew, "Foreground startup rolled back the helper's newer access token");
        ServerConfig.Token = uwpNew;
        await DesktopRuntimePublisher.PublishAsync();
        Check((await store.ReadAsync()).Token == uwpNew, "Publishing a newer UWP renewal restored an older helper access token");
        Check(await DesktopRuntimePublisher.ReadRefreshedTokenAsync(ServerConfig.Origin, ServerConfig.Account, old) == uwpNew, "UWP could not adopt a newer same-session protected token");
        Check(await DesktopRuntimePublisher.ReadRefreshedTokenAsync("https://other.invalid", ServerConfig.Account, old) == null &&
            await DesktopRuntimePublisher.ReadRefreshedTokenAsync(ServerConfig.Origin, "other@fixture.invalid", old) == null, "Refresh credentials crossed an origin or account boundary");
        Task stale;
        using (await store.LockRefreshAsync(CancellationToken.None))
        {
            stale = DesktopRuntimePublisher.PublishAsync();
            DesktopRuntimePublisher.Revoke();
            ServerConfig.Account = "next@publisher.invalid";
            ServerConfig.Token = DesktopRuntimeHarness.Token("another_session_12345", now, now + 900);
            DesktopRuntimePublisher.Changed();
        }
        await stale;
        await DesktopRuntimePublisher.PublishAsync();
        Check(await store.ReadAsync() == null, "A queued settings publication resurrected credentials after sign-out or account change");
        DesktopRuntimePublisher.CredentialsChanged();
        await DesktopRuntimePublisher.PublishAsync();
        config = await store.ReadAsync();
        Check(config.Account == ServerConfig.Account && config.Token == ServerConfig.Token, "A new login did not publish its own protected authorization");
        Console.WriteLine("PASS: " + checks + " production publisher assertions for both token directions, identity boundaries, queued publication and sign-out");
    }
}
