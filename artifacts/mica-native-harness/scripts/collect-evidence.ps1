param(
    [ValidateSet('Baseline','Current')]
    [string]$Variant = 'Current'
)
$ErrorActionPreference = 'Stop'
$harnessRoot = Split-Path -Parent $PSScriptRoot
$out = Join-Path $harnessRoot ('reports\' + $Variant.ToLowerInvariant() + '-evidence.json')
$logRoot = Join-Path $harnessRoot 'reports\buildlogs'
New-Item -ItemType Directory -Path (Split-Path -Parent $out) -Force | Out-Null

$snapshot = Join-Path $harnessRoot ('snapshot\' + $Variant.ToLowerInvariant() + '\Windows11VisualStyleService.cs')
if (-not (Test-Path -LiteralPath $snapshot)) { throw "Snapshot missing: $snapshot" }
$sha = (Get-FileHash -LiteralPath $snapshot -Algorithm SHA256).Hash
$buildLogs = Get-ChildItem -LiteralPath $logRoot -Filter ('build-*' + $Variant.ToLowerInvariant() + '*.log') -ErrorAction SilentlyContinue | Select-Object FullName,Length,LastWriteTime
$result = [pscustomobject]@{
    variant = $Variant
    snapshot_path = $snapshot
    snapshot_sha256 = $sha
    build_logs = $buildLogs
    generated_utc = (Get-Date).ToUniversalTime().ToString('o')
}
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $out -Encoding UTF8
'Evidence index: ' + $out
Get-Content -LiteralPath $out -Raw