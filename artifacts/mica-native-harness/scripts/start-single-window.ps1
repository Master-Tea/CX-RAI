[CmdletBinding()]
param(
 [ValidateSet('Current','Baseline')][string]$Variant='Current',
 [ValidateRange(1,500)][int]$Samples=100,
 [ValidateRange(100,5000)][int]$SettleMs=500,
 [ValidateRange(1,200)][int]$StreamChunks=24,
 [ValidateRange(1,1000)][int]$RefreshBurst=32,
 [ValidateRange(50,5000)][int]$MaxLagMs=250,
 [switch]$Launch,
 [switch]$VisualTransitions,
 [switch]$CaptureScreenshot,
 [switch]$ExitAfterRun
)
$ErrorActionPreference='Stop'
if(!$Launch){ Write-Output 'NO ACTION. Main agent may explicitly use -Launch after QA-only registration; one existing QA view only.'; return }
if(Get-Process -Name 'MicaNativeHarness' -ErrorAction SilentlyContinue){ throw 'A QA harness is running. Reuse or close that single window before launching. This script never activates an existing window or opens a second view.' }
$name='MicaNativeHarness.QA.'+$Variant
$qa=Get-AppxPackage -Name $name
if(!$qa){throw "Register the inspected QA layout first: $name"}
$manifest=Join-Path $qa.InstallLocation 'AppxManifest.xml'
[xml]$xml=Get-Content -LiteralPath $manifest -Raw -Encoding UTF8
if($xml.Package.Identity.Name -cne $name -or $xml.Package.Identity.Publisher -cne 'CN=MicaNativeHarness.QA'){throw 'QA identity mismatch'}
if($xml.SelectNodes('//*[local-name()="Capabilities"]/*').Count -ne 0){throw 'Unexpected QA capabilities'}
$built=& (Join-Path $PSScriptRoot 'prepare-layout.ps1') -Variant $Variant
if($xml.Package.Identity.Version -cne $built.Version){throw 'Registered QA package version does not match verified build'}
foreach($file in @('MicaNativeHarness.exe','entrypoint/MicaNativeHarness.exe','resources.pri','AppxManifest.xml')){
 $registeredHash=(Get-FileHash -LiteralPath (Join-Path $qa.InstallLocation $file) -Algorithm SHA256).Hash
 $builtHash=(Get-FileHash -LiteralPath (Join-Path (Split-Path -Parent $built.Manifest) $file) -Algorithm SHA256).Hash
 if($registeredHash -ne $builtHash){throw "Registered QA layout is stale ($file). Use run-isolated-qa.ps1 -Run -RegisterQa for this variant."}
}
if(-not ('QaActivate' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QaActivate {
 [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IApplicationActivationManager {
  [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint processId);
 }
 public static uint Launch(string id,string args) {
  object instance=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")));
  try { uint pid; int hr=((IApplicationActivationManager)instance).ActivateApplication(id,args,0,out pid); Marshal.ThrowExceptionForHR(hr); return pid; }
  finally {Marshal.ReleaseComObject(instance);}
 }
}
'@
}

$arguments="autorun=$Samples settle-ms=$SettleMs stream-chunks=$StreamChunks refresh-burst=$RefreshBurst max-lag-ms=$MaxLagMs"
if($VisualTransitions){$arguments+=' --visual-transitions'}
if($CaptureScreenshot){$arguments+=' --capture-screenshot'}
if($ExitAfterRun){$arguments+=' --exit-after-run'}
$qaPid=[QaActivate]::Launch($qa.PackageFamilyName+'!HarnessApp',$arguments)
[pscustomobject]@{Identity=$name;Version=$built.Version;ManagedSHA256=$built.ManagedSHA256;PreparedManifest=$built.Manifest;Pid=$qaPid;Arguments=$arguments;Evidence=(Join-Path $env:LOCALAPPDATA ('Packages/'+$qa.PackageFamilyName+'/LocalState/mica-native-harness'))}
