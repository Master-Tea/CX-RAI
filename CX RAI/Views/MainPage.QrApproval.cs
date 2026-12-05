using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using CX_RAI.Models;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class MainPage
    {
        private QrApprovalAttempt _qrApprovalAttempt;
        private CancellationTokenSource _qrScanCancellation;
        private QrCameraScanner _qrCamera;
        private ContentDialog _qrScannerDialog;
        private ContentDialog _qrConfirmationDialog;
        private bool _qrPickingFile;
        private DispatcherTimer _qrContextTimer;

        private bool IsQrApprovalCurrent(QrApprovalAttempt attempt)
        {
            return !_isNavigatedAway && ReferenceEquals(_qrApprovalAttempt, attempt) &&
                attempt.CanApprove(ServerConfig.GetServerUrl(), ServerConfig.GetToken());
        }

        private void CloseQrApproval()
        {
            _qrApprovalAttempt?.Close();
            _qrScanCancellation?.Cancel();
            _qrCamera?.Dispose();
            _qrScannerDialog?.Hide();
            _qrConfirmationDialog?.Hide();
        }

        private void QrWindow_VisibilityChanged(object sender, VisibilityChangedEventArgs args)
        {
            // The native file picker can briefly move focus away from the app.
            // Otherwise an invisible approval window cannot retain consent.
            if (!args.Visible && !_qrPickingFile) CloseQrApproval();
        }

        private async void ScanLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_qrApprovalAttempt != null) return;
            try
            {
                if (ServerConfig.UsesMobilePersistentAuthentication())
                    await AuthService.Instance.RefreshAuthenticationIfNeededAsync();
                if (_qrApprovalAttempt != null || _isNavigatedAway) return;
                var server = ServerConfig.GetServerUrl();
                var token = ServerConfig.GetToken();
                if (string.IsNullOrWhiteSpace(token))
                {
                    await ShowQrNoticeAsync(UiText.Get("无法扫码", "Unable to scan", "無法掃碼"), UiText.Get("请先登录 RAI，再为另一台设备扫码授权。", "Sign in to RAI before scanning to authorize another device.", "請先登入 RAI，再為另一台裝置掃碼授權。"));
                    return;
                }
                var attempt = new QrApprovalAttempt(server, token);
                _qrApprovalAttempt = attempt;
                _qrContextTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _qrContextTimer.Tick += (s, args) => { if (!IsQrApprovalCurrent(attempt)) CloseQrApproval(); };
                _qrContextTimer.Start();
                Window.Current.VisibilityChanged += QrWindow_VisibilityChanged;
                try
                {
                    QrLoginCode code;
                    JObject claim;
                    while (true)
                    {
                        code = await ScanLoginCodeAsync(attempt);
                        if (code == null || !IsQrApprovalCurrent(attempt)) return;
                        try
                        {
                            claim = await AuthService.Instance.QrApprovalRequestAsync("claim",
                                new JObject { ["id"] = code.Id, ["scanToken"] = code.ScanToken }, attempt);
                            break;
                        }
                        catch (QrScanExpiredException)
                        {
                            if (!IsQrApprovalCurrent(attempt) || !Window.Current.Visible) return;
                            await ShowQrNoticeAsync(UiText.Get("二维码已换新", "QR code refreshed", "QR 碼已更新"), UiText.Get("请重新扫描待登录设备上当前显示的二维码。", "Scan the current QR code displayed on the device you want to sign in.", "請重新掃描待登入裝置上目前顯示的 QR 碼。"));
                            if (!IsQrApprovalCurrent(attempt)) return;
                        }
                    }
                    if (!IsQrApprovalCurrent(attempt)) return;
                    string claimId = claim.Value<string>("id"), secret = claim.Value<string>("approvalSecret");
                    string checkCode = claim.Value<string>("code");
                    if (claimId != code.Id || !Regex.IsMatch(secret ?? "", "^[A-Za-z0-9_-]{43}\\z") ||
                        !Regex.IsMatch(checkCode ?? "", "^[0-9]{6}\\z"))
                        throw new InvalidOperationException("Invalid QR claim");
                    bool approve = await ConfirmQrApprovalAsync(attempt, claim);
                    if (!IsQrApprovalCurrent(attempt)) return;
                    var result = await AuthService.Instance.QrApprovalRequestAsync("confirm",
                        new JObject { ["id"] = claimId, ["approvalSecret"] = secret, ["approve"] = approve }, attempt);
                    if (!IsQrApprovalCurrent(attempt)) return;
                    if (result.Value<string>("status") != (approve ? "approved" : "denied"))
                        throw new InvalidOperationException("Invalid QR decision");
                    await ShowQrNoticeAsync(approve ? UiText.Get("已确认登录", "Sign-in approved", "已確認登入") : UiText.Get("已拒绝登录", "Sign-in denied", "已拒絕登入"),
                        approve ? UiText.Get("待登录设备正在完成登录。", "The other device is completing sign-in.", "待登入裝置正在完成登入。") : UiText.Get("该设备不会获得登录授权。", "This device will not be authorized to sign in.", "該裝置不會獲得登入授權。"));
                }
                finally
                {
                    attempt.Close();
                    _qrContextTimer?.Stop(); _qrContextTimer = null;
                    _qrScanCancellation?.Cancel();
                    _qrScanCancellation?.Dispose(); _qrScanCancellation = null;
                    _qrScannerDialog = null; _qrConfirmationDialog = null;
                    _qrApprovalAttempt = null; _qrPickingFile = false;
                    Window.Current.VisibilityChanged -= QrWindow_VisibilityChanged;
                }
            }
            catch (OperationCanceledException) { /* navigation, sign-out or dismissal */ }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", ex.GetType().Name);
                if (!_isNavigatedAway)
                    await ShowQrNoticeAsync(UiText.Get("扫码未完成", "Scan not completed", "掃碼尚未完成"), UiText.Get("二维码已失效、账号发生变化或网络异常。请重新扫描待登录设备上的当前二维码。", "The QR code expired, the account changed, or a network error occurred. Scan the current QR code on the other device again.", "QR 碼已失效、帳號已變更或網路異常。請重新掃描待登入裝置上的目前 QR 碼。"));
            }
        }

        private async Task<QrLoginCode> ScanLoginCodeAsync(QrApprovalAttempt attempt)
        {
            var scan = new CancellationTokenSource(); _qrScanCancellation = scan;
            var found = new TaskCompletionSource<QrLoginCode>(TaskCreationOptions.RunContinuationsAsynchronously);
            var preview = new CaptureElement { Width = 300, Height = 210, Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5) };
            var status = new TextBlock { Text = UiText.Get("正在开启相机…", "Starting camera…", "正在開啟相機…"), TextWrapping = TextWrapping.Wrap };
            var pick = new Button { Content = UiText.Get("选择二维码图片", "Choose QR image", "選擇 QR 碼圖片"), HorizontalAlignment = HorizontalAlignment.Left };
            var mirrorLabel = new StackPanel { Orientation = Orientation.Horizontal };
            mirrorLabel.Children.Add(new FontIcon { Glyph = "\uE8AB", FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            mirrorLabel.Children.Add(new TextBlock { Text = UiText.Get("镜像画面", "Mirror preview", "鏡像畫面"), VerticalAlignment = VerticalAlignment.Center });
            var mirror = new ToggleButton { Content = mirrorLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 0, 0) };
            ToolTipService.SetToolTip(mirror, UiText.Get("左右翻转相机画面，仅影响本机预览", "Flip the camera preview horizontally; decoding is unchanged", "左右翻轉相機畫面，僅影響本機預覽"));
            mirror.Checked += (s, args) => preview.RenderTransform = new ScaleTransform { ScaleX = -1 };
            mirror.Unchecked += (s, args) => preview.RenderTransform = new ScaleTransform { ScaleX = 1 };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(pick); actions.Children.Add(mirror);
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = UiText.Get("扫描另一台设备正在显示的 RAI 登录二维码。图片只在本机识别，不会上传。", "Scan the RAI sign-in QR code displayed on another device. Images are decoded locally and are not uploaded.", "掃描另一台裝置正在顯示的 RAI 登入 QR 碼。圖片僅在本機辨識，不會上傳。"), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(preview); body.Children.Add(status); body.Children.Add(actions);
            var dialog = new ContentDialog { Title = UiText.Get("扫码授权登录", "Scan to authorize sign-in", "掃碼授權登入"), Content = body, PrimaryButtonText = UiText.Get("取消", "Cancel", "取消") };
            _qrScannerDialog = dialog;
            QrCameraScanner camera = new QrCameraScanner(); _qrCamera = camera;
            EventHandler<object> closed = (s, args) =>
            {
                if (!found.Task.IsCompleted) { attempt.Close(); found.TrySetResult(null); }
                scan.Cancel(); camera.Dispose();
            };
            dialog.Closed += closed;
            pick.Click += async (s, args) =>
            {
                if (found.Task.IsCompleted || !IsQrApprovalCurrent(attempt)) return;
                pick.IsEnabled = false; _qrPickingFile = true;
                try
                {
                    string text = await QrCameraScanner.PickImageAsync();
                    if (text != null && IsQrApprovalCurrent(attempt))
                    {
                        if (QrLoginCode.TryParse(text, attempt.ServerUrl, out QrLoginCode code)) found.TrySetResult(code);
                        else status.Text = UiText.Get("这不是当前 RAI 服务的登录二维码，请重新选择。", "This is not a sign-in QR code for the current RAI server. Choose another image.", "這不是目前 RAI 服務的登入 QR 碼，請重新選擇。");
                    }
                }
                catch (Exception ex) { DiagnosticLog.Write("auth", ex.GetType().Name); status.Text = UiText.Get("无法读取图片，请重新选择或使用相机。", "Unable to read the image. Choose another image or use the camera.", "無法讀取圖片，請重新選擇或使用相機。"); }
                finally { if (ReferenceEquals(_qrApprovalAttempt, attempt)) _qrPickingFile = false; pick.IsEnabled = true; }
            };
            var shown = dialog.ShowAsync();
            try
            {
                _ = PumpQrCameraAsync(camera, preview, status, found, attempt, scan.Token);
                var result = await found.Task;
                scan.Cancel();
                await camera.StopAsync();
                if (dialog.IsPrimaryButtonEnabled) dialog.Hide();
                await shown;
                return result;
            }
            finally
            {
                scan.Cancel();
                camera.Dispose();
                if (ReferenceEquals(_qrCamera, camera)) _qrCamera = null;
                if (_qrScannerDialog == dialog) _qrScannerDialog = null;
                if (ReferenceEquals(_qrScanCancellation, scan)) _qrScanCancellation = null;
                dialog.Closed -= closed;
                scan.Dispose();
                if (dialog.IsPrimaryButtonEnabled) dialog.Hide();
            }
        }

        private async Task PumpQrCameraAsync(QrCameraScanner camera, CaptureElement preview, TextBlock status,
            TaskCompletionSource<QrLoginCode> found, QrApprovalAttempt attempt, CancellationToken cancel)
        {
            try
            {
                await camera.StartAsync(preview);
                if (cancel.IsCancellationRequested || found.Task.IsCompleted || !IsQrApprovalCurrent(attempt)) return;
                status.Text = UiText.Get("将二维码放入取景框；识别后还需在下一步确认。", "Place the QR code in the viewfinder. You must confirm authorization after it is recognized.", "將 QR 碼放入取景框；辨識後仍須在下一步確認。");
                while (!cancel.IsCancellationRequested && !found.Task.IsCompleted && IsQrApprovalCurrent(attempt))
                {
                    if (Window.Current.Visible && !_qrPickingFile)
                    {
                        var text = await camera.ReadAsync();
                        if (!cancel.IsCancellationRequested && !found.Task.IsCompleted && !_qrPickingFile &&
                            Window.Current.Visible && IsQrApprovalCurrent(attempt) && !string.IsNullOrWhiteSpace(text))
                        {
                            if (QrLoginCode.TryParse(text, attempt.ServerUrl, out QrLoginCode code))
                                found.TrySetResult(code);
                            else status.Text = UiText.Get("请扫描当前 RAI 服务的登录二维码。", "Scan a sign-in QR code for the current RAI server.", "請掃描目前 RAI 服務的登入 QR 碼。");
                        }
                    }
                    await Task.Delay(100, cancel);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested || !IsQrApprovalCurrent(attempt)) { }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", ex.GetType().Name);
                if (!cancel.IsCancellationRequested && !found.Task.IsCompleted && IsQrApprovalCurrent(attempt)) status.Text = UiText.Get("无法使用相机。请允许相机权限，或选择二维码图片。", "Unable to use the camera. Allow camera access or choose a QR image.", "無法使用相機。請允許相機權限，或選擇 QR 碼圖片。");
            }
            finally { camera.Dispose(); }
        }

        private async Task<bool> ConfirmQrApprovalAsync(QrApprovalAttempt attempt, JObject claim)
        {
            if (!IsQrApprovalCurrent(attempt)) throw new OperationCanceledException();
            var details = new StackPanel();
            details.Children.Add(new TextBlock
            {
                Text = UiText.Get("确认后，下面这台设备将直接登录你的账号。只批准你正在操作的设备。", "After approval, this device will sign in to your account. Only approve a device you are operating.", "確認後，下方這台裝置將直接登入你的帳號。僅批准你正在操作的裝置。"),
                TextWrapping = TextWrapping.Wrap
            });
            foreach (var field in new[] { new[] { UiText.Get("设备", "Device", "裝置"), "device" }, new[] { UiText.Get("IP 地址", "IP address", "IP 位址"), "ip" }, new[] { UiText.Get("大致位置", "Approximate location", "大致位置"), "location" } })
                details.Children.Add(new TextBlock { Text = UiText.FormatLanguages("{0}：{1}", "{0}: {1}", "{0}：{1}", field[0], LimitQrDisplay(claim.Value<string>(field[1]), UiText.Get("无法确定", "Unknown", "無法確定"), 240)), TextWrapping = TextWrapping.Wrap });
            details.Children.Add(new TextBlock
            {
                Text = UiText.FormatLanguages("核对码 {0} · 与待登录设备一致即可，无需输入。IP 位置可能受 VPN、代理影响。", "Verification code {0} · Match it with the other device; no entry is needed. VPNs and proxies may affect the IP location.", "核對碼 {0} · 與待登入裝置一致即可，無須輸入。IP 位置可能受 VPN、代理影響。", claim.Value<string>("code")),
                TextWrapping = TextWrapping.Wrap, Opacity = .75
            });
            var confirm = new ContentDialog
            {
                Title = UiText.Get("确认登录另一台设备？", "Authorize another device to sign in?", "確認登入另一台裝置？"), Content = details,
                PrimaryButtonText = UiText.Get("确认登录", "Approve sign-in", "確認登入"), SecondaryButtonText = UiText.Get("拒绝", "Deny", "拒絕"),
                DefaultButton = ContentDialogButton.None
            };
            _qrConfirmationDialog = confirm;
            var choice = await confirm.ShowAsync();
            _qrConfirmationDialog = null;
            if (!IsQrApprovalCurrent(attempt) || !Window.Current.Visible) throw new OperationCanceledException();
            return choice == ContentDialogResult.Primary;
        }

        private static string LimitQrDisplay(string value, string fallback, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            value = Regex.Replace(value, @"[\x00-\x1F\x7F]", "").Trim();
            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }

        private static async Task ShowQrNoticeAsync(string title, string message)
        {
            await new ContentDialog { Title = title, Content = message, CloseButtonText = UiText.Get("确定", "OK", "確定") }.ShowAsync();
        }
    }
}