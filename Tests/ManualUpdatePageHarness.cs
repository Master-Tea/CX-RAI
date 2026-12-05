using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CXUpdate;
using CX_RAI.Services;
using Windows.Storage;
using Windows.UI.Xaml;
using static ManualUpdateHarness;

namespace CX_RAI.Views
{
    public class UserControl
    {
        public event EventHandler Unloaded;
        protected void Unload() => Unloaded?.Invoke(this, EventArgs.Empty);
    }

    internal sealed class ComboBoxItem { internal object Content; }
    internal sealed class TestControl
    {
        internal string Text;
        internal object Content;
        internal bool IsEnabled, IsIndeterminate;
        internal double Value;
        internal Visibility Visibility;
        internal int SelectedIndex;
        internal object SelectedItem => new ComboBoxItem { Content = new[] { "Automatic", "GitHub", "OneDrive", "Server" }[SelectedIndex] };
        internal void Begin() { }
        internal void Stop() { }
    }

    internal sealed class UISettings { internal bool AnimationsEnabled => true; }
    internal static class UiText
    {
        internal static string T(string text) => text;
        internal static string Get(string chinese, string english, string traditional) => chinese;
        internal static string FormatLanguages(string chinese, string english, string traditional, params object[] values) => string.Format(chinese, values);
    }

    internal static class Launcher
    {
        internal static int Calls;
        internal static bool Accepted;
        internal static Task<bool> LaunchFileAsync(StorageFile file)
        {
            Check(file.FileType == ".appxbundle", "The Windows launcher received a non-bundle");
            Calls++;
            return Task.FromResult(Accepted);
        }
    }

    internal sealed class CommandBridgeService
    {
        internal static bool IsSupported => !DeviceCompatibilityService.IsWindowsMobile;
        internal static readonly CommandBridgeService Instance = new CommandBridgeService();
        internal static int Calls;
        internal static string Outcome;
        internal bool Success => Outcome != "invalid-setup";
        internal string Stdout => Outcome;
        internal string Error => Outcome;
        internal Task<CommandBridgeService> OpenManualSetupAsync(Version version, string url, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(IsSupported && UpdatePolicy.IsOfficialSetup(url, version), "Nonofficial or mobile updater launch");
            Calls++;
            return Task.FromResult(this);
        }
    }

    internal sealed class InputEvent : SynchronizationContext
    {
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void OperationCompleted() => _done.TrySetResult(true);
        internal static async Task InvokeAsync(Action handler)
        {
            var input = new InputEvent();
            var previous = Current;
            SetSynchronizationContext(input);
            try { handler(); } finally { SetSynchronizationContext(previous); }
            if (await Task.WhenAny(input._done.Task, Task.Delay(TimeSpan.FromSeconds(15))) != input._done.Task)
                throw new TimeoutException("Manual update UI event did not finish");
        }
    }

    public sealed partial class ManualUpdateControl
    {
        private readonly TestControl UpdateSourceComboBox = new TestControl(), ResultPanel = new TestControl(),
            StageTitle = new TestControl(), UpdateStatusTextBlock = new TestControl(), UpdateProgressBar = new TestControl(),
            OpenUpdateButton = new TestControl(), CancelUpdateButton = new TestControl(), CheckForUpdatesButton = new TestControl(),
            AlternateUpdateButton = new TestControl(), AlternateUpdatePanel = new TestControl(), AlternateUpdateHint = new TestControl();
        private void InitializeComponent() { }

        internal static async Task ExerciseLoginAsync()
        {
            await OfflineUpdate.ResetAsync();
            var page = new ManualUpdateControl();
            Check(page.UpdateSourceComboBox.SelectedIndex == 0 && OfflineUpdate.Handler.Assets.IsEmpty, "Showing the inline updater downloaded before explicit input");
            page.UpdateSourceComboBox.SelectedIndex = 1;
            page.UpdateSource_Changed(null, null);
            await InputEvent.InvokeAsync(() => page.CheckForUpdatesButton_Click(null, null));
            Check(page._ready?.SetupUrl == OfflineUpdate.Git + OfflineUpdate.Setup && Equals(page.OpenUpdateButton.Content, page.BrandedLabel()) &&
                CommandBridgeService.Calls == 0 && Launcher.Calls == 0, "Login check ignored GitHub or launched without consent");
            CommandBridgeService.Outcome = "cancelled";
            await InputEvent.InvokeAsync(() => page.OpenUpdate_Click(null, null));
            Check(page.StageTitle.Text == "已取消" && page._ready != null && CommandBridgeService.Calls == 1, "UAC decline was not a retryable cancellation");
            CommandBridgeService.Outcome = "invalid-setup";
            string setupPath = page._ready.File.Path;
            await InputEvent.InvokeAsync(() => page.OpenUpdate_Click(null, null));
            Check(page._ready == null && !File.Exists(setupPath) && page.AlternateUpdatePanel.Visibility == Visibility.Visible &&
                OfflineUpdate.Handler.Assets.Count == 1 && Launcher.Calls == 0, "Rejected Setup launched, downloaded a fallback or left no explicit system fallback");
            await InputEvent.InvokeAsync(() => page.AlternateUpdate_Click(null, null));
            Check(page._ready == null && page.StageTitle.Text == "更新未就绪" && Launcher.Calls == 0 &&
                OfflineUpdate.Handler.Assets.SequenceEqual(new[] { OfflineUpdate.Git + OfflineUpdate.Setup, OfflineUpdate.Git + OfflineUpdate.Desktop }), "Explicit system fallback used a second mirror or opened an unsigned bundle");
            page.Unload();
            Check(page._ready == null && page._latest == null && page.StageTitle.Text == string.Empty && page.ResultPanel.Visibility == Visibility.Collapsed, "Detached update control retained its result");
        }

        internal static async Task ExerciseCachedPageAsync(string package, string number, bool mobile)
        {
            await OfflineUpdate.ResetAsync(mobile);
            OfflineUpdate.Handler.Release = number;
            CommandBridgeService.Calls = Launcher.Calls = 0;
            await WritePendingAsync(UpdatePolicy.ParseVersion(number), "Server", package);
            var page = new ManualUpdateControl();
            try
            {
                page.UpdateSourceComboBox.SelectedIndex = 3;
                await InputEvent.InvokeAsync(() => page.CheckForUpdatesButton_Click(null, null));
                Check(page.UpdateSourceComboBox.SelectedIndex == 3 && page._ready?.File.FileType == ".appxbundle" &&
                    Equals(page.OpenUpdateButton.Content, "在系统中确认更新") && OfflineUpdate.Handler.Assets.IsEmpty, "Settings did not keep its source and ready signed bundle at zero downloads");
                if (mobile)
                {
                    Check(page.AlternateUpdatePanel.Visibility == Visibility.Collapsed, "Mobile offered the desktop updater");
                    Launcher.Accepted = false;
                    await InputEvent.InvokeAsync(() => page.OpenUpdate_Click(null, null));
                    Check(page.StageTitle.Text == "未启动更新" && page._ready != null, "Windows launch failure reported success or discarded the bundle");
                    Launcher.Accepted = true;
                    await InputEvent.InvokeAsync(() => page.OpenUpdate_Click(null, null));
                    Check(Launcher.Calls == 2 && CommandBridgeService.Calls == 0 && page._ready == null && page.StageTitle.Text == "已打开更新程序" &&
                        OfflineUpdate.Handler.Assets.IsEmpty, "Mobile did not stay in the signed system-confirmation path");
                }
                else
                {
                    Check(page.AlternateUpdatePanel.Visibility == Visibility.Visible && Equals(page.AlternateUpdateButton.Content, page.BrandedLabel()) &&
                        page.AlternateUpdateHint.Text.Contains("额外下载"), "The branded alternative or data warning is missing beside the cached bundle");
                    string original = page._ready.File.Path;
                    OfflineUpdate.Handler.MissingSetup = true;
                    await InputEvent.InvokeAsync(() => page.AlternateUpdate_Click(null, null));
                    Check(page._ready?.File.Path == original && page.OpenUpdateButton.Visibility == Visibility.Visible && OfflineUpdate.Handler.Assets.Count == 1,
                        "Missing optional Setup discarded or downloaded the ready bundle");
                    OfflineUpdate.Handler.MissingSetup = false;
                    await InputEvent.InvokeAsync(() => page.AlternateUpdate_Click(null, null));
                    string url = (OfflineUpdate.Server + OfflineUpdate.Setup).Replace("1.8.75", number);
                    Check(page._ready?.SetupUrl == url && OfflineUpdate.Handler.Assets.SequenceEqual(new[] { url, url }) && CommandBridgeService.Calls == 0,
                        "Clicking the alternative skipped readiness, launched or downloaded a different asset");
                    page.Unload();
                    page = new ManualUpdateControl();
                    page.UpdateSourceComboBox.SelectedIndex = 3;
                    await InputEvent.InvokeAsync(() => page.CheckForUpdatesButton_Click(null, null));
                    Check(page._ready?.SetupUrl == url && Equals(page.OpenUpdateButton.Content, page.BrandedLabel()) && OfflineUpdate.Handler.Assets.Count == 2,
                        "Cached Setup was not directly available without a new download on re-entry");
                    CommandBridgeService.Outcome = "opened";
                    await InputEvent.InvokeAsync(() => page.OpenUpdate_Click(null, null));
                    Check(CommandBridgeService.Calls == 1 && Launcher.Calls == 0 && page.StageTitle.Text == "已打开更新程序" && OfflineUpdate.Handler.Assets.Count == 2,
                        "Explicit click did not reach only the desktop installer bridge");
                }
            }
            finally { page.Unload(); File.Delete(Path.Combine(OfflineUpdate.Cache.Path, "AutomaticUpdates", "background.appxbundle")); }
        }

        private string BrandedLabel() => "使用 CX RAI 更新程序";
    }
}
