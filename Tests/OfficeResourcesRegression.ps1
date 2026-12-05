$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$production = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/OfficeSkillResources.cs'))
$start = $production.IndexOf('        internal static void Extract(')
$end = $production.LastIndexOf("`n    }")
$method = $production.Substring($start, $end - $start)
$driver = @'
using System;
using System.IO;
using System.IO.Compression;
class Program {
__METHOD__
 static void Main(string[] args) {
  string root=args[0];Directory.CreateDirectory(root);
  foreach(string name in new[]{"presentations","documents","spreadsheets"}) {
   using(var zip=ZipFile.OpenRead(Path.Combine(args[1],name+".zip"))) Extract(zip,Path.Combine(root,name));
  }
  if(!File.Exists(Path.Combine(root,"presentations/scripts/attribution_guard.py")) || !File.Exists(Path.Combine(root,"documents/bootstrap.ps1")) || !File.Exists(Path.Combine(root,"spreadsheets/hermes/scripts/xlsx_create.py")))throw new Exception("Incomplete Office runtime resources");
  foreach(string bad in new[]{"../escape.txt","a/../../escape.txt","a/..\\..\\escape.txt","/escape.txt","C:/escape.txt"}) {
   using(var stream=new MemoryStream()) {
    using(var write=new ZipArchive(stream,ZipArchiveMode.Create,true)){using(var entry=write.CreateEntry(bad).Open()){entry.WriteByte(1);}}
    stream.Position=0;using(var read=new ZipArchive(stream,ZipArchiveMode.Read)){
     try{Extract(read,Path.Combine(root,"reject"));throw new Exception("Unsafe archive accepted: "+bad);}catch(InvalidDataException){}
    }
   }
  }
  Console.WriteLine("PASS: all bundled Office archives extracted with production code; traversal and absolute paths rejected");
 }
}
'@
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $root 'artifacts/office-extract-regression'
[void][IO.Directory]::CreateDirectory($work)
$source = Join-Path $work 'OfficeExtract.cs'
$exe = Join-Path $work 'OfficeExtract.exe'
[IO.File]::WriteAllText($source,$driver.Replace('__METHOD__',$method),[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/out:$exe" $source
if ($LASTEXITCODE) { throw 'Office resources compilation failed' }
& $exe (Join-Path $work 'extracted') (Join-Path $root 'CX RAI/Assets/OfficeSkills')
if ($LASTEXITCODE) { throw 'Office resources runtime test failed' }
