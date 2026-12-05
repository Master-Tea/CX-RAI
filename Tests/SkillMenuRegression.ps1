param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }
$page = Read 'CX RAI/Views/ChatPage.xaml.cs'
$modelControls = Read 'CX RAI/Views/ChatPage.ModelControls.cs'
if (-not $modelControls.Contains('private MenuFlyoutSubItem CreateModelReasoningMenu(')) { throw 'Thinking selection must be available inside each model submenu' }

[xml]$chat = Read 'CX RAI/Views/ChatPage.xaml'
$ns = [System.Xml.XmlNamespaceManager]::new($chat.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')

# 1. Inline @ suggestions replace the standalone button.
$skill = $chat.SelectSingleNode('//*[@x:Name="SkillButton"]', $ns)
$attach = $chat.SelectSingleNode('//*[@x:Name="AttachButton"]', $ns)
if ($null -ne $skill) { throw 'Standalone @ button must be removed' }
if ($null -eq $attach) { throw 'Missing + attach button' }
$input = $chat.SelectSingleNode('//*[@x:Name="InputTextBox"]', $ns)
if (-not $input.PlaceholderText.Contains('@')) { throw 'Composer placeholder must explain @ skills' }
if ($input.TextChanged -ne 'InputTextBox_TextChanged' -or $input.SelectionChanged -ne 'InputTextBox_SelectionChanged') { throw 'Inline suggestions must react to text and caret changes' }
$suggestions = $chat.SelectSingleNode('//*[@x:Name="SkillSuggestionSurface"]', $ns)
$composer = $chat.SelectSingleNode('//*[@x:Name="ComposerInputGrid"]', $ns)
$composerSurface = $chat.SelectSingleNode('//*[@x:Name="ComposerSurface"]', $ns)
if ($null -eq $suggestions -or $suggestions.ParentNode -ne $composerSurface.ParentNode -or
    $suggestions.GetAttribute('Grid.Row') -ne '0' -or $suggestions.VerticalAlignment -ne 'Bottom' -or
    $composerSurface.GetAttribute('Grid.Row') -ne '1') {
    throw 'Skill suggestions must float within the message row above the composer without enlarging its background'
}
$scroll = $chat.SelectSingleNode('//*[@x:Name="SkillSuggestionScrollViewer"]', $ns)
if ($scroll.ParentNode -ne $suggestions -or $scroll.BorderThickness -ne '0' -or $scroll.Background -ne 'Transparent') {
    throw 'Skill suggestions need only one outer surface and a borderless internal scroll viewer'
}
if (!$page.Contains('SkillSuggestionScrollViewer.Content = CreateDesktopSkillMenu()') -or $page.Contains('CreateDesktopMenuSurface(_desktopSkillPanel)')) {
    throw 'Skill list must not introduce a second nested menu surface'
}
if ($null -ne $chat.SelectSingleNode('//*[@x:Name="SkillSuggestionPopup"]', $ns) -or $page.Contains('SkillSuggestionPopup.')) {
    throw 'Skill suggestions must not mix page and window popup coordinates'
}

# 2. The native + menu keeps attachments/models; functions move to the shared @ picker.
$attachFlyout = $chat.SelectSingleNode('//*[@x:Name="AttachFlyout"]', $ns)
if ($attachFlyout.LocalName -ne 'MenuFlyout') { throw 'The + menu must preserve native flyout input and animations' }
$skillsEntry = $chat.SelectSingleNode('//*[@x:Name="SkillsMenuItem"]', $ns)
if ($null -eq $skillsEntry -or $skillsEntry.ParentNode -ne $attachFlyout -or $skillsEntry.Click -ne 'SkillsMenuItem_Click') {
    throw 'The + menu must expose the same shared skill picker'
}
foreach ($contract in @('bool fromMenu = _skillSuggestionsFromMenu;', 'string query = fromMenu || _skillMentionSelectionCommitted ? string.Empty', 'if (!fromMenu)', '_skillSuggestionFlyout = new Flyout', 'ChatLayoutRoot.Children.Remove(SkillSuggestionSurface)', '_skillSuggestionFlyout.Content = SkillSuggestionSurface')) {
    if (-not $page.Contains($contract)) { throw "Shared native skill picker contract missing: $contract" }
}
foreach ($name in @('LocalComputerMenuItem', 'ThinkingModeMenuItem', 'InternetSearchMenuItem', 'CopyConversationMenuItem', 'ClipboardMenuItem')) {
    if ($null -ne $attachFlyout.SelectSingleNode(".//*[@x:Name='$name']", $ns)) { throw "$name must not remain in +" }
}
foreach ($tag in @('internet_toggle','compress','auto_toggle')) {
    if (!$page.Contains('CreateDesktopMenuButton("' + $tag + '"')) { throw "Missing @ function $tag" }
}
if ($page.Contains('CreateDesktopMenuButton("thinking_toggle"')) { throw 'Thinking belongs to the model reasoning submenu' }

# 3. 技能项来自注册表（动态构建），菜单 key 必须能被 read_skill 读到
$registry = Read 'CX RAI/Services/SkillRegistryService.cs'
$project = Read 'CX RAI/CX RAI.csproj'
$catalog = [regex]::Matches($registry, 'Key = "([a-z_-]+)", DisplayName')
if ($catalog.Count -ne 16) { throw "Official skill catalog must list all 16 packaged skills, got $($catalog.Count)" }
foreach ($match in $catalog) {
    $key = $match.Groups[1].Value
    if (-not $project.Contains("Assets\Skills\$key.md")) { throw "Skill is not packaged: $key" }
}
if (-not $registry.Contains('OfficialKeys')) { throw 'Official keys must remain a closed allowlist' }
if (-not $page.Contains('SkillRegistryService.Instance.GetEnabledSkillsAsync(_workingDirectoryEnabled)')) { throw '@ menu must read the dynamic registry' }
foreach ($contract in @('SkillMentionPolicy.FindStart', 'ChooseSuggestedSkill', 'InputTextBox.Text = text.Remove(start, caret - start)', 'CloseSkillSuggestions();', 'version != _skillSuggestionVersion')) {
    if (-not $page.Contains($contract)) { throw "Inline @ contract missing: $contract" }
}

# 4. 联网搜索默认开启（迁移不得改变该默认值）
$navigated = [regex]::Match($page, 'protected override async void OnNavigatedTo[\s\S]*?ServerConfig\.SetAutoContextCompressionEnabled').Value
if (-not $navigated.Contains('ServerConfig.SetInternetSearchEnabled(true)')) { throw 'New conversations must default internet search to on' }
if (-not $navigated.Contains('SetInternetSearchToggle(true)')) { throw 'Internet search toggle must sync to the default' }

# 5. 技能选择状态保留：只有显式取消才清空，发送/切换会话都不清空
if (-not $page.Contains('PromptPolicy.FormatSkills(turnSkills)')) { throw 'Skills must ride on the turn context' }
$send = [regex]::Match($page, 'private async void SendMessage\(\)[\s\S]*?private void StartThinkingAnimation\(\)').Value
if ($send.Contains('_selectedSkills.Clear()')) { throw 'Sending must not clear the skill selection' }
$navigatedBody = [regex]::Match($page, 'protected override async void OnNavigatedTo[\s\S]*?private void HideInitialSessionLoading').Value
if ($navigatedBody.Contains('_selectedSkills.Clear()')) { throw 'Session switches must keep the skill selection' }
$clear = [regex]::Match($page, 'private void ClearSelectedSkillButton_Click[\s\S]*?\n        \}').Value
if (-not $clear.Contains('_selectedSkills.Clear()')) { throw 'Explicit clear must reset the skill selection' }

# 6. 已发出的用户消息下方要有灰字技能标注，且历史重渲染同样生效
if (-not $page.Contains('AddUserMessageSkillLabel(wrapper, message)')) { throw 'User messages must render a skill annotation' }
$annotate = [regex]::Match($page, 'private void AddUserMessageSkillLabel[\s\S]*?\n        \}').Value
if (-not $annotate.Contains('PromptPolicy.SkillsFromContext')) { throw 'Annotation must derive from the turn context' }
if (-not $annotate.Contains('SystemControlForegroundBaseMediumBrush')) { throw 'Skill annotation must use the muted grey foreground' }
if ([regex]::Matches($page, 'AddUserMessageSkillLabel\(wrapper, message\)').Count -lt 2) { throw 'Both user-message render paths need the annotation' }

# 7. PromptPolicy 两参重载输出保持不变，三参仅追加 skill，解析可往返
Add-Type -Path (Join-Path $root 'CX RAI/Services/PromptPolicy.cs')
$stamp = [DateTimeOffset]::Parse('2026-10-11T09:14:00+08:00')
if ([CX_RAI.Services.PromptPolicy]::UserContext($stamp, $true) -ne '[ctx 2026-10-11T09:14+08:00 ui=cx-desktop]') { throw 'Two-argument turn context changed' }
if ([CX_RAI.Services.PromptPolicy]::UserContext($stamp, $false, 'documents') -ne '[ctx 2026-10-11T09:14+08:00 ui=cx-mobile skill=documents]') { throw 'Skill turn context incorrect' }
if ([CX_RAI.Services.PromptPolicy]::UserContext($stamp, $true, $null) -ne '[ctx 2026-10-11T09:14+08:00 ui=cx-desktop]') { throw 'Empty skill must not change the context' }
if ([CX_RAI.Services.PromptPolicy]::SkillFromContext('[ctx 2026-10-11T09:14+08:00 ui=cx-mobile skill=documents]') -ne 'documents') { throw 'Skill round-trip failed' }
if ($null -ne [CX_RAI.Services.PromptPolicy]::SkillFromContext('[ctx 2026-10-11T09:14+08:00 ui=cx-desktop]')) { throw 'Context without a skill must yield null' }
if ($null -ne [CX_RAI.Services.PromptPolicy]::SkillFromContext($null)) { throw 'Null context must yield null' }

# 8. 消息技能标注使用显示名（多选逗号分隔）
if (-not $page.Contains('string.Join("、", skills')) { throw 'Multi-skill annotation must join display names' }

'PASS: no @ button, typed @ suggestions with mouse/keyboard selection and stale-update guards, functions in the native @ picker, internet default, persistent explicit skill chips and historical annotations. Native visuals require installed acceptance.'

# Execute the exact production routing method: labels alone must not hide disconnected functions.
$start = $page.IndexOf('        private void LegacyMenuButton_Click(')
$end = $page.IndexOf('        private void InputTextBox_TextChanged(', $start + 1)
if ($start -lt 0 -or $end -le $start) { throw 'Skill route extraction moved' }
$route = $page.Substring($start, $end - $start)
$driver = @"
using System;
class RoutedEventArgs {}
class Button {public object Tag;}
class Probe {
 const string SkillMenuTagPrefix="skill:";
 public string Result;public int CloseCount;
 void CloseAttachMenu(){CloseCount++;}
 void ChooseSuggestedSkill(string key){Result="skill:"+key;}
 void CompressContextMenuItem_Click(object sender,RoutedEventArgs e){Result="compress";}
 void AttachToggleMenuItem_Click(object sender,RoutedEventArgs e){Result="toggle:"+((Button)sender).Tag;}
 $route
 public void Click(object tag){Result=null;LegacyMenuButton_Click(tag==null?null:new Button{Tag=tag},new RoutedEventArgs());}
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static int Main(){try{var p=new Probe();p.Click(null);Check(p.Result==null&&p.CloseCount==0,"null sender does nothing");p.Click("");Check(p.Result==null&&p.CloseCount==0,"empty tag does nothing");
 foreach(var pair in new[]{new[]{"internet_toggle","toggle:internet"},new[]{"auto_toggle","toggle:auto_compress"},new[]{"local","toggle:local"},new[]{"compress","compress"}}){int before=p.CloseCount;p.Click(pair[0]);Check(p.Result==pair[1],"function route lost: "+pair[0]);Check(p.CloseCount==before+1,"function closes the native attach menu");}
 int count=p.CloseCount;p.Click("skill:documents");Check(p.Result=="skill:documents"&&p.CloseCount==count,"skill key must route without collapsing the shared multi-picker");
 p.Click("unknown");Check(p.Result==null,"unknown tags cannot toggle a mode");
 Console.WriteLine("PASS: "+checks+" exact production skill/function route assertions (not native visual acceptance)");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-skill-route-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($work)
function Execute-Route([string]$name,[string]$body,[bool]$expected){
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe');[IO.File]::WriteAllText($path,$body,[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" $path
 if($LASTEXITCODE){throw "Skill route extraction failed: $name"}
 try{$ErrorActionPreference='Continue';$output=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expected){throw "Skill route case failed: $name $output"}
 if($expected){$output}else{"PASS: caught skill route mutation $name"}
}
Execute-Route 'production' $driver $true
if($VerifyMutations){foreach($m in @(

 @('internet-disconnected','? "internet" :','? "local" :'),
 @('compress-disconnected','CompressContextMenuItem_Click(sender, e);','Result = null;'),
 @('skill-key-disconnected','ChooseSuggestedSkill(tag.Substring(SkillMenuTagPrefix.Length));','ChooseSuggestedSkill(tag);')
)){$changed=$driver.Replace($m[1],$m[2]);if($changed -ceq $driver){throw "Skill mutation anchor missing: $($m[0])"};Execute-Route $m[0] $changed $false}}
