using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CXDesktop;
using CXRAIHelper;

namespace CXRAIHelper
{
    static class HelperUiText { public static string T(string text) { return text; } }
    static class SelectionHookService { public static string LanguageName(string code) { return code; } }
    static class DesktopPet
    {
        internal static bool IsBusy = false;
        internal static readonly List<string> Bubbles = new List<string>();
        internal static void ShowBubble(string text) { Bubbles.Add(text); }
    }
}

sealed class PendingStream : Stream
{
    readonly TaskCompletionSource<bool> disposed = new TaskCompletionSource<bool>();
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
    { await disposed.Task; throw new ObjectDisposedException("cancelled fixture"); }
    protected override void Dispose(bool disposing) { disposed.TrySetResult(true); base.Dispose(disposing); }
    public override int Read(byte[] b, int o, int c) { disposed.Task.GetAwaiter().GetResult(); throw new ObjectDisposedException("cancelled fixture"); }
    public override bool CanRead => true; public override bool CanWrite => false; public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); } public override void SetLength(long n) { throw new NotSupportedException(); }
    public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); } public override void Flush() { }
}

sealed class FixtureHttp : HttpMessageHandler
{
    internal readonly Queue<HttpResponseMessage> Responses = new Queue<HttpResponseMessage>();
    internal readonly List<string> Requests = new List<string>();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Headers.Authorization?.Parameter != "SYNTHETIC_TOKEN") throw new Exception("Missing protected authorization");
        if (!request.Headers.Contains("X-RAI-Client-Key")) throw new Exception("Missing software client identity");
        Requests.Add(request.Method + " " + request.RequestUri.AbsolutePath + " " + (request.Content == null ? "" : await request.Content.ReadAsStringAsync()));
        if (Responses.Count == 0) throw new Exception("Unexpected fixture HTTP call");
        return Responses.Dequeue();
    }
    internal void Reply(string text, HttpStatusCode status = HttpStatusCode.OK)
    { Responses.Enqueue(new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8) }); }
}

static class DesktopRuntimeHarness
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static DesktopRuntimeConfig Config(DesktopRuntimeStore store)
    {
        return new DesktopRuntimeConfig
        {
            Revision = store.Revoke(), Origin = "https://fixture.invalid", Account = "fixture@example.invalid", Token = "SYNTHETIC_TOKEN",
            Headers = new Dictionary<string, string> { { "X-RAI-Client-Key", "SYNTHETIC_CLIENT" } }, KeepRunning = true,
            Explain = true, Translate = true, PetEnabled = true, ChatterFrequency = "local", Quotes = new[] { "LOCAL_FIXTURE" }, UiLanguage = "zh-CN"
        };
    }
    static async Task Until(Func<bool> condition)
    { var end = DateTime.UtcNow.AddSeconds(5); while (!condition()) { if (DateTime.UtcNow > end) throw new Exception("Fixture transition timed out"); await Task.Delay(20); } }
    static async Task Publish(DesktopRuntimeStore store, Action<DesktopRuntimeConfig> change = null)
    {
        var config = Config(store); change?.Invoke(config); await store.SaveAsync(config);
        await Until(() => ((DesktopRuntimeConfig)typeof(DesktopRuntime).GetField("_config", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))?.Revision == config.Revision);
    }
    static async Task Protection(string directory, bool write)
    {
        var store = new DesktopRuntimeStore(directory);
        if (write)
        {
            var config = Config(store); await store.SaveAsync(config);
            Check((await store.ReadAsync()).Token == "SYNTHETIC_TOKEN", "LOCAL=user same-user roundtrip failed");
        }
        else
        {
            Check((await store.ReadAsync()).Token == "SYNTHETIC_TOKEN", "Separate helper process failed to decrypt UWP-format snapshot");
            string path = Path.Combine(directory, DesktopRuntimeStore.FileName);
            byte[] encrypted = File.ReadAllBytes(path);
            Check(!Encoding.UTF8.GetString(encrypted).Contains("SYNTHETIC_TOKEN"), "Token was persisted as plaintext");
            store.Revoke(); Check(await store.ReadAsync() == null, "Revision revoke did not fail closed");
            var old = Config(store); var current = Config(store); await store.SaveAsync(current); await store.SaveAsync(old);
            Check((await store.ReadAsync()).Revision == current.Revision, "Stale pending save overwrote current authorization");
            encrypted = File.ReadAllBytes(path); encrypted[encrypted.Length / 2] ^= 1; File.WriteAllBytes(path, encrypted);
            bool rejected = false; try { await store.ReadAsync(); } catch { rejected = true; }
            Check(rejected, "Tampered encrypted authorization was accepted");
            File.WriteAllBytes(path, new byte[131073]);
            rejected = false; try { await store.ReadAsync(); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Oversize encrypted settings were not bounded before decryption");
        }
        Console.WriteLine("PASS: " + checks + " real Windows LOCAL=user protection, cross-process read, revocation and tamper assertions");
    }
    static async Task Sharing(string directory)
    {
        var store = new DesktopRuntimeStore(directory);
        var config = Config(store);
        await store.SaveAsync(config);
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            for (int i = 0; i < 20; i++)
                if ((await store.ReadAsync()).Revision != config.Revision) throw new Exception("Concurrent read lost the current protected authorization");
        })).ToArray();
        var writer = Task.Run(async () => { for (int i = 0; i < 20; i++) await store.SaveAsync(config); });
        var concurrent = Task.WhenAll(readers.Concat(new[] { writer }));
        if (await Task.WhenAny(concurrent, Task.Delay(30000)) != concurrent) throw new Exception("Concurrent protected-store read/replacement stalled");
        await concurrent;
        Check((await store.ReadAsync()).Revision == config.Revision, "Concurrent publication lost the protected settings");
        Console.WriteLine("PASS: 20 protected saves and 80 concurrent production-store reads");
    }
    internal static string Token(string session, long issued, long expires)
    {
        string claims = "{\"type\":\"user_session\",\"iss\":\"rai\",\"aud\":\"rai-user-api\",\"sub\":\"fixture-user\",\"sid\":\"" + session + "\",\"sv\":1,\"auth_time\":1700000000,\"iat\":" + issued + ",\"exp\":" + expires + "}";
        return "TEST." + Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".TEST_NOT_SIGNED";
    }
    static void RefreshWith(Func<DesktopRuntimeConfig, CancellationToken, Task<string>> exchange)
    { typeof(DesktopRuntime).GetField("RefreshExchange", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, exchange); }
    static async Task Refresh(DesktopRuntimeStore store)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string before = Token("fixture_session_123456", now - 800, now + 30), after = Token("fixture_session_123456", now, now + 900);
        await Publish(store, config => config.Token = before);
        var expected = await store.ReadAsync();
        int exchanges = 0;
        RefreshWith(async (config, token) => { Interlocked.Increment(ref exchanges); await Task.Delay(100, token); return after; });
        var refreshed = await Task.WhenAll(DesktopRuntime.RefreshCredentialAsync(expected, false, CancellationToken.None), DesktopRuntime.RefreshCredentialAsync(expected, false, CancellationToken.None));
        Check(exchanges == 1 && refreshed.All(config => config.Token == after) && (await store.ReadAsync()).Token == after, "Concurrent requests rotated the cookie twice or failed to persist its new access token");
        RefreshWith((config, token) => Task.FromResult(Token("different_session_1234", now, now + 900)));
        bool refused = false;
        try { await DesktopRuntime.RefreshCredentialAsync(refreshed[0], true, CancellationToken.None); } catch (InvalidOperationException) { refused = true; }
        Check(refused && (await store.ReadAsync()).Token == after, "Refresh switched login sessions or overwrote the authorized token");
        var pending = new TaskCompletionSource<string>();
        RefreshWith((config, token) => pending.Task);
        var revoked = DesktopRuntime.RefreshCredentialAsync(refreshed[0], true, CancellationToken.None);
        await Task.Delay(100); store.Revoke(); pending.SetResult(after);
        refused = false;
        try { await revoked; } catch (OperationCanceledException) { refused = true; }
        Check(refused && await store.ReadAsync() == null, "A late cookie response resurrected signed-out credentials");
        RefreshWith((config, token) => { throw new InvalidOperationException(DesktopRuntime.LoginMessage); });
    }
    static async Task Runtime(string directory)
    {
        var store = new DesktopRuntimeStore(directory);
        var handler = new FixtureHttp();
        typeof(DesktopRuntime).GetField("Http", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, new HttpClient(handler));
        RefreshWith((config, token) => { throw new InvalidOperationException(DesktopRuntime.LoginMessage); });
        DesktopRuntime.Start(directory);
        try
        {
            await Publish(store);
            handler.Reply("data: {\"type\":\"content\",\"delta\":\"EXPLANATION\"}\n\ndata: {\"type\":\"done\",\"degraded\":false}\n\n");
            string partial = null;
            var result = await DesktopRuntime.SelectAsync("explain", "fixture text", "auto", "en", text => partial = text, CancellationToken.None);
            Check(result.Success && result.Content == "EXPLANATION" && partial == result.Content, "Helper cannot stream a selection without any UWP owner/dispatcher");
            Check(handler.Requests.Single().StartsWith("POST /api/selection-explanations/stream "), "Selection used the wrong endpoint");
            await DesktopRuntime.TickAsync(DateTime.UtcNow.AddHours(1));
            Check(DesktopPet.Bubbles.SequenceEqual(new[] { "LOCAL_FIXTURE" }), "Local chatter was not scheduled by the independent helper");
            await Publish(store, config => config.ChatterFrequency = "ai");
            handler.Reply("{\"text\":\"AI_FIXTURE\"}");
            await DesktopRuntime.TickAsync(DateTime.UtcNow.AddHours(2));
            Check(DesktopPet.Bubbles.Last() == "AI_FIXTURE" && handler.Requests.Last().StartsWith("GET /api/pet/chitchat "), "AI chatter still depends on UWP work");
            int calls = handler.Requests.Count, bubbles = DesktopPet.Bubbles.Count;
            await Publish(store, config => { config.Explain = false; config.PetEnabled = false; });
            result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            await DesktopRuntime.TickAsync(DateTime.UtcNow.AddHours(3));
            Check(!result.Success && handler.Requests.Count == calls && DesktopPet.Bubbles.Count == bubbles, "Disabled features performed requests or showed a bubble");
            await Publish(store, config => config.ChatterFrequency = "off");
            await DesktopRuntime.TickAsync(DateTime.UtcNow.AddHours(4));
            Check(handler.Requests.Count == calls && DesktopPet.Bubbles.Count == bubbles, "Off frequency generated chatter");
            handler.Reply("{}", HttpStatusCode.Unauthorized);
            result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            Check(!result.Success && result.Error == DesktopRuntime.LoginMessage && handler.Requests.Count == calls + 1, "401 must give a login message without replaying a request");
            handler.Reply("{\"pinned\":[],\"sessions\":[]}"); handler.Reply("{\"sessionId\":\"translation-fixture\"}"); handler.Reply("{\"success\":true}");
            handler.Reply("data: {\"type\":\"reasoning\",\"content\":\"IGNORE\"}\n\ndata: {\"type\":\"content\",\"content\":\"TRANSLATION\"}\n\ndata: [DONE]\n\n");
            handler.Reply("{\"success\":true}");
            result = await DesktopRuntime.SelectAsync("translate", "fixture", "auto", "zh-CN", null, CancellationToken.None);
            Check(result.Success && result.Content == "TRANSLATION", "Helper translation did not complete its own saved-session flow");
            Check(handler.Requests.Any(r => r.Contains("\"client_file_execution\":false")) && handler.Requests.Any(r => r.StartsWith("POST /api/sessions/translation-fixture/pin ")) && handler.Requests.Last().StartsWith("PUT /api/sessions/translation-fixture "), "Translation must pin its session, preserve its title and expose no file execution");
            handler.Reply("{}", HttpStatusCode.NotFound);
            handler.Reply("{\"pinned\":[{\"id\":\"translation-fixture\",\"title\":\"划词翻译\"}],\"sessions\":[]}");
            handler.Reply("{\"sessionId\":\"replacement-fixture\"}"); handler.Reply("{}", HttpStatusCode.Forbidden);
            handler.Reply("data: {\"type\":\"content\",\"content\":\"RECOVERED\"}\n\ndata: [DONE]\n\n"); handler.Reply("{}");
            result = await DesktopRuntime.SelectAsync("translate", "fixture", "auto", "zh-CN", null, CancellationToken.None);
            Check(result.Success && result.Content == "RECOVERED" && handler.Requests.Any(r => r.Contains("\"sessionId\":\"replacement-fixture\"")), "Deleted translation session was not rebuilt once, or a failed pin prevented translation");
            handler.Reply("data: {\"type\":\"content\",\"content\":\"PARTIAL_TRANSLATION\"}\n\ndata: {\"type\":\"stream_warning\",\"message\":\"PRIVATE_PROVIDER_BODY_FIXTURE\"}\n\ndata: {\"type\":\"done\",\"degraded\":true}\n\n");
            calls = handler.Requests.Count;
            result = await DesktopRuntime.SelectAsync("translate", "fixture", "auto", "zh-CN", text => partial = text, CancellationToken.None);
            Check(!result.Success && result.Content == "PARTIAL_TRANSLATION" && partial == result.Content && result.Error == "生成未完成", "Degraded translation lost its partial content, exposed a provider message, or was falsely reported complete");
            Check(handler.Requests.Count == calls + 1, "An incomplete translation replayed its request or performed follow-up work");
            foreach (string terminal in new[]
            {
                "{\"type\":\"done\",\"degraded\":true}",
                "{\"type\":\"stream_warning\",\"message\":\"PRIVATE_PROVIDER_BODY_FIXTURE\"}\n\ndata: {\"type\":\"done\",\"degraded\":false}",
                "{\"type\":\"error\",\"error\":\"PRIVATE_PROVIDER_BODY_FIXTURE\"}"
            })
            {
                handler.Reply("data: {\"type\":\"content\",\"content\":\"PARTIAL\"}\n\ndata: " + terminal + "\n\n");
                result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
                Check(!result.Success && result.Content == "PARTIAL" && result.Error == "生成未完成", "Incomplete SSE outcome lost partial text, exposed upstream details, or was reported complete");
            }
            handler.Reply("data: {\"type\":\"error\",\"message\":\"PRIVATE_PROVIDER_BODY_FIXTURE\"}\n\n");
            result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            Check(!result.Success && string.IsNullOrEmpty(result.Content) && result.Error == "生成未完成", "An empty SSE error showed content or exposed upstream details");
            handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PendingStream()) });
            calls = handler.Requests.Count;
            var pending = DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            await Until(() => handler.Requests.Count > calls);
            store.Revoke();
            await Until(() => pending.IsCompleted);
            var cancelled = await pending;
            Check(!cancelled.Success && string.IsNullOrEmpty(cancelled.Content), "Revocation did not cancel an already open stream without displaying content");
            calls = handler.Requests.Count;
            result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            await DesktopRuntime.TickAsync(DateTime.UtcNow.AddHours(5));
            Check(!result.Success && handler.Requests.Count == calls && DesktopRuntime.KeepAlive, "Revoked credentials were used, or an authentication change cleared the protected keep-running preference");
            await Publish(store, config => config.KeepRunning = false);
            Check(!DesktopRuntime.KeepAlive, "A protected keep-running opt-out did not stop independent residency");
            await Publish(store); handler.Reply("data: {\"type\":\"content\",\"delta\":\"PARTIAL\"}\n\n");
            result = await DesktopRuntime.SelectAsync("explain", "fixture", "auto", "en", null, CancellationToken.None);
            Check(!result.Success && result.Content == "PARTIAL" && result.Error == "生成未完成", "Interrupted selection stream lost partial content or was falsely reported complete");
            await Refresh(store);
            Console.WriteLine("PASS: " + checks + " production helper assertions for independent selection, translation, chatter, settings, 401, cancellation and revoke");
        }
        finally { DesktopRuntime.Stop(); }
    }
    static int Main(string[] args)
    {
        try
        {
            Directory.CreateDirectory(args[1]);
            if (args[0] == "runtime") Runtime(args[1]).GetAwaiter().GetResult();
            else if (args[0] == "sharing") Sharing(args[1]).GetAwaiter().GetResult();
            else if (args[0] == "publisher") DesktopPublisherFixture.Run(args[1]).GetAwaiter().GetResult();
            else Protection(args[1], args[0] == "write").GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
