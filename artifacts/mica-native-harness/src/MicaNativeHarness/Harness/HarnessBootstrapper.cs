using System.Reflection;
using System;
using CX_RAI.Services;
using MicaNativeHarness.Stubs;

namespace MicaNativeHarness.Harness
{
    internal static class LinkedHarnessInfo
    {
        public static string ActivationSource = "unknown";
        public static string SnapshotHash = "unset";
        public static string SnapshotPath;
    }

    internal sealed class HarnessBootstrapper
    {
        public bool WasActivated;
        public bool AutoRun;
        public int AutoSamples;
        public bool VisualTransitions;
        public bool CaptureScreenshot;
        public bool ExitAfterRun;
        public int SettleMs = 500;
        public int StreamChunks = 24;
        public int RefreshBurst = 32;
        public int MaxLagMs = 250;
        public string ActivationArguments;

        public static HarnessBootstrapper Parse(string arguments)
        {
            var bootstrap = new HarnessBootstrapper
            {
                ActivationArguments = arguments ?? string.Empty,
                AutoRun = false,
                AutoSamples = 100,
                WasActivated = !string.IsNullOrWhiteSpace(arguments)
            };
            if (string.IsNullOrWhiteSpace(arguments))
            {
                LinkedHarnessInfo.ActivationSource = "interactive";
                return bootstrap;
            }

            string value = arguments.Trim();
            LinkedHarnessInfo.ActivationSource = value;
            foreach (string token in value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("autorun=", StringComparison.OrdinalIgnoreCase))
                {
                    int parsed;
                    if (!int.TryParse(token.Substring(8), out parsed) || parsed < 1 || parsed > 500)
                        throw new ArgumentException("autorun must be 1..500");
                    bootstrap.AutoRun = true;
                    bootstrap.AutoSamples = parsed;
                }
                else if (token.StartsWith("settle-ms=")) bootstrap.SettleMs = Bounded(token, 100, 5000);
                else if (token.StartsWith("stream-chunks=")) bootstrap.StreamChunks = Bounded(token, 1, 200);
                else if (token.StartsWith("refresh-burst=")) bootstrap.RefreshBurst = Bounded(token, 1, 1000);
                else if (token.StartsWith("max-lag-ms=")) bootstrap.MaxLagMs = Bounded(token, 50, 5000);
                else if (token == "--exit-after-run") bootstrap.ExitAfterRun = true;
                else if (token == "--visual-transitions") bootstrap.VisualTransitions = true;
                else if (token == "--capture-screenshot") bootstrap.CaptureScreenshot = true;
                else throw new ArgumentException("Unknown QA argument: " + token);
            }
            return bootstrap;
        }

        private static int Bounded(string token, int min, int max)
        {
            int value;
            if (!int.TryParse(token.Substring(token.IndexOf('=') + 1), out value) || value < min || value > max)
                throw new ArgumentException("Out of range QA argument: " + token);
            return value;
        }

        public void WriteBoundary(StressRunResult run)
        {
            HarnessLocalLog.Line("ACTIVATED_BY_QA_RUNNER=" + WasActivated);
            HarnessLocalLog.Line("AUTO_RUN=" + AutoRun);
            HarnessLocalLog.Line("ACTIVATION_SOURCE=" + LinkedHarnessInfo.ActivationSource);
            HarnessLocalLog.Line("REQUESTED_SAMPLES=" + run.RequestedSamples);
            HarnessLocalLog.Line("SAMPLES_COMPLETED=" + run.SamplesCompleted);
            HarnessLocalLog.Line("RUN_COMPLETED=" + run.Completed);
            HarnessLocalLog.Line("RUN_DURATION_MS=" + run.DurationMs);
            HarnessLocalLog.Line("SNAPSHOT_HASH=" + LinkedHarnessInfo.SnapshotHash);
            HarnessLocalLog.Line("SNAPSHOT_PATH=" + LinkedHarnessInfo.SnapshotPath);
            HarnessLocalLog.Line("REAL_DEVICE_FAMILY=" + DeviceCompatibilityService.DeviceFamily);
            HarnessLocalLog.Line("REAL_WINDOWS_BUILD=" + DeviceCompatibilityService.RealWindowsBuild);
            HarnessLocalLog.Line("ACRYLIC_TYPE_PRESENT=" + DeviceCompatibilityService.SupportsAcrylicBrush);
            HarnessLocalLog.Line("CORNER_RADIUS_PRESENT=" + DeviceCompatibilityService.SupportsControlCornerRadius);
            HarnessLocalLog.Line("SERVICE_IS_SUPPORTED=" + Windows11VisualStyleService.IsSupported);
            HarnessLocalLog.Line("SERVICE_IS_ENABLED=" + Windows11VisualStyleService.IsEnabled);
            HarnessLocalLog.Line("SERVICE_OWNS_WINDOW_BACKGROUND=" + DescribeOwnsWindowBackground());
            HarnessLocalLog.Line(MaterialAccessTelemetryCounters());
            HarnessLocalLog.Line("UI_THREAD_ID=" + Environment.CurrentManagedThreadId);
            HarnessLocalLog.Line("QA_PACKAGE_ONLY=true;REAL_CX_DATA_TOUCHED=false;REAL_CX_PROCESS_TOUCHED=false");
        }

        private static string DescribeOwnsWindowBackground()
        {
            var property = typeof(Windows11VisualStyleService).GetProperty("OwnsWindowBackground");
            if (property == null) return "not-present-in-this-snapshot";
            try { return property.GetValue(null).ToString(); }
            catch (Exception exception) { return "probe-failed:" + exception.GetType().Name; }
        }

        public static string MaterialAccessTelemetryCounters()
        {
            return "MATERIAL_ACCESS_TELEMETRY initialize=" + MaterialAccessTelemetry.InitializeWindowCalls +
                   ";refresh=" + MaterialAccessTelemetry.RefreshCalls +
                   ";refreshElement=" + MaterialAccessTelemetry.RefreshElementCalls +
                   ";styleRounded=" + MaterialAccessTelemetry.StyleRoundedControlCalls +
                   ";assistantBubble=" + MaterialAccessTelemetry.StyleAssistantReplyBubbleCalls +
                   ";userBubble=" + MaterialAccessTelemetry.StyleUserMessageBubbleCalls +
                   ";pageHeader=" + MaterialAccessTelemetry.SetPageHeaderBackgroundCalls +
                   ";flyout=" + MaterialAccessTelemetry.StyleFlyoutPresenterCalls +
                   ";menu=" + MaterialAccessTelemetry.StyleMenuFlyoutCalls +
                   ";toggle=" + MaterialAccessTelemetry.ToggleCalls +
                   ";theme=" + MaterialAccessTelemetry.ThemeSwitches +
                   ";page=" + MaterialAccessTelemetry.PageSwitches +
                   ";menuOpens=" + MaterialAccessTelemetry.MenuOpens +
                   ";flyoutOpens=" + MaterialAccessTelemetry.FlyoutOpens;
        }
    }
}
