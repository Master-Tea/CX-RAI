$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path (Join-Path $root 'CX RAI/Services/QrLoginCode.cs')
Add-Type -Path (Join-Path $root 'CX RAI/Services/QrApprovalAttempt.cs')
$server = 'https://rai.example.invalid'
$id = 'a' * 43
$scan = 'b' * 43
$inputCode = "${server}/qr-login.html#${id}.${scan}"
$result = $null
if (-not [CX_RAI.Services.QrLoginCode]::TryParse($inputCode, $server, [ref]$result) -or
    $result.Id -ne $id -or $result.ScanToken -ne $scan) { throw 'Trusted QR should parse exactly' }
foreach ($invalid in @(
    "http://rai.example.invalid/qr-login.html#${id}.${scan}",
    "https://rai.example.invalid.evil/qr-login.html#${id}.${scan}",
    "https://rai.example.invalid:444/qr-login.html#${id}.${scan}",
    "https://other.example.invalid/qr-login.html#${id}.${scan}",
    "${server}/redirect#${id}.${scan}",
    "${server}/qr-login.html?continue=evil#${id}.${scan}",
    "${server}/qr-login.html#${id}.${scan}X",
    "${server}/qr-login.html#${id}.short",
    "${server}/qr-login.html#${id}.${scan}`n",
    "https://name@rai.example.invalid/qr-login.html#${id}.${scan}"
)) {
    $rejected = $null
    if ([CX_RAI.Services.QrLoginCode]::TryParse($invalid, $server, [ref]$rejected))
    { throw ('Accepted an invalid/foreign QR input: ' + $invalid) }
}
$attempt = New-Object CX_RAI.Services.QrApprovalAttempt($server, 'original-account')
if (-not $attempt.CanApprove($server, 'original-account')) { throw 'Original account should be eligible' }
if ($attempt.CanApprove($server, 'different-account') -or $attempt.CanApprove('https://other.example.invalid', 'original-account'))
{ throw 'An account or server change must block approval' }
$attempt.Close()
if ($attempt.CanApprove($server, 'original-account')) { throw 'A dismissed approval must remain closed' }
$view = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.QrApproval.cs')
$scanner = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/QrCameraScanner.cs')
$auth = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AuthService.cs')
$manifest = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Package.Mobile.appxmanifest')
if (-not $view.Contains('QrApprovalRequestAsync("claim"') -or -not $view.Contains('QrApprovalRequestAsync("confirm"') -or
    -not $view.Contains('choice == ContentDialogResult.Primary') -or -not $view.Contains('CloseQrApproval();'))
{ throw 'Native scanner must require an explicit confirmation and account fence' }
if (-not $view.Contains('catch (QrScanExpiredException)') -or
    -not $view.Contains('!cancel.IsCancellationRequested && !found.Task.IsCompleted && !_qrPickingFile') -or
    -not $auth.Contains('response.StatusCode == System.Net.HttpStatusCode.Gone'))
{ throw 'Rotated QR must re-open the scanner, and a late camera frame must not beat the file picker' }
if (-not $view.Contains('RenderTransformOrigin') -or -not $view.Contains('ScaleX = -1') -or -not $view.Contains('Glyph = "\uE8AB"'))
{ throw 'Scanner must offer a camera mirror toggle that flips the preview only' }
if (-not $scanner.Contains('TryHarder = true') -or -not $view.Contains('Task.Delay(100, cancel)'))
{ throw 'Scanner must poll faster and decode with higher tolerance' }
if (-not $auth.Contains('UseCookies = false') -or -not $auth.Contains('AllowAutoRedirect = false') -or
    -not $auth.Contains('Authorization = new AuthenticationHeaderValue("Bearer", attempt.Token)'))
{ throw 'Approval requests must not redirect or reuse cookies and must bind to original bearer' }
if (-not $manifest.Contains('<DeviceCapability Name="webcam" />') -or $manifest.Contains('runFullTrust'))
{ throw 'Mobile camera must work without desktop full-trust capability' }
'PASS: native QR strict-origin parser, account/server/dismissal fences, rotated-frame retry, picker/camera race, explicit confirmation, isolated transport and mobile camera capability'