param(
    [Parameter(Mandatory=$true)][string]$ResultPath,
    [string]$StageLogPath = '',
    [ValidateRange(50,5000)][int]$MaxLagMs = 250
)
$ErrorActionPreference = 'Stop'
$r = Get-Content -LiteralPath $ResultPath -Raw -Encoding UTF8 | ConvertFrom-Json
$a = $r.acceptance
$reasons = New-Object 'System.Collections.Generic.List[string]'
foreach ($reason in @($a.rejection_reasons)) { if ($reason) { $reasons.Add([string]$reason) } }
foreach ($key in @('stream_latency_max_ms','dispatcher_latency_max_ms','heartbeat_lag_max_ms')) {
    if ($null -eq $a.$key) { $reasons.Add("missing-$key") }
    elseif ($a.$key -gt $MaxLagMs) { $reasons.Add("threshold-$key") }
}
if ($a.activate_calls -ne 1 -or $a.launch_calls -ne 1) { $reasons.Add('unexpected-launch-or-activate-count') }
if ($a.activation_changes_during_run -ne 0) { $reasons.Add('activation-churn-during-run') }
if ($r.extended_execution.hidden_events -gt 0) { $reasons.Add('window-hidden-contamination') }
if ($r.extended_execution.background_events -gt 0) { $reasons.Add('background-contamination') }
if (!$r.extended_execution.allowed -or !$r.extended_execution.valid -or $r.extended_execution.revoked -or $r.extended_execution.suspending_events -gt 0) { $reasons.Add('execution-lease-invalid-or-suspended') }
if ($a.retired_old_alive -gt 4) { $reasons.Add('retired-wrappers-threshold') }
if ($a.memory_growth_bytes -gt 67108864) { $reasons.Add('memory-growth-threshold') }
if ($a.native_ownership_on_checks -ne $r.requested_samples) { $reasons.Add('native-ownership-coverage-missing') }
if ($a.ownership_or_stability_violations -gt 0) { $reasons.Add('ownership-or-stability-violations') }
if (!$r.completed -or $r.samples_completed -ne $r.requested_samples -or $r.failure) { $reasons.Add('run-incomplete') }

# Stage logs append across launches. Match the unique completed run by variant, sample
# count and UTC completion stamp in the immutable result filename, not the newest run.
$stages = @()
$gcWindows = @()
$lifecycle = @()
$logStatus = 'not-supplied'
if ($StageLogPath) {
    $all = @(Get-Content -LiteralPath $StageLogPath -Encoding UTF8)
    $name = [IO.Path]::GetFileName($ResultPath)
    if ($name -notmatch '^result-(baseline|current)-(\d{8}-\d{6})\.json$') { throw 'Expected timestamped immutable result filename for stage matching' }
    $stamp = [DateTimeOffset]::ParseExact($Matches[2], 'yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal)
    $package = 'MicaNativeHarness.QA.' + $r.variant.Substring(0,1).ToUpperInvariant() + $r.variant.Substring(1)
    $runCandidates = @()
    $begin = -1
    for ($i = 0; $i -lt $all.Count; $i++) {
        if ($all[$i] -notmatch ('^(\S+) package=' + [regex]::Escape($package) + ' thread=\d+ (.*)$')) { continue }
        $time = [DateTimeOffset]::Parse($Matches[1]); $text = $Matches[2]
        if ($text -eq 'App.ctor enter') { $begin = $i }
        if ($begin -ge 0 -and $text -eq ('sweep ' + $r.requested_samples + ' phase=run finished') -and [math]::Abs(($time-$stamp).TotalSeconds) -lt 2) {
            $runCandidates += ,@($begin,$i)
        }
    }
    if ($runCandidates.Count -ne 1) { throw "Cannot uniquely match completed run in stages.log: candidates=$($runCandidates.Count)" }
    $range = $runCandidates[0]
    for ($i = $range[0]; $i -le $range[1]; $i++) {
        if ($all[$i] -match '^(\S+) package=\S+ thread=\d+ (.*)$') {
            $stages += [pscustomobject]@{Line=($i+1);UTC=[DateTimeOffset]::Parse($Matches[1]);Text=$Matches[2]}
        }
    }
    for ($i = 0; $i -lt $stages.Count; $i++) {
        $entry = $stages[$i]
        if ($entry.Text -match '^LIFECYCLE .*;running=True;') { $lifecycle += $entry }
        if ($entry.Text -match '^sweep (\d+) phase=checkpoint begin collect=True$') {
            $sweep = [int]$Matches[1]
            $end = $null
            for ($j = $i+1; $j -lt $stages.Count; $j++) {
                if ($stages[$j].Text -eq "sweep $sweep phase=checkpoint end") { $end = $stages[$j]; break }
                if ($stages[$j].Text -match '^sweep \d+ begin$|^RUN_EXCEPTION|^sweep \d+ phase=cleanup begin$') { break }
            }
            if ($null -ne $end) { $gcWindows += [pscustomobject]@{Sweep=$sweep;StartUTC=$entry.UTC.ToString('o');WallMs=[math]::Round(($end.UTC-$entry.UTC).TotalMilliseconds,3)} }
        }
    }
    $logStatus = 'matched-unique-completed-run'
}
$violationBreakdown = @()
$completionLog = ''
$resultName = [IO.Path]::GetFileName($ResultPath)
if ($resultName -match '^result-(baseline|current)-(\d{8}-\d{6})\.json$') {
    $candidate = Join-Path (Split-Path -Parent $ResultPath) ('mica-stress-' + $Matches[2] + '-complete.log')
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        $completionLog = $candidate
        $violationBreakdown = @(Get-Content -LiteralPath $candidate -Encoding UTF8 | Where-Object {$_ -match '^NATIVE_VIOLATION '} | Group-Object {
            if ($_ -match 'ownership API missing') { 'ownership-api-unavailable' }
            elseif ($_ -match 'idle refresh changed brush identity') { 'idle-refresh-brush-churn' }
            elseif ($_ -match 'retired wrappers older') { 'retired-old-wrappers' }
            else { $_ }
        } | ForEach-Object { [pscustomobject]@{Kind=$_.Name;Count=$_.Count} })
        if (@($violationBreakdown | Where-Object {$_.Kind -eq 'ownership-api-unavailable'}).Count -gt 0) { $reasons.Add('ownership-api-unavailable') }
    }
}
$diagnostics = $a.timing_diagnostics
$attribution = 'unavailable: legacy result has no heartbeat timestamp/context; GC checkpoint walls are not peak correlation'
if ($null -ne $diagnostics) { $attribution = 'interval overlap recorded; GC/background overlap is correlation, not proof of cause; raw threshold unchanged' }
[pscustomobject]@{
    ResultPath = (Resolve-Path -LiteralPath $ResultPath).Path
    ResultSHA256 = (Get-FileHash -LiteralPath $ResultPath -Algorithm SHA256).Hash
    Variant = $r.variant
    OriginalAccepted = $a.accepted
    MaxLagMs = $MaxLagMs
    RejectionReasons = @($reasons | Select-Object -Unique)
    LogMatch = $logStatus
    LifecycleDuringRun = @($lifecycle | ForEach-Object { [pscustomobject]@{Line=$_.Line;UTC=$_.UTC.ToString('o');Event=$_.Text} })
    GcCheckpointWindows = $gcWindows
    HeartbeatAttribution = $attribution
    TimingDiagnostics = $diagnostics
    CompletionLogPath = $completionLog
    ViolationBreakdown = $violationBreakdown
    CallbackScope = 'callback_peak is active QA DP observer registrations; dp_summary lifetime is property-change events, not production service registrations'
    Scope = 'Read-only diagnostics, not a replacement acceptance gate. No source result or threshold is changed. Lock state is not inferred solely from background/visibility.'
}
