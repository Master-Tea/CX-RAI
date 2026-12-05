using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
namespace CX_RAI.Services
{
    // Authentication transport deliberately has no refresh/retry policy: wrapping it with
    // ApiRequestHelper would recurse during refresh and could replay an authorization.
    public static class DiagnosticTransport
    {
        public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken = default(CancellationToken))
        {
            return await SendAsync(client, request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, HttpCompletionOption completionOption, CancellationToken cancellationToken)
        {
            var trace = CreateTrace(request.RequestUri, request.Method.Method);
            trace.ActivityAccountScope = UserActivityLog.CurrentTrace.Value?.ActivityAccountScope ?? ServerConfig.GetCacheScope();
            object requestedModel;
            if (request.Properties.TryGetValue("rai.requested-model", out requestedModel))
                trace.RequestedModel = requestedModel as string;
            request.Properties["rai.diagnostic-trace"] = trace;
            object activitySession, activityContext;
            trace.SessionId = request.Properties.TryGetValue("rai.activity-session", out activitySession) ? activitySession as string : UserActivityLog.CurrentTrace.Value?.SessionId;
            trace.ActivityContext = request.Properties.TryGetValue("rai.activity-context", out activityContext) ? activityContext as Newtonsoft.Json.Linq.JObject : UserActivityLog.CurrentTrace.Value?.ActivityContext;
            UserActivityLog.ConfigureRequest(request, trace.SessionId, trace.ActivityContext);
            if (DiagnosticPolicy.IsServerApi(request.RequestUri, ServerConfig.GetServerUrl()))
            {
                request.Headers.Remove("X-RAI-Client-Request-Id");
                request.Headers.TryAddWithoutValidation("X-RAI-Client-Request-Id", trace.ClientRequestId);
            }
            var clock = Stopwatch.StartNew(); DiagnosticLog.Write("http", "started", trace: trace);
            try
            {
                var response = await client.SendAsync(request, completionOption, cancellationToken);
                if (response.RequestMessage == null) response.RequestMessage = request;
                trace = DiagnosticTrace.FromResponse(response, trace.OperationId);
                trace.HeaderMs = clock.ElapsedMilliseconds;
                trace.HttpStatus = (int)response.StatusCode;
                trace.Attempt = 0;
                if (!response.IsSuccessStatusCode) DeveloperRequestDiagnostics.RecordFailure(trace);
                DiagnosticLog.Write("http", completionOption == HttpCompletionOption.ResponseHeadersRead ? "headers" : "completed", status: (int)response.StatusCode, durationMs: clock.ElapsedMilliseconds, trace: trace);
                return response;
            }
            catch (Exception ex)
            {
                DeveloperRequestDiagnostics.RecordFailure(trace, ex is OperationCanceledException);
                DiagnosticLog.Write("http", ex is OperationCanceledException ? "cancelled" : "error", status: ex.HResult, durationMs: clock.ElapsedMilliseconds, trace: trace);
                throw;
            }
        }
        public static async Task<Windows.Web.Http.HttpResponseMessage> SendAsync(Windows.Web.Http.HttpClient client, Windows.Web.Http.HttpRequestMessage request)
        {
            var trace = CreateTrace(request.RequestUri, request.Method.Method);
            trace.ActivityAccountScope = ServerConfig.GetCacheScope();
            if (DiagnosticPolicy.IsServerApi(request.RequestUri, ServerConfig.GetServerUrl()))
            {
                request.Headers.Remove("X-RAI-Client-Request-Id");
                request.Headers.TryAppendWithoutValidation("X-RAI-Client-Request-Id", trace.ClientRequestId);
            }
            var clock = Stopwatch.StartNew(); DiagnosticLog.Write("http", "started", trace: trace);
            try
            {
                var response = await client.SendRequestAsync(request);
                string value;
                if (response.Headers.TryGetValue("X-RAI-Diagnostic-Id", out value)) trace.ServerRequestId = DiagnosticPolicy.Id(value);
                if (response.Headers.TryGetValue("X-Request-ID", out value)) trace.ChatRequestId = DiagnosticPolicy.ChatId(value);
                DiagnosticLog.Write("http", "completed", status: (int)response.StatusCode, durationMs: clock.ElapsedMilliseconds, trace: trace);
                return response;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("http", ex is OperationCanceledException ? "cancelled" : "error", status: ex.HResult, durationMs: clock.ElapsedMilliseconds, trace: trace);
                throw;
            }
        }
        private static DiagnosticTrace CreateTrace(Uri uri, string method)
        {
            return new DiagnosticTrace { OperationId = Guid.NewGuid().ToString("D"), ClientRequestId = Guid.NewGuid().ToString("D"),
                Method = DiagnosticPolicy.Label(method), Endpoint = DiagnosticPolicy.Endpoint(uri, ServerConfig.GetServerUrl()) };
        }
    }
}
