param([string]$Manifest=(Join-Path (Split-Path -Parent $PSScriptRoot) 'src/MicaNativeHarness/Package.appxmanifest'))
$ErrorActionPreference='Stop'
[xml]$xml=Get-Content -LiteralPath $Manifest -Raw -Encoding UTF8
$name=$xml.Package.Identity.Name
if($name -cnotin @('MicaNativeHarness.QA.Current','MicaNativeHarness.QA.Baseline') -or $xml.Package.Identity.Publisher -cne 'CN=MicaNativeHarness.QA'){throw 'Only the independent QA identities are permitted'}
if($xml.SelectNodes('//*[local-name()="Capabilities"]/*').Count -ne 0){throw 'QA harness must declare zero capabilities'}
[pscustomobject]@{Manifest=$Manifest;Identity=$name;Publisher=$xml.Package.Identity.Publisher;Version=$xml.Package.Identity.Version;Capabilities=0;IndependentQa=$true}
