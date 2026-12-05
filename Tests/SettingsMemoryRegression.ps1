$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$memoryXamlPath = Join-Path $root 'CX RAI/Views/SettingsMemoryPage.xaml'
$memoryXaml = Get-Content -Raw -Encoding UTF8 $memoryXamlPath
[void][xml]$memoryXaml
foreach ($control in @('LongMemoryToggleSwitch', 'MemoryManagementPanel', 'NewMemoryTextBox',
    'AddMemoryButton', 'MemoryListPanel', 'NoMemoriesTextBlock', 'ClearMemoriesButton',
    'SelectMemoryBatchButton', 'DeleteSelectedMemoriesButton', 'MemoryBackupsButton')) {
    if (-not $memoryXaml.Contains('x:Name="' + $control + '"')) { throw "Missing RAI memory control: $control" }
}

$memoryCode = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsMemoryPage.xaml.cs')
foreach ($contract in @('SettingsPageNavigation.SetTitle(', 'GetUserConfigAsync', 'SaveUserConfigAsync',
    'GetUserMemoriesAsync', 'AddUserMemoryAsync', 'DeleteUserMemoryAsync', 'ClearUserMemoriesAsync',
    'LongMemoryToggleSwitch_Toggled', 'AddMemoryButton_Click', 'DeleteMemoryButton_Click', 'ClearMemoriesButton_Click',
    'AddUserMemoriesAsync', 'DeleteUserMemoriesAsync', 'GetUserMemoryBackupsAsync', 'contents.Count > 500')) {
    if (-not $memoryCode.Contains($contract)) { throw "Missing RAI memory behavior: $contract" }
}

$personalizationXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPersonalizationPage.xaml')
$personalizationCode = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPersonalizationPage.xaml.cs')
if ($personalizationXaml.Contains('LongMemoryToggleSwitch') -or
    $personalizationXaml.Contains('MemoryManagementPanel') -or
    $personalizationCode.Contains('GetUserMemoriesAsync') -or
    $personalizationCode.Contains('LongMemoryToggleSwitch_Toggled')) {
    throw 'Memory management must be removed from the personalization page'
}

$navigation = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPageNavigation.cs')
$settingsXaml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPage.xaml')
$settingsCode = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsPage.xaml.cs')
$search = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SettingsSearchService.cs')
$project = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/CX RAI.csproj')
if (-not $navigation.Contains('"memory"') -or
    -not $settingsXaml.Contains('Tag="memory"') -or
    -not $settingsCode.Contains('case "memory": Frame.Navigate(typeof(SettingsMemoryPage))') -or
    -not $search.Contains('typeof(SettingsMemoryPage)') -or
    -not $project.Contains('Views\SettingsMemoryPage.xaml.cs') -or
    -not $project.Contains('Views\SettingsMemoryPage.xaml')) {
    throw 'RAI memory page must be registered in category navigation, settings search and the UWP project'
}

'PASS: RAI memory controls and CRUD moved to a dedicated searchable settings page'
