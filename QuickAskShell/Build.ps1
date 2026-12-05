[CmdletBinding()]
param([ValidateSet('x86','x64')][string]$Architecture = 'x64', [string]$CrtInclude, [string]$ProbeDirectory)
$ErrorActionPreference = 'Stop'
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -property installationPath | Select-Object -First 1
$tools = Get-ChildItem "$vs/VC/Tools/MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1
$kit = "${env:ProgramFiles(x86)}/Windows Kits/10"
$sdk = '10.0.19041.0'
if (!$CrtInclude) { $CrtInclude = Join-Path $tools.FullName 'include' }
if (!(Test-Path "$CrtInclude/vcruntime.h")) { throw 'Install the v143 C++ headers or provide their verified directory using -CrtInclude.' }
$platform = if ($Architecture -eq 'x86') { 'Win32' } else { 'x64' }
$out = if ($ProbeDirectory) { [IO.Path]::GetFullPath($ProbeDirectory) } else { Join-Path $PSScriptRoot "bin/$platform/Release" }
[void][IO.Directory]::CreateDirectory($out)
$compiler = "$($tools.FullName)/bin/Hostx64/$Architecture/cl.exe"
$env:INCLUDE = (@($CrtInclude, "$($tools.FullName)/include") + @('ucrt','shared','um','winrt').ForEach({ "$kit/Include/$sdk/$_" })) -join ';'
$env:LIB = @("$($tools.FullName)/lib/$Architecture", "$($tools.FullName)/lib/onecore/$Architecture", "$kit/Lib/$sdk/um/$Architecture", "$kit/Lib/$sdk/ucrt/$Architecture") -join ';'
Push-Location -LiteralPath $out
try {
    $flags = @('/nologo','/MT','/O2','/EHsc','/D_WIN32_WINNT=0x0A00','/DUNICODE','/D_UNICODE')
    if ($ProbeDirectory) { $flags += '/DQUICK_ASK_CLASS_ID=\"B24628B5-68E9-4665-B08B-9A34D671F94C\"' }
    & $compiler @flags /LD "$PSScriptRoot/QuickAskShell.cpp" /link "/DEF:$PSScriptRoot/QuickAskShell.def" /OUT:QuickAskShell.dll shell32.lib shlwapi.lib ole32.lib runtimeobject.lib uuid.lib
    if ($LASTEXITCODE) { throw 'Shell extension build failed' }
    if ($ProbeDirectory) {
        & $compiler @flags "$PSScriptRoot/../Tests/QuickAskShellProbe.cpp" /link /OUT:QuickAskShellProbe.exe shell32.lib user32.lib ole32.lib uuid.lib
        if ($LASTEXITCODE) { throw 'Activation probe build failed' }
    }
} finally { Pop-Location }
