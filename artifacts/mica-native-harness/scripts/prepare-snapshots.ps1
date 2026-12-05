param(
 [ValidateSet('Baseline','Current','Both')][string]$Variant='Current',
 [string]$CurrentRevision='51a63f5',
 [string]$CurrentSourceRoot=''
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$repo=Split-Path -Parent (Split-Path -Parent $root)
if ([string]::IsNullOrWhiteSpace($CurrentSourceRoot)) {
 $CurrentSourceRoot = $repo
}
function EscapeCs([string]$text) { $text.Replace('\','\\').Replace('"','\"') }
$results=@()
foreach($one in @('Baseline','Current')) {
 if($Variant -ne 'Both' -and $one -ne $Variant){continue}
 $rev=if($one -eq 'Baseline'){'c010fbd9bda1698c76e2e3ad11a26486a5eb2499'}else{$CurrentRevision}
 $resolved=& git -C $repo rev-parse --verify "$rev^{commit}"
 if($LASTEXITCODE -ne 0){throw "Missing revision $rev"}
 $resolved=$resolved.Trim()
 $dir=Join-Path $root ('snapshot/'+$one.ToLowerInvariant())
 New-Item -ItemType Directory -Path $dir -Force | Out-Null
 $hashes=@{}
 foreach($name in @('Windows11VisualStyleService','StreamTextReveal','ChatPresentationPolicy','BackgroundPersonalizationService')) {
  $relative="CX RAI/Services/$name.cs"
  $dest=Join-Path $dir "$name.cs"
  if($one -eq 'Current'){
   $source=Join-Path $CurrentSourceRoot $relative
   if(!(Test-Path -LiteralPath $source)){throw "Missing current main-workspace source: $source"}
   $changes=& git -C $CurrentSourceRoot diff $resolved -- $relative
   if($LASTEXITCODE -ne 0 -or $changes){throw "Current source differs from expected revision $resolved : $relative; set the correct -CurrentRevision first"}
   Copy-Item -LiteralPath $source -Destination $dest
   $hashes[$name]=(Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
   if($hashes[$name] -ne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash){throw 'Source copy hash mismatch'}
   continue
  }
  $info=New-Object Diagnostics.ProcessStartInfo
  $info.FileName='git.exe'; $info.WorkingDirectory=$repo
  $info.Arguments='show "'+$resolved+':'+$relative+'"'
  $info.UseShellExecute=$false; $info.CreateNoWindow=$true
  $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true
  $process=[Diagnostics.Process]::Start($info)
  $stream=[IO.File]::Create($dest)
  try{$process.StandardOutput.BaseStream.CopyTo($stream)}finally{$stream.Dispose()}
  $errorText=$process.StandardError.ReadToEnd(); $process.WaitForExit()
  if($process.ExitCode -ne 0){throw $errorText}
  $process.Dispose()
  $hashes[$name]=(Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
 }
 $variantLower=$one.ToLowerInvariant()
 $sourcePath=if($one -eq 'Current'){Join-Path $CurrentSourceRoot 'CX RAI/Services/Windows11VisualStyleService.cs'}else{$resolved+':CX RAI/Services/Windows11VisualStyleService.cs'}
 $snapshotPath=Join-Path $dir 'Windows11VisualStyleService.cs'
 $captured=[DateTime]::UtcNow.ToString('o')
 $text=@"
namespace MicaNativeHarness.Harness {
 internal static class LinkedProductionFileInfo {
  public const string Variant = "$variantLower";
  public const string SourceRevision = "$resolved";
  public const string SourcePath = "$(EscapeCs $sourcePath)";
  public const string SnapshotPath = "$(EscapeCs $snapshotPath)";
  public const string Sha256 = "$($hashes.Windows11VisualStyleService)";
  public const string StreamRevealSha256 = "$($hashes.StreamTextReveal)";
  public const string PresentationSha256 = "$($hashes.ChatPresentationPolicy)";
  public const string BackgroundReferenceSha256 = "$($hashes.BackgroundPersonalizationService)";
  public const string CapturedUtc = "$captured";
  public const string FileLength = "$((Get-Item -LiteralPath $snapshotPath).Length)";
 }
}
"@
 [IO.File]::WriteAllText((Join-Path $root 'src/MicaNativeHarness/Generated/LinkedProductionFileInfo.g.cs'),$text,[Text.UTF8Encoding]::new($false))
 $results += [pscustomobject]@{Variant=$one;Revision=$resolved;Sha256=$hashes.Windows11VisualStyleService}
}
$results
