$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
foreach($file in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1') {
 $tokens=$null; $parseErrors=$null
 [System.Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$tokens,[ref]$parseErrors) > $null
 if($parseErrors){throw ($parseErrors | Out-String)}
}
$noAction=& (Join-Path $PSScriptRoot 'run-isolated-qa.ps1')
if($noAction -notmatch 'NO ACTION'){throw 'Default runner did not return no-action'}
$legacyBlocked=$false
try { & (Join-Path $PSScriptRoot 'run-harness.ps1') } catch { $legacyBlocked=$_.Exception.Message -match 'is disabled' }
if(!$legacyBlocked){throw 'Legacy entry point not disabled'}
# Execute the actual production QA argument parser in isolation, without any UWP/window code.
$bootstrap=Get-Content (Join-Path $root 'src/MicaNativeHarness/Harness/HarnessBootstrapper.cs') -Raw
$from=$bootstrap.IndexOf('    internal static class LinkedHarnessInfo')
$to=$bootstrap.IndexOf('        public void WriteBoundary')
$parser='using System; namespace OfflineQaParser {'+$bootstrap.Substring($from,$to-$from).Replace('internal static class','public static class').Replace('internal sealed class','public sealed class')+'}}'
Add-Type -TypeDefinition $parser
$default=[OfflineQaParser.HarnessBootstrapper]::Parse('autorun=100')
if($default.ExitAfterRun -or $default.SettleMs -ne 500 -or $default.StreamChunks -ne 24 -or $default.RefreshBurst -ne 32 -or $default.MaxLagMs -ne 250){throw 'Wrong stress defaults'}
if(!$default.AutoRun -or $default.AutoSamples -ne 100 -or $default.VisualTransitions -or $default.CaptureScreenshot){throw 'Unsafe default activation arguments'}
$explicit=[OfflineQaParser.HarnessBootstrapper]::Parse('autorun=100 --visual-transitions --capture-screenshot')
if(!$explicit.VisualTransitions -or !$explicit.CaptureScreenshot){throw 'Explicit opt-in parsing failed'}
foreach($bad in @('autorun=0','autorun=501','autorun=abc','unexpected','settle-ms=99','settle-ms=5001','stream-chunks=0','stream-chunks=201','refresh-burst=0','refresh-burst=1001','max-lag-ms=49','max-lag-ms=5001')) {
 $rejected=$false
 try { [OfflineQaParser.HarnessBootstrapper]::Parse($bad) > $null } catch { $rejected=$true }
 if(!$rejected){throw "Bad activation accepted: $bad"}
}
$launchDefault=& (Join-Path $PSScriptRoot 'start-single-window.ps1')
if($launchDefault -notmatch 'NO ACTION'){throw 'Launcher default did work'}
$main=Get-Content (Join-Path $root 'src/MicaNativeHarness/MainPage.xaml.cs') -Raw
if($main.IndexOf('await Windows.Storage.FileIO.WriteTextAsync(evidence') -gt $main.IndexOf('HarnessScreenshot.CaptureAsync')){throw 'Screenshot precedes saved result'}
if($main -notmatch 'Task.WhenAny\(capture, Task.Delay\(5000\)\)'){throw 'Missing screenshot wait bound'}
Write-Output 'PASS offline: script syntax, default no-action, retired runner, actual argument parser defaults/opt-ins/rejections, result-before-screenshot and timeout guard. No registration or activation executed.'
