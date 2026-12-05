using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.AppService;
using Windows.Foundation.Collections;

namespace CXRAIHelper
{
    // An AppService lifetime survives independently of the consolidated main view.
    internal static class ResidentWorkerConnection
    {
        private static readonly object Gate = new object();
        private static CancellationTokenSource _stop;
        private static TaskCompletionSource<bool> _ready;

        internal static async Task<bool> PrepareAsync(string family, string bridge)
        {
            Task<bool> ready;
            CancellationTokenSource lifetime;
            lock (Gate)
            {
                if (_stop == null)
                {
                    _stop = new CancellationTokenSource();
                    _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = RunAsync(family, bridge, _stop.Token);
                }
                ready = _ready.Task;
                lifetime = _stop;
            }
            bool success = await Task.WhenAny(ready, Task.Delay(5000)) == ready && await ready;
            if (!success)
                lock (Gate)
                    if (ReferenceEquals(_stop, lifetime)) Stop();
            return success;
        }

        private static async Task RunAsync(string family, string bridge, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    string lease = CommandEngine.ReadFileWithRetry(Path.Combine(bridge, "app-lifetime.json"), 1);
                    if (CommandEngine.ReadJsonBool(lease, "closed")) return;
                    using (var connection = new AppServiceConnection { AppServiceName = "CXRAIResidentWorker", PackageFamilyName = family })
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    {
                        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        connection.ServiceClosed += (sender, args) => ended.TrySetResult(true);
                        deadline.CancelAfter(TimeSpan.FromSeconds(5));
                        if (await connection.OpenAsync().AsTask(deadline.Token) != AppServiceConnectionStatus.Success)
                            throw new InvalidOperationException("Resident app service unavailable");
                        var response = await connection.SendMessageAsync(new ValueSet { ["operation"] = "ping" }).AsTask(deadline.Token);
                        object ready;
                        if (response.Status != AppServiceResponseStatus.Success || !response.Message.TryGetValue("ready", out ready) || !(ready is bool) || !(bool)ready)
                            throw new InvalidOperationException("Resident worker did not acknowledge startup");
                        stop.ThrowIfCancellationRequested();
                        lock (Gate)
                            if (!stop.IsCancellationRequested) _ready.TrySetResult(true);
                        using (stop.Register(() => ended.TrySetCanceled())) await ended.Task;
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception ex) { SelectionHookService.Log("后台服务连接：" + ex.Message); }
                // Windows ends AppService deferrals at its execution budget. Reopen
                // the background entry without activating or recreating a UI view.
                lock (Gate)
                    if (!stop.IsCancellationRequested && _ready.Task.IsCompleted)
                        _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try { await Task.Delay(500, stop); }
                catch (OperationCanceledException) { return; }
            }
        }

        internal static void Stop()
        {
            lock (Gate)
            {
                _stop?.Cancel();
                _stop?.Dispose();
                _stop = null;
                _ready?.TrySetResult(false);
            }
        }
    }
}
