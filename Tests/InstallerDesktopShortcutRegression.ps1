$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CXRAIInstaller/Program.cs'))
$start = $source.IndexOf('    private static string BuildDesktopShortcutScript(')
$end = $source.IndexOf('    public static int InstallSilent(', $start)
if ($start -lt 0 -or $end -le $start) { throw 'Desktop shortcut builder moved' }
$builder = $source.Substring($start, $end - $start)
$driver = @'
using System;
using System.IO;
using System.Text;
class Probe {
 BUILDER
 static string QuotePowerShell(string value){return "'"+value.Replace("'", "''")+"'";}
 static void Main(string[] args){Console.OutputEncoding=new UTF8Encoding(false);Console.Write(BuildDesktopShortcutScript(args[0],args[1],args[2]));}
}
'@
$work = Join-Path $env:TEMP ('cxrai-shortcut-regression-' + [guid]::NewGuid().ToString('N'))
$desktop = Join-Path $work "Desktop 中文 'test"
[void][IO.Directory]::CreateDirectory($desktop)
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$code = Join-Path $work 'Probe.cs'; $exe = Join-Path $work 'Probe.exe'
[IO.File]::WriteAllText($code, $driver.Replace(' BUILDER', $builder))
try {
    & "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /target:exe "/out:$exe" $code
    if ($LASTEXITCODE) { throw 'Shortcut builder probe failed to compile' }
    $pfn = 'CXRAI.Independent.QA_testfamily'
    $location = Join-Path $work "Package's 中文目录"
    $script = (& $exe $pfn $location $desktop) -join "`n"
    if ($LASTEXITCODE) { throw 'Shortcut builder probe failed' }
    & ([scriptblock]::Create($script))
    & ([scriptblock]::Create($script))
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $desktop 'CX RAI.lnk'))
    if ($link.TargetPath -ne (Join-Path $env:WINDIR 'explorer.exe')) { throw 'Shortcut executable target is wrong' }
    if ($link.Arguments -ne "shell:AppsFolder\$pfn!App") { throw 'Shortcut must activate the main App entry, never the hidden Helper' }
    if ($link.IconLocation -ne ((Join-Path $location 'CXRAIHelper.exe') + ',0')) { throw 'Shortcut icon path was not preserved' }
    if (@(Get-ChildItem -LiteralPath $desktop -File).Count -ne 1) { throw 'Repeated installation must update one desktop shortcut' }
    'PASS: actual installer builder creates and updates a native .lnk; quoted/Unicode paths, exact !App activation and icon verified'
}
finally {
    $resolved = [IO.Path]::GetFullPath($work)
    $tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^cxrai-shortcut-regression-[a-f0-9]{32}$') { throw 'Unsafe test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
