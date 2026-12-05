param([ValidateSet('Current','Baseline')][string]$Variant='Current', [string]$ExpectedVersion='0.1.2.0')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$variantLower=$Variant.ToLowerInvariant()
$packages=@(Get-ChildItem -LiteralPath (Join-Path $root "build/$variantLower-packages") -Recurse -Filter 'MicaNativeHarness_*_x64_Debug.appx')
if($packages.Count -eq 0){
 $index=Join-Path $root ("build/prepared-layout-$variantLower.json")
 if(!(Test-Path -LiteralPath $index)){throw "No appx or frozen prepared layout for $Variant"}
 $prepared=Get-Content -LiteralPath $index -Raw -Encoding UTF8 | ConvertFrom-Json
 $layout=Split-Path -Parent $prepared.Manifest
 foreach($file in @('MicaNativeHarness.exe','entrypoint/MicaNativeHarness.exe','resources.pri','AppxManifest.xml')){
  if((Get-FileHash -LiteralPath (Join-Path $layout $file) -Algorithm SHA256).Hash -ne $prepared.Hashes.$file){throw "Frozen layout changed: $file"}
 }
 $package=$null; $hash=$prepared.SHA256
}else{
 if($packages.Count -ne 1){throw "Expected one QA appx; found $($packages.Count)"}
 $package=$packages[0]
 $hash=(Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash
 $layout=Join-Path $root ("build/layout-$variantLower-"+$hash.Substring(0,12))
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 if(!(Test-Path -LiteralPath $layout)){[IO.Compression.ZipFile]::ExtractToDirectory($package.FullName,$layout)}
}
$manifest=Join-Path $layout 'AppxManifest.xml'
[xml]$xml=Get-Content -LiteralPath $manifest -Raw -Encoding UTF8
if($xml.Package.Identity.Name -cne ('MicaNativeHarness.QA.'+$Variant) -or $xml.Package.Identity.Publisher -cne 'CN=MicaNativeHarness.QA'){throw 'Wrong QA identity'}
if($xml.Package.Identity.Version -cne $ExpectedVersion){throw "QA package is stale: expected $ExpectedVersion"}
if($xml.SelectNodes('//*[local-name()="Capabilities"]/*').Count -ne 0){throw 'Unexpected capabilities'}
foreach($extension in $xml.SelectNodes('//*[local-name()="Extension"]')){
 if($extension.Category -ne 'windows.activatableClass.inProcessServer' -or $extension.InProcessServer.Path -ne 'MicaNativeHarness.exe'){throw 'External activation extension'}
}
$managedPath=Join-Path $layout 'entrypoint/MicaNativeHarness.exe'
$managedBytes=[IO.File]::ReadAllBytes($managedPath)
$ascii=[Text.Encoding]::ASCII.GetString($managedBytes)
$unicode0=[Text.Encoding]::Unicode.GetString($managedBytes)
$unicode1=[Text.Encoding]::Unicode.GetString($managedBytes,1,$managedBytes.Length-1)
foreach($symbol in @('NativeExecutionLease','RequestExtensionAsync','CurrentPhase')){if(!$ascii.Contains($symbol)){throw "Managed app code is stale: missing $symbol"}}
foreach($marker in @('EXTENDED_EXECUTION ','LIFECYCLE ',' phase=')){if(!$unicode0.Contains($marker) -and !$unicode1.Contains($marker)){throw "Managed stage marker missing: $marker"}}
$managedHash=(Get-FileHash -LiteralPath $managedPath -Algorithm SHA256).Hash
$hashes=@{}
foreach($file in @('MicaNativeHarness.exe','entrypoint/MicaNativeHarness.exe','resources.pri','AppxManifest.xml')){$hashes[$file]=(Get-FileHash -LiteralPath (Join-Path $layout $file) -Algorithm SHA256).Hash}
[pscustomobject]@{Manifest=$manifest;SHA256=$hash;Hashes=$hashes} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root ("build/prepared-layout-$variantLower.json")) -Encoding UTF8
[pscustomobject]@{Package=$(if($package){$package.FullName}else{'frozen-layout (appx cleaned by shared MSBuild Rebuild)'});SHA256=$hash;Manifest=$manifest;Identity=$xml.Package.Identity.Name;Version=$xml.Package.Identity.Version;ManagedExecutable=$managedPath;ManagedSHA256=$managedHash;LeaseMetadataPresent=$true;StageMarkersPresent=$true;Capabilities=0;Registered=$false;Launched=$false}
