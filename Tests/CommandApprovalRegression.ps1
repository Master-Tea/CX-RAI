$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$engine = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$config = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Models/ServerConfig.cs'))
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
function Method([string]$source, [string]$signature) {
    $start = $source.IndexOf($signature)
    if ($start -lt 0) { throw "Production method missing: $signature" }
    $brace = $source.IndexOf('{', $start); $depth = 1; $end = $brace + 1
    while ($depth -gt 0 -and $end -lt $source.Length) {
        if ($source[$end] -eq '{') { $depth++ }
        if ($source[$end] -eq '}') { $depth-- }
        $end++
    }
    $source.Substring($start, $end - $start).Replace('private static', 'public static').Replace('private async', 'public async')
}
$methods = (Method $engine 'private static string BuildPermissionKey(') +
    (Method $engine 'private static string BuildPermissionFullDetail(') +
    (Method $engine 'private static string Value(') +
    (Method $engine 'private static bool AppendInterjections(') +
    (Method $config 'public static string GetCommandApprovalMode(') +
    (Method $config 'public static void SetCommandApprovalMode(') +
    (Method $chat 'private async Task<ToolPermissionDecision> RequestToolPermissionAsync(')
$driver = @'
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
class Values:Dictionary<string,object> {public new object this[string key]{get{object value;return TryGetValue(key,out value)?value:null;}set{base[key]=value;}}}
class ApplicationData {public static readonly ApplicationData Current=new ApplicationData();public readonly ApplicationData LocalSettings;public readonly Values Values=new Values();public ApplicationData(){LocalSettings=this;}}
enum ToolPermissionDecision {Ignored,AllowedOnce,Denied}
class Production {
public event Func<Guid,string,string,string,Task<ToolPermissionDecision>> OnToolPermissionRequested;
__METHODS__
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static void Main(){
  Check(Production.GetCommandApprovalMode()=="auto","new installs default to automatic review");
  foreach(string mode in new[]{"manual","auto","full"}){Production.SetCommandApprovalMode(mode);Check(Production.GetCommandApprovalMode()==mode,"explicit mode persists");}
  ApplicationData.Current.LocalSettings.Values["RAI_CommandApprovalMode"]="invalid";Check(Production.GetCommandApprovalMode()=="auto","unknown stored mode cannot grant full access");
  try{Production.SetCommandApprovalMode("other");throw new Exception("invalid mode accepted");}catch(ArgumentException){}
  var first=new JObject{["command"]=new string('x',90)+"a",["cwd"]="one",["elevated"]=false,["timeout_seconds"]=30};
  var second=(JObject)first.DeepClone();second["command"]=new string('x',90)+"b";
  Check(Production.BuildPermissionKey("run_command",first)!=Production.BuildPermissionKey("run_command",second),"shared 80-char prefixes must not grant a different command");
  foreach(string field in new[]{"cwd","elevated","timeout_seconds"}){second=(JObject)first.DeepClone();second[field]=field=="cwd"?(JToken)"two":field=="elevated"?(JToken)true:(JToken)60;Check(Production.BuildPermissionKey("run_command",first)!=Production.BuildPermissionKey("run_command",second),"all parameters bind approval");}
  var script=new JObject{["script"]="Get-Date",["elevated"]=false};second=(JObject)script.DeepClone();second["script"]="Remove-Item data.txt";
  Check(Production.BuildPermissionKey("sandbox_exec",script)!=Production.BuildPermissionKey("sandbox_exec",second),"new scripts require a new decision");
  Check(JObject.Parse(Production.BuildPermissionFullDetail("run_command",first)).Value<int>("timeout_seconds")==30,"review includes the complete execution parameters");
  var messages=new List<JObject>{new JObject{["role"]="assistant",["tool_calls"]=new JArray()},new JObject{["role"]="tool",["tool_call_id"]="existing"}};
  var queued=new Queue<string>();queued.Enqueue("Correct the report title");int saved=0;
  Func<List<string>> drain=()=>{var batch=new List<string>(queued);queued.Clear();return batch;};
  Check(Production.AppendInterjections(messages,drain,message=>{saved++;Check(message.Value<string>("role")=="user","correction is user input");}),"pending correction delivered");
  Check(messages.Count==3&&messages[2].Value<string>("content")=="Correct the report title","correction follows the completed tool result");
  Check(!Production.AppendInterjections(messages,drain,message=>saved++)&&saved==1,"correction consumed exactly once");
  var service=new Production();var owner=Guid.NewGuid();int charged=0;
  service.OnToolPermissionRequested+=(stream,name,description,detail)=>Task.FromResult(ToolPermissionDecision.Ignored);
  service.OnToolPermissionRequested+=(stream,name,description,detail)=>{if(stream!=owner)return Task.FromResult(ToolPermissionDecision.Ignored);charged++;return Task.FromResult(ToolPermissionDecision.AllowedOnce);};
  service.OnToolPermissionRequested+=(stream,name,description,detail)=>Task.FromResult(ToolPermissionDecision.Ignored);
  Check(service.RequestToolPermissionAsync(owner,"run_command","test","{}").GetAwaiter().GetResult()==ToolPermissionDecision.AllowedOnce&&charged==1,"only the stream owner reviews and its decision survives other subscribers");
  Check(service.RequestToolPermissionAsync(Guid.NewGuid(),"run_command","test","{}").GetAwaiter().GetResult()==ToolPermissionDecision.Ignored&&charged==1,"unowned streams never charge or execute");
  Console.WriteLine("PASS: "+checks+" production approval mode, exact-parameter binding and correction delivery assertions");
 }
}
'@
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-approval-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$source = Join-Path $work 'Approval.cs'; $exe = Join-Path $work 'Approval.exe'
[IO.File]::WriteAllText($source, $driver.Replace('__METHODS__', $methods), [Text.UTF8Encoding]::new($false))
& (Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe') /nologo /target:exe "/reference:$json" "/out:$exe" $source
if ($LASTEXITCODE) { throw 'Approval harness compile failed' }
& $exe
if ($LASTEXITCODE) { throw 'Approval regression failed' }
