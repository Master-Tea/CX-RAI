$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$fixtureSource = Join-Path $PSScriptRoot 'obj/DesktopRuntime/DesktopRuntimePublisher.cs'
[IO.Directory]::CreateDirectory((Split-Path $fixtureSource -Parent)) | Out-Null
# Execute the production publisher with only its package-folder lookup replaced by a synthetic directory.
$publisher = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/DesktopRuntimePublisher.cs'))
$packageDirectory = 'Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "CommandBridge")'
if (!$publisher.Contains($packageDirectory)) { throw 'Production publisher package-directory boundary moved' }
[IO.File]::WriteAllText($fixtureSource, $publisher.Replace($packageDirectory, 'DesktopPublisherFixture.DirectoryPath'))
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
& (Join-Path $vs 'MSBuild/Current/Bin/MSBuild.exe') (Join-Path $PSScriptRoot 'DesktopRuntimeHarness.csproj') /t:Build /v:minimal /nologo
if ($LASTEXITCODE) { throw 'Production desktop runtime harness did not build' }
$work = Join-Path $env:TEMP ('cx-desktop-runtime-' + [Guid]::NewGuid().ToString('N'))
$exe = Join-Path $PSScriptRoot 'bin/DesktopRuntime/DesktopRuntimeHarness.exe'
# HttpOnly transport is verified by the separately installed UWP/FullTrust HTTPS probe;
# GetCookies cannot inspect HttpOnly cookies, and SetCookie(false) means a new cookie.
foreach ($mode in @('write', 'read', 'sharing', 'runtime', 'publisher')) {
    & $exe $mode $work
    if ($LASTEXITCODE) { throw "Desktop runtime regression failed: $mode" }
}
$selection = [IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/SelectionFeatures.cs'))
$app = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/App.xaml.cs'))
if ($selection.Contains('IsMainAppRunning()') -or $selection.Contains('PollForResponseAsync') -or !$selection.Contains('DesktopRuntime.SelectAsync(')) { throw 'Selection UI still depends on a UWP owner or file-response worker' }
if ($app.Contains('SelectionBridgeService.Instance.Start()') -or $app.Contains('PetChatterService.Instance.Start()')) { throw 'UWP still runs a duplicate selection/chatter worker' }
'PASS: helper result windows call their own cancellable API work; UWP cannot duplicate the background scheduler'
