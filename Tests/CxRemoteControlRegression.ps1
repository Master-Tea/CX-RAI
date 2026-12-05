$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }
$service = Read 'CX RAI/Services/CxRemoteControlService.cs'
foreach ($needle in @('SemaphoreSlim', 'AccountCurrent()', 'HttpCompletionOption.ResponseHeadersRead', 'memory.Length + count > 200000', 'ContentDialogButton.Secondary', 'activeJobIds', 'activeSessionIds', 'approvalExpiresAt', 'CancelAfter', 'confirmationCode', 'OfficialTools.ExecuteAsync(name, args, approvedFolder', '"/start"', 'X-CX-Device-Key', 'PickWorkingDirectoryAsync', 'IsLoggedIn()', 'ClientIdentity.AddHeaders', 'server.Scheme != "https"', 'Store.SaveAsync(snapshot)', 'saved.Matches(', 'TryGetWorkingDirectoryAsync(conversationId, true)', 'RemoteRootPolicy.ResolveTaskAsync(bindings, activeSession, conversationId', 'RemoteExecutionGate.Validate(expected, proof', 'executionGate.RunAsync', 'RemoteAuthorizationProtocol.Matches', 'ReadAuthorization(reply["authorization"])', 'rootLabel', 'RemoteDirectoryIdentity')) {
    if (-not $service.Contains($needle)) { throw "Missing remote safety contract: $needle" }
}
if ($service.Contains('AllowedAlways') -or $service.Contains('LocalSettings.Values[')) { throw 'Remote secrets/grants must not be plaintext settings or implicit local bypass' }
$app = Read 'CX RAI/App.xaml.cs'
if (-not $app.Contains('await CxRemoteControlService.Instance.PauseAsync();') -or -not $app.Contains('RestoreAsync()')) { throw 'Missing suspension handoff/restoration' }
if (-not (Read 'CX RAI/Services/AuthService.cs').Contains('await CxRemoteControlService.Instance.DisableAsync();')) { throw 'Missing logout revocation' }
if (-not (Read 'CX RAI/Models/ServerConfig.cs').Contains('CxRemoteControlService.Instance.InvalidateIdentity();')) { throw 'Missing immediate identity invalidation' }
$helper = Read 'CXRAIHelper/RemoteDeviceMonitor.cs'
$agent = Read 'Shared/RemoteHeartbeatAgent.cs'
foreach ($forbidden in @('"/poll', '"/approve', '"/start', 'OfficialTools', 'installationId')) {
    if ($helper.Contains($forbidden) -or $agent.Contains($forbidden)) { throw "Helper must not claim/execute/register: $forbidden" }
}
$store = Read 'Shared/RemoteSnapshotStore.cs'
if (-not $store.Contains('DataProtectionProvider("LOCAL=user")') -or -not $store.Contains('new DataProtectionProvider().UnprotectAsync')) { throw 'Both processes must use the same Windows protection provider' }
$settings = Read 'CX RAI/Views/SettingsGeneralPage.xaml'
foreach ($needle in @('CxRemoteControlToggle','同账号','CxRemoteControlDot','CxRemoteDeviceName')) { if (-not $settings.Contains($needle)) { throw "Missing remote UI: $needle" } }
foreach ($file in @('CX RAI/Views/SettingsGeneralPage.xaml','CX RAI/CX RAI.csproj','CXRAIHelper/CXRAIHelper.csproj')) { [xml](Read $file) | Out-Null }
'PASS: static UWP/helper integration guards; run CxRemoteHelperRegression.ps1 for executable behavior and actual Windows cryptography'

# Supplementary integration guards; executable policies and Windows protection are tested separately.
$auth = Read 'CX RAI/Services/AuthService.cs'
foreach ($method in @('AcceptRefreshedTokenAsync', 'UpdateRefreshedTokenAsync', 'AllowAutoRedirect = false', 'ContextMatches', 'SameSession')) {
    if (-not $auth.Contains($method)) { throw "Missing trusted refresh integration: $method" }
}
$acceptStart = $auth.IndexOf('private static async Task<bool> AcceptRefreshedTokenAsync(')
$acceptEnd = $auth.IndexOf('private async Task<(bool success, bool credentialInvalid, string message)> RefreshWebSessionAsync(', $acceptStart)
if ($acceptStart -lt 0 -or $acceptEnd -le $acceptStart) { throw 'Trusted refresh method boundary missing' }
$accept = $auth.Substring($acceptStart, $acceptEnd - $acceptStart)
$sameSessionPath = [regex]::Match($accept, '(?s)SameSession\(before, after\)\)\s*return await CxRemoteControlService\.Instance\.UpdateRefreshedTokenAsync\(origin, account, before, after\);')
if (-not $sameSessionPath.Success -or $sameSessionPath.Value.Contains('ServerConfig.SetToken(')) { throw 'Same-session refresh must not advance the login generation and cancel its 401 retry' }
if (-not $service.Contains('LockCredentialsAsync') -or -not $service.Contains('RemoteCredentialHandoff.CommitAsync')) { throw 'Missing atomic credential handoff integration' }
$app = Read 'CX RAI/App.xaml.cs'
$program = Read 'CXRAIHelper/Program.cs'
if (-not $app.Contains('OnBackgroundActivated') -or -not $app.Contains('CallerPackageFamilyName') -or -not $program.Contains('AppServiceConnection')) { throw 'Missing background-only same-package renewal channel' }
if ($program.Contains('cxrai://remote-refresh')) { throw 'Credential-only renewal must not force protocol foreground activation' }
$desktop = Read 'CX RAI/Package.appxmanifest'
$mobile = Read 'CX RAI/Package.Mobile.appxmanifest'
if (-not $desktop.Contains('CXRemoteCredentialRefresh') -or $mobile.Contains('CXRemoteCredentialRefresh')) { throw 'Credential AppService must be declared only in desktop package' }
'PASS: trusted refresh, no-foreground app-service and credential-handoff integration guards'

$suspendStart = $app.IndexOf('private async void OnSuspending')
$suspendEnd = $app.IndexOf('private void OnResuming', $suspendStart)
if ($suspendStart -lt 0 -or $suspendEnd -le $suspendStart) { throw 'Suspension handler boundary missing' }
$suspend = $app.Substring($suspendStart, $suspendEnd - $suspendStart)
if (-not $suspend.Contains('Window.Current?.Content') -or $suspend.Contains('Window.Current.Content') -or -not $suspend.Contains('finally') -or -not $suspend.Contains('deferral.Complete()')) { throw 'Windowless AppService suspend must skip UI and complete deferral' }
if (-not $service.Contains('RemoteRefreshFailureGuard.StopIfCurrentAsync(saved, lifecycle')) { throw 'Refresh failure must recheck context/generation/revision within lifecycle' }
'PASS: windowless suspension and late-refresh rejection integration guards (not installed UWP acceptance)'

$webGate = Read 'Shared/RemoteWebAuthorization.cs'
foreach ($needle in @('proof.SameAs(reply.Authorization)', 'rootCurrent()', 'CheckCurrent(current, ct)', 'attempted.Add', '!web &')) {
    if (-not $webGate.Contains($needle)) { throw "Missing production Web execution gate: $needle" }
}
$identity = Read 'CXRAIHelper/RemoteDirectoryInspector.cs'
foreach ($needle in @('GetFileInformationByHandleEx', 'GetFinalPathNameByHandle', 'GetVolumeInformationByHandleW')) {
    if (-not $identity.Contains($needle)) { throw "Missing actual root identity guard: $needle" }
}
if (-not (Read 'Shared/RemoteCredentialPolicy.cs').Contains('a.EffectiveAuthorizationProtocol == b.EffectiveAuthorizationProtocol')) { throw 'Token rotation must not widen local consent' }
if (-not $settings.Contains('CxRemoteAuthorizationStatus') -or -not $settings.Contains('全信任命令')) { throw 'Missing explicit unattended-consent UI' }
'PASS: web-v2 integration; executable legacy/proof/start/root/revoke assertions run in CxRemoteHelperRegression.ps1'

# Precise production-call guards supplement (do not replace) the executable shared gates.
if (-not $service.Contains('refreshed = await RefreshCredentialsInBackgroundAsync()') -or
    -not $service.Contains('RemoteCredentialPolicy.CanPoll(saved.Token') -or
    -not $service.Contains('RemoteCredentialPolicy.CanPoll(snapshot.Token') -or
    -not $service.Contains('resumeAfterRenewal') -or
    -not $service.Contains('!ct.IsCancellationRequested && !renewalPending') -or
    -not $service.Contains('cx_remote_poll_rejected')) { throw 'Missing expired-token pause/controlled-resume or poll-result gate' }
$approvalStart = $service.IndexOf('private async Task ApproveAsync(')
$approvalEnd = $service.IndexOf('private async Task ExecuteAsync(', $approvalStart)
$approvalBody = $service.Substring($approvalStart, $approvalEnd - $approvalStart)
$replyIndex = $approvalBody.IndexOf('var reply = await RequestAsync')
if ($replyIndex -lt 0 -or $approvalBody.Substring(0, $replyIndex).Contains('pendingApproval = null;')) { throw 'In-flight approval must retain cancellation identity until reply completes' }
if (-not $program.Contains('LaunchRemoteMainApp') -or -not $program.Contains('TargetApplicationPackageFamilyName = pfn')) { throw 'Remote wake must target the helper package' }
$native = Read 'CX RAI/Services/NativeConversationService.cs'
if (-not $native.Contains('bool refreshed = await AuthService.Instance.TryRefreshAuthenticationAsync()') -or
    -not $native.Contains('RemoteCredentialPolicy.SameSession(token, next)') -or
    -not $native.Contains('/api/sessions?limit=100&offset=') -or -not $native.Contains('NativeConversationLink.NextOffset')) { throw 'Native ownership lookup must check renewal and search beyond first page' }
'PASS: production renewal result, expiry pause/resume, approval cancellation, pinned remote wake and paginated native ownership integration guards'
