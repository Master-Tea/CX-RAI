param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$productionPath = Join-Path $root 'CX RAI/Services/ApiRequestHelper.cs'
$production = [IO.File]::ReadAllText($productionPath)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-api-request-cancellation-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
function Require([bool]$condition, [string]$message) { if (!$condition) { throw $message } }
function Execute([string]$name, [string]$source, [bool]$expected) {
    # Late faults must be observed without a cancelled token or a captured UI scheduler.
    $observesFaults = $source -match '(?s)pendingRefresh\.ContinueWith\(completed\s*=>\s*\{\s*var observed = completed\.Exception;\s*\},\s*CancellationToken\.None,\s*TaskContinuationOptions\.OnlyOnFaulted\s*\|\s*TaskContinuationOptions\.ExecuteSynchronously,\s*TaskScheduler\.Default\)'
    if (!$observesFaults) {
        Require (!$expected) "Shared refresh late-fault observer is missing: $name"
        Write-Output "PASS: caught API request cancellation mutation $name (late-fault ownership contract)"
        return
    }
    $sourcePath = Join-Path $work ($name + '.cs')
    $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($sourcePath, $source, [Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe /reference:System.Net.Http.dll "/reference:$json" "/out:$exe" $sourcePath (Join-Path $PSScriptRoot 'ApiRequestCancellationHarness.cs')
    Require ($LASTEXITCODE -eq 0) "API request cancellation harness failed to compile: $name"
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE }
    finally { $ErrorActionPreference = 'Stop' }
    Require (($code -eq 0) -eq $expected) "Unexpected API request cancellation result: $name $output"
    if ($expected) { $output } else { "PASS: caught API request cancellation mutation $name" }
}
Execute 'production' $production $true
if ($VerifyMutations) {
    $mutations = @(
        @('missing-sync-opt-in-forwarding', 'onAuthFailed, cancelRefreshWait);', 'onAuthFailed);'),
        @('uncancellable-refresh-wait', 'Task.WhenAny(pendingRefresh, cancelled.Task)', 'Task.WhenAny(pendingRefresh)'),
        @('missing-abandoned-response-disposal', "catch`r`n                    {`r`n                        response.Dispose();", "catch`r`n                    {"),
        @('missing-pre-start-cancellation-check', 'if (cancelRefreshWait) cancellationToken.ThrowIfCancellationRequested();', ''),
        @('missing-post-refresh-cancellation-check', "                            if (cancelRefreshWait) cancellationToken.ThrowIfCancellationRequested();`r`n                            if (refresh.Success)", "                            if (refresh.Success)"),
        @('changed-legacy-refresh-wait', ': await pendingRefresh;', ': await WaitForSharedRefreshAsync(pendingRefresh, cancellationToken);'),
        @('unobserved-abandoned-refresh', 'var observed = completed.Exception;', '')
    )
    foreach ($mutation in $mutations) {
        $anchor = $mutation[1]
        $replacement = $mutation[2]
        if (!$production.Contains($anchor)) {
            $anchor = $anchor.Replace("`r`n", "`n")
            $replacement = $replacement.Replace("`r`n", "`n")
        }
        Require ($production.Contains($anchor)) "Cancellation mutation anchor is missing: $($mutation[0])"
        Execute $mutation[0] ($production.Replace($anchor, $replacement)) $false
    }
}
Write-Output "Harness evidence: $work"
