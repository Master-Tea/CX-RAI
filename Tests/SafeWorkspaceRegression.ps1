$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$vs=& "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json=Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work=Join-Path $env:TEMP ('cxrai-safe-workspace-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item -LiteralPath $json -Destination $work
$workspaceRoot=Join-Path $work 'workspace'
$outsideRoot=Join-Path $work 'outside'
New-Item -ItemType Directory -Path $workspaceRoot,$outsideRoot | Out-Null
New-Item -ItemType Junction -Path (Join-Path $workspaceRoot 'link') -Value $outsideRoot | Out-Null
$driver=@'
using System; using System.IO; using Newtonsoft.Json.Linq; using CX_RAI.Services;
class Program {
 static int count; static void Check(bool ok,string message){count++;if(!ok)throw new Exception(message);}
 static int Main(string[] input){try{
  string root=input[0];
  Check(SafeWorkspacePolicy.ArtifactRelativePath(root,Path.Combine(root,@"exports\file.pptx"))==@"exports\file.pptx","A real contained absolute receipt was rejected");
  Check(SafeWorkspacePolicy.ArtifactRelativePath(root,@".\reports/test.txt")==@"reports\test.txt","A valid nested receipt changed file name");
  foreach(string bad in new[]{root+@"-other\secret.txt",@"..\secret.txt",@"C:document.txt",@"\\server\secret.txt",@"reports\NUL.txt",@"file.txt:hidden","file.txt.","/mnt/data/output.pptx"})
   Check(SafeWorkspacePolicy.ArtifactRelativePath(root,bad)==null,"Outside or invalid file was treated as a delivery: "+bad);
  foreach(string tool in new[]{"read_file","write_file","edit_file","delete_file","update_sheet"})
   Check(SafeWorkspacePolicy.CanExecute(root,tool,new JObject{["file_id"]="reports/output.txt"}),"Contained file tool needs unnecessary permission: "+tool);
  Check(SafeWorkspacePolicy.CanExecute(root,"create_artifact",new JObject{["format"]="docx"}),"Generated default artifact names must work");
  Check(SafeWorkspacePolicy.CanExecute(root,"list_files",new JObject{["path"]="."}),"Workspace root cannot be listed");
  foreach(string escape in new[]{"../private.txt","a/../../private.txt","C:/private.txt","\\\\server\\share\\private.txt","/private.txt","a:stream","a./file","a /file","a//file","CON","NUL.txt","COM1.txt","link/private.txt"})
   Check(!SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]=escape}),"Path escaped automatic workspace permission: "+escape);
  Check(!SafeWorkspacePolicy.CanExecute(Path.Combine(root,"link"),"read_file",new JObject{["file_id"]="private.txt"}),"A workspace root junction was accepted");
  Check(!SafeWorkspacePolicy.CanExecute(Path.Combine(root,"link","child"),"read_file",new JObject{["file_id"]="private.txt"}),"A workspace ancestor junction was accepted");
  string container=Path.GetDirectoryName(root);
  Check(SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]="safe.txt"},container),"Contained app-container workspace was denied");
  Check(!SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]="safe.txt"},Path.Combine(container,"outside")),"Unrelated trusted container was accepted");
  Check(!SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]="link/private.txt"},container),"A contained junction bypassed the app-container boundary");
  Check(!SafeWorkspacePolicy.CanExecute(Path.Combine(root,"link","child"),"write_file",new JObject{["file_id"]="private.txt"},container),"An ancestor junction bypassed the app-container boundary");
  Check(!SafeWorkspacePolicy.CanExecute(Path.Combine(root,"link","child"),"write_file",new JObject{["file_id"]="private.txt"},Path.Combine(root,"link")),"A trusted boundary junction was accepted");
  Check(!SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]="safe.txt",["elevated"]=new JObject()}),"Malformed elevation bypassed permission");
  Check(SafeWorkspacePolicy.CanExecute(root,"write_document",new JObject{["name"]="report.docx"}),"Contained document generation needs unnecessary permission");
  foreach(string tool in new[]{"run_command","sandbox_exec","install_skill","cxrai_setting","unknown"})
   Check(!SafeWorkspacePolicy.CanExecute(root,tool,new JObject{["file_id"]="safe.txt"}),"Privileged or unknown tool bypassed permission: "+tool);
  Check(!SafeWorkspacePolicy.CanExecute(root,"write_file",new JObject{["file_id"]="safe.txt",["elevated"]=true}),"Elevation bypassed permission");
  Check(!SafeWorkspacePolicy.CanExecute(root,"copy_file",new JObject{["from"]="safe.txt",["to"]="../private.txt"}),"Copy destination escaped");
  Check(!SafeWorkspacePolicy.CanExecute(root,"insert_image",new JObject{["file_id"]="safe.docx",["image_file"]="C:/private.png"}),"Image source escaped");
  Check(!SafeWorkspacePolicy.CanExecute(root,"read_file",new JObject{["file_id"]=new JObject()}),"Malformed path was accepted");
  Console.WriteLine("PASS: "+count+" production safe-workspace permission/path assertions");return 0;
 }catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
'@
[IO.File]::WriteAllText("$work/policy.cs",$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/r:$json" "/out:$work/policy.exe" "$work/policy.cs" (Join-Path $root 'CX RAI/Services/SafeWorkspacePolicy.cs')
if($LASTEXITCODE){throw 'Safe workspace policy did not compile'}
& "$work/policy.exe" $workspaceRoot
if($LASTEXITCODE){throw 'Safe workspace permission boundary regressed'}
