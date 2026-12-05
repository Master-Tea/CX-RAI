$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/LocalComputerService.cs'))
function Extract([string]$from, [string]$to) {
    $start = $source.IndexOf($from, [StringComparison]::Ordinal)
    $end = $source.IndexOf($to, $start, [StringComparison]::Ordinal)
    if ($start -lt 0 -or $end -le $start) { throw "Missing production method: $from" }
    $source.Substring($start, $end - $start)
}
$methods = (Extract 'public string SaveWorkingDirectory(' 'private const string LastWorkingDirectoryToken') +
    (Extract 'public bool HasWorkingDirectoryBinding(' 'public async Task<StorageFolder> GetToolWorkingDirectoryAsync(') +
    (Extract 'public void RemoveWorkingDirectory(' 'public async Task<WorkingDirectorySummary>') +
    (Extract 'private static string GetSettingsKey(' '    public sealed class WorkingDirectorySummary')
$template = @'
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
namespace CX_RAI.Models { class ServerConfig { public static string Scope; public static int AuthGeneration; public static string GetCacheScope()=>Scope; } }
namespace CX_RAI.Services {
class SafeWorkspaceService { public static string ScopeName => CX_RAI.Models.ServerConfig.Scope; }
class StorageFolder { public string Path; public string Name=>Path; }
class Settings : Dictionary<string,object> { public new object this[string key] { get { return TryGetValue(key,out var value)?value:null; } set { base[key]=value; } } }
class ApplicationData { public static ApplicationData Current=new ApplicationData(); public ApplicationData LocalSettings=>this; public Settings Values=new Settings(); }
class StorageApplicationPermissions {
 public static StorageApplicationPermissions FutureAccessList=new StorageApplicationPermissions();
 readonly Dictionary<string,StorageFolder> folders=new Dictionary<string,StorageFolder>();
 public TaskCompletionSource<bool> Gate;
 public void AddOrReplace(string token,StorageFolder folder,string metadata){ folders[token]=folder; }
 public void Remove(string token){folders.Remove(token);}
 public async Task<StorageFolder> GetFolderAsync(string token){if(Gate!=null)await Gate.Task;return folders[token];}
}
class LocalComputerService {
 const string WorkingDirectorySettingsKeyPrefix="RAI_WorkingDirectory_";
 void SaveLastWorkingDirectory(StorageFolder folder){}
__METHODS__
class Probe {
 static void User(string scope){CX_RAI.Models.ServerConfig.Scope=scope; CX_RAI.Models.ServerConfig.AuthGeneration++;}
 static void Check(bool ok){if(!ok)throw new Exception("Directory isolation contract failed");}
 static async Task Run(){
   var service=new LocalComputerService(); var settings=ApplicationData.Current.LocalSettings.Values;
   var first=new StorageFolder{Path="first"}; var second=new StorageFolder{Path="second"};
   User("A"); service.SaveWorkingDirectory("same",first);
   User("B"); Check(!service.HasWorkingDirectoryBinding("same") && !LocalComputerService.HasSessionUsedWorkingDirectory("same"));
   service.SaveWorkingDirectory("same",second);
   User("A"); Check(await service.TryGetWorkingDirectoryAsync("same")==first);
   service.RemoveWorkingDirectory("same");
   User("B"); Check(await service.TryGetWorkingDirectoryAsync("same")==second);
   const string legacy="RAI_WorkingDirectory_history";
   settings[legacy]=JsonConvert.SerializeObject(new {scope="A",token="old",name="first",path="first"});
   StorageApplicationPermissions.FutureAccessList.AddOrReplace("old",first,"first");
   Check(!service.HasWorkingDirectoryBinding("history")); service.RemoveWorkingDirectory("history"); Check(settings.ContainsKey(legacy));
   User("A"); Check(await service.TryGetWorkingDirectoryAsync("history")==first && !settings.ContainsKey(legacy));
   var access=StorageApplicationPermissions.FutureAccessList; access.Gate=new TaskCompletionSource<bool>();
   var pending=service.TryGetWorkingDirectoryAsync("history"); User("B"); access.Gate.SetResult(true); Check(await pending==null);
   settings[legacy]="{\"token\":\"old\"}"; Check(!service.HasWorkingDirectoryBinding("history"));
 }
 public static int Main(){try{Run().GetAwaiter().GetResult();Console.WriteLine("PASS: directory ownership, isolated removal, owner-only migration, account change while resolving, unowned legacy denial");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
} }
'@
$work = Join-Path $env:TEMP ('cxrai-folder-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination $work
$test = Join-Path $work 'Probe.cs'
[IO.File]::WriteAllText($test,$template.Replace('__METHODS__',$methods))
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /target:exe "/out:$work/Probe.exe" "/r:$json" $test
if ($LASTEXITCODE) { throw 'Working folder regression did not compile' }
& "$work/Probe.exe"
if ($LASTEXITCODE) { throw 'Working folder regression failed' }
$backup = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/SettingsBackupService.cs'))
foreach ($key in 'RAI_WorkingDirectory_', 'RAI_WDUsed_', 'RAI_LastWorkingDirectory') {
    if (!$backup.Contains('key.StartsWith("' + $key + '"')) { throw "Backup does not exclude directory metadata: $key" }
}
