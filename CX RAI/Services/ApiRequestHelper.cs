using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CX_RAI.Services
{
    /// <summary>
    /// 统一所有 API 请求的 token 401 处理：
    /// 收到 401 → 调 AuthService 刷新（auth/refresh）→ 用新 token 重建请求重试一次；
    /// 刷新失败或重试仍 401 → 回调 onAuthFailed（清 token 并通知登录失效）。
    /// 与 GET /api/sessions 的既有 401 刷新逻辑行为一致，避免逐个接口遗漏。
    /// requestFactory 每次调用用最新 token 重建完整请求（含 body）。
    /// </summary>
    public static class ApiRequestHelper
    {
        public static Task<HttpResponseMessage> SendWithAuthRetryAsync(
            HttpClient client, Func<HttpRequestMessage> requestFactory,
            HttpCompletionOption completionOption, CancellationToken cancellationToken, Action onAuthFailed,
            bool cancelRefreshWait = false)
        {
            return SendWithAuthRetryAsync(client, () => Task.FromResult(requestFactory()), completionOption, cancellationToken, onAuthFailed, cancelRefreshWait);
        }

        public static async Task<HttpResponseMessage> SendWithAuthRetryAsync(
            HttpClient client,
            Func<Task<HttpRequestMessage>> requestFactory,
            HttpCompletionOption completionOption,
            CancellationToken cancellationToken,
            Action onAuthFailed,
            bool cancelRefreshWait = false)
        {
            string operationId = Guid.NewGuid().ToString("D");
            int generation = CX_RAI.Models.ServerConfig.AuthGeneration;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (generation != CX_RAI.Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
                using (HttpRequestMessage request = await requestFactory())
                {
                    if (generation != CX_RAI.Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
                    object operation, requestedModel;
                    var trace = new DiagnosticTrace { OperationId = request.Properties.TryGetValue("rai.operation-id", out operation)
                        ? DiagnosticPolicy.Id(operation as string) ?? operationId : operationId, ClientRequestId = Guid.NewGuid().ToString("D"), Method = DiagnosticPolicy.Label(request.Method.Method),
                        Endpoint = DiagnosticPolicy.Endpoint(request.RequestUri, CX_RAI.Models.ServerConfig.GetServerUrl()), Attempt = attempt,
                        RequestedModel = request.Properties.TryGetValue("rai.requested-model", out requestedModel) ? requestedModel as string : null };
                    request.Properties["rai.diagnostic-trace"] = trace;
                    trace.ActivityAccountScope = UserActivityLog.CurrentTrace.Value?.ActivityAccountScope ?? CX_RAI.Models.ServerConfig.GetCacheScope();
                    object activitySession, activityContext;
                    trace.SessionId = request.Properties.TryGetValue("rai.activity-session", out activitySession) ? activitySession as string : UserActivityLog.CurrentTrace.Value?.SessionId;
                    trace.ActivityContext = request.Properties.TryGetValue("rai.activity-context", out activityContext) ? activityContext as Newtonsoft.Json.Linq.JObject : UserActivityLog.CurrentTrace.Value?.ActivityContext;
                    UserActivityLog.ConfigureRequest(request, trace.SessionId, trace.ActivityContext);
                    if (DiagnosticPolicy.IsServerApi(request.RequestUri, CX_RAI.Models.ServerConfig.GetServerUrl()))
                    {
                        request.Headers.Remove("X-RAI-Client-Request-Id");
                        request.Headers.TryAddWithoutValidation("X-RAI-Client-Request-Id", trace.ClientRequestId);
                    }
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    DiagnosticLog.Write("http", "started", attempt, trace: trace);
                    HttpResponseMessage response;
                    try { response = await client.SendAsync(request, completionOption, cancellationToken); }
                    catch (Exception ex) { DeveloperRequestDiagnostics.RecordFailure(trace, ex is OperationCanceledException); DiagnosticLog.Write("http", ex is OperationCanceledException ? "cancelled" : "error", attempt, ex.HResult, clock.ElapsedMilliseconds, trace); throw; }
                    if (response.RequestMessage == null) response.RequestMessage = request;
                    trace = DiagnosticTrace.FromResponse(response, trace.OperationId);
                    trace.HeaderMs = clock.ElapsedMilliseconds;
                    trace.HttpStatus = (int)response.StatusCode;
                    if (!response.IsSuccessStatusCode) DeveloperRequestDiagnostics.RecordFailure(trace);
                    DiagnosticLog.Write("http", completionOption == HttpCompletionOption.ResponseHeadersRead ? "headers" : "completed", attempt, (int)response.StatusCode, clock.ElapsedMilliseconds, trace);
                    try
                    {
                        if (generation != CX_RAI.Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
                        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
                        if (cancelRefreshWait) cancellationToken.ThrowIfCancellationRequested();
                        if (attempt == 0)
                        {
                            Task<AutoLoginResult> pendingRefresh = AuthService.Instance.TryRefreshAuthenticationWithDiagnosticAsync();
                            AutoLoginResult refresh = cancelRefreshWait
                                ? await WaitForSharedRefreshAsync(pendingRefresh, cancellationToken)
                                : await pendingRefresh;
                            if (generation != CX_RAI.Models.ServerConfig.AuthGeneration) throw new OperationCanceledException();
                            if (cancelRefreshWait) cancellationToken.ThrowIfCancellationRequested();
                            if (refresh.Success)
                            {
                                response.Dispose();
                                continue; // 用新 token 重建请求重试
                            }
                            // Network/429/5xx failures do not revoke the saved session.
                            if (refresh.CredentialInvalid) onAuthFailed?.Invoke();
                        }
                        else
                            onAuthFailed?.Invoke();
                        return response;
                    }
                    catch
                    {
                        response.Dispose();
                        throw;
                    }
                }
            }
            return null;
        }

        private static async Task<AutoLoginResult> WaitForSharedRefreshAsync(
            Task<AutoLoginResult> pendingRefresh, CancellationToken cancellationToken)
        {
            // Only abandon this caller's wait; authentication can still serve foreground work.
            _ = pendingRefresh.ContinueWith(completed => { var observed = completed.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            cancellationToken.ThrowIfCancellationRequested();
            if (!cancellationToken.CanBeCanceled) return await pendingRefresh.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(pendingRefresh, cancelled.Task).ConfigureAwait(false) != pendingRefresh)
                    throw new OperationCanceledException(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return await pendingRefresh.ConfigureAwait(false);
            }
        }
    }
}
