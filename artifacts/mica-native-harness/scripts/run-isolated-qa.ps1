[CmdletBinding()]
param(
 [ValidateSet('Current','Baseline')][string]$Variant='Current',
 [ValidateRange(1,500)][int]$Samples=100,
 [ValidateRange(100,5000)][int]$SettleMs=500,
 [ValidateRange(1,200)][int]$StreamChunks=24,
 [ValidateRange(1,1000)][int]$RefreshBurst=32,
 [ValidateRange(50,5000)][int]$MaxLagMs=250,
 [ValidateRange(20,7200)][int]$TimeoutSeconds=900,
 [switch]$Run,[switch]$RegisterQa,[switch]$WaitForResult,
 [switch]$VisualTransitions,[switch]$CaptureScreenshot,[switch]$ExitAfterRun
)
$ErrorActionPreference='Stop'
if(!$Run){Write-Output 'NO ACTION. Explicit -Run authorizes one isolated QA launch; -RegisterQa authorizes QA-only developer registration. No interactive prompt.'; return}
if(Get-Process -Name 'MicaNativeHarness' -ErrorAction SilentlyContinue){throw 'A QA harness is already running; no registration, extra view, or focus activation will occur.'}
if($RegisterQa){
 $layout=& (Join-Path $PSScriptRoot 'prepare-layout.ps1') -Variant $Variant
 # prepare-layout verifies independent QA identity, publisher, zero capabilities/extensions.
 # ForceUpdateFromAnyVersion applies only to this explicitly inspected developer layout.
 Add-AppxPackage -Register $layout.Manifest -ForceUpdateFromAnyVersion
}
$started=[DateTime]::UtcNow
$params=@{Launch=$true;Variant=$Variant;Samples=$Samples;SettleMs=$SettleMs;StreamChunks=$StreamChunks;RefreshBurst=$RefreshBurst;MaxLagMs=$MaxLagMs;VisualTransitions=$VisualTransitions;CaptureScreenshot=$CaptureScreenshot;ExitAfterRun=$ExitAfterRun}
$launched=& (Join-Path $PSScriptRoot 'start-single-window.ps1') @params
$launched
if(!$WaitForResult){return}
$deadline=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
while([DateTime]::UtcNow -lt $deadline){
 if(Test-Path -LiteralPath $launched.Evidence){
  $files=Get-ChildItem -LiteralPath $launched.Evidence -Filter ('result-'+$Variant.ToLowerInvariant()+'-*.json') | Where-Object {$_.LastWriteTimeUtc -ge $started} | Sort-Object LastWriteTimeUtc -Descending
  foreach($file in $files){
   try{$result=Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json}catch{continue}
   if($result.activation_source -cne $launched.Arguments -or $result.package_identity -cne $launched.Identity){continue}
   [pscustomobject]@{ResultPath=$file.FullName;Completed=$result.completed;Samples=$result.samples_completed;Accepted=$result.acceptance.accepted;Failure=$result.failure;Variant=$Variant}
   if(!$result.completed){throw 'QA run incomplete; inspect persisted result and stages.log'}
   if($ExitAfterRun){
    $exitDeadline=[DateTime]::UtcNow.AddSeconds(30)
    while((Get-Process -Id $launched.Pid -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $exitDeadline){Start-Sleep -Milliseconds 250}
    if(Get-Process -Id $launched.Pid -ErrorAction SilentlyContinue){throw 'QA saved results but has not exited; do not start a second test window.'}
   }
   return
  }
 }
 Start-Sleep -Milliseconds 1000
}
throw ('QA result timeout; no activation retry/kill was performed. Inspect '+$launched.Evidence+'/stages.log')
