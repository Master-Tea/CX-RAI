param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourcePath = Join-Path $root 'CX RAI/Views/MainPage.Mdl2GroupAnimations.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$harnessPath = Join-Path $PSScriptRoot 'Mdl2SidebarAnimationHarness.cs'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-mdl2-group-motion-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-Case([string]$name, [string]$production, [bool]$shouldPass) {
    $casePath = Join-Path $work ($name + '.cs')
    $exePath = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($casePath, $production, [Text.UTF8Encoding]::new($false))
    & $compiler /nologo /target:exe /langversion:7.3 "/out:$exePath" $casePath $harnessPath
    if ($LASTEXITCODE -ne 0) { throw "Group animation harness did not compile: $name" }
    $previousErrorPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = & $exePath 2>&1
        $exitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousErrorPreference }
    [IO.File]::WriteAllText((Join-Path $work ($name + '.log')), ($output -join "`n"), [Text.UTF8Encoding]::new($false))
    if ($shouldPass) {
        $output | Write-Output
        if ($exitCode -ne 0) { throw "Group animation production assertions failed: $name" }
    } elseif ($exitCode -eq 0) { throw "Group animation mutation escaped: $name" }
    else { "PASS: caught group animation mutation $name" }
}
Run-Case 'production' $source $true
if ($VerifyMutations) {
    $mutations = @(
        @{ Name = 'stale-completion'; From = 'if (_mdl2GroupTransitions.TryGetValue(group, out Mdl2GroupTransition current) && ReferenceEquals(current, state))'; To = 'if (true)' },
        @{ Name = 'lose-accepted-intent'; From = 'commit?.Invoke();'; To = '/* removed commit */' },
        @{ Name = 'ignore-reduced-motion'; From = '&& Mdl2GroupAnimationsEnabled();'; To = '&& true;' },
        @{ Name = 'animate-other-groups'; From = 'if (!ReferenceEquals(candidate, group) && !(group.Key == "folders" && candidate.Key == "folder"))'; To = 'if (false)' }
    )
    foreach ($mutation in $mutations) {
        if (-not $source.Contains($mutation.From)) { throw ('Group animation mutation anchor missing: ' + $mutation.Name) }
        Run-Case $mutation.Name ($source.Replace($mutation.From, $mutation.To)) $false
    }
}
"Evidence: $work"
