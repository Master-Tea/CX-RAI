param([switch]$VerifyMutations, [string]$NativeFixture='')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$production=Join-Path $root 'CXRAIHelper/ResidentShellViewController.cs'
$harness=Join-Path $PSScriptRoot 'ResidentShellViewHarness.cs'
$vs=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-shell-view-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-Case([string]$name,[string]$source,[bool]$pass,[bool]$native) {
    $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
    [IO.File]::WriteAllText($path,$source,[Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" $path $harness
    if($LASTEXITCODE){throw "Shell-view harness did not compile: $name"}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$exe;$start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.WindowStyle='Hidden'
    $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    if($native){
        $fixture=ConvertFrom-Json -InputObject ([IO.File]::ReadAllText((Resolve-Path -LiteralPath $NativeFixture).Path))
        if($fixture.AppId -notmatch '^CXRAI\.NativeResident\.QA_[a-z0-9]+!App$'){throw 'Only the independent UWP QA fixture is permitted'}
        $start.Arguments='--native {0} {1} {2} {3} {4}' -f [long]$fixture.Core,[uint32]$fixture.Owner,[long]$fixture.Host,[uint32]$fixture.HostOwner,$fixture.AppId
    }
    $process=[Diagnostics.Process]::Start($start)
    $stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
    if(!$process.WaitForExit(20000)){$process.Kill();throw 'Isolated Shell-view harness timed out'}
    $process.WaitForExit()
    [IO.File]::WriteAllText((Join-Path $work ($name+'.out')),$stdout.Result)
    [IO.File]::WriteAllText((Join-Path $work ($name+'.err')),$stderr.Result)
    if(($process.ExitCode -eq 0) -ne $pass){throw "Unexpected Shell-view result: $name $($stderr.Result)"}
    if($pass){Write-Output $stdout.Result.Trim()}else{Write-Output "PASS: caught Shell-view mutation $name"}
    $process.Dispose()
}
$source=[IO.File]::ReadAllText($production)
Run-Case 'production' $source $true ([bool]$NativeFixture)
if($VerifyMutations){
    foreach($mutation in @(
        @('missing-shell-unregister','view.ShowInSwitchers = 0;','view.ShowInSwitchers = 1;'),
        @('missing-shell-cloak','view.SetCloaked(true);','/* missing native Shell cloak */'),
        @('missing-shell-uncloak','if (saved.CloakApplied) view.SetCloaked(false);','/* missing native Shell restore */'),
        @('uncloak-windows-state','if (saved.CloakApplied) view.SetCloaked(false);','view.SetCloaked(false);'),
        @('restore-hidden-flag','ShowInSwitchers = view.ShowInSwitchers','ShowInSwitchers = 0'),
        @('foreign-view','!string.Equals(view.AppId, appId, StringComparison.Ordinal)','false'),
        @('sibling-view','(view.ThumbnailWindow != core && view.ThumbnailWindow != host)','false'),
        @('recycled-hwnd','GetProp(core, MarkerName) == saved.Marker','true')
    )){
        $variant=$source.Replace($mutation[1],$mutation[2])
        if($mutation[0] -eq 'recycled-hwnd'){$variant=$variant.Replace('GetProp(pair.Key, MarkerName) != pair.Value.Marker','false')}
        if($variant -ceq $source){throw "Missing Shell-view mutation anchor: $($mutation[0])"}
        Run-Case $mutation[0] $variant $false $false
    }
}
