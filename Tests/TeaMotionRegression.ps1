param([string]$HelperPath = "$PSScriptRoot/../CXRAIHelper/bin/Debug/CXRAIHelper.exe", [string]$PreviewDirectory)
$ErrorActionPreference = 'Stop'
$scratch = Join-Path $env:TEMP ('cxrai-tea-probe-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$exe = Join-Path $scratch 'TeaMotionHarness.exe'
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" "$PSScriptRoot/TeaMotionHarness.cs"
if ($LASTEXITCODE) { throw 'Could not compile Tea motion harness' }
$arguments = @((Resolve-Path -LiteralPath $HelperPath).Path, $scratch)
if ($PreviewDirectory) { $arguments += [IO.Path]::GetFullPath($PreviewDirectory) }
& $exe @arguments
if ($LASTEXITCODE) { throw 'Tea native interaction regression failed' }
