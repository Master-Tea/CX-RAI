param([string]$HelperPath = "$PSScriptRoot/../CXRAIHelper/bin/Release/CXRAIHelper.exe")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manifest = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Package.appxmanifest'))
$main = $manifest.SelectSingleNode('//*[local-name()="Application" and @Id="App"]')
$background = $manifest.SelectSingleNode('//*[local-name()="Application" and @Id="Helper"]')
if ($null -eq $background -or $background.GetAttribute('EntryPoint') -ne 'Windows.FullTrustApplication' -or
    $background.GetAttribute('Executable') -ne 'CXRAIHelper.exe' -or
    $background.SelectSingleNode('*[local-name()="VisualElements"]').GetAttribute('AppListEntry') -ne 'none' -or
    $background.SelectNodes('.//*[local-name()="Extension" and @Category="windows.fullTrustProcess" and @Executable="CXRAIHelper.exe"]').Count -ne 1 -or
    $main.SelectNodes('.//*[local-name()="Extension" and @Category="windows.fullTrustProcess"]').Count -ne 0) {
    throw 'Resident Helper must launch under its own hidden package application identity'
}
$bridge = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/CommandBridgeService.cs'))
if (!$bridge.Contains('LaunchFullTrustProcessForAppAsync("Helper")') -or $bridge.Contains('LaunchFullTrustProcessForCurrentAppAsync(')) {
    throw 'Helper launch must use the independent package entry, not the main application identity'
}
Write-Output 'PASS: packaged Helper identity and matching full-trust launch contract'
$helper = (Resolve-Path -LiteralPath $HelperPath).Path
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-taskbar-identity-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$project = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/CX RAI.csproj'))
$restore = $project.SelectSingleNode('//*[local-name()="Target" and @Name="RestoreDesktopHelperPayload"]')
if (!$restore -or $restore.GetAttribute('AfterTargets') -ne '_WireUpCoreRuntime') { throw 'Restore the desktop Helper after CoreRuntime rewrites UWP entrypoints' }
$restoreXml = $restore.OuterXml.Replace(' xmlns="http://schemas.microsoft.com/developer/msbuild/2003"', '').Replace('$(MSBuildProjectDirectory)', [Security.SecurityElement]::Escape((Join-Path $root 'CX RAI')))
$payloadProject = Join-Path $work 'payload.proj'
$payloadList = Join-Path $work 'payload.txt'
[IO.File]::WriteAllText($payloadProject, @"
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <PropertyGroup><Configuration>Release</Configuration></PropertyGroup>
 <ItemGroup>
  <AppxPackagePayload Include="shim/CXRAIHelper.exe"><TargetPath>CXRAIHelper.exe</TargetPath></AppxPackagePayload>
  <AppxPackagePayload Include="original/CXRAIHelper.exe"><TargetPath>entrypoint\CXRAIHelper.exe</TargetPath></AppxPackagePayload>
  <AppxPackagePayload Include="uwp/Main.exe"><TargetPath>Main.exe</TargetPath></AppxPackagePayload>
 </ItemGroup>
 <Target Name="_WireUpCoreRuntime"/>
 $restoreXml
 <Target Name="Probe" DependsOnTargets="_WireUpCoreRuntime"><WriteLinesToFile File="$payloadList" Lines="@(AppxPackagePayload->'%(Identity)|%(TargetPath)')" Overwrite="true"/></Target>
</Project>
"@)
foreach ($platform in @('x86', 'x64', 'ARM', 'ARM64')) {
    & (Join-Path $vs 'MSBuild/Current/Bin/MSBuild.exe') $payloadProject /nologo /v:quiet /t:Probe "/p:Platform=$platform"
    if ($LASTEXITCODE) { throw 'Desktop Helper package payload target failed' }
    $payload = @(Get-Content -LiteralPath $payloadList)
    if ($platform -in @('x86','x64')) {
        if ($payload.Count -ne 2 -or $payload -notcontains 'uwp/Main.exe|Main.exe' -or
            $payload -notcontains ((Join-Path $root 'CX RAI\..\CXRAIHelper\bin\Release\CXRAIHelper.exe') + '|CXRAIHelper.exe')) {
            throw "$platform must package the original desktop Helper and preserve the UWP executable"
        }
    } elseif ($payload.Count -ne 3) { throw 'Mobile payload must not be modified by the desktop repair' }
}
Write-Output 'PASS: x86/x64 restore the desktop Helper after UWP wrapping; ARM/ARM64 are untouched'
foreach ($architecture in @('x86', 'x64')) {
    $exe = Join-Path $work ('Identity-' + $architecture + '.exe')
    & $csc /nologo /target:exe "/platform:$architecture" /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" (Join-Path $PSScriptRoot 'HelperTaskbarIdentityHarness.cs')
    if ($LASTEXITCODE) { throw 'Identity harness did not compile' }
    $start = [Diagnostics.ProcessStartInfo]::new($exe, ('"' + $helper + '"'))
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = 'Hidden'
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(15000)) { $process.Kill(); throw 'Independent identity test timed out' }
    $process.WaitForExit()
    if ($process.ExitCode) { throw "$architecture identity regression failed: $($stderr.Result)" }
    Write-Output ($architecture + ': ' + $stdout.Result.Trim())
    $process.Dispose()
}
