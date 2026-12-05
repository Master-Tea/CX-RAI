$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/PetChatterService.cs')
$bridge = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/CommandBridgeService.cs')
$page = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsServerPage.xaml')
$code = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsServerPage.xaml.cs')
foreach ($contract in @('Task<ChatterResult> TriggerAiNowAsync()', 'TrimEnd(''/'') + "/api/pet/chitchat"',
    'AiRequestTimeoutSeconds = 30', 'ApiRequestHelper.SendWithAuthRetryAsync(', 'result.Throttled',
    'result.BubbleDelivered = await SpeakAsync(result.Text)', 'catch (OperationCanceledException)')) {
    if (-not $service.Contains($contract)) { throw "Missing pet chatter contract: $contract" }
}
if (-not $bridge.Contains('Task<bool> NotifyPetBubbleAsync(string text)') -or -not $bridge.Contains('return result.Success;')) {
    throw 'Pet bubble bridge must return queue status to debug UI'
}
if (-not $page.Contains('x:Name="PetBubbleStatusTextBlock"') -or
    -not $code.Contains('await PetChatterService.Instance.TriggerAiNowAsync()') -or
    -not $code.Contains('PetBubbleStatusTextBlock.Text = result.UserMessage')) {
    throw 'AI debug must await and report completion or failure'
}
$start=$service.IndexOf('public sealed class ChatterResult')
$end=$service.IndexOf('private static readonly HttpClient', $start)
$policy=$service.Substring($start,$end-$start)
$driver=@'
using System;
'@ + $policy + @'
public static class PetResultRegression {
 static void Assert(bool b,string m){if(!b)throw new Exception(m);}
 public static void Main(){
  string empty=new ChatterResult { StatusCode=200 }.UserMessage;
  Assert(!string.IsNullOrWhiteSpace(empty) && !empty.Contains("HTTP 200"),"Empty success classified as HTTP failure");
  string throttle=new ChatterResult { StatusCode=200,Throttled=true }.UserMessage;
  Assert(throttle!=empty,"Throttle indistinguishable from empty");
  string auth=new ChatterResult { StatusCode=401 }.UserMessage;
  Assert(auth!=empty,"Authentication failure not explained");
  Assert(new ChatterResult { StatusCode=500,Error="private-upstream-canary" }.UserMessage.IndexOf("private-upstream-canary")<0,"Raw upstream error leaked");
  Assert(new ChatterResult { HasText=true }.UserMessage!=new ChatterResult { HasText=true,BubbleDelivered=true }.UserMessage,"Queue failure reported as success");
  Console.WriteLine("PASS: production pet result policy distinguishes empty, throttling, auth, queue status; AI debug uses authenticated retry and 30-second budget");
 }
}
'@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-pet-result-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$source=Join-Path $work 'PetResult.cs';$exe=Join-Path $work 'PetResult.exe'
[IO.File]::WriteAllText($source,$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $source
if($LASTEXITCODE -ne 0){throw 'Pet result regression compile failed'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Pet result regression failed'}
