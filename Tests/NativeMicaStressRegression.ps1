# Offline code/contract tests only. No XAML runtime, registration, or GUI activation.
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$harness=Join-Path $repo 'artifacts/mica-native-harness'
& (Join-Path $harness 'scripts/verify-offline-safety.ps1')
$work=Join-Path $harness 'build/offline-tests'
New-Item -ItemType Directory -Path $work -Force | Out-Null
$source=@'
using System;
using CX_RAI.Services;
class NativeAlgorithmOfflineTest {
 static void Assert(bool ok,string message) { if(!ok) throw new Exception(message); }
 static int Main() {
  var reveal = new StreamTextReveal();
  string text = "first \U0001F680 e\u0301 tail";
  string shown = "";
  for(int i=0;i<500 && reveal.HasPending(text);i++) {
   shown=reveal.Advance(text);
   Assert(shown.Length==0 || !char.IsHighSurrogate(shown[shown.Length-1]),"split surrogate pair");
   Assert(!shown.EndsWith(" e",StringComparison.Ordinal),"split combining element");
  }
  Assert(shown==text,"tail not revealed");
  reveal.Reset(); Assert(reveal.HasPending(text),"reset did not reset");
  Assert(reveal.Advance("x")=="x","first character must be immediate");
  Assert(reveal.Advance("")=="","shrinking projection did not reset");
  string ask="begin\n~~~rai_ask_user\n{\"question\":\"hello\"}\n~~~\nend";
  string projected=ChatPresentationPolicy.StreamingText(ask);
  Assert(!projected.Contains("rai_ask_user") && !projected.Contains("question") && projected.Contains("end"),"ask-user data leak/tail drop");
  string partial=ChatPresentationPolicy.StreamingText("begin\n~~~rai_ask_user\n{\"question\":");
  Assert(!partial.Contains("question"),"partial question data leaked");
  Console.WriteLine("PASS offline production algorithms: Unicode reveal, immediate first text, reset/shrink, complete and partial ask-user projection. No native runtime executed.");
  return 0;
 }
}
'@
$sourcePath=Join-Path $work 'NativeAlgorithmOfflineTest.cs'
[IO.File]::WriteAllText($sourcePath,$source,[Text.UTF8Encoding]::new($false))
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw "Visual Studio discovery failed: vswhere.exe not found at $vswhere" }
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($vs)) { throw 'Visual Studio or Build Tools with Microsoft.Component.MSBuild was not found' }
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
if (!(Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Roslyn C# compiler not found: $csc" }
$exe=Join-Path $work 'NativeAlgorithmOfflineTest.exe'
& $csc /nologo /target:exe "/out:$exe" $sourcePath (Join-Path $harness 'snapshot/current/StreamTextReveal.cs') (Join-Path $harness 'snapshot/current/ChatPresentationPolicy.cs')
if($LASTEXITCODE -ne 0){throw 'Offline algorithm compilation failed'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Offline algorithm execution failed'}
$app=Get-Content -LiteralPath (Join-Path $harness 'src/MicaNativeHarness/App.xaml.cs') -Raw -Encoding UTF8
$all=Get-ChildItem -LiteralPath (Join-Path $harness 'src/MicaNativeHarness') -Recurse -Filter '*.cs' | Where-Object {$_.FullName -notmatch '[\\/](obj|bin)[\\/]'} | ForEach-Object {Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8}
if(($app.Split(@('Window.Current.Activate()'),[StringSplitOptions]::None)).Count -ne 2){throw 'Expected exactly one initial Activate call'}
if(($all -join "\n") -match 'CreateNewView|TryShowAsStandalone|SwitchAsync|SetForegroundWindow'){throw 'Unexpected secondary view or focus manipulation'}
$fixture=[ordered]@{
 extended_execution=@{allowed=$true;valid=$true;revoked=$false;suspending_events=0}
 completed=$true; requested_samples=100; samples_completed=100; failure=$null
 package_identity='MicaNativeHarness.QA.Current'; linked_source_revision='51a63f59063a9cc08ac5c0f358a4ae79d54821bd'
 linked_source_sha256=(Get-FileHash -LiteralPath (Join-Path $harness 'snapshot/current/Windows11VisualStyleService.cs')).Hash
 linked_stream_reveal_sha256=(Get-FileHash -LiteralPath (Join-Path $harness 'snapshot/current/StreamTextReveal.cs')).Hash
 linked_presentation_sha256=(Get-FileHash -LiteralPath (Join-Path $harness 'snapshot/current/ChatPresentationPolicy.cs')).Hash
 stream_chunks_per_cycle=24; refresh_burst_per_cycle=32
 acceptance=[ordered]@{ accepted=$true; native_material_supported=$true; high_contrast=$false; coverage_complete=$true; timing_within_threshold=$true
 settings_opened=100;settings_closed=100;off_checks=100;on_checks=100;native_ownership_on_checks=100;pages_loaded=200;pages_unloaded=200;stable_refresh_checks=100;stream_tail_flushes=100
 stream_chunks_received=2400;stream_chunks_applied=2400;refresh_requests=3200;activate_calls=1;launch_calls=1;activation_changes_during_run=0
 callbacks_after_cleanup=0;stream_mismatches=0;ownership_or_stability_violations=0;stream_latency_max_ms=250;dispatcher_latency_max_ms=250;heartbeat_lag_max_ms=250;retired_old_alive=4;memory_growth_bytes=67108864;violations=@() }
 samples=@(1..100 | ForEach-Object {@{host_backdrop_backgrounds=1}})
}
$fixturePath=Join-Path $work 'validator-fixture-NOT-RUNTIME.json'
function SaveFixture { $fixture | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $fixturePath -Encoding UTF8 }
SaveFixture
& (Join-Path $harness 'scripts/verify-result.ps1') -ResultPath $fixturePath | Out-Null
foreach($change in @(@('stream_chunks_applied',2399),@('pages_unloaded',199),@('callbacks_after_cleanup',1),@('activate_calls',2),@('stream_latency_max_ms',251),@('retired_old_alive',5),@('memory_growth_bytes',67108865))){
 $key=$change[0]; $old=$fixture.acceptance[$key]; $fixture.acceptance[$key]=$change[1]; SaveFixture
 $rejected=$false
 try {& (Join-Path $harness 'scripts/verify-result.ps1') -ResultPath $fixturePath | Out-Null}catch{$rejected=$true}
 if(!$rejected){throw "Validator accepted bad fixture: $key"}
 $fixture.acceptance[$key]=$old
}
Write-Output 'PASS offline: one initial activation/no secondary views; validator fixture boundaries reject lost chunks, lifecycle imbalance, leaked callbacks, reactivation, latency and retention excess. Fixtures are NOT native runtime results.'

$fixture.extended_execution.valid=$false
SaveFixture
$leaseRejected=$false
try {& (Join-Path $harness 'scripts/verify-result.ps1') -ResultPath $fixturePath | Out-Null}catch{$leaseRejected=$true}
if(!$leaseRejected){throw 'Validator accepted an invalid execution lease'}
Write-Output 'PASS offline evidence validation rejects interrupted execution; OS granting of ExtendedExecution still needs native validation.'
