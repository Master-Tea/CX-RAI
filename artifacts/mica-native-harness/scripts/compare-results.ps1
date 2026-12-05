param([Parameter(Mandatory=$true)][string]$BaselinePath,[Parameter(Mandatory=$true)][string]$CurrentPath)
$ErrorActionPreference='Stop'
$b=Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
$c=Get-Content -LiteralPath $CurrentPath -Raw -Encoding UTF8 | ConvertFrom-Json
if(!$b.completed -or !$c.completed -or $b.variant -ne 'baseline' -or $c.variant -ne 'current'){throw 'Need completed baseline/current native results'}
foreach($key in @('requested_samples','samples_completed','settle_ms','stream_chunks_per_cycle','refresh_burst_per_cycle','visual_transitions')){
 if($null -eq $b.$key -or $null -eq $c.$key -or $b.$key -ne $c.$key){throw "Mismatched workload: $key"}
}
if($b.package_identity -cne 'MicaNativeHarness.QA.Baseline' -or $c.package_identity -cne 'MicaNativeHarness.QA.Current'){throw 'Wrong QA identity'}
if($b.linked_source_revision -ne 'c010fbd9bda1698c76e2e3ad11a26486a5eb2499' -or $c.linked_source_revision -ne '51a63f59063a9cc08ac5c0f358a4ae79d54821bd'){throw 'Wrong compared source revision'}
foreach($result in @($b,$c)){if(!$result.extended_execution.allowed -or !$result.extended_execution.valid -or $result.extended_execution.revoked -or $result.extended_execution.suspending_events -ne 0){throw 'Denied/revoked/suspended run is not comparable'};if($result.acceptance.activate_calls -ne 1 -or $result.acceptance.activation_changes_during_run -ne 0 -or $result.acceptance.stream_chunks_applied -ne $result.requested_samples*$result.stream_chunks_per_cycle){throw 'Run contaminated by activation/chunk loss'}}
foreach($metric in @('duration_ms','stream_latency_max_ms','stream_latency_p95_ms','dispatcher_latency_max_ms','dispatcher_latency_p95_ms','heartbeat_lag_max_ms','memory_growth_bytes','retired_old_alive','ownership_or_stability_violations')){
 $left=if($metric -eq 'duration_ms'){$b.duration_ms}else{$b.acceptance.$metric}
 $right=if($metric -eq 'duration_ms'){$c.duration_ms}else{$c.acceptance.$metric}
 if($null -eq $left -or $null -eq $right){throw "Missing metric: $metric"}
 [pscustomobject]@{Metric=$metric;Baseline=$left;Current=$right;Delta=([double]$right-[double]$left);ChangePercent=$(if([double]$left -ne 0){[Math]::Round(100*([double]$right-[double]$left)/[double]$left,2)}else{$null})}
}
# This comparison measures native synthetic harness runs, not production-client performance.
