[CmdletBinding()]
param([Alias('VerifyMutations')][switch]$VerifySensitivity, [string]$CompilerPath, [string]$EvidencePath)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
if (-not $CompilerPath) {
    $taskVswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    $taskVs = & $taskVswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    if (-not $taskVs) { throw 'Visual Studio MSBuild installation not found' }
    $CompilerPath = Join-Path $taskVs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
$taskWork = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-material-settings-ui-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($taskWork)
$taskUiPath = Join-Path $taskRoot 'CX RAI/Views/SettingsPersonalizationPage.xaml.cs'
$taskConfigPath = Join-Path $taskRoot 'CX RAI/Models/ServerConfig.cs'
$taskUi = [IO.File]::ReadAllText($taskUiPath)
$taskConfig = [IO.File]::ReadAllText($taskConfigPath)
$taskHarness = Join-Path $PSScriptRoot 'MaterialSettingsUiRuntimeHarness.cs'
$taskMethodNames = @('LoadDesktopVisualEffectsSettings', 'MaterialAreaComboBox_SelectionChanged', 'MaterialEffectModeComboBox_SelectionChanged',
    'CommitPendingMaterialAppearance', 'MaterialAppearanceSlider_ValueChanged', 'UpdateMaterialAppearanceValues',
    'ResetMaterialAppearanceButton_Click', 'ScheduleVisualSettingsCommit', 'VisualSettingsDebounceTimer_Tick',
    'CommitPendingVisualSettingsAsync')
function Read-TaskMethod([string]$source, [string]$name) {
    $masked = [regex]::Replace($source, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''',
        [Text.RegularExpressions.MatchEvaluator]{ param($match) ' ' * $match.Length })
    $match = [regex]::Match($masked, '(?m)^\s*private [^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    if (-not $match.Success) { throw "Production UI method is missing: $name" }
    $open = $masked.IndexOf('{', $match.Index)
    $depth = 1; $end = $open + 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        elseif ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($depth -ne 0) { throw "Unbalanced production method: $name" }
    return $source.Substring($match.Index, $end - $match.Index)
}
$taskMethods = [ordered]@{}
foreach ($taskName in $taskMethodNames) { $taskMethods[$taskName] = Read-TaskMethod $taskUi $taskName }
$taskFieldNames = @('_isNavigatedAway', '_isLoadingBackground', '_isLoadingDesktopVisualEffects', '_visualSettingsDebounceTimer',
    '_hasPendingAcrylicTransparency', '_pendingAcrylicTransparency', '_hasPendingBackgroundBlurRadius', '_pendingBackgroundBlurRadius',
    '_isAccentControlsReady', '_materialSidebar', '_hasPendingMaterialAppearance', '_pendingMaterialKind', '_pendingMaterialBlur')
$taskFields = foreach ($taskFieldName in $taskFieldNames) {
    $taskField = [regex]::Match($taskUi, '(?m)^\s*private [^\r\n;]+\b' + [regex]::Escape($taskFieldName) + '\b[^;]*;')
    if (-not $taskField.Success) { throw "Missing production UI field: $taskFieldName" }
    $taskField.Value
}
[xml]$taskXaml = [IO.File]::ReadAllText((Join-Path $taskRoot 'CX RAI/Views/SettingsPersonalizationPage.xaml'))
$taskNs = New-Object System.Xml.XmlNamespaceManager($taskXaml.NameTable)
$taskNs.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$taskCombo = $taskXaml.SelectSingleNode('//*[@x:Name="MaterialEffectModeComboBox"]', $taskNs)
$taskTags = @($taskCombo.ChildNodes | Where-Object { $_.LocalName -eq 'ComboBoxItem' } | ForEach-Object { $_.Tag })
if (($taskTags -join ',') -ne 'acrylic,mica,native,gaussian,off' -or
    $taskCombo.SelectionChanged -ne 'MaterialEffectModeComboBox_SelectionChanged') { throw 'Production XAML must expose the five stable kinds and real selection handler' }
$taskInit = 'private void InitializeMaterialXamlForTest() {'
foreach ($taskTag in $taskTags) { $taskInit += 'MaterialEffectModeComboBox.Items.Add(new ComboBoxItem { Tag = "' + $taskTag + '" });' }
foreach ($taskSliderName in @('MaterialBlurSlider', 'MaterialTransparencySlider', 'MaterialDimmingSlider')) {
    $taskSlider = $taskXaml.SelectSingleNode(('//*[@x:Name="' + $taskSliderName + '"]'), $taskNs)
    if ($taskSlider.ValueChanged -ne 'MaterialAppearanceSlider_ValueChanged' -or $taskSlider.Minimum -ne '0' -or $taskSlider.Maximum -ne '100') {
        throw "Production XAML material slider contract is missing: $taskSliderName"
    }
    $taskInit += $taskSliderName + '.Value = ' + $taskSlider.Value + ';'
}
if ($taskXaml.SelectSingleNode('//*[@x:Name="ResetMaterialAppearanceButton"]', $taskNs).Click -ne 'ResetMaterialAppearanceButton_Click') {
    throw 'Production XAML reset button must use its actual handler'
}
$taskInit += '}'
$taskUiPrefix = 'using System; using System.Globalization; using Windows.UI.Xaml; using Windows.UI.Xaml.Controls; using Windows.UI.Xaml.Controls.Primitives; using CX_RAI.Models; using CX_RAI.Services; namespace CX_RAI.Views { public sealed partial class SettingsPersonalizationPage {' + ($taskFields -join "`r`n") + $taskInit
$taskGeneratedUi = $taskUiPrefix + ($taskMethods.Values -join "`r`n") + '} }'
$taskStart = $taskConfig.IndexOf('public static string GetMaterialEffectMode()')
$taskEnd = $taskConfig.IndexOf('public static string GetUiStylePreference()', $taskStart)
if ($taskStart -lt 0 -or $taskEnd -lt 0) { throw 'Production material preference extraction boundaries are missing' }
$taskConfigFields = [regex]::Matches($taskConfig, '(?m)^\s*private (?:const string (?:Material\w+Key|Windows11MicaEffectEnabledKey) = [^;]+;|static readonly object MaterialAppearanceLock = [^;]+;)') | ForEach-Object { $_.Value }
$taskGeneratedConfig = 'using System; using Windows.Storage; using CX_RAI.Services; namespace CX_RAI.Models { public static class ServerConfig {' + ($taskConfigFields -join "`r`n") + $taskConfig.Substring($taskStart, $taskEnd - $taskStart) + ' public static void SetLegacyMicaForTest(bool enabled) { ApplicationData.Current.LocalSettings.Values[Windows11MicaEffectEnabledKey] = enabled; } } }'
$taskGeneratedConfigPath = Join-Path $taskWork 'ProductionMaterialPreferences.cs'
[IO.File]::WriteAllText($taskGeneratedConfigPath, $taskGeneratedConfig, [Text.UTF8Encoding]::new($false))
function Invoke-TaskUiHarness([string]$name, [string]$uiSource) {
    $path = Join-Path $taskWork ($name + '.cs')
    $exe = Join-Path $taskWork ($name + '.exe')
    [IO.File]::WriteAllText($path, $uiSource, [Text.UTF8Encoding]::new($false))
    $compileOutput = (& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$exe" $path $taskGeneratedConfigPath $taskHarness 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { throw "UI harness compilation failed ($name): $compileOutput" }
    $output = (& $exe 2>&1 | Out-String)
    return [pscustomobject]@{ Name = $name; ExitCode = $LASTEXITCODE; Output = $output.Trim() }
}
$taskBaseline = Invoke-TaskUiHarness 'MaterialSettingsUiRunner' $taskGeneratedUi
$taskBaseline.Output
if ($taskBaseline.ExitCode -ne 0) { throw "Production material settings UI runtime failed: $taskWork" }
$taskMutations = @(
    @{ Name = 'wrong-captured-kind'; Method = 'MaterialAppearanceSlider_ValueChanged'; From = '_pendingMaterialKind = kind;'; To = '_pendingMaterialKind = "mica";'; Expected = 'Dragging did not defer and capture the original kind' },
    @{ Name = 'switch-before-commit'; Method = 'MaterialEffectModeComboBox_SelectionChanged'; From = 'CommitPendingMaterialAppearance();'; To = ''; Expected = 'Switching kind failed to commit the old kind first' },
    @{ Name = 'commit-global-kind'; Method = 'CommitPendingMaterialAppearance'; From = 'SetMaterialAppearance(_pendingMaterialKind,'; To = 'SetMaterialAppearance(ServerConfig.GetMaterialKind(),'; Expected = 'Deferred commit used the new global kind instead of its captured kind' },
    @{ Name = 'reset-keeps-pending'; Method = 'ResetMaterialAppearanceButton_Click'; From = '_hasPendingMaterialAppearance = false;'; To = ''; Expected = 'Reset resurrected pending parameters or changed the selected kind' },
    @{ Name = 'load-preview-reentrancy'; Method = 'MaterialAppearanceSlider_ValueChanged'; From = 'if (_isLoadingDesktopVisualEffects) return;'; To = ''; Expected = 'Load generated pending writes or material preview' },
    @{ Name = 'acrylic-radius-editable'; Method = 'LoadDesktopVisualEffectsSettings'; From = 'MaterialBlurSlider.IsEnabled = MaterialEffectService.IsBlurAdjustable(kind);'; To = 'MaterialBlurSlider.IsEnabled = supported;'; Expected = 'Native Acrylic blur is adjustable or its transparency/dimming were disabled' },
    @{ Name = 'unsupported-selection-write'; Method = 'MaterialEffectModeComboBox_SelectionChanged'; From = 'if (!MaterialEffectService.IsKindSupported(kind)) return;'; To = ''; Expected = 'Unsupported selection handler changed material settings' }
)
$taskSensitivity = @()
if ($VerifySensitivity) {
    foreach ($taskMutation in $taskMutations) {
        $taskOriginal = $taskMethods[$taskMutation.Method]
        if (-not $taskOriginal.Contains($taskMutation.From)) { throw "Mutation anchor is missing: $($taskMutation.Name)" }
        $taskMutated = $taskGeneratedUi.Replace($taskOriginal, $taskOriginal.Replace($taskMutation.From, $taskMutation.To))
        $taskResult = Invoke-TaskUiHarness $taskMutation.Name $taskMutated
        if ($taskResult.ExitCode -eq 0 -or -not $taskResult.Output.Contains($taskMutation.Expected)) {
            throw "Mutation did not fail for its expected behavior: $($taskMutation.Name): $($taskResult.Output)"
        }
        $taskSensitivity += $taskResult
        "PASS: negative control detected $($taskMutation.Name)"
    }
}
if ($EvidencePath) {
    $taskEvidenceDirectory = Split-Path $EvidencePath -Parent
    if ($taskEvidenceDirectory) { [void][IO.Directory]::CreateDirectory($taskEvidenceDirectory) }
    [ordered]@{
        Timestamp = (Get-Date).ToString('o'); Workspace = $taskRoot; Artifacts = $taskWork
        UiSha256 = (Get-FileHash -LiteralPath $taskUiPath -Algorithm SHA256).Hash
        ConfigSha256 = (Get-FileHash -LiteralPath $taskConfigPath -Algorithm SHA256).Hash
        Methods = $taskMethodNames; Baseline = $taskBaseline; Sensitivity = $taskSensitivity
        Limits = 'Deterministic controls/timer doubles execute actual UI methods and preferences; no product build, compositor pixels, installed preferences or physical WP10.'
    } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $EvidencePath -Encoding UTF8
}
"Artifacts: $taskWork"
"PASS: material settings UI production-method regression; sensitivity=$($taskSensitivity.Count)"
