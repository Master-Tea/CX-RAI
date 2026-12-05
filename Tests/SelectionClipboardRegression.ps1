param([switch]$VerifyMutations)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$selection=[IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/SelectionFeatures.cs'))
$policyPath=Join-Path $root 'CXRAIHelper/SelectionClipboardPolicy.cs'
$policy=[IO.File]::ReadAllText($policyPath)
foreach($forbidden in @('ClipboardSnapshot','EmptyClipboard','SetClipboardData','SendCtrlC','SendInput','keybd_event','WM_COPY','CaptureSelectionText')) {
 if($selection.Contains($forbidden)){throw "Automatic selection capture must not mutate the user's clipboard or inject copy: $forbidden"}
}
if($selection -notmatch 'ClipboardSelection.Complete\(ticket' -or $selection -notmatch 'GetClipboardOwner\('){throw 'Asynchronous selection source fences missing'}
if($selection -match 'RunUiaCaptureRetry|Thread.Sleep\(80\)' -or $selection -notmatch 'wake.Wait\(1000\)' -or $selection -notmatch 'RunUiaQueryInWorker\(foreground, 1000'){throw 'Single bounded query and event-driven worker required'}
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path ([IO.Path]::GetTempPath()) ('cx-selection-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name,[string]$source,[bool]$pass){
 $exe=Join-Path $work ($name+'.exe')
 & $csc /nologo /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'SelectionClipboardHarness.cs') $source (Join-Path $root 'CXRAIHelper/SelectionIpcSignal.cs')
 if($LASTEXITCODE){throw "Selection production-source harness compile failed: $name"}
 try{$ErrorActionPreference='Continue';$result=& $exe 2>&1;$exit=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($exit -eq 0) -ne $pass){throw "Selection case $name failed: $result"}
 if($pass){$result}else{"PASS: caught clipboard mutation $name"}
}
Execute 'production' $policyPath $true
if($VerifyMutations){
 foreach($mutation in @(
  @('lose-source','foreground == ticket.Window','true'),
  @('lose-owner','ownerProcessId != ticket.ProcessId','false'),
  @('lose-expiry','now <= ticket.ExpiresUtc','true'),
  @('lose-generation','ticket.Generation == _current.Generation','true'),
  @('lose-copy-sequence','sequence == ticket.CopiedSequence','true'),
  @('read-old-clipboard','sequence == ticket.InitialSequence','false')
 )){
  $changed=$policy.Replace($mutation[1],$mutation[2]); if($mutation[0] -eq 'read-old-clipboard'){$changed=$changed.Replace('_readingSequence = sequence;','_readingSequence = 0;')} ;if($changed -ceq $policy){throw 'Mutation anchor missing'}
  $path=Join-Path $work ($mutation[0]+'.cs');[IO.File]::WriteAllText($path,$changed)
  Execute $mutation[0] $path $false
 }
}
