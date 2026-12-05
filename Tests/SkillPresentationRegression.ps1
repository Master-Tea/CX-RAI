param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { [IO.File]::ReadAllText((Join-Path $root $path)) }
$page = Read 'CX RAI/Views/ChatPage.xaml.cs'
$settings = Read 'CX RAI/Views/SettingsSkillPage.xaml.cs'
$registry = Read 'CX RAI/Services/SkillRegistryService.cs'
$policyPath = Join-Path $root 'CX RAI/Services/SkillPresentationPolicy.cs'
$policy = [IO.File]::ReadAllText($policyPath)

foreach ($contract in @('SkillPresentationPolicy.MenuSignature(skills)', 'ReconcileSelectedSkills(skills)', 'await RefreshSelectedSkillsAsync();', 'Where(skill => skill.EnabledForMode(_workingDirectoryEnabled))', '_skillSuggestionFlyout.Content = SkillSuggestionSurface', 'SkillSuggestionScrollViewer.MaxHeight =', 'Grid.SetColumnSpan(InputTextBox, 1)', 'Grid.SetRow(control, 0)')) {
    if (-not $page.Contains($contract)) { throw "Skill presentation integration missing: $contract" }
}
if (-not $registry.Contains('Glyph = official.Glyph')) { throw 'Official semantic icons must survive asynchronous registry loading' }
if ($settings.Contains('并默认选中')) { throw 'Installation must not claim to select a skill automatically' }
foreach ($contract in @('version != _reloadVersion', 'if (!_isActive)', 'ClearRootButton.IsEnabled = !busy && _hasExternalRoot', 'control.IsEnabled = !busy', 'RootActionsPanel.Orientation = narrow ? Orientation.Vertical', 'Grid.SetRow(InstallSkillButton, narrow ? 1 : 0)')) {
    if (-not $settings.Contains($contract)) { throw "Skill settings integration missing: $contract" }
}
[xml]$chat = Read 'CX RAI/Views/ChatPage.xaml'
$ns = [Xml.XmlNamespaceManager]::new($chat.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$composer = $chat.SelectSingleNode('//*[@x:Name="ComposerInputGrid"]', $ns)
if ($composer.SelectNodes('./*[local-name()="Grid.RowDefinitions"]/*').Count -ne 1) { throw 'Phone and desktop composer must retain one row for + and the editor containing voice/send' }
[xml]$skillXaml = Read 'CX RAI/Views/SettingsSkillPage.xaml'
if (-not $skillXaml.OuterXml.Contains('RootActionsPanel')) { throw 'Narrow skill roots must expose responsive controls' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('cx-skill-presentation-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name, [string]$source, [bool]$expected) {
    $file = Join-Path $work ($name + '.cs')
    [IO.File]::WriteAllText($file, $source, [Text.UTF8Encoding]::new($false))
    $exe = Join-Path $work ($name + '.exe')
    & $csc /nologo /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'SkillPresentationHarness.cs') $file
    if ($LASTEXITCODE -ne 0) { throw "Skill presentation compile failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    if (($code -eq 0) -ne $expected) { throw "Unexpected presentation result: $name $output" }
    if ($expected) { $output } else { "PASS: rejected presentation mutation $name" }
}
Execute 'production' $policy $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('stale-label', 'AppendField(result, skill.DisplayName);', ''),
        @('stale-icon', 'AppendField(result, skill.Glyph);', ''),
        @('stale-description', 'AppendField(result, skill.Description);', ''),
        @('disabled-selection', 'skill != null && skill.IsEnabled &&', 'skill != null &&'),
        @('missing-dedup', ' && seen.Add(key)', '')
    )) {
        $changed = $policy.Replace($mutation[1], $mutation[2])
        if ($changed -ceq $policy) { throw "Missing presentation mutation anchor: $($mutation[0])" }
        Execute $mutation[0] $changed $false
    }
}
'PASS: responsive skills UI, scroll-bounded menus, semantic icons, selection reconciliation and navigation/busy contracts. Real-device visual acceptance is separate.'
