param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$controlDir = Join-Path $root 'build/timing-control-fixtures'
New-Item -ItemType Directory -Path $controlDir -Force | Out-Null
# Generated controls are synthetic and never replace or edit device results.
function New-Control {
    $a = [ordered]@{
        accepted=$true; native_material_supported=$true; high_contrast=$false
        coverage_complete=$true; timing_within_threshold=$true
        activate_calls=1; launch_calls=1; activation_changes_during_run=0
        settings_opened=20; settings_closed=20; off_checks=20; on_checks=20
        native_ownership_on_checks=20; pages_loaded=40; pages_unloaded=40
        stable_refresh_checks=20; stream_tail_flushes=20
        stream_chunks_received=480; stream_chunks_applied=480; refresh_requests=640
        callbacks_after_cleanup=0; stream_mismatches=0; ownership_or_stability_violations=0
        stream_latency_max_ms=250; dispatcher_latency_max_ms=250; heartbeat_lag_max_ms=250
        retired_old_alive=4; memory_growth_bytes=67108864; violations=@()
        environment_uncontaminated=$true
    }
    $r = [ordered]@{
        synthetic_control=$true; variant='current'; package_identity='MicaNativeHarness.QA.Current'
        linked_source_revision='51a63f59063a9cc08ac5c0f358a4ae79d54821bd'
        completed=$true; samples_completed=20; requested_samples=20; failure=$null
        stream_chunks_per_cycle=24; refresh_burst_per_cycle=32
        extended_execution=@{allowed=$true;valid=$true;revoked=$false;suspending_events=0;hidden_events=0;background_events=0}
        acceptance=$a
        samples=@(1..20 | ForEach-Object {@{host_backdrop_backgrounds=1}})
    }
    foreach($entry in @(@('Windows11VisualStyleService','linked_source_sha256'),@('StreamTextReveal','linked_stream_reveal_sha256'),@('ChatPresentationPolicy','linked_presentation_sha256'))) {
        $r[$entry[1]]=(Get-FileHash -LiteralPath (Join-Path $root ('snapshot/current/'+$entry[0]+'.cs')) -Algorithm SHA256).Hash
    }
    return $r
}
$cases = @(
    @{Name='exact-threshold-clean';Expected=$true;Change={param($r)}},
    @{Name='heartbeat-251';Expected=$false;Change={param($r) $r.acceptance.heartbeat_lag_max_ms=251}},
    @{Name='dispatcher-251';Expected=$false;Change={param($r) $r.acceptance.dispatcher_latency_max_ms=251}},
    @{Name='stream-251';Expected=$false;Change={param($r) $r.acceptance.stream_latency_max_ms=251}},
    @{Name='hidden-with-no-focus-change';Expected=$false;Change={param($r) $r.extended_execution.hidden_events=1}},
    @{Name='background-with-no-focus-change';Expected=$false;Change={param($r) $r.extended_execution.background_events=1}},
    @{Name='run-activation-churn';Expected=$false;Change={param($r) $r.acceptance.activation_changes_during_run=1}},
    @{Name='started-deactivated';Expected=$false;Change={param($r) $r.acceptance.environment_uncontaminated=$false}},
    @{Name='gc-overlap-cannot-excuse-251';Expected=$false;Change={param($r) $r.acceptance.heartbeat_lag_max_ms=251; $r.acceptance.timing_diagnostics=@{heartbeat_peak=@{overlaps_qa_gc_checkpoint=$true}}}},
    @{Name='retired-5';Expected=$false;Change={param($r) $r.acceptance.retired_old_alive=5}},
    @{Name='memory-over-limit';Expected=$false;Change={param($r) $r.acceptance.memory_growth_bytes=67108865}}
)
foreach ($case in $cases) {
    $r=New-Control
    & $case.Change $r
    $controlPath=Join-Path $controlDir ($case.Name+'.synthetic.json')
    $r | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $controlPath -Encoding UTF8
    $passed=$true; $failure=''
    try { & (Join-Path $PSScriptRoot 'verify-result.ps1') -ResultPath $controlPath -MaxLagMs 250 | Out-Null }
    catch { $passed=$false; $failure=$_.Exception.Message }
    if($passed -ne $case.Expected){throw "Control failed: $($case.Name); passed=$passed; $failure"}
    Write-Output "PASS control: $($case.Name) (expected acceptance=$($case.Expected))"
}
