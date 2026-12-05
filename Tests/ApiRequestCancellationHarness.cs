using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;

// Compile the production request helper unchanged. HTTP, authentication and
// diagnostics are isolated substitutes; this executable never uses the network.
namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        public static int AuthGeneration;
        public static string GetCacheScope() { return "fixture-account"; }
        public static string GetServerUrl() { return "https://synthetic.invalid"; }
    }
}

namespace CX_RAI.Services
{
    public sealed class AutoLoginResult { public bool Success, CredentialInvalid; }
    public sealed class AuthService
    {
        public static readonly AuthService Instance = new AuthService();
        public Func<Task<AutoLoginResult>> Refresh;
        public int Calls;
        public Task<AutoLoginResult> TryRefreshAuthenticationWithDiagnosticAsync()
        {
            Calls++;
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
    public static class UserActivityLog
    {
        public static readonly AsyncLocal<DiagnosticTrace> CurrentTrace = new AsyncLocal<DiagnosticTrace>();
        public static void ConfigureRequest(HttpRequestMessage request, string session, Newtonsoft.Json.Linq.JObject context) { }
    }
    public static class DiagnosticPolicy
    {
        public static string Id(string value) { return value; }
        public static string Label(string value) { return value; }
        public static string Endpoint(Uri uri, string server) { return "synthetic"; }
        public static bool IsServerApi(Uri uri, string server) { return false; }
    }
    public static class DiagnosticLog
    {
        public static Action Headers;
        public static void Write(string category, string action, int count = 0, int status = 0,
            long durationMs = 0, DiagnosticTrace trace = null)
        {
            if (action == "headers") Headers?.Invoke();
        }
    }
    public static class DeveloperRequestDiagnostics
    {
        public static void RecordFailure(DiagnosticTrace trace, bool cancelled = false) { }
    }
}

internal sealed class ResponseContent : HttpContent
{
    public int DisposeCalls;
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) { return Task.CompletedTask; }
    protected override bool TryComputeLength(out long length) { length = 0; return true; }
    protected override void Dispose(bool disposing) { if (disposing) DisposeCalls++; base.Dispose(disposing); }
}

internal sealed class SyntheticHandler : HttpMessageHandler
{
    public int Calls;
    public bool RejectRetry;
    public readonly List<ResponseContent> Contents = new List<ResponseContent>();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        var content = new ResponseContent();
        Contents.Add(content);
        return Task.FromResult(new HttpResponseMessage(Calls == 1 || RejectRetry ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
        {
            Content = content
        });
    }
}

internal sealed class RequestFactory
{
    public int Calls;
    public HttpRequestMessage Create()
    {
        Calls++;
        return new HttpRequestMessage(HttpMethod.Get, "https://synthetic.invalid/api/sessions");
    }
}

internal sealed class QueuedContext : SynchronizationContext
{
    private readonly Queue<Action> callbacks = new Queue<Action>();
    public readonly TaskCompletionSource<bool> Posted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    public override void Post(SendOrPostCallback callback, object state)
    {
        lock (callbacks) callbacks.Enqueue(() => callback(state));
        Posted.TrySetResult(true);
    }
    public void Drain()
    {
        Action callback;
        while (true)
        {
            lock (callbacks)
            {
                if (callbacks.Count == 0) return;
                callback = callbacks.Dequeue();
            }
            callback();
        }
    }
}

internal static class ApiRequestCancellationHarness
{
    private static int checks;
    private static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    private static TaskCompletionSource<AutoLoginResult> Pending()
    {
        return new TaskCompletionSource<AutoLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static void Reset(Func<Task<AutoLoginResult>> refresh)
    {
        AuthService.Instance.Refresh = refresh;
        AuthService.Instance.Calls = 0;
        DiagnosticLog.Headers = null;
    }
    private static Task<HttpResponseMessage> Send(HttpClient client, RequestFactory factory, bool asyncFactory,
        CancellationToken token, Action failed, bool? cancelRefreshWait)
    {
        if (asyncFactory)
        {
            Func<Task<HttpRequestMessage>> create = () => Task.FromResult(factory.Create());
            return cancelRefreshWait.HasValue
                ? ApiRequestHelper.SendWithAuthRetryAsync(client, create, HttpCompletionOption.ResponseHeadersRead, token, failed, cancelRefreshWait.Value)
                : ApiRequestHelper.SendWithAuthRetryAsync(client, create, HttpCompletionOption.ResponseHeadersRead, token, failed);
        }
        return cancelRefreshWait.HasValue
            ? ApiRequestHelper.SendWithAuthRetryAsync(client, factory.Create, HttpCompletionOption.ResponseHeadersRead, token, failed, cancelRefreshWait.Value)
            : ApiRequestHelper.SendWithAuthRetryAsync(client, factory.Create, HttpCompletionOption.ResponseHeadersRead, token, failed);
    }
    private static async Task<T> Bounded<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(3000)).ConfigureAwait(false) != task)
            throw new Exception("Synthetic request exceeded the cancellation watchdog");
        return await task.ConfigureAwait(false);
    }
    private static async Task Cancelled(Task<HttpResponseMessage> task, CancellationToken? expectedToken = null)
    {
        try { using (await Bounded(task).ConfigureAwait(false)) { } throw new Exception("Expected request cancellation"); }
        catch (OperationCanceledException error)
        {
            Check(!expectedToken.HasValue || error.CancellationToken == expectedToken.Value, "Caller cancellation token was lost");
        }
    }
    private static async Task Failed(Task<HttpResponseMessage> task, Exception expected)
    {
        Exception actual = null;
        try { using (await Bounded(task).ConfigureAwait(false)) { } }
        catch (Exception error) { actual = error; }
        Check(ReferenceEquals(actual, expected), "Refresh/callback failure identity changed");
    }

    private static async Task NormalOutcomes(bool asyncFactory, bool optIn)
    {
        for (int outcome = 0; outcome < 4; outcome++)
        {
            bool success = outcome >= 2;
            bool invalid = outcome == 1;
            Reset(() => Task.FromResult(new AutoLoginResult { Success = success, CredentialInvalid = invalid }));
            var handler = new SyntheticHandler { RejectRetry = outcome == 3 };
            var factory = new RequestFactory();
            int logout = 0;
            using (var client = new HttpClient(handler))
            {
                var response = await Bounded(Send(client, factory, asyncFactory, CancellationToken.None, () => logout++, optIn));
                Check(handler.Calls == (success ? 2 : 1) && factory.Calls == handler.Calls && AuthService.Instance.Calls == 1,
                    "Normal refresh must rebuild exactly one retry request");
                Check(logout == (invalid || outcome == 3 ? 1 : 0), "Normal refresh failure classification changed");
                Check(response.StatusCode == (outcome == 2 ? HttpStatusCode.OK : HttpStatusCode.Unauthorized), "Normal response changed");
                Check(handler.Contents[0].DisposeCalls == (success ? 1 : 0), "Original response ownership changed");
                Check(handler.Contents[handler.Contents.Count - 1].DisposeCalls == 0, "Returned response is caller-owned");
                response.Dispose();
                Check(handler.Contents[handler.Contents.Count - 1].DisposeCalls == 1, "Caller can dispose the returned response");
            }
        }
    }

    private static async Task AbandonPendingRefresh(bool asyncFactory, int lateOutcome)
    {
        var refresh = Pending();
        Reset(() => refresh.Task);
        var handler = new SyntheticHandler();
        int logout = 0;
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            var task = Send(client, new RequestFactory(), asyncFactory, cancellation.Token, () => logout++, true);
            Check(AuthService.Instance.Calls == 1 && !task.IsCompleted, "Pending shared refresh was not reached");
            cancellation.Cancel();
            await Cancelled(task, cancellation.Token);
            Check(!refresh.Task.IsCompleted, "Background cancellation must not cancel shared authentication");
            Check(handler.Contents[0].DisposeCalls == 1 && handler.Calls == 1 && logout == 0, "Abandoned 401 leaked or triggered authentication effects");

            if (lateOutcome == 0)
            {
                var foregroundHandler = new SyntheticHandler();
                using (var foregroundClient = new HttpClient(foregroundHandler))
                {
                    var foreground = Send(foregroundClient, new RequestFactory(), asyncFactory, CancellationToken.None, () => logout++, null);
                    refresh.SetResult(new AutoLoginResult { Success = true });
                    using (var response = await Bounded(foreground))
                        Check(response.StatusCode == HttpStatusCode.OK && foregroundHandler.Calls == 2,
                            "Cancelling preload prevented a foreground waiter from using shared refresh");
                }
            }
            else if (lateOutcome == 1) refresh.SetResult(new AutoLoginResult { CredentialInvalid = true });
            else refresh.SetException(new InvalidOperationException("isolated late refresh failure"));
            Check(handler.Calls == 1 && logout == 0 && handler.Contents[0].DisposeCalls == 1,
                "An abandoned caller retried, logged out, or disposed twice after late refresh completion");
        }
    }

    private static async Task AlreadyCancelledAtHeaders(bool asyncFactory)
    {
        Reset(() => { throw new Exception("Cancelled preload must not start refresh"); });
        var handler = new SyntheticHandler();
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            DiagnosticLog.Headers = cancellation.Cancel;
            await Cancelled(Send(client, new RequestFactory(), asyncFactory, cancellation.Token,
                () => { throw new Exception("Cancelled preload logged out"); }, true), cancellation.Token);
            Check(AuthService.Instance.Calls == 0 && handler.Contents[0].DisposeCalls == 1,
                "Cancellation before refresh must release 401 without starting shared auth");
        }
        DiagnosticLog.Headers = null;
    }

    private static async Task CancelledWhileStartingRefresh(bool asyncFactory, int outcome)
    {
        var refresh = Pending();
        if (outcome == 2) refresh.SetException(new InvalidOperationException("isolated completed refresh failure"));
        else refresh.SetResult(new AutoLoginResult { Success = outcome == 0, CredentialInvalid = outcome == 1 });
        var handler = new SyntheticHandler();
        int logout = 0;
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            Reset(() => { cancellation.Cancel(); return refresh.Task; });
            await Cancelled(Send(client, new RequestFactory(), asyncFactory, cancellation.Token, () => logout++, true), cancellation.Token);
            Check(handler.Calls == 1 && handler.Contents[0].DisposeCalls == 1 && logout == 0,
                "Cancellation lost to an already-completed shared refresh");
        }
    }

    private static async Task CancelledBeforeResultDispatch(bool asyncFactory, bool invalid)
    {
        var refresh = Pending();
        Reset(() => refresh.Task);
        var handler = new SyntheticHandler();
        int logout = 0;
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            var context = new QueuedContext();
            var previous = SynchronizationContext.Current;
            Task<HttpResponseMessage> task;
            SynchronizationContext.SetSynchronizationContext(context);
            try { task = Send(client, new RequestFactory(), asyncFactory, cancellation.Token, () => logout++, true); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            refresh.SetResult(new AutoLoginResult { Success = !invalid, CredentialInvalid = invalid });
            await Bounded(context.Posted.Task);
            cancellation.Cancel();
            context.Drain();
            await Cancelled(task, cancellation.Token);
            Check(handler.Calls == 1 && handler.Contents[0].DisposeCalls == 1 && logout == 0,
                "Queued shared-refresh completion ignored cancellation before retry/logout dispatch");
        }
    }

    private static async Task RefreshFailures(bool asyncFactory, int outcome, bool optIn)
    {
        var marker = new InvalidOperationException("isolated refresh failure");
        var refresh = Pending();
        if (outcome == 2) refresh.SetCanceled();
        else if (outcome == 1) refresh.SetException(marker);
        Reset(() => { if (outcome == 0) throw marker; return refresh.Task; });
        var handler = new SyntheticHandler();
        int logout = 0;
        using (var client = new HttpClient(handler))
        {
            var task = Send(client, new RequestFactory(), asyncFactory, CancellationToken.None, () => logout++, optIn);
            if (outcome == 2) await Cancelled(task);
            else await Failed(task, marker);
            Check(handler.Calls == 1 && handler.Contents[0].DisposeCalls == 1 && logout == 0,
                "Opt-in refresh failure leaked 401 or triggered extra effects");
        }
    }

    private static async Task CallbackFailure(bool asyncFactory, bool secondUnauthorized)
    {
        Reset(() => Task.FromResult(new AutoLoginResult { Success = secondUnauthorized, CredentialInvalid = !secondUnauthorized }));
        var handler = new SyntheticHandler { RejectRetry = true };
        var marker = new InvalidOperationException("isolated callback failure");
        using (var client = new HttpClient(handler))
        {
            await Failed(Send(client, new RequestFactory(), asyncFactory, CancellationToken.None, () => { throw marker; }, true), marker);
            Check(handler.Contents.TrueForAll(content => content.DisposeCalls == 1), "Opt-in callback failure leaked its response");
        }
    }

    private static async Task LegacyCancellation(bool asyncFactory, bool? explicitFlag)
    {
        var refresh = Pending();
        Reset(() => refresh.Task);
        var handler = new SyntheticHandler();
        var factory = new RequestFactory();
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            var task = Send(client, factory, asyncFactory, cancellation.Token, () => { throw new Exception("Unexpected logout"); }, explicitFlag);
            cancellation.Cancel();
            Check(await Task.WhenAny(task, Task.Delay(100)) != task, "Default/false flag changed legacy shared-refresh waiting");
            Check(handler.Contents[0].DisposeCalls == 0 && !refresh.Task.IsCompleted, "Legacy pending ownership changed");
            refresh.SetResult(new AutoLoginResult { Success = true });
            await Cancelled(task);
            Check(factory.Calls == 2 && handler.Contents[0].DisposeCalls == 1,
                "Legacy refresh must still attempt a retry using the caller's cancelled request token");
        }
    }

    private static async Task ReturnedResponseSurvivesLaterCancellation(bool asyncFactory)
    {
        Reset(() => Task.FromResult(new AutoLoginResult()));
        var handler = new SyntheticHandler();
        using (var client = new HttpClient(handler))
        using (var cancellation = new CancellationTokenSource())
        using (var response = await Bounded(Send(client, new RequestFactory(), asyncFactory, cancellation.Token, null, true)))
        {
            cancellation.Cancel();
            Check(handler.Contents[0].DisposeCalls == 0, "A lingering cancellation callback disposed a returned response");
        }
        Check(handler.Contents[0].DisposeCalls == 1, "Returned response lost caller ownership");
    }

    private static async Task Run()
    {
        foreach (bool asyncFactory in new[] { false, true })
        {
            foreach (bool switchAtHeaders in new[] { false, true })
            foreach (bool credentialInvalid in new[] { false, true })
            {
                var pending = Pending();
                Reset(() => pending.Task);
                var handler = new SyntheticHandler();
                int logouts = 0;
                using (var client = new HttpClient(handler))
                {
                    if (switchAtHeaders) DiagnosticLog.Headers = () => CX_RAI.Models.ServerConfig.AuthGeneration++;
                    var response = Send(client, new RequestFactory(), asyncFactory, CancellationToken.None, () => logouts++, false);
                    if (!switchAtHeaders) CX_RAI.Models.ServerConfig.AuthGeneration++;
                    pending.SetResult(new AutoLoginResult { Success = !credentialInvalid, CredentialInvalid = credentialInvalid });
                    await Cancelled(response);
                    Check(handler.Calls == 1 && handler.Contents[0].DisposeCalls == 1 && logouts == 0 && AuthService.Instance.Calls == (switchAtHeaders ? 0 : 1),
                        "A previous login must not start a refresh, retry, log out the next account or retain its response");
                }
            }
            await NormalOutcomes(asyncFactory, false);
            await NormalOutcomes(asyncFactory, true);
            for (int outcome = 0; outcome < 3; outcome++) await AbandonPendingRefresh(asyncFactory, outcome);
            await AlreadyCancelledAtHeaders(asyncFactory);
            for (int outcome = 0; outcome < 3; outcome++) await CancelledWhileStartingRefresh(asyncFactory, outcome);
            await CancelledBeforeResultDispatch(asyncFactory, false);
            await CancelledBeforeResultDispatch(asyncFactory, true);
            for (int outcome = 0; outcome < 3; outcome++)
                foreach (bool optIn in new[] { false, true }) await RefreshFailures(asyncFactory, outcome, optIn);
            await CallbackFailure(asyncFactory, false);
            await CallbackFailure(asyncFactory, true);
            await LegacyCancellation(asyncFactory, null);
            await LegacyCancellation(asyncFactory, false);
            await ReturnedResponseSurvivesLaterCancellation(asyncFactory);
        }
    }
    private static int Main()
    {
        try
        {
            Run().GetAwaiter().GetResult();
            Console.WriteLine("PASS: " + checks + " production API cancellation/refresh/ownership checks; isolated synthetic HTTP and auth only");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
