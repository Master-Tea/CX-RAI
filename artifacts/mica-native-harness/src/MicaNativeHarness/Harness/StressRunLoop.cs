using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace MicaNativeHarness.Harness
{
    internal sealed class StressRunResult
    {
        public bool Started;
        public bool Completed;
        public int SamplesCompleted;
        public int RequestedSamples;
        public long DurationMs;
        public string Failure;
        public string AcceptanceJson = "null";
        public string ExecutionJson = "null";
    }

    internal static class StressRunLoop
    {
        public static bool IsRunning { get; private set; }
        public static int CurrentSweep { get; private set; }
        public static string CurrentPhase { get; private set; } = "idle";
        public static void Phase(string phase)
        {
            CurrentPhase = phase;
            HarnessLocalLog.Stage("sweep " + CurrentSweep + " phase=" + phase);
        }
        public static CancellationTokenSource Cancellation { get; private set; }

        public static async Task<StressRunResult> RunAsync(
            int samples,
            HarnessBootstrapper options,
            NativeExecutionLease execution,
            StressScenario scenario,
            Action<string> progress,
            Func<MaterialMetricsSnapshot, Task> snapshotReady)
        {
            var result = new StressRunResult
            {
                RequestedSamples = samples,
                Started = false,
                Completed = false,
                Failure = null
            };

            if (IsRunning)
            {
                result.Failure = "already-running";
                return result;
            }

            IsRunning = true;
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(execution.Token);
            CancellationToken token = Cancellation.Token;
            var stopwatch = Stopwatch.StartNew();
            result.Started = true;

            try
            {
                scenario.BeginRun(options);
                DpChangeInstrumentation.AttachTree(Windows.UI.Xaml.Window.Current.Content);
                DpChangeInstrumentation.BeginWindow();
                for (int sweep = 1; sweep <= samples; sweep++)
                {
                    if (token.IsCancellationRequested) break;
                    CurrentSweep = sweep;
                    HarnessLocalLog.Stage("sweep " + sweep + " begin");
                    await scenario.PrepareSweepAsync(sweep, token);
                    HarnessLocalLog.Stage("sweep " + sweep + " scenario end; metrics begin");
                    DpWindowResult dp = DpChangeInstrumentation.EndWindow();
                    MaterialMetricsSnapshot snapshot = await MaterialMetrics.CaptureAsync(
                        "latency-sweep-" + sweep.ToString(CultureInfo.InvariantCulture),
                        Windows.UI.Xaml.Window.Current.Content as Windows.UI.Xaml.FrameworkElement,
                        sweep,
                        dp);
                    await snapshotReady(snapshot);
                    result.SamplesCompleted = sweep;
                    Phase("checkpoint begin collect=" + (sweep % 10 == 0));
                    await scenario.Acceptance.CheckpointAsync(sweep, sweep % 10 == 0);
                    Phase("checkpoint end");
                    HarnessLocalLog.Stage("sweep " + sweep + " end");
                    progress(snapshot.Sweep.ToString(CultureInfo.InvariantCulture) + "/" + samples.ToString(CultureInfo.InvariantCulture) + " " + snapshot.Markdown.Replace(Environment.NewLine, " | "));
                    DpChangeInstrumentation.BeginWindow();
                    await Task.Delay(4);
                }

                if (!token.IsCancellationRequested && result.SamplesCompleted == samples)
                {
                    result.Completed = true;
                }
            }
            catch (OperationCanceledException) { result.Failure = execution.Failure ?? "cancelled"; }
            catch (Exception exception)
            {
                HarnessLocalLog.Stage("RUN_EXCEPTION " + exception);
                result.Failure = exception.ToString();
                HarnessLocalLog.Line("RUN_EXCEPTION " + exception);
            }
            finally
            {
                Phase("cleanup begin");
                MaterialMetrics.ReleaseReferences();
                try
                {
                    if (scenario.Acceptance != null)
                    {
                        await scenario.CleanupAsync(result.SamplesCompleted);
                        if (!execution.Valid) { result.Completed = false; result.Failure = execution.Failure ?? "execution-lease-invalid"; }
                        result.AcceptanceJson = scenario.Acceptance.Json(result, options);
                    }
                }
                catch (Exception cleanup)
                {
                    result.Completed = false; result.Failure = (result.Failure ?? "") + " cleanup: " + cleanup;
                    HarnessLocalLog.Stage("CLEANUP_EXCEPTION " + cleanup);
                }
                stopwatch.Stop();
                result.DurationMs = stopwatch.ElapsedMilliseconds;
                DpChangeInstrumentation.DetachAll();
                NativeAcceptance.Current = null;
                IsRunning = false;
                Phase("run finished");
                if (Cancellation != null)
                {
                    Cancellation.Dispose();
                    Cancellation = null;
                }
            }
            return result;
        }

        public static void RequestStop()
        {
            if (Cancellation != null) Cancellation.Cancel();
        }
    }
}