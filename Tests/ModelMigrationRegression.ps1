$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path @('PromptPolicy','ResearchOptions' | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" })
$models = [CX_RAI.Services.ResearchOptions]::AllowedModels
if ($models -notcontains 'gpt-6.2-sol' -or $models -notcontains 'gpt-6.2-astra' -or $models -notcontains 'deepseek-v4.1-flash') { throw 'Missing active Sol/Astra/Flash research model' }
foreach ($retired in @('gpt-5.6-sol','gpt-6-sol','gpt-6.1-sol','gpt-6-astra','deepseek-pro')) {
    if ($models -contains $retired) { throw "Retired model remains selectable: $retired" }
}
$config = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Models/ServerConfig.cs')
if ($config -notmatch '(?s)case "gpt-5\.6-sol":.*?case "gpt-6-sol":.*?case "gpt-6\.1-sol":\s*case "gpt-6\.2-sol":\s*return "gpt-6\.2-sol";') { throw 'Sol aliases must migrate to GPT 6.2 Sol' }
if ($config -notmatch 'case "gpt-6-astra":\s*case "gpt-6\.2-astra":\s*return "gpt-6\.2-astra";') { throw 'Astra alias must migrate to GPT 6.2 Astra' }
if ($config -notmatch 'case "deepseek-pro":[\s\S]*?return "deepseek-v4.1-flash";') { throw 'DeepSeek Pro alias must migrate to Flash' }
if ($config -notmatch 'case "gpt-5\.6-terra":\s*return "deepseek-v4\.1-flash";') { throw 'Terra legacy alias must migrate to DeepSeek' }
if ($config -match 'case "gpt-5\.6-luna"|case "gpt-6-luna"') { throw 'Luna should resolve from the runtime model catalog' }
foreach ($manifestName in @('Package.appxmanifest','Package.Mobile.appxmanifest')) {
    $path = Join-Path $root "CX RAI/$manifestName"
    [xml]$manifest = Get-Content -Raw -Encoding UTF8 $path
    $version = $manifest.Package.Identity.Version
    if ($version -notmatch '^1\.8\.\d+\.0$') { throw "Invalid package version in ${manifestName}: $version" }
    if ($null -eq $script:CurrentManifestVersion) { $script:CurrentManifestVersion = $version }
    if ($version -ne $script:CurrentManifestVersion) { throw "Manifest versions differ in ${manifestName}: $version" }
    $text = Get-Content -Raw -Encoding UTF8 $path
    if ($manifestName -like '*.Mobile.*' -and $text -match 'runFullTrust|fullTrustProcess') { throw 'Mobile manifest must not contain desktop full-trust capability' }
    if ($manifestName -eq 'Package.appxmanifest' -and ($text -notmatch 'runFullTrust' -or $text -notmatch 'fullTrustProcess')) { throw 'Desktop manifest must retain Helper/full trust' }
}
'PASS: GPT 6.2 Sol/Astra migration, desktop/mobile version contracts and capability isolation'
