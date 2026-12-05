param([string]$HelperPath = "$PSScriptRoot\..\CXRAIHelper\bin\Release\CXRAIHelper.exe")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $HelperPath))
$monitor = $assembly.GetType('CXRAIHelper.AppLifetimeMonitor', $true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$policy = $monitor.GetMethod('LeaseMustExit', $flags)
$now = [DateTime]::UtcNow
$started = $now.AddMinutes(-10)
function Assert-Lease($closed, $resident, $published, $ownerStarted, $expected, $message) {
    $actual = $policy.Invoke($null, @($closed, $resident, $published, $now, $ownerStarted))
    if ($actual -ne $expected) { throw $message }
}
Assert-Lease $false $true $now $started $false 'Fresh serviced resident lease must remain alive'
Assert-Lease $true $true $now $started $true 'Explicit exit must override residency'
Assert-Lease $false $true $now.AddSeconds(-61) $started $true 'A suspended/stale resident must not pretend to service translation'
Assert-Lease $false $false $now.AddMinutes(-5) $started $false 'Visible/minimized nonresident owner retains legacy behavior'
Assert-Lease $false $true $now.AddMinutes(-2) $now.AddMinutes(-1) $true 'PID reuse must not inherit a resident lease'
Assert-Lease $false $true $now.AddSeconds(10) $started $true 'Future-dated lease must not bypass freshness checks'

function Source($path) { [IO.File]::ReadAllText((Join-Path $root $path), [Text.Encoding]::UTF8) }
$config = Source 'CX RAI/Models/ServerConfig.cs'
$app = Source 'CX RAI/App.xaml.cs'
$bridge = Source 'CX RAI/Services/CommandBridgeService.cs'
$keep = Source 'CX RAI/Services/KeepAliveService.cs'
$program = Source 'CXRAIHelper/Program.cs'
$monitorSource = Source 'CXRAIHelper/AppLifetimeMonitor.cs'
$settings = Source 'CX RAI/Views/SettingsDesktopPage.xaml.cs'
if (-not $config.Contains('(ApplicationData.Current.LocalSettings.Values["RAI_KeepRunningAfterMainWindowClose"] as bool?) ?? true')) { throw 'Resident close must default on' }
foreach ($required in @('args.Handled = true;', 'PrepareResidentWorkerAsync()', 'TryConsolidateAsync()', 'SetAppResidentAsync(true)', 'SetAppResidentAsync(false)', 'SetAppLifetimeAsync(true)', 'KeepAliveService.Stop()')) {
    if (-not $app.Contains($required)) { throw "Missing lifetime contract: $required" }
}
if ($app.Contains('GetAwaiter().GetResult()') -or $keep.Contains('GetAwaiter().GetResult()')) { throw 'Never block the UWP dispatcher waiting for async work' }
$close = [regex]::Match($app, 'private async void MainView_CloseRequested[\s\S]*?private async Task ExitDesktopApplicationAsync').Value
$publish = $close.IndexOf('await CommandBridgeService.SetAppResidentAsync(true);')
$probe = $close.IndexOf('await CommandBridgeService.Instance.EnsureBridgeStartedAsync(')
$prepare = $close.IndexOf('PrepareResidentWorkerAsync()')
$hide = $close.IndexOf('TryConsolidateAsync()')
$update = $close.IndexOf('if (await AutomaticUpdateService.Instance.TryApplyOnCloseAsync()) return;', $hide)
if ($publish -lt 0 -or $probe -lt $publish -or $prepare -lt $probe -or $hide -lt $prepare -or $update -lt $hide) { throw 'Publish residency, prepare the independent worker, then consolidate before update negotiation' }
if ($close.Contains('SetAppResidentAsync(true, handle)')) { throw 'Native close must not retain and hide the main HWND' }
foreach ($required in @('new FileSystemWatcher(bridgeDirectory, "app-lifetime.json")', '_watcher.Renamed +=', '_watcher.Changed +=', '_watcher.Created +=', '_watcher?.Dispose()', 'new Timer(_ => requestCheck(), null, 0, 1000)')) {
    if (-not $monitorSource.Contains($required)) { throw "Immediate lease notification / health-poll fallback missing: $required" }
}
if (-not $bridge.Contains('["resident"] = !closed && _appResident') -or -not $bridge.Contains('if (_appClosing) return;') -or -not $bridge.Contains('request.Value<long?>("pid") == pid')) { throw 'Resident lease/exit/reopen fence missing' }
if (-not $keep.Contains('await _sessionLock.WaitAsync()') -or -not $keep.Contains('_stopped || result == ExtendedExecutionResult.Denied')) { throw 'Extension acquisition must serialize and not resurrect stopped service' }
if (-not $program.Contains('windowPid != (uint)ownerPid') -or -not $program.Contains('RestoreResidentWindow();') -or -not $program.Contains('EnsureMainAppExited(); AutomaticUpdateAgent.TryStart(_bridgeDirectory, true); CleanExit();')) { throw 'Scoped native hide/reopen or graceful tray exit/update ordering missing' }
if (-not $settings.Contains('GetKeepRunningAfterMainWindowClose() ? 0 : 1')) { throw 'Settings must display persisted/default resident option' }
$activated = [regex]::Match($app, 'private void CoreWindow_Activated\(CoreWindow sender, WindowActivatedEventArgs args\)\s*\{[\s\S]*?\n        \}').Value
if (-not $activated) { throw 'Main-window activation handler moved' }
$visibility = [regex]::Match($app, 'private void CoreWindow_VisibilityChanged\(CoreWindow sender, VisibilityChangedEventArgs args\)\s*\{[\s\S]*?\n        \}').Value
if (-not $visibility) { throw 'Main-window visibility handler moved' }
if (-not [regex]::IsMatch($app, 'OnFileActivated\(FileActivatedEventArgs e\)[\s\S]*?MarkMainWindowReopened\(\);')) { throw 'Explicit file activation must reopen the resident main view' }
Add-Type -TypeDefinition @"
using System;
public enum CoreWindowActivationState { Activated, Deactivated }
public class CoreWindow { public bool Visible; }
public class WindowActivatedEventArgs { public CoreWindowActivationState WindowActivationState; }
public class VisibilityChangedEventArgs { public bool Visible; }
public class MainCloseActivationProbe {
    bool _handlingMainClose, _mainViewResident; bool IsWindowVisible; int reopened;
    void MarkMainWindowReopened() { reopened++; }
    $activated
    $visibility
    public static void Run() {
        foreach (bool closing in new[] { false, true })
        foreach (bool resident in new[] { false, true })
        foreach (bool visible in new[] { false, true })
        foreach (CoreWindowActivationState state in Enum.GetValues(typeof(CoreWindowActivationState))) {
            var probe = new MainCloseActivationProbe { _handlingMainClose = closing, _mainViewResident = resident };
            probe.CoreWindow_Activated(new CoreWindow { Visible = visible }, new WindowActivatedEventArgs { WindowActivationState = state });
            bool expected = !closing && !resident && visible && state != CoreWindowActivationState.Deactivated;
            if (probe.IsWindowVisible != expected || probe.reopened != 0)
                throw new Exception("Shell activation, including visible detached CoreWindows, must not cancel resident mode");
            probe.CoreWindow_VisibilityChanged(new CoreWindow { Visible = visible }, new VisibilityChangedEventArgs { Visible = visible });
            if (probe.IsWindowVisible != (visible && !resident))
                throw new Exception("A detached/cloaked visible content window must not mark the closed main view visible");
        }
    }
}
"@
[MainCloseActivationProbe]::Run()
'PASS: resident lease expiry, explicit exit, PID reuse, fresh worker, settings default, async close, reopen and tray exit contracts'
# Integration dependency: desktop Package.appxmanifest must declare rescap:confirmAppClose.
# These tests do not replace installed-device close/reopen/translation acceptance.
