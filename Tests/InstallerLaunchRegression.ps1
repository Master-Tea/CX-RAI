param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CXRAIInstaller/Program.cs'))
function Extract([string]$first, [string]$next) {
    $start = $source.IndexOf($first)
    $end = $source.IndexOf($next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Installer method moved: $first" }
    $source.Substring($start, $end - $start)
}
$entry = Extract '    [STAThread]' 'internal static class InstallerCore'
$silent = Extract '    public static int InstallSilent(' '    public static void LaunchInstalledApp('
$driver = @'
using System;
using System.Linq;
class Application {
 public static void SetHighDpiMode(HighDpiMode mode){}
 public static void EnableVisualStyles(){}
 public static void SetCompatibleTextRenderingDefault(bool value){}
 public static void Run(InstallerForm form){}
}
enum HighDpiMode { PerMonitorV2 }
class InstallerForm {
 public static bool Launch,Update;
 public InstallerForm(bool launchAfterInstall,bool update){Launch=launchAfterInstall;Update=update;}
}
class InstallerCore {
 public static bool Installed,Launched,FailInstall,FailLaunch,Registered;
 public static int RegistrationQueries;
 public static bool IsRegisteredForCurrentUser(){RegistrationQueries++;return Registered;}
 static void Install(IProgress<string> progress){if(FailInstall)throw new Exception("install");Installed=true;}
 static void LaunchInstalledApp(IProgress<string> progress){if(!Installed)throw new Exception("launch before install");Launched=true;if(FailLaunch)throw new Exception("launch");}
 static void WriteDiagnostic(string value){}
 static void WriteSilentFailureLog(Exception error){}
 SILENT
}
class Program {
 ENTRY
 static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Reset(){InstallerCore.Installed=false;InstallerCore.Launched=false;InstallerCore.FailInstall=false;InstallerCore.FailLaunch=false;InstallerCore.Registered=false;InstallerCore.RegistrationQueries=0;Environment.ExitCode=0;}
 public static int RunTests(){try{
  Reset();Main(new string[0]);Check(InstallerForm.Launch&&!InstallerForm.Update&&!InstallerCore.Installed,"Fresh interactive run must open the install welcome page");
  Reset();Main(new[]{"--NO-LAUNCH"});Check(!InstallerForm.Launch,"Interactive no-launch flag ignored");
  Reset();Main(new[]{"--UpDaTe","--no-launch"});Check(InstallerForm.Update&&!InstallerForm.Launch&&InstallerCore.RegistrationQueries==0,"Explicit update must override detection and honor no-launch");
  Reset();InstallerCore.Registered=true;Main(new string[0]);Check(InstallerForm.Update&&!InstallerCore.Installed,"Registered package must open update welcome without installing");
  Reset();Main(new[]{"--silent"});Check(InstallerCore.Installed&&InstallerCore.Launched&&InstallerCore.RegistrationQueries==0&&Environment.ExitCode==0,"Silent install must bypass interactive detection and launch after success");
  Reset();Main(new[]{"--SILENT","--no-launch"});Check(InstallerCore.Installed&&!InstallerCore.Launched&&Environment.ExitCode==0,"Silent no-launch flag ignored");
  Reset();InstallerCore.FailInstall=true;Main(new[]{"--silent"});Check(!InstallerCore.Launched&&Environment.ExitCode==1,"Failed install must not launch");
  Reset();InstallerCore.FailLaunch=true;Main(new[]{"--silent"});Check(InstallerCore.Installed&&Environment.ExitCode==0,"Launch failure must not undo successful install");
  Console.WriteLine("PASS: "+checks+" executable installer launch/opt-out/error cases; installation and launch are isolated test doubles");return 0;
 }catch(Exception error){Console.Error.WriteLine(error.Message);return 1;}}
}
class TestEntry {public static int Main(){return Program.RunTests();}}
'@
$driver = $driver.Replace(' SILENT', $silent).Replace(' ENTRY', $entry.TrimEnd().TrimEnd('}'))
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-installer-regression-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-Case([string]$name, [string]$text, [bool]$expected) {
    $file = Join-Path $work ($name + '.cs'); $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($file, $text)
    & $csc /nologo /target:exe /main:TestEntry /langversion:7.3 "/out:$exe" $file
    if ($LASTEXITCODE) { throw "Installer harness failed to compile: $name" }
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe; $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = 'Hidden'
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    $out = $process.StandardOutput.ReadToEndAsync(); $err = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'Installer harness timed out' }; $process.WaitForExit()
    if (($process.ExitCode -eq 0) -ne $expected) { throw "Unexpected installer test result: $name $($err.Result)" }
    if ($expected) { $out.Result } else { "PASS: caught installer mutation $name" }
}
Run-Case 'production' $driver $true
if ($VerifyMutations) {
    Run-Case 'default-no-launch' ($driver.Replace('!HasArgument(args, "--no-launch")', 'HasArgument(args, "--no-launch")')) $false
    Run-Case 'ignore-no-launch' ($driver.Replace('InstallerCore.InstallSilent(launchAfterInstall)', 'InstallerCore.InstallSilent(true)')) $false
    Run-Case 'launch-failure-means-install-failed' ($driver.Replace('catch (Exception error) { WriteDiagnostic("installed; automatic launch unavailable: " + error.GetType().Name); }', 'catch (Exception error) { throw new Exception("launch treated as install failure", error); }')) $false
}
foreach ($required in @('shell:AppsFolder', 'Get-AppxPackage -Name', 'GetInteractiveUserName()')) {
    if (!$source.Contains($required)) { throw "Missing exact-package launch contract: $required" }
}
'PASS: exact installed-package activation contract'
