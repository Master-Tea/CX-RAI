$ErrorActionPreference = 'Stop'
Add-Type -Path "$PSScriptRoot\..\CX RAI\Helpers\SessionDateHelper.cs"
$reference = [datetime]'2026-09-27T17:30:00'
$cases = @(
    @('2026-09-27T09:05:00', '今天', '09:05'),
    @('2026-09-26T23:59:00', '9月26日', ''),
    @('2026-01-01T00:00:00', '1月1日', ''),
    @('2025-12-31T23:59:00', '2025年12月31日', '')
)
foreach ($case in $cases) {
    $date = [datetime]$case[0]
    if ([CX_RAI.Helpers.SessionDateHelper]::GetGroupLabel($date, $reference) -ne $case[1]) { throw "Wrong date group: $date" }
    if ([CX_RAI.Helpers.SessionDateHelper]::GetTimeLabel($date, $reference) -ne $case[2]) { throw "Wrong time label: $date" }
}
$fallback = [CX_RAI.Helpers.SessionDateHelper]::GetLocalDate('invalid', '2026-09-26T15:00:00+08:00')
if ($fallback -ne ([datetimeoffset]'2026-09-26T15:00:00+08:00').LocalDateTime) { throw 'created_at fallback or local timezone failed' }
if ([CX_RAI.Helpers.SessionDateHelper]::GetGroupLabel([datetime]'2026-09-27T23:59:00', [datetime]'2026-09-28T00:00:00') -ne '9月27日') { throw 'Midnight rollover failed' }
'PASS: deployed Web date rules, today clock, previous year, midnight, created_at/timezone fallback'
