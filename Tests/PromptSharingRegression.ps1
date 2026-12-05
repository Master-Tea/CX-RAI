$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path (Join-Path $root 'CX RAI/Services/PromptPolicy.cs')
Add-Type -Path (Join-Path $root 'CX RAI/Services/ConversationSharePolicy.cs')
foreach ($kind in @('chat','flow','')) {
    if (-not [CX_RAI.Services.ConversationSharePolicy]::IsShareableKind($kind)) { throw "Persisted cloud kind missing share actions: $kind" }
}
foreach ($kind in @('normal','temporary_saved','temporary_classic','custom_local','unknown')) {
    if ([CX_RAI.Services.ConversationSharePolicy]::IsShareableKind($kind)) { throw "Nonshareable kind leaked into menu: $kind" }
}
$policy = [CX_RAI.Services.PromptPolicy]
if (-not [CX_RAI.Services.PromptPolicy]::Main.Contains('温和')) { throw 'Gentle tone missing from the baseline prompt' }
if ([CX_RAI.Services.PromptPolicy]::Main.Length -gt 800) { throw 'Main prompt exceeded character budget (not a token measurement)' }
if (-not [CX_RAI.Services.PromptPolicy]::Main.Contains('Rick') -or -not [CX_RAI.Services.PromptPolicy]::Main.Contains('老茶')) { throw 'Product attribution missing' }
if (-not [CX_RAI.Services.PromptPolicy]::Main.Contains('本端Windows') -or -not [CX_RAI.Services.PromptPolicy]::Main.Contains('local-tools') -or -not [CX_RAI.Services.PromptPolicy]::Main.Contains('等待用户选择后再按需作答')) { throw 'Native environment and clarification rules missing' }
foreach ($selection in @('auto','fast','thinking','deepseek-flash','deepseek-pro')) {
    if ([CX_RAI.Services.PromptPolicy]::ResearchMode($selection) -ne 'off') { throw "Implicit research enabled for $selection" }
    $expected = if ($selection -eq 'fast') { 'fast-auto' } elseif ($selection -eq 'thinking') { 'think-auto' } else { $selection }
    if ([CX_RAI.Services.PromptPolicy]::RequestModel($selection) -ne $expected) { throw "Unexpected model switch: $selection" }
}
if ([CX_RAI.Services.PromptPolicy]::RequestModel('research') -ne 'auto' -or [CX_RAI.Services.PromptPolicy]::ResearchMode('research') -ne 'deep') { throw 'Research must be a protocol mode, not a model id' }
$first = [DateTimeOffset]::Parse('2026-09-29T09:14:00+08:00')
$old = [CX_RAI.Services.PromptPolicy]::UserContext($first, $true)
if ($old -ne '[ctx 2026-09-29T09:14+08:00 ui=cx-desktop]') { throw 'Compact turn context is not deterministic' }
if ([CX_RAI.Services.PromptPolicy]::UserContext($first.AddMinutes(3), $false) -ne '[ctx 2026-09-29T09:17+08:00 ui=cx-mobile]') { throw 'Device/time context incorrect' }
if ($old.Length -gt 64 -or $old.Contains('hand=')) { throw 'Do not invent handedness on CX' }
$chat = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatService.cs')
$base = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/BaselinePromptService.cs')
$engine = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ToolCallEngine.cs')
if ($base.Contains('ShouldUseEnglish') -or $base.Contains('DateTime.Now') -or $chat.Contains('baselinePrompt +=')) { throw 'Dynamic baseline prompt detected' }
if (-not $chat.Contains('Content = WithUserContext(message, includeInterruptedToolRecord: true)') -or -not $chat.Contains('string content = WithUserContext(message)')) { throw 'Both official/custom paths must use persisted turn contexts' }
$send = $chat.Substring($chat.IndexOf('public async Task SendMessageAsync'), $chat.IndexOf('private void NotifyStreamError') - $chat.IndexOf('public async Task SendMessageAsync'))
if ($send.Contains('max_tokens = 2000') -or $send.Contains('thinkingBudget = 1024')) { throw 'Legacy hardcoded budgets can truncate reasoning before visible content' }
if (-not $chat.Contains('ResearchOptions.RequestFields(normalizedModel, researchOptions)')) { throw 'Research routing integration missing' }
if ($engine.Contains('third_party_tools.log') -or $engine.Contains('AppendTextAsync')) { throw 'Raw tool payload logs must not return' }
$read = $engine.IndexOf('if (string.Equals(name, "read_skill"')
$gate = $engine.IndexOf('if (!CommandBridgeService.IsSupported', $engine.IndexOf('private async Task<string> ExecuteToolCoreAsync'))
if ($read -lt 0 -or $read -gt $gate) { throw 'Skill reads must precede platform/directory gates' }
$loader = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/LocalSkillService.cs')
# 技能读取必须经注册表登记校验，官方技能只能从安装包读取，不按调用方给的路径读任意文件
$registryService = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SkillRegistryService.cs')
if (-not $loader.Contains('SkillRegistryService.Instance.FindAsync') -or -not $loader.Contains('ReadContentAsync')) { throw 'Skill reads must go through the registry allowlist' }
if (-not $registryService.Contains('ms-appx:///Assets/Skills/')) { throw 'Official skill path must stay package-only' }
if (-not $registryService.Contains('IsOfficialKey')) { throw 'Official skill keys must remain a closed allowlist' }
if ($registryService.IndexOf('IsOfficialKey(normalized)') -gt $registryService.IndexOf('FindAsync(normalized)')) { throw 'Official allowlist must be checked before any folder lookup' }
$project = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/CX RAI.csproj')
foreach ($name in @('documents','spreadsheets','presentations','rai-product','cx-rai-ui','rai-web-ui','local-tools','memory')) {
    if (-not $project.Contains("Assets\Skills\$name.md")) { throw "Skill is not packaged: $name" }
    $text = Get-Content -Raw -Encoding UTF8 (Join-Path $root "CX RAI/Assets/Skills/$name.md")
    if ([string]::IsNullOrWhiteSpace($text) -or $text.Length -gt 16000) { throw "Invalid skill length: $name" }
}
$main = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/MainPage.xaml.cs')
if (-not $main.Contains('ConversationSharePolicy.IsShareableKind(session.SessionKind)')) { throw 'Sidebar must use the tested persisted-kind contract' }
$share = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ConversationShareService.cs')
if ($share.IndexOf('confirm.ShowAsync') -gt $share.IndexOf('SendWithAuthRetryAsync')) { throw 'Share mutation needs prior public-snapshot consent' }
foreach ($guard in @('UseCookies = false','AllowAutoRedirect = false','account != FileLibraryService.AccountContext','Uri.EscapeDataString(session.Id)','^[A-Za-z0-9_-]{43}$','ContentDialogResult.Primary')) {
    if (-not $share.Contains($guard)) { throw "Missing share boundary: $guard" }
}
"PASS: compact stable prompt ($([CX_RAI.Services.PromptPolicy]::Main.Length) characters), explicit research, deterministic turn context, packaged skills, redacted logs and sharing integration contracts. Real-device/network behavior still needs testing."
