param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourcePath = Join-Path $root 'CX RAI/Services/QrCameraScanner.cs'
$source = Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8
$view = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Views/MainPage.QrApproval.cs') -Raw -Encoding UTF8
if ($view -notmatch 'finally \{ camera.Dispose\(\); \}') { throw 'Camera pump errors must release hardware' }
if ($view -match 'await pump') { throw 'Dismissal must not wait for a stalled camera pump' }
if ($view -notmatch '(?s)EventHandler<object> closed.*?camera.Dispose\(\).*?dialog.Closed \+= closed' -or $view -notmatch 'dialog.Closed -= closed;\s*scan.Dispose\(\)'  -or $view -notmatch 'await camera.StopAsync\(\);\s*if \(dialog.IsPrimaryButtonEnabled\) dialog.Hide') { throw 'Dialog dismissal and successful recognition must close capture before approval' }
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('cx-camera-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$driverPath = Join-Path $PSScriptRoot 'QrCameraLifetimeHarness.cs'
function Execute-Source([string]$name, [string]$path, [bool]$ExpectPass) {
    $exe = Join-Path $work ($name+'.exe')
    & $csc /nologo /target:exe "/out:$exe" $driverPath $path
    if ($LASTEXITCODE -ne 0) { throw "Camera production-source harness compile failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $result = & $exe 2>&1 }
    finally { $ErrorActionPreference = 'Stop' }
    $passed = $LASTEXITCODE -eq 0
    if ($passed -ne $ExpectPass) { throw "Camera case $name failed: $result" }
    if ($ExpectPass) { $result } else { "PASS: caught camera mutation $name" }
}
Execute-Source 'production' $sourcePath $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('lose-disposal', 'camera\?\.Dispose\(\);', ''),
        @('lose-preview-detach', 'preview.Source = null;', ';'),
        @('lose-late-fences', 'ThrowIfClosed\(camera\);', ''),
        @('lose-start-failure-close', 'catch\s*\{\s*Dispose\(\);\s*throw;', 'catch { throw;'),
        @('allow-start-after-close', 'if \(_disposed\) throw new ObjectDisposedException\(nameof\(QrCameraScanner\)\);', '')
    )) {
        $changed = [regex]::Replace($source,$mutation[1],$mutation[2])
        if ($changed -ceq $source) { throw "Mutation did not match: $($mutation[0])" }
        $mutant = Join-Path $work ($mutation[0]+'.cs')
        [IO.File]::WriteAllText($mutant,$changed,[Text.UTF8Encoding]::new($false))
        Execute-Source $mutation[0] $mutant $false
    }
}
exit 0
