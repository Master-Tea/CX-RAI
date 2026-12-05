$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$name) { Get-Content -Raw -Encoding UTF8 (Join-Path $root $name) }
$chat = Read 'CX RAI/Views/ChatPage.xaml.cs'
$config = Read 'CX RAI/Models/ServerConfig.cs'
$qr = Read 'CX RAI/Views/MainPage.QrApproval.cs'
$app = Read 'CX RAI/App.xaml.cs'
$camera = Read 'CX RAI/Services/QrCameraScanner.cs'
$research = Read 'CX RAI/Services/ResearchOptions.cs'
$packaging = Read '打包.ps1'
foreach ($id in @('gpt-6.2-sol', 'deepseek-v4.1-flash')) {
    if (-not $research.Contains('"' + $id + '"')) { throw "Lost latest research model: $id" }
}
if ($config -notmatch 'case "deepseek-pro":[\s\S]*?return "deepseek-v4.1-flash";') { throw 'Lost retired-model migration' }
foreach ($token in @('_importingAttachment', 'InputTextBox_Paste', 'InputTextBox_Drop', 'cachedMessages.Count > 0', 'OnToolPermissionRequestedHandler("working_directory"')) {
    if (-not $chat.Contains($token)) { throw "Latest chat regression: $token" }
}
foreach ($token in @('_qrCamera?.Dispose()', 'camera.Dispose()', 'UiText.Get(', 'ScaleX = -1', 'ScaleX = 1')) {
    if (-not $qr.Contains($token)) { throw "QR port lost lifecycle, localization or mirror: $token" }
}
if ($camera.Contains('GetAwaiter().GetResult()') -or -not $camera.Contains('_disposed || !ReferenceEquals(_camera, camera)')) { throw 'Camera late-permission cleanup regressed' }
# MainCloseUpdateRegression executes denied/throwing optional-worker branches; this guard keeps that exact close integration.
foreach ($token in @('MainView_CloseRequested', 'var worker = await CommandBridgeService.Instance.PrepareResidentWorkerAsync();', 'if (!worker.Success) DiagnosticLog.Write("lifetime", "resident-worker-unavailable", 0, 0);', 'SetAppResidentAsync(true', 'AccentColorService.EnsureInitialized()', 'BackgroundPersonalizationService.Initialize(rootFrame)')) {
    if (-not $app.Contains($token)) { throw "Latest resident lifecycle or color init lost: $token" }
}
$service = Read 'CX RAI/Services/BackgroundPersonalizationService.cs'
if ($service -match 'private static AcrylicBrush|private static AcrylicBrush CreateSidebar') { throw 'Old WP must not resolve optional AcrylicBrush in service fields/signatures' }
foreach ($manifestName in @('Package.appxmanifest','Package.Mobile.appxmanifest')) {
    $text = Read ('CX RAI/' + $manifestName)
    [xml]$manifest = $text
    if ($manifest.Package.Identity.Version -notmatch '^1\.8\.\d+\.0$') { throw "Invalid current version: $manifestName" }
    if ($null -eq $script:CurrentManifestVersion) { $script:CurrentManifestVersion = $manifest.Package.Identity.Version }
    if ($manifest.Package.Identity.Version -ne $script:CurrentManifestVersion) { throw "Manifest versions differ: $manifestName" }
    if ($text.Contains([char]0xfffd)) { throw "Color branch introduced replacement-character corruption: $manifestName" }
    if ($manifestName -eq 'Package.appxmanifest' -and -not $text.Contains('Name="confirmAppClose"')) { throw 'Resident close capability lost' }
    if ($manifestName -like '*.Mobile.*' -and $text -match 'runFullTrust|fullTrustProcess|confirmAppClose') { throw 'Desktop capabilities leaked to mobile' }
}
if (-not $packaging.Contains('1\.8\.')) { throw 'Packaging must accept the 1.8.x version scheme' }
'PASS: color features merged without model, attachment, cache, camera, language, residency, manifest or packaging rollback'
