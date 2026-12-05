$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-runtime-catalog-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$catalogExe = Join-Path $work 'RuntimeCatalog.exe'
& $csc /nologo /target:exe "/out:$catalogExe" /reference:System.Net.Http.dll "/reference:$json" (Join-Path $PSScriptRoot 'RuntimeModelCatalogHarness.cs') (Join-Path $root 'CX RAI/Services/RuntimeModelCatalog.cs') (Join-Path $root 'CX RAI/Services/AdminRuntimeService.cs')
if ($LASTEXITCODE) { throw 'Production runtime model/admin harness compile failed' }
& $catalogExe
if ($LASTEXITCODE) { throw 'Production runtime model/admin contract failed' }
