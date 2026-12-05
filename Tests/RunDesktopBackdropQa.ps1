[CmdletBinding()]
param([switch]$Run, [switch]$Probe, [switch]$Bridge)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repository 'artifacts/desktop-backdrop-qa'
$compiler = 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Roslyn compiler unavailable.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
$executable = Join-Path $output $(if ($Bridge) { 'DesktopBackdropBridgeQa.exe' } else { 'DesktopBackdropQa.exe' })
$framework = 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319'
& $compiler /nologo /target:winexe /platform:x64 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll "/reference:$framework/System.Runtime.WindowsRuntime.dll" '/reference:C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8/Facades/System.Runtime.dll' '/reference:C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8/Facades/System.Runtime.InteropServices.WindowsRuntime.dll' '/reference:C:/Program Files (x86)/Windows Kits/10/UnionMetadata/10.0.19041.0/Windows.winmd' "/out:$executable" (Join-Path $PSScriptRoot 'DesktopBackdropQa/DesktopBackdropQa.cs') (Join-Path $PSScriptRoot 'DesktopBackdropQa/BackdropFramePublisher.cs') (Join-Path $PSScriptRoot 'NativeBackdropQa/BackdropGpuInterop.cs')
if ($LASTEXITCODE) { throw 'Desktop backdrop QA compilation failed.' }
if ($Run) {
    $arguments = @()
    if ($Probe) { $arguments += '--probe' }
    if ($Bridge) { $arguments += '--bridge'; $arguments += (Join-Path $env:LOCALAPPDATA 'Packages/CXRAI.NativeBackdrop.QA_9vr0qvqrx116p/LocalState') }
    $launch = @{ FilePath = $executable; PassThru = $true }
    if ($arguments.Count) { $launch.ArgumentList = $arguments }
    if ($Probe -or $Bridge) { $launch.WindowStyle = 'Hidden' }
    $process = Start-Process @launch
    if ($Probe) { $process.WaitForExit(15000) | Out-Null; Get-Content -LiteralPath ($executable + '.log') -Encoding UTF8 }
    else { Write-Output "QA PID: $($process.Id)" }
}
