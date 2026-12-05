[CmdletBinding()]
param([switch]$Build, [switch]$Run, [switch]$Offscreen, [switch]$SimulateReducedMotion, [ValidateSet('zh-CN', 'zh-Hant', 'en')][string]$Language = 'zh-CN')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'CX RAI'
$app = [IO.File]::ReadAllText((Join-Path $source 'App.xaml.cs'))
$launch = [regex]::Match($app, 'protected override void OnLaunched\(.*?(?=\r?\n        private void )', 'Singleline').Value
if ($launch -notmatch '(?s)if \(e.PrelaunchActivated == false\)\s*\{\s*MarkMainWindowReopened\(\);[^}]*if \(string.IsNullOrEmpty\(e.Arguments\) && FirstLightGuide.TryShowOnLaunch' -or
    [regex]::Matches($app, 'FirstLightGuide.TryShowOnLaunch').Count -ne 1) { throw 'First Light must only be offered by an ordinary foreground launch' }
foreach ($entry in @('OnFileActivated', 'OnActivated')) {
    $method = [regex]::Match($app, "protected override (?:async )?void $entry\(.*?(?=\r?\n        (private|public|protected) )", 'Singleline').Value
    if ($method.IndexOf('FirstLightGuide.Interrupt()') -lt 0 -or $method.IndexOf('EnsureRootFrame()') -lt $method.IndexOf('FirstLightGuide.Interrupt()')) { throw "$entry must take precedence over an active guide" }
}
if ($app -notmatch '(?s)if \(waitingPage != null\) rootFrame.Content = waitingPage;.*?await NativeConversationService.OpenAsync\(protocolArgs.Uri\);\s*if \(waitingPage != null && rootFrame.Content == waitingPage\) ContinueForegroundLaunch\(rootFrame\);') { throw 'A failed cold conversation link must restore startup without replacing a successful destination' }
$guide = [IO.File]::ReadAllText((Join-Path $source 'Views/FirstLightGuide.xaml.cs'))
if ($guide -match '\b(ChatPage|ChatService|ServerConfig|FileOpenPicker|HttpClient|SendMessageAsync)\b') { throw 'Practice must be isolated from real chat, login, files and delivery' }
if ($guide -notmatch '_accessibility.HighContrast \|\| !_uiSettings.AnimationsEnabled' -or $guide -notmatch 'FocusManager.GetFocusedElement\(\) is TextBox') { throw 'Motion preferences or text editing keyboard guard missing' }
Write-Output 'PASS ordinary/prelaunch/external activation boundaries, isolated practice and accessibility guards'
if (!$Build -and !$Run) { return }

$scenario = $Language.Replace('-', '')
if ($Offscreen) { $scenario += '.Offscreen' }
if ($SimulateReducedMotion) {
    if ($Offscreen) { throw 'Use the rendered native probe to verify reduced-motion pixels' }
    $scenario += '.RM'
}
$suffix = '.FL.' + $scenario
$identity = 'CXRAI.FullPages.Current.QA1830' + $suffix
$output = Join-Path $root ('artifacts/first-light-guide-qa/' + $scenario)
$qa = Join-Path $output 'current'
$existing = Get-AppxPackage -Name $identity
$version = if ($existing) { '0.0.1.' + (1 + ([Version]$existing.Version).Revision) } else { '0.0.1.0' }
& (Join-Path $PSScriptRoot 'Mdl2FullPageNativeHarness.ps1') -OutputDirectory $output -UiStyle current -QaIdentitySuffix $suffix -QaVersion $version
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'FirstLightGuideNativeProbe.cs') -Destination (Join-Path $qa 'FullPageQaShell.cs') -Force
$qaApp = Join-Path $qa 'App.xaml.cs'
[IO.File]::WriteAllText($qaApp, [IO.File]::ReadAllText($qaApp).Replace('values["RAI_UiLanguage"] = "zh-CN";', "values[`"RAI_UiLanguage`"] = `"$Language`";"))
$projectPath = Join-Path $qa 'FullPageQA.csproj'
$project = [xml][IO.File]::ReadAllText($projectPath)
if ($Language -eq 'zh-Hant') {
    $locale = $project.SelectNodes('//*[local-name()="Compile"]') | Where-Object { $_.Link -eq 'Services\UiText.cs' }
    $fixture = [IO.File]::ReadAllText($locale.Include).Replace('GlobalizationPreferences.Languages', 'new[] { "zh-TW" }')
    [IO.File]::WriteAllText((Join-Path $qa 'UiText.QaLocale.cs'), $fixture)
    $locale.SetAttribute('Include', 'UiText.QaLocale.cs')
    $project.Save($projectPath)
}
if ($SimulateReducedMotion) {
    $control = $project.SelectNodes('//*[local-name()="Compile"]') | Where-Object { $_.Link -eq 'Views\FirstLightGuide.xaml.cs' }
    $fixture = [IO.File]::ReadAllText($control.Include).Replace('_uiSettings.AnimationsEnabled', 'false')
    [IO.File]::WriteAllText((Join-Path $qa 'FirstLightGuide.QaMotion.cs'), $fixture)
    $control.SetAttribute('Include', 'FirstLightGuide.QaMotion.cs')
    $project.Save($projectPath)
}
foreach ($entry in @(@('Page', 'Views\FirstLightGuide.xaml'), @('Compile', 'Views\FirstLightGuide.xaml.cs'), @('Content', 'Assets\FirstLight\saturn.jpg'))) {
    $kind, $relative = $entry
    $present = $project.SelectNodes("//*[local-name()='$kind']") | Where-Object { $_.Link -eq $relative -or $_.Include -eq $relative }
    if (!$present) { throw "Production project is missing $kind $relative" }
}
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$log = Join-Path $qa 'build.log'
& "$vs/MSBuild/Current/Bin/MSBuild.exe" $projectPath /restore /t:Build /m:1 /nr:false /v:minimal *> $log
if ($LASTEXITCODE) { Get-Content -LiteralPath $log -Tail 24; throw 'Isolated First Light UWP build failed' }
Write-Output "PASS compiled actual guide, settings and search in offline x64 QA: $log"
if (!$Run) { return }
$package = Get-ChildItem -LiteralPath (Join-Path $qa 'AppPackages') -Recurse -Filter "*_${version}_x64_Debug.appx" | Select-Object -First 1
if (!$package) { throw 'Isolated QA appx not found' }
$layout = Join-Path $output ('layout-' + $version + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
[IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $layout)
$manifest = Join-Path $layout 'AppxManifest.xml'
$metadata = [xml][IO.File]::ReadAllText($manifest)
if ($metadata.Package.Identity.Name -cne $identity -or $metadata.Package.Identity.Publisher -cne 'CN=CXRAI.FullPages.QA' -or
    $metadata.SelectNodes('//*[local-name()="Capabilities"]/* | //*[local-name()="Application"]/*[local-name()="Extensions"]/*').Count) { throw 'Refusing non-isolated registration' }
if (!(Test-Path -LiteralPath (Join-Path $layout 'Assets/FirstLight/saturn.jpg')) -or !(Test-Path -LiteralPath (Join-Path $layout 'Views/FirstLightGuide.xbf'))) { throw 'Guide XBF or artwork missing from QA payload' }
Add-AppxPackage -Register $manifest -ForceApplicationShutdown
$registered = Get-AppxPackage -Name $identity
if (!$registered -or $registered.InstallLocation -ne $layout) { throw 'QA registration did not use the new layout' }
$localState = Join-Path $env:LOCALAPPDATA ('Packages/' + $registered.PackageFamilyName + '/LocalState')
foreach ($file in @('first-light-results.txt', 'first-light-relaunch.txt')) {
    $result = Join-Path $localState $file
    $windowStyle = if ($Offscreen) { 'Hidden' } else { 'Normal' }
    Start-Process explorer.exe -ArgumentList ('shell:AppsFolder\' + $registered.PackageFamilyName + '!QA') -WindowStyle $windowStyle
    $deadline = (Get-Date).AddSeconds(55)
    $checkSuspension = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 400
        if (Test-Path -LiteralPath $result) {
            $text = [IO.File]::ReadAllText($result)
            if ($text.StartsWith("$version`n")) {
                Write-Output $text
                $expected = if ($Language -eq 'zh-CN') { 'zh-Hans' } else { $Language }
                if ($text.Contains('FAIL') -or !$text.Contains("PASS ALL $expected")) { throw "Native probe failed: $result" }
                Copy-Item -LiteralPath $result -Destination (Join-Path $output $file) -Force
                break
            }
        }
        if (!$Offscreen -and (Get-Date) -ge $checkSuspension) {
            $checkSuspension = (Get-Date).AddSeconds(5)
            $running = Get-Process -Name FullPageQA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $layout 'FullPageQA.exe') }
            if ($running -and !($running.Threads | Where-Object { $_.ThreadState -ne 'Wait' -or $_.WaitReason -ne 'Suspended' })) {
                Start-Process explorer.exe -ArgumentList ('shell:AppsFolder\' + $registered.PackageFamilyName + '!QA') -WindowStyle Normal
            }
        }
        if ((Get-Date) -gt $deadline) { throw "No fresh native result for QA $version. Inspect $localState" }
    } while ($true)
    $process = Get-Process -Name FullPageQA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $layout 'FullPageQA.exe') }
    if ($process -and !$process.WaitForExit(8000)) { throw "QA process did not exit after writing $file" }
}
if (!$Offscreen) {
    $images = @('first-light-welcome.png', 'first-light-composer.png', 'first-light-card-320.png', 'first-light-finish.png')
    if (Select-String -LiteralPath (Join-Path $output 'first-light-results.txt') -Pattern '^Animation frame') { $images += 'first-light-motion.png' }
    foreach ($image in $images) { Copy-Item -LiteralPath (Join-Path $localState $image) -Destination $output -Force }
}
Write-Output "Native evidence: $output"
