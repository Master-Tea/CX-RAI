param([switch]$Build, [switch]$Run, [switch]$Probe)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$projectRoot = Join-Path $PSScriptRoot 'NativeBackdropQa'
if ($Build) {
    $vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    & "$vs/MSBuild/Current/Bin/MSBuild.exe" (Join-Path $projectRoot 'NativeBackdropQa.csproj') /restore /t:Build /p:AppxPackageSigningEnabled=false /nr:false /v:minimal /nologo
    if ($LASTEXITCODE) { throw 'Native backdrop QA build failed' }
}
if (!$Run) { Write-Output 'Use -Build to compile; -Run explicitly registers and launches the independent offline QA identity.'; return }
if (Get-Process -Name NativeBackdropQa -ErrorAction SilentlyContinue) { throw 'An existing QA window is running. Close that QA window before another run.' }
$package = Get-ChildItem -LiteralPath (Join-Path $projectRoot 'AppPackages') -Recurse -Filter '*_x64_Debug.appx' | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
if (!$package) { throw 'Build the native QA app first' }
$hash = (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash
$layout = Join-Path $root ('artifacts/native-backdrop-qa/backdrop-qa-' + $hash.Substring(0, 12))
if (!(Test-Path -LiteralPath $layout)) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $layout)
}
$manifest = Join-Path $layout 'AppxManifest.xml'
[xml]$xml = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8
if ($xml.Package.Identity.Name -cne 'CXRAI.NativeBackdrop.QA' -or $xml.Package.Identity.Publisher -cne 'CN=CXRAI.NativeBackdrop.QA') { throw 'QA identity mismatch' }
if ($xml.SelectNodes('//*[local-name()="Capabilities"]/*').Count -ne 0) { throw 'QA must have zero capabilities' }
Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion
$qa = Get-AppxPackage -Name 'CXRAI.NativeBackdrop.QA'
if ([IO.Path]::GetFullPath($qa.InstallLocation) -ne [IO.Path]::GetFullPath($layout)) { throw 'QA registration retained a stale layout. Increment the QA manifest version before rebuilding.' }
if (!('NativeBackdropQaActivation' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NativeBackdropQaActivation {
 [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IActivation { [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint pid); }
 public static uint Launch(string id, string args) {
  object value=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")));
  try {uint pid;Marshal.ThrowExceptionForHR(((IActivation)value).ActivateApplication(id,args,0,out pid));return pid;}
  finally {Marshal.ReleaseComObject(value);}
 }
}
'@
}
$launchArguments = if ($Probe) { '--probe' } else { '' }
$qaPid = [NativeBackdropQaActivation]::Launch($qa.PackageFamilyName + '!App', $launchArguments)
[pscustomobject]@{ Pid = $qaPid; Identity = $qa.Name; PackageSHA256 = $hash; Evidence = (Join-Path $env:LOCALAPPDATA ('Packages/' + $qa.PackageFamilyName + '/LocalState/results.log')) }
