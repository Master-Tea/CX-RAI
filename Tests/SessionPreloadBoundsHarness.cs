using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Services;
using Newtonsoft.Json;

// Only platform/account/diagnostic plumbing is substituted. Production cache
// services, the shared API request helper and models compile unchanged here.
namespace System
{
    public static class HarnessTaskExtensions
    {
        public static Task<T> AsTask<T>(this Task<T> value) { return value; }
        public static Task AsTask(this Task value) { return value; }
    }
}

namespace Windows.Storage
{
    public enum NameCollisionOption { ReplaceExisting }
    public sealed class BasicProperties { public ulong Size; }
    public sealed class StorageFile
    {
        public string Path;
        public static Task<StorageFile> GetFileFromPathAsync(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException();
            return Task.FromResult(new StorageFile { Path = path });
        }
        public Task RenameAsync(string name, NameCollisionOption collision)
        {
            string destination = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path), name);
            if (File.Exists(destination)) File.Replace(Path, destination, null);
            else File.Move(Path, destination);
            return Task.CompletedTask;
        }
        public Task<BasicProperties> GetBasicPropertiesAsync()
        {
            return Task.FromResult(new BasicProperties { Size = (ulong)new FileInfo(Path).Length });
        }
    }
    public sealed class StorageFolder
    {
        public string Path;
        public Task<StorageFolder> GetFolderAsync(string name)
        {
            string child = System.IO.Path.Combine(Path, name);
            if (!Directory.Exists(child)) throw new DirectoryNotFoundException();
            return Task.FromResult(new StorageFolder { Path = child });
        }
        public Task<StorageFile> GetFileAsync(string name)
        {
            return StorageFile.GetFileFromPathAsync(System.IO.Path.Combine(Path, name));
        }
    }
    public sealed class ApplicationData
    {
        public static readonly ApplicationData Current = new ApplicationData();
        public readonly StorageFolder LocalCacheFolder = new StorageFolder();
    }
    public static class FileIO
    {
        public static Task<string> ReadTextAsync(StorageFile file) { return Task.FromResult(File.ReadAllText(file.Path)); }
    }
}

namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        public static volatile string Scope;
        public static int AuthGeneration => 0;
        public static string GetCacheScope() { return Scope; }
        public static string GetServerUrl() { return "https://rai.example.invalid"; }
    }
}

namespace CX_RAI.Services
{
    public sealed class AutoLoginResult { public bool Success, CredentialInvalid; }
    public sealed class AuthService
    {
        public static readonly AuthService Instance = new AuthService();
        public Func<Task<AutoLoginResult>> Refresh = () => Task.FromResult(new AutoLoginResult());
        public int Calls;
        public Task<AutoLoginResult> TryRefreshAuthenticationWithDiagnosticAsync()
        {
            Interlocked.Increment(ref Calls);
            return Refresh();
        }
    }
    public sealed class DiagnosticTrace
    {
        public string OperationId, ClientRequestId, Method, Endpoint, RequestedModel, ActivityAccountScope, SessionId;
        public Newtonsoft.Json.Linq.JObject ActivityContext;
        public long? Attempt, HeaderMs, HttpStatus;
        public static DiagnosticTrace FromResponse(HttpResponseMessage response, string operationId)
        {
            return (DiagnosticTrace)response.RequestMessage.Properties["rai.diagnostic-trace"];
        }
    }
    public static class UserActivityLog { public static readonly AsyncLocal<DiagnosticTrace> CurrentTrace = new AsyncLocal<DiagnosticTrace>(); public static void ConfigureRequest(HttpRequestMessage request, string session, Newtonsoft.Json.Linq.JObject context) {} }
    public static class DiagnosticPolicy
    {
        public static string Id(string value) { return value; }
        public static string Label(string value) { return value; }
        public static string Endpoint(Uri uri, string server) { return "synthetic"; }
        public static bool IsServerApi(Uri uri, string server) { return false; }
    }
    public static class DiagnosticLog
    {
        public static void Write(string category, string action, int count = 0, int status = 0,
            long durationMs = 0, DiagnosticTrace trace = null) { }
    }
    public static class DeveloperRequestDiagnostics
    {
        public static void RecordFailure(DiagnosticTrace trace, bool cancelled = false) { }
    }
    public partial class ChatService
    {
        public const string ImportedOfficialSessionKind = "official_imported";
        private const string SessionMessagesCacheFolderName = "SessionMessages";
        private readonly HttpClient _httpClient;
        public List<SessionInfo> CachedSessions = new List<SessionInfo>();
        public int UnauthorizedCalls;
        public ChatService(HttpClient client) { _httpClient = client; }
        public List<SessionInfo> LoadSessionsFromCache() { return CachedSessions; }
        private HttpRequestMessage CreateRequest(HttpMethod method, string url) { return new HttpRequestMessage(method, url); }
        private void HandleUnauthorized() { Interlocked.Increment(ref UnauthorizedCalls); }
        /*PRODUCTION_CACHE_HASH*/
        /*PRODUCTION_ATTACHMENT_NORMALIZATION*/
        private static string GetSessionMessagesCacheFileName(string id) { return GetCacheScopeHash(id) + ".json"; }
        public SessionMessageCache Snapshots { get { return MessageSnapshots.Value; } }
        public Task SaveSnapshotAsync(string id, List<ChatMessage> messages)
        {
            return SaveSessionMessagesForScopeAsync(ServerConfig.GetCacheScope(), id, messages);
        }
        public static MethodInfo SaveAdmissionMethod { get { return typeof(ChatService).GetMethod("SaveSessionMessagesForScopeAsync", BindingFlags.Instance | BindingFlags.NonPublic); } }
        public static MethodInfo DurableAdmissionMethod { get { return typeof(ChatService).GetMethod("SaveSessionMessagesForScopeWithResultAsync", BindingFlags.Instance | BindingFlags.NonPublic); } }
        public static MethodInfo ScopeObserverMethod { get { return typeof(ChatService).GetMethod("ObserveScopedPersistenceAsync", BindingFlags.Static | BindingFlags.NonPublic); } }
        /*PRODUCTION_DURABLE_SAVE_API*/
        public Task<List<ChatMessage>> FetchForegroundAsync(string id, CancellationToken token = default(CancellationToken))
        {
            return FetchSessionMessagesForCacheAsync(ServerConfig.GetCacheScope(), id, token);
        }
    }
}

internal sealed class ProbeStream : Stream
{
    private readonly byte[] bytes;
    private int position;
    public int TotalRead, ReadCalls, MaximumRequested;
    public bool BlockUntilCanceled, Canceled, WasDisposed;
    public Action<ProbeStream> AfterRead;
    public readonly TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    public ProbeStream(string text) { bytes = Encoding.UTF8.GetBytes(text); }
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        Started.TrySetResult(true);
        MaximumRequested = Math.Max(MaximumRequested, count);
        ReadCalls++;
        try
        {
            token.ThrowIfCancellationRequested();
            if (BlockUntilCanceled) await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            int read = Math.Min(count, bytes.Length - position);
            Buffer.BlockCopy(bytes, position, buffer, offset, read);
            position += read;
            TotalRead += read;
            AfterRead?.Invoke(this);
            return read;
        }
        catch (OperationCanceledException) { Canceled = true; throw; }
    }
    public override int Read(byte[] buffer, int offset, int count) { return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult(); }
    protected override void Dispose(bool disposing) { WasDisposed = true; base.Dispose(disposing); }
    public override bool CanRead { get { return true; } }
    public override bool CanSeek { get { return false; } }
    public override bool CanWrite { get { return false; } }
    public override long Length { get { return bytes.Length; } }
    public override long Position { get { return position; } set { throw new NotSupportedException(); } }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
}

internal sealed class ProbeContent : HttpContent
{
    public readonly ProbeStream Body;
    public int StreamCreations, DisposeCalls;
    private readonly long? reportedLength;
    public ProbeContent(ProbeStream body, long? length = null)
    {
        Body = body;
        reportedLength = length;
        if (length.HasValue) Headers.ContentLength = length.Value;
    }
    protected override bool TryComputeLength(out long length) { length = reportedLength ?? 0; return reportedLength.HasValue; }
    protected override Task<Stream> CreateContentReadStreamAsync() { StreamCreations++; return Task.FromResult((Stream)Body); }
    protected override async Task SerializeToStreamAsync(Stream destination, TransportContext context)
    {
        await Body.CopyToAsync(destination).ConfigureAwait(false);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { DisposeCalls++; Body.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class SyntheticHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond;
    public int Requests, MaximumActive;
    private int active;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Interlocked.Increment(ref Requests);
        int now = Interlocked.Increment(ref active);
        MaximumActive = Math.Max(MaximumActive, now);
        try { return await Respond(request, token).ConfigureAwait(false); }
        finally { Interlocked.Decrement(ref active); }
    }
}

internal static class PreloadProgram
{
    private static int assertions, scopes;
    private static void Check(bool result, string message) { assertions++; if (!result) throw new Exception(message); }
    private static TaskCompletionSource<bool> Signal() { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
    private static async Task WaitFor(Task task, string message)
    {
        Check(await Task.WhenAny(task, Task.Delay(5000)).ConfigureAwait(false) == task, message);
        await task.ConfigureAwait(false);
    }
    private static string NewScope(string name)
    {
        ServerConfig.Scope = "https://rai.example.invalid|synthetic-" + (++scopes) + "-" + name;
        return ServerConfig.Scope;
    }
    private static List<SessionInfo> Sessions(params string[] ids) { return ids.Select(id => new SessionInfo { Id = id }).ToList(); }
    private static List<ChatMessage> Messages(string value)
    {
        return new List<ChatMessage> { new ChatMessage { Id = "synthetic", Role = "user", Content = value } };
    }
    private static HttpResponseMessage Response(string body) { return Response(new ProbeContent(new ProbeStream(body))); }
    private static HttpResponseMessage Response(ProbeContent content) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = content }; }
    private static string MessageBody(string value) { return JsonConvert.SerializeObject(Messages(value)); }
    private static ChatService Service(SyntheticHandler handler) { return new ChatService(new HttpClient(handler)); }
    private static string DiskFolder(string scope)
    {
        return Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "SessionMessagesV2", SessionMessageCache.Hash(scope));
    }
    private static int DiskCount(string scope) { return Directory.Exists(DiskFolder(scope)) ? Directory.GetFiles(DiskFolder(scope), "*.json").Length : 0; }
    private static int HotCount(SessionMessageCache cache)
    {
        return ((System.Collections.IDictionary)typeof(SessionMessageCache).GetField("memory", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cache)).Count;
    }
    private static async Task BodyBoundsAsync()
    {
        string scope = NewScope("declared-large");
        var oversized = new ProbeContent(new ProbeStream("not JSON"), SessionMessageCache.MaximumWarmPayloadBytes + 1);
        var handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(oversized)) };
        var service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("header-large"));
        Check(handler.Requests == 1 && oversized.StreamCreations == 0 && oversized.Body.TotalRead == 0, "Oversized Content-Length was not rejected before opening the body");
        Check(DiskCount(scope) == 0 && oversized.Body.WasDisposed, "Rejected Content-Length leaked response or stored data");

        scope = NewScope("chunked-large");
        var chunked = new ProbeStream(new string('x', SessionMessageCache.MaximumWarmPayloadBytes * 2));
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(new ProbeContent(chunked))) };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("chunked-large"));
        Check(chunked.TotalRead == SessionMessageCache.MaximumWarmPayloadBytes + 1 && chunked.MaximumRequested <= 8192, "Unknown-length response was not bounded before JSON parsing");
        Check(DiskCount(scope) == 0 && chunked.WasDisposed, "Oversized chunked body persisted or leaked");

        scope = NewScope("collection-limit");
        string many = JsonConvert.SerializeObject(Enumerable.Range(0, SessionMessageCache.MaximumWarmMessages + 1).Select(i => new ChatMessage { Role = "user", Content = "synthetic-" + i }));
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(many)) };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("many"));
        Check(DiskCount(scope) == 0 && HotCount(service.Snapshots) == 0, "Background collection over budget was truncated or retained");
        var full = await service.FetchForegroundAsync("many");
        Check(full != null && full.Count == SessionMessageCache.MaximumWarmMessages + 1, "Background collection limit leaked into foreground requests");

        scope = NewScope("malformed-message");
        foreach (string malformed in new[] { "null", "{}", "{\"messages\":null}", "{\"messages\":[null]}", "[] {}", "[{\"role\":\"user\",\"content\":\"truncated\"}" })
        {
            handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(malformed)) };
            service = Service(handler);
            await service.PreloadRecentSessionMessagesAsync(Sessions("bad"));
            Check(DiskCount(scope) == 0, "Malformed message response was saved: " + malformed);
        }
    }
    private static async Task GateAndCancellationAsync()
    {
        string scope = NewScope("closed-gate");
        var handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(MessageBody("synthetic"))) };
        var service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("closed"), CancellationToken.None, () => false);
        Check(handler.Requests == 0 && DiskCount(scope) == 0, "Closed resource gate performed background IO");

        scope = NewScope("gate-during-stream");
        bool allowed = true;
        var body = new ProbeStream(MessageBody(new string('g', 40000)));
        body.AfterRead = stream => allowed = false;
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(new ProbeContent(body))) };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("gated"), CancellationToken.None, () => allowed);
        Check(body.TotalRead == 8192 && body.WasDisposed && DiskCount(scope) == 0, "Resource gate closed during streaming but parsing/store continued");

        scope = NewScope("cancel-stream");
        body = new ProbeStream(MessageBody("synthetic")) { BlockUntilCanceled = true };
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(new ProbeContent(body))) };
        service = Service(handler);
        using (var cancel = new CancellationTokenSource())
        {
            var warming = service.PreloadRecentSessionMessagesAsync(Sessions("cancel"), cancel.Token);
            await WaitFor(body.Started.Task, "Cancelable background body never opened");
            cancel.Cancel();
            await WaitFor(warming, "Canceled preload did not return promptly");
        }
        Check(body.Canceled && body.WasDisposed && DiskCount(scope) == 0, "Cancellation allowed a late background store or leaked the response");

        scope = NewScope("scope-switch");
        string original = scope;
        body = new ProbeStream(MessageBody(new string('s', 40000)));
        body.AfterRead = stream => ServerConfig.Scope = original + "-other-account";
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(new ProbeContent(body))) };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(Sessions("old-scope"));
        Check(body.TotalRead == 8192 && DiskCount(original) == 0 && DiskCount(ServerConfig.Scope) == 0, "Account switch admitted a stale background store");
    }
    private static async Task ForegroundPriorityAsync()
    {
        string scope = NewScope("foreground-priority");
        var warmingBody = new ProbeStream(MessageBody("background")) { BlockUntilCanceled = true };
        var foregroundResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int ordinal = 0;
        var handler = new SyntheticHandler { Respond = (request, token) => Interlocked.Increment(ref ordinal) == 1
            ? Task.FromResult(Response(new ProbeContent(warmingBody))) : foregroundResponse.Task };
        var service = Service(handler);
        var warming = service.PreloadRecentSessionMessagesAsync(Sessions("same"));
        await WaitFor(warmingBody.Started.Task, "Warm request did not start before foreground test");
        var first = service.FetchForegroundAsync("same");
        var second = service.FetchForegroundAsync("same");
        string large = new string('f', SessionMessageCache.MaximumWarmPayloadBytes + 32000);
        foregroundResponse.SetResult(Response("{\"messages\":" + MessageBody(large) + "}"));
        var results = await Task.WhenAll(first, second);
        await WaitFor(warming, "Foreground priority left the canceled warming request running");
        Check(handler.Requests == 2 && warmingBody.Canceled, "Foreground request did not cancel warming or concurrent foreground callers were not deduplicated");
        Check(ReferenceEquals(results[0], results[1]) && results[0][0].Content == large, "Foreground full-fidelity result was capped or detached per caller");
        Check(DiskCount(scope) == 0 && warmingBody.WasDisposed, "Canceled warming request saved a stale result");

        scope = NewScope("foreground-owned");
        foregroundResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        handler = new SyntheticHandler { Respond = (request, token) => foregroundResponse.Task };
        service = Service(handler);
        first = service.FetchForegroundAsync("owned");
        await service.PreloadRecentSessionMessagesAsync(Sessions("owned"));
        Check(handler.Requests == 1, "Background preload joined or duplicated an active foreground request");
        foregroundResponse.SetResult(Response(MessageBody("owned")));
        Check((await first)[0].Content == "owned", "Background skip disturbed the foreground owner");
    }
    private static async Task RequestDeadlineEndsPassAsync()
    {
        string scope = NewScope("request-deadline");
        var entered = Signal();
        var handler = new SyntheticHandler { Respond = async (request, token) => {
            entered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return Response(MessageBody("must-not-be-saved"));
        } };
        var service = Service(handler);
        var warming = service.PreloadRecentSessionMessagesAsync(Sessions("deadline-first", "deadline-second"));
        await WaitFor(entered.Task, "Deadline fixture never entered its background request");
        Check(await Task.WhenAny(warming, Task.Delay(8000)).ConfigureAwait(false) == warming,
            "Per-request deadline did not release the preload single-flight pass");
        await warming.ConfigureAwait(false);
        Check(handler.Requests == 1 && DiskCount(scope) == 0,
            "Expired background request started another speculative request or saved a response");
        handler.Respond = (request, token) => Task.FromResult(Response(MessageBody("recovered")));
        await service.PreloadRecentSessionMessagesAsync(Sessions("recovered"));
        Check(handler.Requests == 2 && DiskCount(scope) == 1,
            "Completed deadline pass kept the same-scope preload gate locked");
    }
    private static async Task SharedRefreshDeadlineEndsPassAsync()
    {
        string scope = NewScope("shared-refresh-deadline");
        var entered = Signal();
        var refresh = new TaskCompletionSource<AutoLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var auth = AuthService.Instance;
        auth.Calls = 0;
        auth.Refresh = () => { entered.TrySetResult(true); return refresh.Task; };
        var rejected = new ProbeContent(new ProbeStream("synthetic authentication required"));
        var handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = rejected }) };
        var service = Service(handler);
        var recent = Enumerable.Range(0, 50).Select(index => new SessionInfo { Id = "refresh-" + index }).ToList();
        using (var stop = new CancellationTokenSource())
        try
        {
            var warming = service.PreloadRecentSessionMessagesAsync(recent, stop.Token);
            await WaitFor(entered.Task, "Preload never reached the real helper's pending authentication refresh");
            Check(ReferenceEquals(warming, service.PreloadRecentSessionMessagesAsync(recent, stop.Token)),
                "Pending authentication lost the same-scope single-flight guard");
            Check(await Task.WhenAny(warming, Task.Delay(8000)).ConfigureAwait(false) == warming,
                "Shared refresh exceeded the production request deadline and retained the preload pass");
            await warming.ConfigureAwait(false);
            Check(handler.Requests == 1 && handler.MaximumActive == 1 && auth.Calls == 1,
                "Authentication deadline continued the fifty-session pass or queued more shared refresh waiters");
            Check(rejected.DisposeCalls == 1 && rejected.Body.WasDisposed && rejected.StreamCreations == 0,
                "Abandoned authentication response was leaked, parsed or disposed more than once");
            Check(!refresh.Task.IsCompleted && service.UnauthorizedCalls == 0,
                "Background deadline cancelled shared authentication or invoked logout");
            Check(DiskCount(scope) == 0 && HotCount(service.Snapshots) == 0,
                "Unauthorized preload stored an unauthenticated response");

            handler.Respond = (request, token) => Task.FromResult(Response(MessageBody("recovered-before-auth-completed")));
            var recovered = service.PreloadRecentSessionMessagesAsync(Sessions("refresh-0"));
            Check(!ReferenceEquals(warming, recovered), "Authentication timeout retained the completed preload single-flight task");
            await WaitFor(recovered, "Same-scope/same-session recovery stayed blocked by an abandoned authentication wait");
            List<ChatMessage> body;
            Check(handler.Requests == 2 && auth.Calls == 1 && DiskCount(scope) == 1 &&
                service.TryGetSessionMessagesFromMemory("refresh-0", out body) && body[0].Content == "recovered-before-auth-completed",
                "Authentication timeout retained a per-message owner or prevented durable same-session recovery");
            Check(!refresh.Task.IsCompleted, "Recovery unexpectedly completed or cancelled independently owned authentication work");

            var sharedConsumer = refresh.Task.ContinueWith(completed => completed.GetAwaiter().GetResult().Success,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            refresh.SetResult(new AutoLoginResult { Success = true });
            await WaitFor(sharedConsumer, "Abandoned preload interfered with another consumer of shared authentication");
            Check(sharedConsumer.Result, "Shared authentication was not usable after the preload deadline");
            await service.PreloadRecentSessionMessagesAsync(Sessions("refresh-0"));
            Check(handler.Requests == 2 && auth.Calls == 1 && service.UnauthorizedCalls == 0 && rejected.DisposeCalls == 1,
                "Late shared refresh retried/logged out the abandoned preload or bypassed its recovered cache");
        }
        finally
        {
            stop.Cancel();
            refresh.TrySetResult(new AutoLoginResult { Success = true });
            auth.Refresh = () => Task.FromResult(new AutoLoginResult());
        }
    }
    private static async Task OfflinePreservationAsync()
    {
        string scope = NewScope("offline-preservation");
        var handler = new SyntheticHandler();
        var service = Service(handler);
        for (int index = 0; index < 50; index++) await service.SaveSnapshotAsync("durable-" + index, Messages("synthetic-durable-" + index));
        Check(DiskCount(scope) == 50, "Offline-preservation fixture did not fill the disk cache");
        service.TrimSessionMessageMemory();
        Check(HotCount(service.Snapshots) == 0, "Pressure bridge failed to trim only hot snapshots");
        handler.Respond = (request, token) => { throw new HttpRequestException("Synthetic offline fixture"); };
        await service.PreloadRecentSessionMessagesAsync(new List<SessionInfo>());
        Check(DiskCount(scope) == 50, "Offline empty sidebar deleted prior disk conversations");
        foreach (string response in new[] { "null", "[]", "{}", "{\"sessions\":null}", "{\"sessions\":[]}",
            "{\"sessions\":[{\"id\":\"temp\",\"session_kind\":\"temporary_saved\"}]}",
            "{\"sessions\":[],\"pinned\":[{\"id\":\"temp\",\"session_kind\":\"temporary_saved\"}]}",
            "{\"sessions\":[]} {}" })
        {
            handler.Respond = (request, token) => Task.FromResult(Response(response));
            await service.PreloadRecentSessionMessagesAsync(new List<SessionInfo>());
            Check(DiskCount(scope) == 50, "Invalid/empty/nonstandard sessions response erased durable cache: " + response);
        }
        handler.Respond = (request, token) => Task.FromResult(Response("{\"sessions\":[]}"));
        await service.PreloadRecentSessionMessagesAsync(new[] { new SessionInfo { Id = "temp", SessionKind = "temporary_saved" } });
        Check(DiskCount(scope) == 50, "Temporary-only provided list was treated as authoritative deletion");
        await service.PreloadRecentSessionMessagesAsync(Sessions("durable-49"));
        Check(DiskCount(scope) == 50, "Partial cached sidebar pruned conversations outside the visible list");
        List<ChatMessage> hot;
        Check(service.TryGetSessionMessagesFromMemory("durable-49", out hot) && hot[0].Content == "synthetic-durable-49", "Preserved disk cache could not be warmed after offline failures");

        scope = NewScope("oversize-session-list");
        await service.SaveSnapshotAsync("durable", Messages("keep"));
        var tooMany = JsonConvert.SerializeObject(new { sessions = Enumerable.Range(0, 51).Select(index => new SessionInfo { Id = "s-" + index }) });
        handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(tooMany)) };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(new List<SessionInfo>());
        Check(handler.Requests == 1 && DiskCount(scope) == 1, "Oversized sessions collection was expanded into requests or pruned existing cache");
    }
    private static async Task SerialTargetsAsync()
    {
        string scope = NewScope("serial-targets");
        var handler = new SyntheticHandler { Respond = async (request, token) => {
            await Task.Delay(2, token).ConfigureAwait(false);
            string id = Uri.UnescapeDataString(request.RequestUri.AbsolutePath.Split('/')[3]);
            return Response(MessageBody("synthetic-" + id));
        } };
        var service = Service(handler);
        var recent = Enumerable.Range(0, 60).Select(index => new SessionInfo { Id = "recent-" + index,
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-index).ToString("o") }).ToList();
        var first = service.PreloadRecentSessionMessagesAsync(recent);
        Check(ReferenceEquals(first, service.PreloadRecentSessionMessagesAsync(recent)), "Startup preload lost its same-scope single-flight guard");
        await first;
        Check(handler.Requests == 50 && handler.MaximumActive == 1, "Warmup was parallel or exceeded its fifty-session target");
        Check(DiskCount(scope) == 50 && HotCount(service.Snapshots) == 10, "Best-effort fifty disk/ten hot targets were not reached for small conversations");
        await service.PreloadRecentSessionMessagesAsync(recent);
        Check(handler.Requests == 50 && DiskCount(scope) == 50, "Already cached conversations were redundantly fetched or erased");
        List<ChatMessage> body;
        Check(service.TryGetSessionMessagesFromMemory("recent-0", out body) && body[0].Content == "synthetic-recent-0", "Recent hot snapshot missing after repeat preload");
        Check(!service.TryGetSessionMessagesFromMemory("recent-10", out body), "Warmup retained more than ten small conversation bodies");

        scope = NewScope("bounded-list-success");
        int messageRequests = 0;
        handler = new SyntheticHandler { Respond = (request, token) => {
            if (request.RequestUri.AbsolutePath == "/api/sessions")
                return Task.FromResult(Response("{\"sessions\":[{\"id\":\"normal\"},{\"id\":\"import\",\"session_kind\":\"official_imported\"},{\"id\":\"temp\",\"session_kind\":\"temporary_saved\"}],\"pinned\":[{\"id\":\"normal\"}]}"));
            messageRequests++;
            return Task.FromResult(Response("{\"messages\":[{\"role\":\"user\",\"content\":\"synthetic\",\"attachment_refs\":[{\"fileId\":\"attachment\"}]}]}"));
        } };
        service = Service(handler);
        await service.PreloadRecentSessionMessagesAsync(null);
        Check(handler.Requests == 2 && messageRequests == 1 && DiskCount(scope) == 1, "Bounded session-list fallback duplicated pins or fetched imported/temporary messages");
        Check(service.TryGetSessionMessagesFromMemory("normal", out body) && body[0].Attachments[0].FileId == "attachment", "Bounded envelope response bypassed production attachment normalization");
    }
    private static async Task DurableSaveResultAsync()
    {
        string scope = NewScope("durable-result");
        var handler = new SyntheticHandler { Respond = (request, token) => Task.FromResult(Response(MessageBody("synthetic"))) };
        var service = Service(handler);
        Check(!await service.SaveSessionMessagesToCacheWithResultAsync("", Messages("invalid")), "Invalid durable save id reported success");
        Check(!await service.SaveSessionMessagesToCacheWithResultAsync("missing", null), "Null durable save body reported success");
        Check(await service.SaveSessionMessagesToCacheWithResultAsync("import", Messages("synthetic-import")), "New durable import did not report its committed result");
        var before = Directory.GetFiles(DiskFolder(scope), "*.json").Single();
        string prior = File.ReadAllText(before);
        Check(!await service.SaveSessionMessagesToCacheWithResultAsync("import", Messages(new string((char)1, 1500000))), "Byte-limit durable import failure was hidden by an in-memory snapshot");
        Check(File.ReadAllText(before) == prior, "Failed durable import replaced the prior file");
        Check(await service.SaveSessionMessagesToCacheWithResultAsync("other", Messages("synthetic-other")), "A prior sticky failure incorrectly failed another session's durable save");
        Check(service.Snapshots.LastPersistenceFailure != null && DiskCount(scope) == 2, "Result harness did not preserve independent durable outcome/global diagnostic separation");
    }
    private static async Task RetainedSnapshotControl(List<ChatMessage> snapshot, Task queued)
    {
        await queued;
        GC.KeepAlive(snapshot);
    }
    private static bool RetainsMessageSnapshot(MethodInfo method)
    {
        var state = method.GetCustomAttribute<AsyncStateMachineAttribute>();
        return state != null && state.StateMachineType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(field => field.FieldType == typeof(List<ChatMessage>) || field.FieldType == typeof(IList<ChatMessage>) || field.FieldType == typeof(ChatMessage));
    }
    private static void SnapshotRetentionAsyncFrames()
    {
        Check(ChatService.SaveAdmissionMethod.GetCustomAttribute<AsyncStateMachineAttribute>() == null,
            "Foreground save admission retained a detached snapshot in an async state machine");
        Check(ChatService.DurableAdmissionMethod.GetCustomAttribute<AsyncStateMachineAttribute>() == null,
            "Durable save admission retained a detached snapshot in an async state machine");
        Check(!RetainsMessageSnapshot(ChatService.ScopeObserverMethod), "Scoped durability observer retained message snapshots");
        var observer = typeof(SessionMessageCache).GetMethod("ObservePersistenceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Check(!RetainsMessageSnapshot(observer), "Per-revision queue observer retained message snapshots");
        var control = typeof(PreloadProgram).GetMethod("RetainedSnapshotControl", BindingFlags.Static | BindingFlags.NonPublic);
        Check(RetainsMessageSnapshot(control), "Snapshot retention detector missed its deliberate async-frame retention control");
    }
    private static async Task InteractionPrefetchAsync()
    {
        string scope = NewScope("pointer-intent");
        var release = Signal();
        var twoStarted = Signal();
        int active = 0;
        var handler = new SyntheticHandler { Respond = async (request, token) => {
            if (Interlocked.Increment(ref active) == 2) twoStarted.TrySetResult(true);
            await release.Task;
            return Response(MessageBody("prefetched"));
        } };
        var service = Service(handler);
        Task first = service.PrefetchSessionAsync("hovered");
        Check(ReferenceEquals(first, service.PrefetchSessionAsync("hovered")), "Repeated hover did not share its pending fetch");
        Task second = service.PrefetchSessionAsync("touched");
        await WaitFor(twoStarted.Task, "Interaction fetches never started");
        Check(service.PrefetchSessionAsync("swept").IsCompleted && handler.Requests == 2, "Pointer sweeps queued more than two requests");
        await service.SaveSnapshotAsync("hovered", Messages("newer foreground answer"));
        release.TrySetResult(true);
        await Task.WhenAll(first, second);
        List<ChatMessage> messages;
        Check(service.TryGetSessionMessagesFromMemory("hovered", out messages) && messages[0].Content == "newer foreground answer", "Late hover data overwrote a foreground save");
        Check(service.TryGetSessionMessagesFromMemory("touched", out messages) && messages[0].Content == "prefetched", "Touch did not warm the memory cache");
        await service.PrefetchSessionAsync("touched");
        await service.PrefetchSessionAsync("imported-local-only", true);
        Check(handler.Requests == 2, "Warm or imported conversations triggered another network fetch");

        scope = NewScope("pointer-scope");
        var entered = Signal(); release = Signal();
        handler = new SyntheticHandler { Respond = async (request, token) => { entered.TrySetResult(true); await release.Task; return Response(MessageBody("private old account")); } };
        service = Service(handler);
        first = service.PrefetchSessionAsync("account-switch");
        await WaitFor(entered.Task, "Scope prefetch never started");
        NewScope("pointer-new-account");
        release.TrySetResult(true); await first;
        Check(DiskCount(scope) == 0 && !service.TryGetSessionMessagesFromMemory("account-switch", out messages), "An account switch admitted a stale hover result");
    }

    private static async Task RunAsync()
    {
        await BodyBoundsAsync();
        await GateAndCancellationAsync();
        await ForegroundPriorityAsync();
        await RequestDeadlineEndsPassAsync();
        await SharedRefreshDeadlineEndsPassAsync();
        await OfflinePreservationAsync();
        await SerialTargetsAsync();
        await DurableSaveResultAsync();
        await InteractionPrefetchAsync();
        SnapshotRetentionAsyncFrames();
        Console.WriteLine("PASS: " + assertions + " real ChatService/API preload assertions: body/count limits, cancellation/resource gates, request/auth deadlines, foreground priority/dedup/fidelity, offline preservation, serial 50-disk/10-hot targets");
    }
    private static int Main(string[] args)
    {
        Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path = args[0];
        Directory.CreateDirectory(args[0]);
        try { RunAsync().GetAwaiter().GetResult(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
