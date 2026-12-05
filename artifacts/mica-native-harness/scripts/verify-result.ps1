param([Parameter(Mandatory=$true)][string]$ResultPath,[switch]$Smoke,[ValidateRange(50,5000)][int]$MaxLagMs=250)
$ErrorActionPreference='Stop'
$r=Get-Content -LiteralPath $ResultPath -Raw -Encoding UTF8 | ConvertFrom-Json
$diagnostic = & (Join-Path $PSScriptRoot 'inspect-timing.ps1') -ResultPath $ResultPath -MaxLagMs $MaxLagMs
if (@($diagnostic.RejectionReasons).Count -gt 0) { Write-Output ('Native rejection reasons: ' + ($diagnostic.RejectionReasons -join '; ')) }
if ($r.extended_execution.hidden_events -gt 0 -or $r.extended_execution.background_events -gt 0 -or ($null -ne $r.acceptance.environment_uncontaminated -and !$r.acceptance.environment_uncontaminated)) { throw 'Environment contaminated (visibility/background/focus); not an uninterrupted foreground native run' }
if(!$r.extended_execution.allowed -or !$r.extended_execution.valid -or $r.extended_execution.revoked -or $r.extended_execution.suspending_events -ne 0){throw 'Execution denied/revoked/suspended; not an accepted uninterrupted native run'}
$a=$r.acceptance; $n=[int]$r.requested_samples
if(!$r.completed -or $r.samples_completed -ne $n -or $r.failure){throw 'Run incomplete/failed'}
if($r.package_identity -cne 'MicaNativeHarness.QA.Current' -or $r.linked_source_revision -ne '51a63f59063a9cc08ac5c0f358a4ae79d54821bd'){throw 'Wrong QA identity/source revision'}
$root=Split-Path -Parent $PSScriptRoot
foreach($entry in @(@('Windows11VisualStyleService','linked_source_sha256'),@('StreamTextReveal','linked_stream_reveal_sha256'),@('ChatPresentationPolicy','linked_presentation_sha256'))){
 $hash=(Get-FileHash -LiteralPath (Join-Path $root ('snapshot/current/'+$entry[0]+'.cs')) -Algorithm SHA256).Hash
 if($r.($entry[1]) -ne $hash){throw "Wrong source hash: $($entry[0])"}
}
if(!$Smoke -and $n -lt 20){throw 'At least 20 cycles required for resource trend'}
if(!$a.native_material_supported -or $a.high_contrast -or !$a.coverage_complete -or !$a.timing_within_threshold){throw 'Unsupported/incomplete/slow native run'}
foreach($entry in @(@('settings_opened',$n),@('settings_closed',$n),@('off_checks',$n),@('on_checks',$n),@('native_ownership_on_checks',$n),@('pages_loaded',(2*$n)),@('pages_unloaded',(2*$n)),@('stable_refresh_checks',$n),@('stream_tail_flushes',$n))){
 if($a.($entry[0]) -ne $entry[1]){throw "Coverage counter mismatch: $($entry[0])"}
}
if($r.stream_chunks_per_cycle -lt 1 -or $a.stream_chunks_received -ne $n*$r.stream_chunks_per_cycle -or $a.stream_chunks_received -ne $a.stream_chunks_applied){throw 'Stream chunks were dropped'}
if($r.refresh_burst_per_cycle -lt 1 -or $a.refresh_requests -ne $n*$r.refresh_burst_per_cycle){throw 'Missing refresh burst requests'}
if($a.activate_calls -ne 1 -or $a.launch_calls -ne 1 -or $a.activation_changes_during_run -ne 0){throw 'Unexpected reactivation or activation churn'}
foreach($key in @('callbacks_after_cleanup','stream_mismatches','ownership_or_stability_violations')) {if($null -eq $a.$key -or $a.$key -ne 0){throw "Nonzero/missing $key"}}
foreach($key in @('stream_latency_max_ms','dispatcher_latency_max_ms','heartbeat_lag_max_ms')) {if($null -eq $a.$key -or $a.$key -gt $MaxLagMs){throw "Latency threshold: $key"}}
if($null -eq $a.retired_old_alive -or $null -eq $a.memory_growth_bytes -or $a.retired_old_alive -gt 4 -or $a.memory_growth_bytes -gt 67108864 -or $a.violations.Count -gt 0){throw 'Retention/memory/ownership threshold failed'}
if(@($r.samples).Count -ne $n){throw 'Missing native samples'}
foreach($sample in $r.samples){if($sample.host_backdrop_backgrounds -ne 1){throw 'Native sample lacks exactly one HostBackdrop root owner'}}
if(!$Smoke -and !$a.accepted){throw 'Native acceptance not passed'}
Write-Output "PASS native evidence: $n cycles; one view; lifecycle/ownership/release/response counters within thresholds. GPU release and production ChatPage/background integration still require separate acceptance."
