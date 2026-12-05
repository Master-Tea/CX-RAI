using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace CX_RAI.Views
{
    public sealed partial class ManualUpdateControl : UserControl
    {
        private readonly UpdateCheckService _updates = new UpdateCheckService();
        private CancellationTokenSource _active;
        private UpdateDownloadResult _ready;
        private UpdateCheckResult _latest;

        public ManualUpdateControl()
        {
            InitializeComponent();
            UpdateSourceComboBox.SelectedIndex = 0;
            Unloaded += (sender, args) => Reset();
        }

        private void Reset()
        {
            var operation = _active;
            _active = null;
            operation?.Cancel();
            ClearSelection();
            StageTitle.Text = UpdateStatusTextBlock.Text = string.Empty;
            ResultPanel.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }

        private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs args) => await PrepareAsync(ManualUpdateChoice.Preferred);

        private async void AlternateUpdate_Click(object sender, RoutedEventArgs args) =>
            await PrepareAsync(_ready != null && _ready.SetupUrl == null ? ManualUpdateChoice.Setup : ManualUpdateChoice.SystemBundle);

        private async Task PrepareAsync(ManualUpdateChoice choice)
        {
            if (_active != null || choice != ManualUpdateChoice.Preferred && _latest == null) return;
            using (var operation = new CancellationTokenSource())
            {
                _active = operation;
                var token = operation.Token;
                try
                {
                    SetBusy(true);
                    ResultPanel.Visibility = Visibility.Visible;
                    if (choice == ManualUpdateChoice.Preferred)
                    {
                        ClearSelection();
                        StageTitle.Text = UiText.T("正在检查更新...");
                        UpdateStatusTextBlock.Text = (UpdateSourceComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
                        var latest = await _updates.CheckSelectedAsync(UpdateSourceComboBox.SelectedIndex, token);
                        token.ThrowIfCancellationRequested();
                        if (!latest.HasUpdate)
                        {
                            StageTitle.Text = UiText.Get("无需更新", "You're up to date", "無需更新");
                            UpdateStatusTextBlock.Text = UiText.FormatLanguages("已安装 {0} · 更新源 {1}", "Installed {0} · Available {1}", "已安裝 {0} · 更新來源 {1}", latest.CurrentVersion, latest.LatestVersion);
                            return;
                        }
                        _latest = latest;
                    }
                    var version = _latest.LatestVersion;
                    StageTitle.Text = UiText.T("正在下载更新...");
                    UpdateStatusTextBlock.Text = "CX RAI " + version;
                    bool downloading = true;
                    var progress = new Progress<double>(value =>
                    {
                        if (!downloading || operation != _active || token.IsCancellationRequested) return;
                        UpdateProgressBar.IsIndeterminate = value <= 0;
                        UpdateProgressBar.Value = value * 100;
                        if (value > 0) UpdateStatusTextBlock.Text = "CX RAI " + version + " · " + value.ToString("P0");
                    });
                    var file = await _updates.DownloadManualAsync(_latest, CommandBridgeService.IsSupported, choice, progress, token);
                    downloading = false;
                    token.ThrowIfCancellationRequested();
                    if (file.SetupUrl == null)
                    {
                        StageTitle.Text = UiText.Get("正在核对更新包", "Checking update package", "正在核對更新套件");
                        try { await UpdateCheckService.VerifyManualBundleAsync(file.File, version, token); }
                        catch (InvalidDataException) when (!token.IsCancellationRequested)
                        {
                            await UpdateCheckService.DeleteIncompleteFileAsync(file.File);
                            throw;
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    _ready = file;
                    StageTitle.Text = UiText.T("更新已准备就绪");
                    UpdateStatusTextBlock.Text = "CX RAI " + version + " · " + (file.Source == UpdateSource.Server ? UiText.Get("RAI 服务器", "RAI server", "RAI 伺服器") : file.Source.ToString());
                    OpenUpdateButton.Content = file.SetupUrl != null ? BrandedUpdaterLabel :
                        UiText.Get("在系统中确认更新", "Review system update", "在系統中確認更新");
                }
                catch (OperationCanceledException) { if (operation == _active) { if (_ready == null) ClearSelection(); ShowCancelled(); } }
                catch (Exception error) { if (operation == _active) { StageTitle.Text = UiText.Get("更新未就绪", "Update not ready", "更新未就緒"); UpdateStatusTextBlock.Text = error.Message; } }
                finally { FinishOperation(operation); }
            }
        }

        private async void OpenUpdate_Click(object sender, RoutedEventArgs args)
        {
            var file = _ready;
            if (file == null || _active != null) return;
            using (var operation = new CancellationTokenSource())
            {
                _active = operation;
                try
                {
                    SetBusy(true);
                    CancelUpdateButton.Visibility = Visibility.Collapsed;
                    StageTitle.Text = UiText.Get("正在打开更新程序", "Opening updater", "正在開啟更新程式");
                    if (file.SetupUrl != null)
                    {
                        var result = await CommandBridgeService.Instance.OpenManualSetupAsync(_latest.LatestVersion, file.SetupUrl, operation.Token);
                        operation.Token.ThrowIfCancellationRequested();
                        if (result.Stdout == "cancelled") { ShowCancelled(); return; }
                        if (!result.Success || result.Stdout != "opened")
                        {
                            if (result.Error == "invalid-setup")
                            {
                                _ready = null;
                                await UpdateCheckService.DeleteIncompleteFileAsync(file.File);
                                throw new InvalidDataException(UiText.Get("安装器签名或版本不匹配，未运行。", "Installer signature or version mismatch. Nothing was run.", "安裝程式簽章或版本不符，未執行。"));
                            }
                            throw new InvalidOperationException(UiText.Get("桌面安装器未确认打开，请检查系统提示后重试。", "The desktop installer did not confirm opening. Check Windows and retry.", "桌面安裝程式未確認開啟，請查看系統提示後重試。"));
                        }
                    }
                    else
                    {
                        await UpdateCheckService.VerifyManualBundleAsync(file.File, _latest.LatestVersion, operation.Token);
                        operation.Token.ThrowIfCancellationRequested();
                        if (!file.File.FileType.Equals(".appxbundle", StringComparison.OrdinalIgnoreCase) || !await Launcher.LaunchFileAsync(file.File))
                            throw new InvalidOperationException(UiText.Get("系统未能打开更新包，请检查应用安装程序后重试。", "Windows could not open the bundle. Check App Installer and retry.", "系統未能開啟更新套件，請檢查應用程式安裝程式後重試。"));
                        operation.Token.ThrowIfCancellationRequested();
                    }
                    ClearSelection();
                    StageTitle.Text = UiText.Get("已打开更新程序", "Updater opened", "已開啟更新程式");
                    UpdateStatusTextBlock.Text = UiText.Get("安装结果以安装窗口为准。", "Follow the result in the installer window.", "安裝結果以安裝視窗為準。");
                }
                catch (OperationCanceledException) { if (operation == _active) ShowCancelled(); }
                catch (Exception error) { if (operation == _active) { StageTitle.Text = UiText.Get("未启动更新", "Update did not start", "未啟動更新"); UpdateStatusTextBlock.Text = error.Message; } }
                finally { FinishOperation(operation); }
            }
        }

        private void FinishOperation(CancellationTokenSource operation)
        {
            if (_active != operation) return;
            if (_ready == null) UpdateCheckService.ReleaseManual(_latest?.LatestVersion);
            _active = null;
            SetBusy(false);
        }

        private static string BrandedUpdaterLabel => UiText.Get("使用 CX RAI 更新程序", "Use the CX RAI updater", "使用 CX RAI 更新程式");

        private void SetBusy(bool busy)
        {
            UpdateSourceComboBox.IsEnabled = !busy;
            CheckForUpdatesButton.Visibility = !busy && _ready == null ? Visibility.Visible : Visibility.Collapsed;
            OpenUpdateButton.Visibility = !busy && _ready != null ? Visibility.Visible : Visibility.Collapsed;
            bool alternate = !busy && CommandBridgeService.IsSupported && UpdateCheckService.HasManualSetup(_latest);
            AlternateUpdatePanel.Visibility = alternate ? Visibility.Visible : Visibility.Collapsed;
            if (alternate)
            {
                bool bundleReady = _ready != null && _ready.SetupUrl == null;
                AlternateUpdateButton.Content = bundleReady ? BrandedUpdaterLabel : UiText.Get("使用系统安装程序", "Use Windows App Installer", "使用系統安裝程式");
                AlternateUpdateHint.Text = bundleReady ?
                    UiText.Get("系统更新包已就绪。改用 CX RAI 更新程序可能需要额外下载。", "The system bundle is ready. Switching to the CX RAI updater may require another download.", "系統更新套件已就緒。改用 CX RAI 更新程式可能需要額外下載。") :
                    UiText.Get("也可使用系统安装程序。没有缓存时，需另行下载系统更新包。", "Windows App Installer is also available. If not cached, the system bundle needs a separate download.", "也可使用系統安裝程式。沒有快取時，需另行下載系統更新套件。");
            }
            CancelUpdateButton.Visibility = busy || _ready != null ? Visibility.Visible : Visibility.Collapsed;
            CancelUpdateButton.Content = busy ? UiText.T("取消") : UiText.T("稍后更新");
            UpdateProgressBar.Value = _ready == null ? 0 : 100;
            UpdateProgressBar.IsIndeterminate = busy;
            UpdateProgressBar.Visibility = busy || _ready != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowCancelled()
        {
            StageTitle.Text = UiText.Get("已取消", "Cancelled", "已取消");
            UpdateStatusTextBlock.Text = UiText.Get("未安装更新。", "No update was installed.", "未安裝更新。");
        }

        private void ClearSelection()
        {
            UpdateCheckService.ReleaseManual(_latest?.LatestVersion);
            _latest = null;
            _ready = null;
        }

        private void CancelUpdate_Click(object sender, RoutedEventArgs args)
        {
            if (_active != null) { _active.Cancel(); return; }
            ClearSelection();
            ShowCancelled();
            SetBusy(false);
        }

        private void UpdateSource_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_active != null || OpenUpdateButton == null) return;
            Reset();
        }
    }
}
