using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MicaNativeHarness.Harness
{
    // All probes below read native XAML objects or OS counters. Weak wrapper collection
    // is managed retention evidence; it does not prove release of GPU/COM resources.
    internal sealed class NativeAcceptance
    {
        private sealed class Retired { public WeakReference Target; public int Sweep; }
        private readonly List<Retired> _retired = new List<Retired>();
        private readonly List<ulong> _memory = new List<ulong>();
        private readonly List<long> _streamLatency = new List<long>();
        private readonly List<long> _dispatcherLatency = new List<long>();
        private readonly List<string> _violations = new List<string>();
        private DispatcherTimer _heartbeat;
        private Stopwatch _clock;
        private long _previous;
        private int _activationStart;
        public static bool AppInBackground;
        public static string LastActivationState = "unknown";
        private bool _startedVisible, _startedBackground, _startedDeactivated;
        private bool _intervalEnvironment, _intervalActivation, _intervalForcedGc, _forcedGcActive;
        private int _hiddenDuringRun, _backgroundDuringRun, _gcCheckpoints, _heartbeatExceeded;
        private int _gc0, _gc1, _gc2;
        private long _gcWallMaxMs, _refreshBurstMaxMs, _refreshCallMaxMs;
        private long _gcMonitoredWallMaxMs;
        private int _gcMonitoredCheckpoints;
        private string _peakHeartbeat = "null";
        private readonly List<string> _heartbeatExceedances = new List<string>();
        private DateTimeOffset _startedUtc;
        public static NativeAcceptance Current;
        public static int LaunchCalls;
        public static int ActivateCalls;
        public static int ActivationEvents;
        public int ViolationCount;
        public int SettingsOpened, SettingsClosed, PagesLoaded, PagesUnloaded;
        public int OffChecks, OnChecks, OwnershipChecks, RefreshRequests, StableChecks;
        public int ReleasedProbes, RetiredTotal, RetiredAlive, RetiredOldAlive;
        public int StreamChunks, StreamApplied, StreamTailFlushes, StreamMismatches;
        public int CallbackPeak, CallbacksAfterCleanup, HeartbeatTicks;
        public long HeartbeatMaxMs, StreamMaxMs, DispatcherMaxMs;
        public ulong MemoryGrowthBytes;
        public int ActivationChanges;
        public int MaxLagMs;
        public bool Supported;
        public bool HighContrast;
        public int NativeOwnershipOnChecks;
        public int OwnershipApiMissingChecks;

        public void Begin(int maxLagMs)
        {
            Current = this;
            MaxLagMs = maxLagMs;
            Supported = Windows11VisualStyleService.IsSupported;
            HighContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            _activationStart = ActivationEvents;
            _clock = Stopwatch.StartNew();
            _startedUtc = DateTimeOffset.UtcNow;
            _previous = 0;
            _startedVisible = Window.Current.Visible;
            _startedBackground = AppInBackground;
            _startActivationState = LastActivationState;
            _startedDeactivated = LastActivationState == "Deactivated";
            _intervalEnvironment = !_startedVisible || _startedBackground;
            _gc0 = GC.CollectionCount(0); _gc1 = GC.CollectionCount(1); _gc2 = GC.CollectionCount(2);
            _heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _heartbeat.Tick += Heartbeat;
            _heartbeat.Start();
        }
        private void Heartbeat(object sender, object args)
        {
            long now = _clock.ElapsedMilliseconds;
            long lag = Math.Max(0, now - _previous - 50);
            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
            if (lag > HeartbeatMaxMs || lag > MaxLagMs)
            {
                string sample = "{\"interval_start_ms\":" + _previous + ",\"interval_end_ms\":" + now +
                    ",\"lag_ms\":" + lag + ",\"sweep_at_end\":" + StressRunLoop.CurrentSweep +
                    ",\"phase_at_end\":" + MaterialMetrics.JsonString(StressRunLoop.CurrentPhase) +
                    ",\"visible_at_end\":" + Bool(Window.Current.Visible) + ",\"background_at_end\":" + Bool(AppInBackground) +
                    ",\"activation_state_at_end\":" + MaterialMetrics.JsonString(LastActivationState) +
                    ",\"overlaps_environment_change_or_background\":" + Bool(_intervalEnvironment) +
                    ",\"overlaps_activation_change\":" + Bool(_intervalActivation) +
                    ",\"overlaps_qa_gc_checkpoint\":" + Bool(_intervalForcedGc) +
                    ",\"managed_gc_collections\":[" + (gc0 - _gc0) + "," + (gc1 - _gc1) + "," + (gc2 - _gc2) + "]}";
                if (lag > HeartbeatMaxMs) _peakHeartbeat = sample;
                if (lag > MaxLagMs) { _heartbeatExceeded++; if (_heartbeatExceedances.Count < 100) _heartbeatExceedances.Add(sample); }
            }
            // The raw interval and strict threshold always include GC/background/focus changes.
            HeartbeatMaxMs = Math.Max(HeartbeatMaxMs, lag);
            _previous = now;
            _gc0 = gc0; _gc1 = gc1; _gc2 = gc2;
            _intervalEnvironment = !Window.Current.Visible || AppInBackground;
            _intervalActivation = false; _intervalForcedGc = _forcedGcActive;
            HeartbeatTicks++;
        }
        private static string Bool(bool value) { return value ? "true" : "false"; }
        public static void ObserveLifecycle(string state)
        {
            if (state == "EnteredBackground") AppInBackground = true;
            else if (state == "LeavingBackground") AppInBackground = false;
            else if (state.StartsWith("Window.Activated=", StringComparison.Ordinal)) LastActivationState = state.Substring("Window.Activated=".Length);
            var current = Current;
            if (current == null) return; // Initial launch events establish state; they are not run churn.
            if (state == "EnteredBackground") { current._backgroundDuringRun++; current._intervalEnvironment = true; }
            if (state == "Window.Visible=False") { current._hiddenDuringRun++; current._intervalEnvironment = true; }
            if (state.StartsWith("Window.Activated=", StringComparison.Ordinal)) current._intervalActivation = true;
        }
        public void RefreshTiming(long burstMs, long callMs)
        {
            _refreshBurstMaxMs = Math.Max(_refreshBurstMaxMs, burstMs);
            _refreshCallMaxMs = Math.Max(_refreshCallMaxMs, callMs);
        }
        private bool EnvironmentClean { get { return _startedVisible && !_startedBackground && !_startedDeactivated && _startActivationState != "unknown" && _hiddenDuringRun == 0 && _backgroundDuringRun == 0 && ActivationChanges == 0; } }
        private string TimingJson()
        {
            return "{\"started_utc\":" + MaterialMetrics.JsonString(_startedUtc.ToString("o")) +
                ",\"run_started_visible\":" + Bool(_startedVisible) + ",\"run_started_in_background\":" + Bool(_startedBackground) +
                ",\"run_started_activation_state\":" + MaterialMetrics.JsonString(_startActivationState) +
                ",\"hidden_events_during_run\":" + _hiddenDuringRun + ",\"background_events_during_run\":" + _backgroundDuringRun +
                ",\"heartbeat_limit_exceeded_count\":" + _heartbeatExceeded + ",\"heartbeat_peak\":" + _peakHeartbeat +
                ",\"heartbeat_exceedances\":[" + string.Join(",", _heartbeatExceedances) + "]" +
                ",\"heartbeat_exceedances_truncated\":" + Bool(_heartbeatExceeded > _heartbeatExceedances.Count) +
                ",\"qa_gc_checkpoint_count\":" + _gcCheckpoints + ",\"qa_gc_checkpoint_wall_max_ms\":" + _gcWallMaxMs +
                ",\"qa_gc_checkpoints_while_heartbeat_active\":" + _gcMonitoredCheckpoints + ",\"qa_gc_wall_max_while_heartbeat_active_ms\":" + _gcMonitoredWallMaxMs +
                ",\"refresh_burst_sync_max_ms\":" + _refreshBurstMaxMs + ",\"refresh_call_sync_max_ms\":" + _refreshCallMaxMs +
                ",\"attribution_scope\":\"Overlap is correlation, not proof of cause; all raw delays still gate acceptance. GC checkpoint wall includes scheduling/finalizer wait, not measured GC CPU time. Lock state is not directly observed.\"}";
        }
        private string _startActivationState;
        public void Violation(string value)
        {
            ViolationCount++;
            if (_violations.Count < 100) _violations.Add(value);
            HarnessLocalLog.Line("NATIVE_VIOLATION " + value);
        }
        public void ObservePage(Page page)
        {
            page.NavigationCacheMode = Windows.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
            page.Loaded += (sender, args) => { PagesLoaded++; DpChangeInstrumentation.AttachTree((DependencyObject)sender); };
            page.Unloaded += (sender, args) => { PagesUnloaded++; DpChangeInstrumentation.DetachTree((DependencyObject)sender); };
        }
        public void Retire(object target, int sweep)
        {
            if (target == null) return;
            _retired.Add(new Retired { Target = new WeakReference(target), Sweep = sweep });
            RetiredTotal++;
        }
        public void CheckOwnership(string phase, bool? expected)
        {
            OwnershipChecks++;
            var property = typeof(Windows11VisualStyleService).GetProperty("OwnsWindowBackground");
            if (property == null) { OwnershipApiMissingChecks++; Violation("ownership API missing: " + phase); return; }
            bool owns = (bool)property.GetValue(null);
            if (phase == "mica-on" && owns) NativeOwnershipOnChecks++;
            var root = Window.Current.Content as Frame;
            bool rootHost = IsHost(root == null ? null : root.Background);
            int nestedHosts = CountHost(root) - (rootHost ? 1 : 0);
            bool nestedAllowed = phase == "QA-custom-background" ? nestedHosts <= 1 : nestedHosts == 0;
            if (owns != rootHost || !nestedAllowed || (expected.HasValue && expected.Value != owns))
                Violation(phase + ": owns=" + owns + ";rootHost=" + rootHost + ";nestedHost=" + nestedHosts);
        }
        private static bool IsHost(Brush brush)
        {
            var acrylic = brush as AcrylicBrush;
            return acrylic != null && acrylic.BackgroundSource == AcrylicBackgroundSource.HostBackdrop;
        }
        private static int CountHost(DependencyObject root)
        {
            if (root == null) return 0;
            Brush brush = root is Border ? ((Border)root).Background : root is Panel ? ((Panel)root).Background : root is Control ? ((Control)root).Background : null;
            int count = IsHost(brush) ? 1 : 0;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) count += CountHost(VisualTreeHelper.GetChild(root, i));
            return count;
        }
        public void Stable(Brush before, Brush after, DpWindowResult dp)
        {
            StableChecks++;
            if (!ReferenceEquals(before, after) || dp.BrushChurn != 0)
                Violation("idle refresh changed brush identity;churn=" + dp.BrushChurn);
        }
        public void StreamLatency(long milliseconds)
        {
            _streamLatency.Add(milliseconds); StreamMaxMs = Math.Max(StreamMaxMs, milliseconds);
        }
        public async Task MeasureDispatcherAsync()
        {
            var watch = Stopwatch.StartNew();
            await Window.Current.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => {
                long elapsed = watch.ElapsedMilliseconds;
                _dispatcherLatency.Add(elapsed); DispatcherMaxMs = Math.Max(DispatcherMaxMs, elapsed);
            });
        }
        public async Task CheckpointAsync(int sweep, bool collect)
        {
            await MeasureDispatcherAsync();
            CallbackPeak = Math.Max(CallbackPeak, DpChangeInstrumentation.ActiveCallbacks);
            _memory.Add(MemoryManager.AppMemoryUsage);
            if (!collect) return;
            DpChangeInstrumentation.ReleaseWindowReferences();
            // Run collection off the UI thread; dispatcher work has already been drained.
            _forcedGcActive = true; _intervalForcedGc = true; _gcCheckpoints++;
            bool heartbeatActive = _heartbeat != null;
            if (heartbeatActive) _gcMonitoredCheckpoints++;
            var gcWatch = Stopwatch.StartNew();
            try { await Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }); }
            finally
            {
                _forcedGcActive = false;
                _gcWallMaxMs = Math.Max(_gcWallMaxMs, gcWatch.ElapsedMilliseconds);
                if (heartbeatActive) _gcMonitoredWallMaxMs = Math.Max(_gcMonitoredWallMaxMs, gcWatch.ElapsedMilliseconds);
            }
            await MeasureDispatcherAsync();
            RetiredAlive = 0; RetiredOldAlive = 0;
            foreach (var retired in _retired)
            {
                if (!retired.Target.IsAlive) continue;
                RetiredAlive++;
                if (retired.Sweep <= sweep - 4) RetiredOldAlive++;
            }
            _retired.RemoveAll(item => !item.Target.IsAlive);
            if (RetiredOldAlive > 4) Violation("retired wrappers older than 4 cycles alive=" + RetiredOldAlive);
            ReleasedProbes = RetiredTotal - RetiredAlive;
        }
        public async Task FinishAsync(int sweep)
        {
            _heartbeat.Stop(); _heartbeat.Tick -= Heartbeat; _heartbeat = null;
            ActivationChanges = ActivationEvents - _activationStart;
            DpChangeInstrumentation.DetachAll();
            CallbacksAfterCleanup = DpChangeInstrumentation.ActiveCallbacks;
            await CheckpointAsync(sweep + 4, true);
            Current = null;
            if (_memory.Count >= 20)
            {
                ulong first = Median(_memory.Skip(5).Take(10));
                ulong last = Median(_memory.Skip(Math.Max(0, _memory.Count - 10)));
                MemoryGrowthBytes = last > first ? last - first : 0;
            }
        }
        private static ulong Median(IEnumerable<ulong> values) { var sorted = values.OrderBy(value => value).ToArray(); return sorted[sorted.Length / 2]; }
        private static long P95(List<long> values) { if (values.Count == 0) return 0; var sorted = values.OrderBy(value => value).ToArray(); return sorted[(int)Math.Ceiling(sorted.Length * .95) - 1]; }
        public string Json(StressRunResult result, HarnessBootstrapper options)
        {
            bool coverage = SettingsOpened == result.RequestedSamples && SettingsClosed == SettingsOpened &&
                OffChecks == SettingsOpened && OnChecks == SettingsOpened &&
                StreamChunks == result.RequestedSamples * options.StreamChunks && StreamApplied == StreamChunks &&
                StreamTailFlushes == SettingsOpened && PagesLoaded == 2 * SettingsOpened && PagesUnloaded == PagesLoaded &&
                StableChecks == SettingsOpened && RefreshRequests == SettingsOpened * options.RefreshBurst;
            bool timing = StreamMaxMs <= MaxLagMs && DispatcherMaxMs <= MaxLagMs && HeartbeatMaxMs <= MaxLagMs;
            bool passed = result.Completed && result.RequestedSamples >= 20 && Supported && coverage && timing &&
                NativeOwnershipOnChecks == result.RequestedSamples && !HighContrast &&
                StreamMismatches == 0 && CallbacksAfterCleanup == 0 && RetiredOldAlive <= 4 &&
                MemoryGrowthBytes <= 64UL * 1024 * 1024 && ViolationCount == 0 &&
                ActivateCalls == 1 && LaunchCalls == 1 && ActivationChanges == 0 && EnvironmentClean;
            var reasons = new List<string>();
            if (!result.Completed) reasons.Add("run-incomplete");
            if (result.RequestedSamples < 20) reasons.Add("insufficient-cycles");
            if (!Supported || HighContrast) reasons.Add("material-unsupported-or-high-contrast");
            if (!coverage) reasons.Add("coverage-incomplete");
            if (NativeOwnershipOnChecks != result.RequestedSamples) reasons.Add("native-ownership-coverage-missing");
            if (StreamMaxMs > MaxLagMs) reasons.Add("stream-latency-threshold");
            if (DispatcherMaxMs > MaxLagMs) reasons.Add("dispatcher-latency-threshold");
            if (HeartbeatMaxMs > MaxLagMs) reasons.Add("heartbeat-lag-threshold");
            if (!_startedVisible || _hiddenDuringRun > 0) reasons.Add("window-hidden-contamination");
            if (_startedBackground || _backgroundDuringRun > 0) reasons.Add("background-contamination");
            if (_startedDeactivated) reasons.Add("run-started-deactivated");
            if (_startActivationState == "unknown") reasons.Add("initial-activation-state-unknown");
            if (ActivationChanges != 0) reasons.Add("activation-churn-during-run");
            if (ActivateCalls != 1 || LaunchCalls != 1) reasons.Add("unexpected-launch-or-activate-count");
            if (StreamMismatches != 0) reasons.Add("stream-mismatch");
            if (CallbacksAfterCleanup != 0) reasons.Add("qa-callbacks-remain-after-cleanup");
            if (RetiredOldAlive > 4) reasons.Add("retired-wrappers-threshold");
            if (MemoryGrowthBytes > 64UL * 1024 * 1024) reasons.Add("memory-growth-threshold");
            if (OwnershipApiMissingChecks != 0) reasons.Add("ownership-api-unavailable");
            if (ViolationCount != 0) reasons.Add("ownership-or-stability-violations");
            var fields = new List<string>();
            Action<string, object> add = (key, value) => fields.Add(MaterialMetrics.JsonString(key) + ":" + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
            add("accepted", passed ? "true" : "false"); add("native_material_supported", Supported ? "true" : "false");
            add("high_contrast", HighContrast ? "true" : "false"); add("native_ownership_on_checks", NativeOwnershipOnChecks);
            add("coverage_complete", coverage ? "true" : "false"); add("timing_within_threshold", timing ? "true" : "false");
            add("activate_calls", ActivateCalls); add("launch_calls", LaunchCalls); add("activation_changes_during_run", ActivationChanges);
            add("settings_opened", SettingsOpened); add("settings_closed", SettingsClosed); add("pages_loaded", PagesLoaded); add("pages_unloaded", PagesUnloaded);
            add("off_checks", OffChecks); add("on_checks", OnChecks); add("ownership_checks", OwnershipChecks); add("ownership_or_stability_violations", ViolationCount); add("ownership_api_missing_checks", OwnershipApiMissingChecks);
            add("stable_refresh_checks", StableChecks); add("refresh_requests", RefreshRequests);
            add("retired_probes", RetiredTotal); add("released_probes", ReleasedProbes); add("retired_alive", RetiredAlive); add("retired_old_alive", RetiredOldAlive);
            add("callback_peak", CallbackPeak); add("callbacks_after_cleanup", CallbacksAfterCleanup);
            add("dp_callback_lifetime_changes", DpChangeInstrumentation.LifetimeChanges);
            fields.Add("\"callback_count_scope\":" + MaterialMetrics.JsonString("QA DP observer registrations; lifetime counts property-change events, not production registrations"));
            add("stream_chunks_received", StreamChunks); add("stream_chunks_applied", StreamApplied); add("stream_tail_flushes", StreamTailFlushes); add("stream_mismatches", StreamMismatches);
            add("stream_latency_max_ms", StreamMaxMs); add("stream_latency_p95_ms", P95(_streamLatency));
            add("dispatcher_latency_max_ms", DispatcherMaxMs); add("dispatcher_latency_p95_ms", P95(_dispatcherLatency));
            add("heartbeat_ticks", HeartbeatTicks); add("heartbeat_lag_max_ms", HeartbeatMaxMs); add("memory_growth_bytes", MemoryGrowthBytes);
            add("max_lag_ms", MaxLagMs); add("max_retired_old_alive", 4); add("max_memory_growth_bytes", 67108864); add("minimum_acceptance_cycles", 20);
            add("environment_uncontaminated", Bool(EnvironmentClean));
            fields.Add("\"rejection_reasons\":[" + string.Join(",", reasons.Select(MaterialMetrics.JsonString)) + "]");
            fields.Add("\"timing_diagnostics\":" + TimingJson());
            fields.Add("\"violations\":[" + string.Join(",", _violations.Select(MaterialMetrics.JsonString)) + "]");
            fields.Add("\"scope\":" + MaterialMetrics.JsonString("native UWP/XAML + pinned material/reveal/presentation algorithms; QA config/background; synthetic stream; wrapper GC is not GPU/COM release"));
            return "{" + string.Join(",", fields) + "}";
        }
    }
}
