param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$mainPath = Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'
$policyPath = Join-Path $root 'CX RAI/Services/StartupPreloadBudget.cs'
$main = [IO.File]::ReadAllText($mainPath)
$policy = [IO.File]::ReadAllText($policyPath)
function Require([bool]$condition, [string]$message) { if (!$condition) { throw $message } }
function Method([string]$source, [string]$name) {
    $masked = [regex]::Replace($source, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"', [Text.RegularExpressions.MatchEvaluator]{ param($match) ' ' * $match.Length })
    $match = [regex]::Match($masked, '(?m)^\s*private[^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    Require $match.Success "Missing production method: $name"
    $open = $masked.IndexOf('{', $match.Index)
    $depth = 1; $end = $open + 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        if ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    Require ($depth -eq 0) "Unbalanced production method: $name"
    $source.Substring($match.Index, $end - $match.Index)
}
$startup = Method $main 'PreloadStartupAsync'
$gate = Method $main 'CanContinueStartupPreload'
$memory = Method $main 'HasStartupPreloadMemoryHeadroom'
$interaction = Method $main 'MarkStartupPreloadInteraction'
$pressure = Method $main 'ReleasePreloadMemoryAsync'
$materialPolicy = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/MaterialEffectService.cs'))
Require (!$startup.Contains('_ = PreloadSessionHistoryAsync')) 'History warm-up must not race native page construction'
Require ($startup.Contains('await cache.PreloadAsync(') -and $startup.Contains('await PreloadSessionHistoryAsync(')) 'Both warm-up features must remain serialized'
foreach ($contract in @('MaximumStartupWindowSeconds', 'TrimInactiveMemory()', 'TrimSessionMessageMemory()', 'cancellationToken.ThrowIfCancellationRequested()', 'SettingsFrameHost.Visibility != Visibility.Visible')) {
    Require $startup.Contains($contract) "Startup safety integration missing: $contract"
}
foreach ($phase in @('started', 'settings_started', 'settings_completed', 'history_started', 'history_pass_completed', 'completed', 'cancelled', 'incomplete')) {
    Require ($startup.Contains('DiagnosticLog.Write("startup_preload", "' + $phase + '"')) "Startup phase must remain observable through metadata-only diagnostics: $phase"
}
Require (!$materialPolicy.Contains('ShouldDeferStartupSettingsPreload') -and !$startup.Contains('ShouldDeferStartupSettingsPreload')) 'System transparency must govern blur, not silently disable budgeted settings-page prewarming.'
Require (!$gate.Contains('ContentFrame') -and !$gate.Contains('SettingsFrameHost') -and !$gate.Contains('Window.Current')) 'Worker predicate cannot touch UI-affine objects'
foreach ($contract in @('Volatile.Read(ref _isNavigatedAway)', 'App.IsWindowVisible', 'ServerConfig.GetCacheScope()', 'ChatService.Instance.HasActiveStreams()', 'Interlocked.Read(ref _lastStartupPreloadInteraction)', 'Interlocked.Read(ref _startupPreloadDeadline)', 'HasStartupPreloadMemoryHeadroom()')) {
    Require $gate.Contains($contract) "Worker eligibility gate missing: $contract"
}
foreach ($contract in @('UIElement.PointerWheelChangedEvent', 'UIElement.KeyDownEvent', 'MarkStartupPreloadInteraction();')) {
    Require $main.Contains($contract) "User interaction does not defer preload: $contract"
}
foreach ($contract in @('MemoryManager.AppMemoryUsageIncreased += MainPage_AppMemoryUsageIncreased', 'MemoryManager.AppMemoryUsageIncreased -= MainPage_AppMemoryUsageIncreased')) {
    Require $main.Contains($contract) "Memory pressure subscription lifetime missing: $contract"
}
foreach ($contract in @('Dispatcher.RunAsync(CoreDispatcherPriority.Low', '_startupPreloadCancellation?.Cancel()', 'TrimInactiveMemory()', 'TrimSessionMessageMemory()', 'ReleaseInactivePresentationCache()')) {
    Require $pressure.Contains($contract) "Memory pressure does not release background/view caches safely: $contract"
}
$presentation = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.PresentationCache.cs'))
Require ($presentation.Contains('internal void ReleaseInactivePresentationCache()') -and $presentation.Contains('_renderedConversations.Clear();')) 'Memory pressure must release off-screen rendered views without clearing visible messages'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-preload-budget-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$driver = @'
using System;
using System.Threading;
using CX_RAI.Services;
namespace Windows.Foundation.Metadata { public static class ApiInformation { public static bool Present = true; public static bool IsPropertyPresent(string type,string name) { return Present; } } }
namespace Windows.System { public static class MemoryManager { public static ulong AppMemoryUsage,AppMemoryUsageLimit; } }
namespace CX_RAI.Models { public static class ServerConfig { public static string Scope="synthetic-A";public static string GetCacheScope(){return Scope;} } }
namespace CX_RAI { public static class App { public static bool IsWindowVisible=true; } }
namespace CX_RAI.Services { public sealed class ChatService { public static readonly ChatService Instance=new ChatService();public bool Active;public bool HasActiveStreams(){return Active;} } }
namespace CX_RAI.Views {
 using Windows.Foundation.Metadata;
 using Windows.System;
 using CX_RAI.Models;
 public sealed class GateProbe {
  private bool _isNavigatedAway;
  private long _lastStartupPreloadInteraction;
  private long _startupPreloadDeadline;
  __METHODS__
  public bool Eligible(string scope){return CanContinueStartupPreload(scope);}
  public void Leave(bool value){_isNavigatedAway=value;}
  public void Interact(){MarkStartupPreloadInteraction();}
  public void SetAge(double seconds){_lastStartupPreloadInteraction=System.Diagnostics.Stopwatch.GetTimestamp()-(long)(System.Diagnostics.Stopwatch.Frequency*seconds);}
  public void SetDeadline(bool expired){_startupPreloadDeadline=System.Diagnostics.Stopwatch.GetTimestamp()+(expired?-1:1)*System.Diagnostics.Stopwatch.Frequency;}
 }
}
internal static class Program {
 static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Main(){
  const ulong MiB=1024UL*1024;
  Check(!StartupPreloadBudget.HasMemoryHeadroom(0,0),"unknown allowance cannot permit allocations");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(50,49),"invalid allowance");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(49,49),"no remaining allowance");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(150*MiB,185*MiB),"low-memory WP headroom");
  Check(StartupPreloadBudget.HasMemoryHeadroom(100*MiB,185*MiB),"reasonable WP budget");
  Check(StartupPreloadBudget.HasMemoryHeadroom(128*MiB,176*MiB),"fixed reserve boundary");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(128*MiB+1,176*MiB),"fixed reserve off-by-one");
  Check(StartupPreloadBudget.HasMemoryHeadroom(768*MiB,1024*MiB),"relative reserve boundary");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(768*MiB+1,1024*MiB),"relative reserve off-by-one");
  Check(StartupPreloadBudget.HasMemoryHeadroom(1,ulong.MaxValue),"large allowance must not overflow");
  Check(!StartupPreloadBudget.HasMemoryHeadroom(ulong.MaxValue-1,ulong.MaxValue),"large usage must not overflow");
  Check(StartupPreloadBudget.IsInteractionQuiet(0,100,1000),"no interaction");
  Check(!StartupPreloadBudget.IsInteractionQuiet(1000,1001,1000),"recent input");
  Check(!StartupPreloadBudget.IsInteractionQuiet(1000,2499,1000),"quiet boundary before");
  Check(StartupPreloadBudget.IsInteractionQuiet(1000,2500,1000),"quiet boundary at");
  Check(!StartupPreloadBudget.IsInteractionQuiet(1001,1000,1000),"clock reversal");
  Check(!StartupPreloadBudget.IsInteractionQuiet(0,100,0),"invalid frequency");
  Windows.System.MemoryManager.AppMemoryUsage=64*MiB;Windows.System.MemoryManager.AppMemoryUsageLimit=185*MiB;
  var probe=new CX_RAI.Views.GateProbe();
  Check(probe.Eligible("synthetic-A"),"baseline production gate");
  probe.Leave(true);Check(!probe.Eligible("synthetic-A"),"navigated away");probe.Leave(false);
  CX_RAI.App.IsWindowVisible=false;Check(!probe.Eligible("synthetic-A"),"hidden app");CX_RAI.App.IsWindowVisible=true;
  Check(!probe.Eligible("synthetic-B"),"account/server boundary");
  ChatService.Instance.Active=true;Check(!probe.Eligible("synthetic-A"),"active answer priority");ChatService.Instance.Active=false;
  probe.Interact();Check(!probe.Eligible("synthetic-A"),"actual interaction postpones warm-up");
  probe.SetAge(2);Check(probe.Eligible("synthetic-A"),"warm-up resumes when quiet");
  probe.SetDeadline(true);Check(!probe.Eligible("synthetic-A"),"elapsed startup budget cannot continue");probe.SetDeadline(false);Check(probe.Eligible("synthetic-A"),"remaining startup budget");
  Windows.Foundation.Metadata.ApiInformation.Present=false;Check(!probe.Eligible("synthetic-A"),"unavailable memory API");Windows.Foundation.Metadata.ApiInformation.Present=true;
  Windows.System.MemoryManager.AppMemoryUsageLimit=0;Check(!probe.Eligible("synthetic-A"),"unknown real allowance");
  Windows.System.MemoryManager.AppMemoryUsageLimit=185*MiB;Windows.System.MemoryManager.AppMemoryUsage=180*MiB;Check(!probe.Eligible("synthetic-A"),"pressure reached between slices");
  Console.WriteLine("PASS: "+checks+" production preload budget/gate checks; synthetic resources only, not installed-device startup proof");
 }
}
'@
function Execute([string]$name, [string]$policySource, [string]$methods, [bool]$expected) {
    $policyFile = Join-Path $work ($name + '-policy.cs')
    $driverFile = Join-Path $work ($name + '-driver.cs')
    $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($policyFile, $policySource, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($driverFile, $driver.Replace('__METHODS__', $methods), [Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe "/out:$exe" $policyFile $driverFile
    Require ($LASTEXITCODE -eq 0) "Budget harness failed to compile: $name"
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    Require (($code -eq 0) -eq $expected) "Unexpected preload budget result: $name $output"
    if ($expected) { $output } else { "PASS: caught preload budget mutation $name" }
}
$methods = $gate + "`n" + $memory + "`n" + $interaction
Execute 'production' $policy $methods $true
if ($VerifyMutations) {
    Execute 'no-memory-reserve' ($policy.Replace('Math.Max(MinimumHeadroomBytes, limit / 4)', '0UL')) $methods $false
    Execute 'no-input-pause' ($policy.Replace('InteractionQuietMilliseconds = 1500', 'InteractionQuietMilliseconds = 0')) $methods $false
    Execute 'ignore-active-answer' $policy ($methods.Replace('ChatService.Instance.HasActiveStreams()', 'false')) $false
    Execute 'ignore-memory-allowance' $policy ($methods.Replace('StartupPreloadBudget.HasMemoryHeadroom(MemoryManager.AppMemoryUsage, MemoryManager.AppMemoryUsageLimit)', 'true')) $false
}
Write-Output "Harness evidence: $work"
