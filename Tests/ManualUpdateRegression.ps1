param([string]$ReleaseDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata/10.0.19041.0/Windows.winmd'
$facades = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8/Facades'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-manual-update-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination $work
$binary = Join-Path $work 'ManualUpdateHarness.exe'
$service = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/UpdateCheckService.cs'))
$boundaries = @{
    'ApplicationData.Current.TemporaryFolder' = 'OfflineUpdate.Temp'; 'ApplicationData.Current.LocalCacheFolder' = 'OfflineUpdate.Cache';
    'Package.Current.Id' = 'OfflineUpdate.Identity';
    'new HttpClientHandler { AllowAutoRedirect = false }' = 'OfflineUpdate.Handler';
    'new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }' = 'OfflineUpdate.Handler';
    'var html = await LoadOneDrivePageHtmlAsync(cancellationToken);' = 'var html = OfflineUpdate.OneDrivePage;'
}
foreach ($entry in $boundaries.GetEnumerator()) {
    if (!$service.Contains($entry.Key)) { throw "Update test boundary changed: $($entry.Key)" }
    $service = $service.Replace($entry.Key, $entry.Value)
}
$fixture = Join-Path $work 'UpdateCheckService.cs'
[IO.File]::WriteAllText($fixture, $service, [Text.UTF8Encoding]::new($false))
$files = @('Shared/UpdatePolicy.cs','CXRAIHelper/UpdatePackageVerifier.cs','CXRAIHelper/CommandEngine.cs','CX RAI/Views/ManualUpdateControl.xaml.cs','Tests/UiTextTestDouble.cs','Tests/ManualUpdatePageHarness.cs','Tests/ManualUpdateHarness.cs') | ForEach-Object { Join-Path $root $_ }
& $compiler /nologo /langversion:7.3 /target:exe "/out:$binary" "/r:$sdk" "/r:$json" "/r:$facades/System.Runtime.dll" "/r:$facades/System.Runtime.InteropServices.WindowsRuntime.dll" /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.Xml.Linq.dll /r:System.Net.Http.dll "/r:$env:SystemRoot/Microsoft.NET/Framework/v4.0.30319/System.Runtime.WindowsRuntime.dll" $files $fixture
if ($LASTEXITCODE) { throw 'Manual update harness compilation failed' }
if ($ReleaseDirectory) { & $binary (Resolve-Path -LiteralPath $ReleaseDirectory).Path } else { & $binary }
if ($LASTEXITCODE) { throw 'Manual update regression failed' }
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ManualUpdateControl.xaml.cs'))
$settings = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsAboutPage.xaml'))
$login = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/LoginPage.xaml'))
$view = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ManualUpdateControl.xaml'))
$helper = [IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/UpdatePackageVerifier.cs'))
$auto = [IO.File]::ReadAllText((Join-Path $root 'CXRAIHelper/AutomaticUpdateAgent.cs'))
if (!$settings.Contains('<views:ManualUpdateControl') -or !$login.Contains('<views:ManualUpdateControl') -or (Test-Path -LiteralPath (Join-Path $root 'CX RAI/Views/LoginUpdatePage.xaml')) -or
    !$page.Contains('CheckSelectedAsync(UpdateSourceComboBox.SelectedIndex, token)') -or !$page.Contains('operation?.Cancel();')) { throw 'Login and About must check inline, keep the chosen source and cancel on unload' }
if (!$view.Contains('Click="AlternateUpdate_Click"') -or !$page.Contains('bundleReady ? BrandedUpdaterLabel') -or !$page.Contains('Switching to the CX RAI updater may require another download.') -or
    !$page.Contains('bool alternate = !busy && CommandBridgeService.IsSupported && UpdateCheckService.HasManualSetup(_latest);')) { throw 'Cached bundle lost its explicit, desktop-only updater choice or extra-download warning' }
if ($page.IndexOf('OpenManualSetupAsync') -lt $page.IndexOf('void OpenUpdate_Click') -or !$page.Contains('!file.File.FileType.Equals(".appxbundle"') -or $page.Contains('ArmAutomaticUpdate')) { throw 'Explicit manual consent and bundle-only launcher required' }
if (!$helper.Contains('new ProcessStartInfo(path, "--update")') -or !$helper.Contains('FileShare.Read') -or $auto.Contains('OpenManualSetup') -or $auto.Contains('"--update"')) { throw 'Interactive launch leaked into quiet flow or the fixed launch contract changed' }
'PASS: login/settings inline updates, cancellable foreground UI, desktop-only branded alternative and data warning, bundle-only Windows launcher, separate silent runner'
