using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using MicaNativeHarness.Harness;
using MicaNativeHarness.Stubs;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MicaNativeHarness
{
    public sealed partial class MainPage : Page
    {
        private readonly List<MaterialMetricsSnapshot> _samples = new List<MaterialMetricsSnapshot>();
        private HarnessBootstrapper _bootstrap;
        private StressScenario _scenario;
        private bool _started;

        public MainPage()
        {
            HarnessLocalLog.Stage("MainPage.ctor InitializeComponent begin");
            InitializeComponent();
            HarnessLocalLog.Stage("MainPage.ctor InitializeComponent end");
            PopupBoundaryText.Text = "QA window is isolated; production CX RAI process/window is not touched.";
            Loaded += OnLoaded;
            StartButton.Click += OnStartClick;
            StopButton.Click += OnStopClick;
            RefreshButton.Click += OnManualButton;
            ThemeToggleButton.Click += OnManualButton;
            PopoutButton.Click += OnManualButton;
            ToggleButton.Click += OnManualButton;
        }

        public int Sweep
        {
            get { return _samples.Count + 1; }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            HarnessLocalLog.Stage("MainPage.OnNavigatedTo");
            base.OnNavigatedTo(e);
            string arguments = e.Parameter as string;
            _bootstrap = HarnessBootstrapper.Parse(arguments);
            RunPhaseText.Text = _bootstrap.AutoRun ? "auto-run armed" : "idle";
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            HarnessLocalLog.Stage("MainPage.Loaded");
            if (_started) return;
            _started = true;
            await RunStartupAsync();
        }

        private async Task RunStartupAsync()
        {
            if (_bootstrap == null) _bootstrap = HarnessBootstrapper.Parse(string.Empty);
            LinkedHarnessInfo.SnapshotHash = LinkedProductionFileInfo.Sha256;
            LinkedHarnessInfo.SnapshotPath = LinkedProductionFileInfo.SnapshotPath;
            try
            {
                if (!_bootstrap.VisualTransitions) ((Frame)Window.Current.Content).RequestedTheme = ElementTheme.Dark;
                HarnessLocalLog.Stage("material InitializeWindow begin");
                Windows11VisualStyleService.InitializeWindow(Window.Current.Content as Frame);
                HarnessLocalLog.Stage("material InitializeWindow end");
                var host = new Grid();
                Grid.SetRowSpan(host, 3);
                DetailHost.Children.Add(host);
                _scenario = new StressScenario(host);
                MaterialAccessTelemetry.InitializeWindowCalls++;
                _scenario.VisualTransitions = _bootstrap.VisualTransitions;
                HarnessLocalLog.Stage("scenario initialize begin visualTransitions=" + _scenario.VisualTransitions);
                await _scenario.InitializeAsync();
                HarnessLocalLog.Stage("scenario initialize end");
                RunPhaseText.Text = "ready";
                StatusText.Text = "ready; real UWP tree probes enabled";
                EnabledText.Text = "device=" + DeviceCompatibilityService.DeviceFamily +
                    "\nbuild=" + DeviceCompatibilityService.WindowsBuildNumber +
                    "\nacrylic=" + DeviceCompatibilityService.SupportsAcrylicBrush +
                    "\ncorner=" + DeviceCompatibilityService.SupportsControlCornerRadius +
                    "\nservice enabled=" + Windows11VisualStyleService.IsEnabled;
                if (_bootstrap.AutoRun)
                {
                    await Task.Delay(400);
                    await StartRunAsync(_bootstrap.AutoSamples);
                }
                else
                {
                    _bootstrap.WriteBoundary(new StressRunResult { RequestedSamples = 0, SamplesCompleted = 0, Completed = false, DurationMs = 0 });
                    await HarnessLocalLog.FlushAsync(DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-interactive-boundary");
                }
            }
            catch (Exception exception)
            {
                HarnessLocalLog.Stage("STARTUP_EXCEPTION " + exception);
                if (_bootstrap.ExitAfterRun) { HarnessLocalLog.Stage("QA exit startup failure"); Application.Current.Exit(); }
                StatusText.Text = "startup failed: " + exception.Message;
                HarnessLocalLog.Line("STARTUP_EXCEPTION " + exception);
            }
        }

        private async void OnStartClick(object sender, RoutedEventArgs e)
        {
            await StartRunAsync(_bootstrap.AutoSamples);
        }

        private async Task StartRunAsync(int samples)
        {
            if (StressRunLoop.IsRunning) return;
            _samples.Clear();
            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            RunPhaseText.Text = "running";
            RunProgressText.Text = "0/" + samples.ToString(CultureInfo.InvariantCulture);

            using (var execution = new NativeExecutionLease())
            {
            if (!await execution.RequestAsync())
            {
                var unavailable = new StressRunResult { RequestedSamples = samples, Failure = execution.Failure, ExecutionJson = execution.Json() };
                StatusText.Text = unavailable.Failure;
                StartButton.IsEnabled = true; StopButton.IsEnabled = false;
                await SaveEvidenceAsync(unavailable);
                if (_bootstrap.ExitAfterRun) Application.Current.Exit();
                return;
            }
            var stopwatch = Stopwatch.StartNew();
            StressRunResult result = await StressRunLoop.RunAsync(
                samples,
                _bootstrap,
                execution,
                _scenario,
                line =>
                {
                    RunProgressText.Text = "progress " + _samples.Count.ToString(CultureInfo.InvariantCulture) + "/" + samples.ToString(CultureInfo.InvariantCulture) + " latest: " + line;
                },
                snapshot =>
                {
                    _samples.Add(snapshot);
                    UiHeartbeatText.Text = "heartbeat max lag=" + _scenario.Acceptance.HeartbeatMaxMs + "ms";
                    RunPhaseText.Text = "sweep " + snapshot.Sweep.ToString(CultureInfo.InvariantCulture);
                    RunProgressText.Text = snapshot.Sweep.ToString(CultureInfo.InvariantCulture) + "/" + samples.ToString(CultureInfo.InvariantCulture) + " " + snapshot.Totals;
                    return Task.CompletedTask;
                });
            stopwatch.Stop();

            if (result.Completed)
            {
                RunPhaseText.Text = "capture phase complete";
                RunProgressText.Text = "captured " + result.SamplesCompleted + " sweeps; brush summary follows";
                await Task.Delay(250);
                // The recorded sweep is the full measurement; no unrecorded extra sweeps.
                RunPhaseText.Text = "ready";
                StatusText.Text = "completed " + result.SamplesCompleted + " sweeps in " + result.DurationMs + " ms";
            }
            else
            {
                RunPhaseText.Text = "incomplete";
                StatusText.Text = "not completed: " + (result.Failure ?? "cancelled");
            }

            StopButton.IsEnabled = false;
            StartButton.IsEnabled = true;
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            if (result.AcceptanceJson != "null") StatusText.Text += result.AcceptanceJson.Contains("\"accepted\":true") ? "; native acceptance PASS" : "; native acceptance FAIL/inconclusive (see JSON)";
            result.ExecutionJson = execution.Json();
            _bootstrap.WriteBoundary(result);
            await SaveEvidenceAsync(result);
            if (_bootstrap.ExitAfterRun) { HarnessLocalLog.Stage("QA exit after evidence"); Application.Current.Exit(); }
            }
        }

        private async void OnManualButton(object sender, RoutedEventArgs e)
        {
            if (StressRunLoop.IsRunning || _scenario == null) return;
            if (ReferenceEquals(sender, RefreshButton)) Windows11VisualStyleService.Refresh();
            else if (ReferenceEquals(sender, ToggleButton)) await _scenario.ToggleMaterialAsync();
            else StatusText.Text = "Theme/popup changes require --visual-transitions in the automated scenario.";
        }

        private async void OnStopClick(object sender, RoutedEventArgs e)
        {
            StressRunLoop.RequestStop();
            await Task.CompletedTask;
        }

        private async Task SaveEvidenceAsync(StressRunResult result)
        {
            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            HarnessLocalLog.Stage("result write begin");

            var payload = new StringBuilder();
            payload.AppendLine("{");
            payload.AppendLine("  \"harness\": \"MicaNativeHarness.QA\",");
            payload.AppendLine("  \"package_identity\": " + MaterialMetrics.JsonString(Windows.ApplicationModel.Package.Current.Id.Name) + ",");
            payload.AppendLine("  \"variant\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.Variant) + ",");
            payload.AppendLine("  \"visual_transitions\": " + (_bootstrap.VisualTransitions ? "true" : "false") + ",");
            payload.AppendLine("  \"linked_source_path\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.SourcePath) + ",");
            payload.AppendLine("  \"linked_source_sha256\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.Sha256) + ",");
            payload.AppendLine("  \"linked_stream_reveal_sha256\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.StreamRevealSha256) + ",");
            payload.AppendLine("  \"background_reference_sha256\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.BackgroundReferenceSha256) + ",");
            payload.AppendLine("  \"background_runtime\": \"QA stub; source snapshot is reference only\",");
            payload.AppendLine("  \"linked_presentation_sha256\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.PresentationSha256) + ",");
            payload.AppendLine("  \"linked_source_revision\": " + MaterialMetrics.JsonString(LinkedProductionFileInfo.SourceRevision) + ",");
            payload.AppendLine("  \"activation_source\": " + MaterialMetrics.JsonString(LinkedHarnessInfo.ActivationSource) + ",");
            payload.AppendLine("  \"started_by_qa_runner\": " + (_bootstrap.WasActivated ? "true" : "false") + ",");
            payload.AppendLine("  \"completed\": " + (result.Completed ? "true" : "false") + ",");
            payload.AppendLine("  \"samples_completed\": " + result.SamplesCompleted + ",");
            payload.AppendLine("  \"requested_samples\": " + result.RequestedSamples + ",");
            payload.AppendLine("  \"duration_ms\": " + result.DurationMs + ",");
            payload.AppendLine("  \"settle_ms\": " + _bootstrap.SettleMs + ",");
            payload.AppendLine("  \"stream_chunks_per_cycle\": " + _bootstrap.StreamChunks + ",");
            payload.AppendLine("  \"refresh_burst_per_cycle\": " + _bootstrap.RefreshBurst + ",");
            payload.AppendLine("  \"extended_execution\": " + result.ExecutionJson + ",");
            payload.AppendLine("  \"acceptance\": " + result.AcceptanceJson + ",");
            payload.AppendLine("  \"failure\": " + MaterialMetrics.JsonString(result.Failure) + ",");
            payload.AppendLine("  \"samples\": [");
            for (int i = 0; i < _samples.Count; i++)
            {
                payload.Append("    ").Append(_samples[i].ToJsonFragment());
                if (i < _samples.Count - 1) payload.Append(',');
                payload.AppendLine();
            }
            payload.AppendLine("  ],");
            payload.AppendLine("  \"telemetry\": " + MaterialMetrics.JsonString(HarnessBootstrapper.MaterialAccessTelemetryCounters()));
            payload.AppendLine("}");
            var evidenceFolder = await Windows.Storage.ApplicationData.Current.LocalFolder.CreateFolderAsync("mica-native-harness", Windows.Storage.CreationCollisionOption.OpenIfExists);
            var evidence = await evidenceFolder.CreateFileAsync("result-" + LinkedProductionFileInfo.Variant + "-" + stamp + ".json", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            await Windows.Storage.FileIO.WriteTextAsync(evidence, payload.ToString());
            HarnessLocalLog.Stage("result write end path=" + evidence.Path);
            string path = await HarnessLocalLog.FlushAsync(stamp + "-" + (result.Completed ? "complete" : "partial"));
            RunPathText.Text = "QA LocalFolder: " + path;
            if (_bootstrap.CaptureScreenshot)
            {
                HarnessLocalLog.Stage("screenshot begin timeout=5000ms");
                Task<string> capture = HarnessScreenshot.CaptureAsync(this, "harness-final", stamp);
                Task winner = await Task.WhenAny(capture, Task.Delay(5000));
                string outcome = winner == capture ? await capture : "timeout: capture is not cancellable; no retry";
                HarnessLocalLog.Stage("screenshot end " + outcome);
            }
            else HarnessLocalLog.Stage("screenshot skipped (explicit opt-in required)");
        }
    }
}
