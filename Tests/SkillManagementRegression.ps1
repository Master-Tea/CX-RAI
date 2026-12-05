$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }

$registry = Read 'CX RAI/Services/LocalSkillService.cs'
$service = Read 'CX RAI/Services/SkillRegistryService.cs'
$policy = Read 'CX RAI/Services/PromptPolicy.cs'
$engine = Read 'CX RAI/Services/ToolCallEngine.cs'
$baseline = Read 'CX RAI/Services/BaselinePromptService.cs'
$page = Read 'CX RAI/Views/ChatPage.xaml.cs'
$settings = Read 'CX RAI/Views/SettingsSkillPage.xaml.cs'
$settingsXaml = Read 'CX RAI/Views/SettingsSkillPage.xaml'
$navigation = Read 'CX RAI/Views/SettingsPageNavigation.cs'
$project = Read 'CX RAI/CX RAI.csproj'
[xml]$chat = Read 'CX RAI/Views/ChatPage.xaml'
$ns = [System.Xml.XmlNamespaceManager]::new($chat.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')

# 1. 安装目录遵循应用可写技能根，并保留正文上限
if (-not $service.Contains('LocalFolder.CreateFolderAsync(') -or -not $service.Contains('SkillsFolderName')) {
    throw 'Installed skills must live under ApplicationData LocalFolder'
}
if ($service.Contains('Environment.GetFolderPath') -or $service.Contains('UserProfile')) {
    throw 'UWP cannot write the user profile directly; use LocalFolder or an authorized folder'
}
$limitMatch = [regex]::Match($service, 'public const int MaxSkillContentLength = (\d+);')
if (-not $limitMatch.Success) { throw 'Skill content limit missing' }
# 上限必须容纳真实技能（官方 pptx 约 20.8k、skill-creator 约 33k），但不能无限大
if ([int]$limitMatch.Groups[1].Value -lt 40000) { throw 'Skill content limit is too small for real skills' }

# 2. 名字归一化必须挡住路径穿越与官方键名占用
foreach ($guard in @('NormalizeKey', 'IsOfficialKey', "Trim('-')")) {
    if (-not $service.Contains($guard)) { throw "Missing skill name guard: $guard" }
}
$normalize = [regex]::Match($service, 'public static string NormalizeKey[\s\S]*?\n        \}').Value
if ($normalize -notmatch "ch >= 'a' && ch <= 'z'") { throw 'NormalizeKey must restrict to lowercase letters' }
if ($normalize -notmatch "ch >= '0' && ch <= '9'") { throw 'NormalizeKey must restrict to digits' }
foreach ($forbidden in @("'/'", "'\\'", "':'", "'%'", "'<'", "'>'")) {
    if ($normalize.Contains($forbidden)) { throw "NormalizeKey must not pass through $forbidden" }
}
if (-not $normalize.Contains("Trim('-')")) { throw 'NormalizeKey must trim leading/trailing dashes' }

# 3. 安装后验证 SKILL.md 与 description
if (-not $service.Contains('安装后未找到 ')) { throw 'Install must verify SKILL.md exists' }
if (-not $service.Contains('安装后无法读回 description')) { throw 'Install must verify description is readable' }
if (-not $service.Contains('AppendOrder(key);')) { throw 'New installs must be appended to the order table' }

# 4. 三种安装来源
if (-not $service.Contains('InstallFromUrlAsync')) { throw 'Remote install missing' }
if (-not $service.Contains('ImportAsync(StorageFile file')) { throw 'Local import missing' }
if (-not $service.Contains('raw.githubusercontent.com')) { throw 'GitHub URLs must be resolved to raw links' }
if (-not $service.Contains('ZipArchive')) { throw 'Zip packages must be supported' }
if (-not $service.Contains('LooksLikeHtml')) { throw 'HTML responses must be rejected instead of stored as skills' }

# 5. 加载纪律：清单只含 name+description，正文按需读取
if (-not $registry.Contains('BuildCatalogHintAsync')) { throw 'Skill catalog hint missing' }
$catalog = [regex]::Match($registry, 'public static async Task<string> BuildCatalogHintAsync[\s\S]*?\n        \}').Value
if ($catalog.Contains('content') -and $catalog.Contains('["content"]')) { throw 'Catalog hint must not include skill bodies' }
if (-not $catalog.Contains('SkillPromptPolicy.Catalog(skills)')) { throw 'Catalog hint must use the bounded name/description policy' }
if (-not $baseline.Contains('LocalSkillService.BuildCatalogHintAsync()')) { throw 'Baseline prompt must inject the catalog dynamically' }
if (-not $baseline.Contains('baseline + "\n" + catalog')) { throw 'Catalog must be appended, not replace the baseline' }
if (-not $service.Contains('if (descriptor == null || descriptor.IsOfficial || !descriptor.IsEnabled)')) {
    throw 'Body reads must go through the registry allowlist'
}

# 6. 工具契约
foreach ($tool in @('read_skill', 'list_skills', 'install_skill')) {
    if (-not $engine.Contains('Tool("' + $tool + '"')) { throw "Missing tool: $tool" }
}
if (-not $engine.Contains('string.Equals(name, "install_skill"')) { throw 'install_skill must be handled' }
if (-not $engine.Contains('BuildSkillListResultAsync')) { throw 'list_skills result builder missing' }
if (-not $engine.Contains('SkillRegistryService.Instance.InstallFromUrlAsync')) { throw 'install_skill must use the registry' }
$sensitive = [regex]::Match($engine, 'private static bool IsSensitiveTool[\s\S]*?\n        \}').Value
if (-not $sensitive.Contains('install_skill')) { throw 'install_skill must require user consent' }
if ($engine.Contains('third_party_tools.log')) { throw 'Raw tool payload logs must not return' }

# 7. 提示词不再硬编码官方技能清单
if ($policy.Contains('documents=Word，spreadsheets=表格')) { throw 'Prompt must not hardcode the skill list any more' }
if (-not $policy.Contains('install_skill')) { throw 'Prompt must tell the model about install_skill' }

# 8. 多选技能：@ 菜单与消息标注
if (-not $page.Contains('private readonly List<string> _selectedSkills')) { throw 'Skill selection must support multiple skills' }
foreach ($guard in @('ApplySkillSelection', 'RemoveSelectedSkillButton_Click', 'FormatSkills(turnSkills)', 'SkillsFromContext')) {
    if (-not $page.Contains($guard)) { throw "Missing multi-select path: $guard" }
}
if ($page.Contains('_selectedSkill;')) { throw 'Single-skill field must be gone' }
$send = [regex]::Match($page, 'private async void SendMessage\(\)[\s\S]*?private void StartThinkingAnimation\(\)').Value
if ($send.Contains('_selectedSkills.Clear()')) { throw 'Sending must not clear the selection' }
if (-not $page.Contains('SkillRegistryService.Instance.GetEnabledSkillsAsync(_workingDirectoryEnabled)')) { throw '@ menu must read the dynamic registry' }

# 8b. @ 菜单必须显示技能中文名，不能被英文 key 覆盖
if (-not $page.Contains('SkillRegistryService.OfficialSkillsSnapshot()')) {
    throw '@ menu must seed official skills synchronously so the first open already has display names'
}
if (-not $page.Contains('RememberSkillDisplayNames')) { throw 'Menu must remember descriptor display names' }
$refreshLabels = [regex]::Match($page, 'private void UpdateAttachMenuLabels\(\)[\s\S]*?\n        \}').Value
if ($refreshLabels.Contains('SetDesktopMenuLabel(pair.Value, GetSkillDisplayNameCached(pair.Key)')) {
    throw 'Label refresh must not rewrite skill rows with unknown (English key) names'
}
if (-not $refreshLabels.Contains('SetDesktopMenuSelected(pair.Value, IsSkillSelected(pair.Key))')) {
    throw 'Skill rows must refresh selection only, keeping the display name written at build time'
}
$tryGet = [regex]::Match($page, 'private string TryGetSkillDisplayName[\s\S]*?\n        \}').Value
if (-not $tryGet.Contains('return null;')) {
    throw 'Unknown display names must return null so callers keep the existing text'
}
$chips = $chat.SelectSingleNode('//*[@x:Name="SelectedSkillChipsPanel"]', $ns)
if ($null -eq $chips) { throw 'Selected skill chips panel missing' }
if (-not $settingsXaml.Contains('SelectedSkillChipsPanel') -and -not (Read 'CX RAI/Views/ChatPage.xaml').Contains('SelectedSkillChipsPanel')) {
    throw 'Chips panel must be declared in ChatPage.xaml'
}
$label = [regex]::Match($page, 'private void AddUserMessageSkillLabel[\s\S]*?\n        \}').Value
if (-not $label.Contains('SkillsFromContext')) { throw 'Message annotation must read all selected skills' }
if (-not $label.Contains('SystemControlForegroundBaseMediumBrush')) { throw 'Annotation must stay muted grey' }

# 9. 多选技能往返
Add-Type -Path (Join-Path $root 'CX RAI/Services/PromptPolicy.cs')
$stamp = [DateTimeOffset]::Parse('2026-10-11T09:14:00+08:00')
if ([CX_RAI.Services.PromptPolicy]::UserContext($stamp, $true) -ne '[ctx 2026-10-11T09:14+08:00 ui=cx-desktop]') { throw 'Two-argument context changed' }
if ([CX_RAI.Services.PromptPolicy]::FormatSkills([string[]]@('documents','code-reviewer')) -ne 'documents,code-reviewer') { throw 'Multi-skill formatting incorrect' }
if ([CX_RAI.Services.PromptPolicy]::FormatSkills([string[]]@('a','a','')) -ne 'a') { throw 'Duplicate/empty skills must be dropped' }
$ctx = [CX_RAI.Services.PromptPolicy]::UserContext($stamp, $false, 'documents,code-reviewer')
if ($ctx -ne '[ctx 2026-10-11T09:14+08:00 ui=cx-mobile skill=documents,code-reviewer]') { throw 'Multi-skill context incorrect' }
$parsed = [CX_RAI.Services.PromptPolicy]::SkillsFromContext($ctx)
if ($parsed.Count -ne 2 -or $parsed[0] -ne 'documents' -or $parsed[1] -ne 'code-reviewer') { throw 'Multi-skill parse failed' }
if ([CX_RAI.Services.PromptPolicy]::SkillsFromContext('[ctx 2026-10-11T09:14+08:00 ui=cx-desktop]').Count -ne 0) { throw 'Context without skills must parse empty' }
if ([CX_RAI.Services.PromptPolicy]::SkillFromContext($ctx) -ne 'documents') { throw 'Single-skill accessor must return the first entry' }
if ([CX_RAI.Services.PromptPolicy]::SkillsFromContext('请参考 skill=hacked 这段正文').Count -ne 0) { throw 'Only [ctx] blocks may carry skill names' }

# 10. 技能管理页：列出官方与第三方，可删除/重命名/移动
if (-not $navigation.Contains('typeof(SettingsSkillPage)')) { throw 'Skill settings page must be registered in navigation' }
# 设置页的分类按钮必须真的有跳转分支，否则页面「点不开」
$settingsPageCode = Read 'CX RAI/Views/SettingsPage.xaml.cs'
if (-not $settingsPageCode.Contains('case "skills": Frame.Navigate(typeof(SettingsSkillPage));')) {
    throw 'Settings page click handler must navigate to the skill page'
}
$settingsPageXaml = Read 'CX RAI/Views/SettingsPage.xaml'
if (-not $settingsPageXaml.Contains('Tag="skills"')) { throw 'Settings page must expose a skills entry button' }
# 每个在导航表里登记的分类，都应该能在设置页找到对应按钮
foreach ($match in [regex]::Matches($navigation, 'new SettingsCategoryDefinition\("([a-z-]+)"')) {
    $key = $match.Groups[1].Value
    if ($key -eq 'server') { continue }   # 开发者选项由搜索解锁后动态插入
    if (-not $settingsPageXaml.Contains('Tag="' + $key + '"')) { throw "Settings category has no button: $key" }
    if (-not $settingsPageCode.Contains('case "' + $key + '":')) { throw "Settings category has no click handler: $key" }
}
if (-not $settingsXaml.Contains('x:Name="InstalledSkillListPanel"')) { throw 'Installed skill list panel missing' }
if (-not $settingsXaml.Contains('x:Name="OfficialSkillListPanel"')) { throw 'Official skill list panel missing' }
foreach ($guard in @('CreateSkillRow', 'RenameSkillButton_Click', 'MoveSkillButton_Click', 'MoveUpButton_Click', 'MoveDownButton_Click', 'DeleteSkillButton_Click', 'InstallSkillButton_Click', 'ImportSkillButton_Click', 'ChooseRootButton_Click')) {
    if (-not $settings.Contains($guard)) { throw "Missing skill management action: $guard" }
}
if (-not $settings.Contains('item.IsOfficial') -and -not $settings.Contains('skill.IsOfficial')) { throw 'Page must separate official and third-party skills' }
if (-not $service.Contains('内置技能不能删除，只能停用')) { throw 'Official skills must reject deletion' }
if (-not $service.Contains('只有第三方技能可以调整顺序')) { throw 'Ordering must be limited to third-party skills' }
if (-not $service.Contains('MoveToRootAsync')) { throw 'Skill move between roots missing' }
if (-not $service.Contains('SetEnabled')) { throw 'Enable/disable missing' }

# 11. 打包与编译登记
foreach ($path in @('Services\SkillRegistryService.cs', 'Views\SettingsSkillPage.xaml.cs', 'Views\SettingsSkillPage.xaml')) {
    if (-not $project.Contains($path)) { throw "Not registered in project: $path" }
}

# 12. All skills default to available; explicit user disables survive migration.
if ($service.Contains('DefaultDisabledOfficialKeys')) { throw 'No skill may be implicitly default-disabled' }
$resolve = [regex]::Match($service, 'private static bool ResolveEnabled[\s\S]*?\n        \}').Value
if (-not $resolve.Contains('return !disabled.Contains(key);')) { throw 'All skills must be on unless explicitly disabled' }
if ($resolve.Contains('explicitlyEnabled.Contains(key)')) { throw 'Legacy default-off enable flags must not disable a skill' }
$snapshot = [regex]::Match($service, 'public static IReadOnlyList<SkillDescriptor> OfficialSkillsSnapshot[\s\S]*?\n        \}').Value
if (-not $snapshot.Contains('ResolveEnabled')) { throw 'Synchronous snapshot must honour explicit user choices' }

# 13. 官方技能各配语义图标，第三方回退到拼图；设置主菜单用拼图
if (-not $service.Contains('public const string SkillGlyph = "\uEA86"')) { throw 'Skill fallback glyph must be the puzzle/plugin icon' }
foreach ($glyph in @('\uE8A5', '\uE80A', '\uE786', '\uE946', '\uE7F4', '\uE774', '\uE756')) {
    if (-not $service.Contains($glyph)) { throw "Official skill must keep a matching glyph: $glyph" }
}
# 表格工具必须配表格图标，不能和其它技能共用
if (-not ($service -match 'Key = "spreadsheets"[^\r\n]*Glyph = SpreadsheetGlyph')) { throw 'Spreadsheet skill must use the grid glyph' }
if (-not $service.Contains('Glyph = SpreadsheetGlyph')) { throw 'Spreadsheet glyph constant missing' }
if (-not $settingsXaml.Contains('&#xEA86;')) { throw 'Skill page header must show the plugin icon' }
if (-not $settings.Contains('SkillRegistryService.SkillGlyph')) { throw 'Skill rows must fall back to the plugin glyph' }
$settingsMainXaml = Read 'CX RAI/Views/SettingsPage.xaml'
if (-not $settingsMainXaml.Contains('Tag="skills" Glyph="&#xEA86;"')) {
    throw 'Settings main menu entry must use the puzzle/plugin icon'
}

# 14. 布局：安装/导入在最上方且展开，内置技能在其下方并默认折叠
$installIndex = $settingsXaml.IndexOf('安装或导入技能')
$installedIndex = $settingsXaml.IndexOf('x:Name="InstalledSkillListPanel"')
$officialIndex = $settingsXaml.IndexOf('x:Name="OfficialSectionPanel"')
if ($installIndex -lt 0 -or $installedIndex -lt 0 -or $officialIndex -lt 0) { throw 'Skill page layout anchors missing' }
if ($installIndex -gt $installedIndex) { throw 'Install section must sit above the installed skill list' }
if ($installedIndex -gt $officialIndex) { throw 'Official skills must sit below the installed skill list' }
# 安装区不再有折叠开关，必须一开始就可见
if ($settingsXaml.Contains('x:Name="InstallSectionPanel"') -or $settingsXaml.Contains('x:Name="InstallSectionToggle"')) {
    throw 'Install section must be expanded, not collapsible'
}
if (-not $settingsXaml.Contains('x:Name="OfficialSectionToggle"')) { throw 'Official section needs a collapse toggle' }
$officialPanel = [regex]::Match($settingsXaml, '<StackPanel x:Name="OfficialSectionPanel"[^>]*>').Value
if (-not $officialPanel.Contains('Visibility="Collapsed"')) { throw 'Official section must start collapsed' }
if (-not $settings.Contains('OfficialSectionToggle_Click')) { throw 'Official section toggle handler missing' }
$toggleHandler = [regex]::Match($settings, 'private void OfficialSectionToggle_Click[\s\S]*?\n        \}').Value
if (-not $toggleHandler.Contains('OfficialSectionPanel.Visibility')) { throw 'Toggle must show/hide the official panel' }

'PASS: skill install/import/load contracts, bounded catalog, multi-select @ annotations, default-available skills with explicit-disable migration, semantic icons, responsive management layout. Device and real-provider acceptance are separate.'
