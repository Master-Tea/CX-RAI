$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path (Join-Path $root 'CX RAI/Services/QrLoginAttempt.cs')
$origin = 'https://rai.example.invalid/beta'
$attempt = New-Object CX_RAI.Services.QrLoginAttempt($origin, '')
if (-not $attempt.CanAccept($origin, $null)) { throw 'Initial anonymous QR attempt must be accepted' }
if ($attempt.CanAccept('https://other.example.invalid', '')) { throw 'Cross-server QR response must not be accepted' }
if ($attempt.CanAccept($origin, 'new-password-login')) { throw 'A newer login must fence out a late QR response' }
$attempt.Close()
if ($attempt.CanAccept($origin, '')) { throw 'Closing the dialog must permanently reject a late response' }
$attempt.Close()
if ($attempt.CanAccept($origin, '')) { throw 'Closing twice must not reopen the attempt' }
$next = New-Object CX_RAI.Services.QrLoginAttempt($origin, 'existing-token')
if (-not $next.CanAccept($origin, 'existing-token')) { throw 'Current account context should be accepted' }
if ($next.CanAccept($origin, '')) { throw 'Logout during QR must invalidate the old attempt' }
if ($next.CanAccept('https://rai.example.invalid/BETA', 'existing-token')) { throw 'Server paths are case sensitive' }
$auth = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AuthService.cs')
$start = $auth.IndexOf('public async Task<JObject> QrRequestAsync')
$end = $auth.IndexOf('private void AcceptQrRefreshCookies', $start)
$qr = $auth.Substring($start, $end - $start)
if ($qr.Contains('SendLoginJsonAsync')) { throw 'QR must never use the shared automatic-cookie login transport' }
if (-not $auth.Contains('UseCookies = false')) { throw 'QR transport must disable automatic cookies' }
if ($qr.IndexOf('RevokeUnacceptedQrSessionAsync') -gt $qr.IndexOf('AcceptQrRefreshCookies')) { throw 'Acceptance fence must precede credential installation' }
$view = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/LoginPage.xaml.cs')
if (-not $view.Contains('attempt.Close()') -or -not $view.Contains('_qrAttempt?.Close()')) { throw 'Cancel and navigation must close the attempt' }
'PASS: QR lifetime/account/server boundaries, no shared-cookie transport, revoke-before-install ordering (real device refresh still requires integration verification)'
