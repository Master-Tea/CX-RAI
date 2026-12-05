param([string]$WebRoot = (Join-Path (Split-Path $PSScriptRoot -Parent) 'RAI-Web-Source'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path @('PromptPolicy','ResearchOptions','ResearchProgressState','ChatPresentationPolicy' | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" })
function Assert-Throws([scriptblock]$action, [string]$description) {
    $failed = $false
    try { & $action | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw "Expected rejection: $description" }
}
$default = [CX_RAI.Services.ResearchOptions]::Default()
if ($default.MasterModel -ne 'deepseek-v4.1-flash' -or $default.AgentModels -contains 'deepseek-pro' -or $default.MaxRounds -gt 3) { throw 'Default config must not silently choose Pro or 50 rounds' }
$allowed = [CX_RAI.Services.ResearchOptions]::AllowedModels
if ($allowed -notcontains 'gpt-6.2-sol' -or [CX_RAI.Services.ResearchOptions]::Label('gpt-6-luna') -ne 'GPT 6 Luna' -or $allowed -contains 'gpt-5.6-sol' -or $allowed -contains 'gpt-6-sol' -or $allowed -contains 'deepseek-pro') { throw 'Research must label current models and exclude retired selections' }
$serverConfig = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Models/ServerConfig.cs')
foreach ($old in @('gpt-5.6-sol', 'gpt-6-sol')) { if (-not $serverConfig.Contains('case "' + $old + '":')) { throw "Missing legacy Sol migration: $old" } }
if (-not $serverConfig.Contains('case "deepseek-pro":')) { throw 'Missing legacy DeepSeek Pro migration' }
$agents = [string[]]@('deepseek-v4.1-flash','gpt-6.2-sol')
$options = [CX_RAI.Services.ResearchOptions]::new('deep',$agents,'deepseek-v4.1-flash',3,8000)
$agents[0] = 'deepseek-pro'
$returned = $options.AgentModels; $returned[0] = 'deepseek-pro'
if ($options.AgentModels[0] -ne 'deepseek-v4.1-flash') { throw 'Options must copy both incoming/outgoing arrays' }
$fields = [CX_RAI.Services.ResearchOptions]::RequestFields('research',$options)
if ($fields.Count -ne 5 -or $fields['researchMode'] -ne 'deep' -or $fields['researchMaxRounds'] -ne 3 -or $fields['researchMasterModel'] -ne 'deepseek-v4.1-flash' -or $fields['max_tokens'] -ne 8000) { throw 'Research request fields differ from server contract' }
$fields['researchAgentModels'][0] = 'deepseek-pro'
if ($options.AgentModels[0] -ne 'deepseek-v4.1-flash') { throw 'Request must use an independent snapshot' }
foreach ($selection in @('auto','fast','thinking','deepseek-v4.1-flash','deepseek-pro','custom:test','')) {
    $normal = [CX_RAI.Services.ResearchOptions]::RequestFields($selection,$options)
    if ($normal.Count -ne 1 -or $normal['researchMode'] -ne 'off') { throw "Research leaked into normal selection: $selection" }
}
Assert-Throws { [CX_RAI.Services.ResearchOptions]::RequestFields('research',$null) } 'unconfirmed research'
foreach ($bad in @(@(), @('unknown'), @('deepseek-v4.1-flash','deepseek-v4.1-flash'), @('gemma','deepseek-v4.1-flash','deepseek-pro','kimi-k2.6','nemotron-3-ultra'))) {
    Assert-Throws { [CX_RAI.Services.ResearchOptions]::new('fast',[string[]]$bad,'deepseek-v4.1-flash',2,8000) } 'empty/unknown/duplicate/too many agents'
}
foreach ($rounds in @(0,51)) { Assert-Throws { [CX_RAI.Services.ResearchOptions]::new('fast',@('deepseek-v4.1-flash'),'deepseek-v4.1-flash',$rounds,8000) } 'round bounds' }
foreach ($tokens in @(99,8001)) { Assert-Throws { [CX_RAI.Services.ResearchOptions]::new('fast',@('deepseek-v4.1-flash'),'deepseek-v4.1-flash',2,$tokens) } 'output bounds' }
Assert-Throws { [CX_RAI.Services.ResearchOptions]::new('invalid',@('deepseek-v4.1-flash'),'deepseek-v4.1-flash',2,8000) } 'invalid mode'
Assert-Throws { [CX_RAI.Services.ResearchOptions]::new('fast',@('deepseek-v4.1-flash'),'unknown',2,8000) } 'invalid master'

$state = [CX_RAI.Services.ResearchProgressState]::new()
$update = [CX_RAI.Services.ResearchProgressUpdate]::new()
$update.Type = 'agent_plan'; $update.MasterModel = 'deepseek-v4.1-flash'; $update.SelectedModels = @('deepseek-v4.1-flash'); $update.DiscussionRounds = 3
$state.Apply($update)
if (-not $state.Summary.Contains('Flash')) { throw 'Model plan not displayed' }
$update = [CX_RAI.Services.ResearchProgressUpdate]::new()
$update.Type = 'agent_draft_delta'; $update.StepId = 'research-flash'; $update.Role = 'flash'; $update.Content = 'first'
$state.Apply($update); $update.Content = '-second'; $state.Apply($update)
if ($state.Snapshot()[0].Content -ne 'first-second') { throw 'Draft fragments lost or duplicated' }
$update.Reset = $true; $update.Content = 'round2'; $update.Round = 2; $state.Apply($update)
if ($state.Snapshot()[0].Content -ne 'round2' -or $state.Snapshot()[0].Round -ne 2) { throw 'Per-round reset broken' }
$update.Type = 'agent_draft'; $update.Content = 'final draft'; $state.Apply($update)
if ($state.Snapshot()[0].Content -ne 'final draft') { throw 'Final draft must replace, not append duplicate speech' }
$update.Reset = $false; $update.Content = 'x' * 15000; $state.Apply($update)
if ($state.Snapshot()[0].Content.Length -ne 12000) { throw 'Progress memory bound missing' }
foreach ($i in 1..100) { $update.StepId = "step-$i"; $state.Apply($update) }
if ($state.Snapshot().Count -ne 16) { throw 'Unbounded native progress controls' }
$state.Finish($false)
if ($state.Snapshot()[0].Status -ne 'stopped') { throw 'Interrupted task claimed success' }
foreach ($type in @('agent_plan','agent_draft_delta','agent_draft','agent_status','agent_metrics')) {
    if (-not [CX_RAI.Services.ResearchProgressState]::IsProgressEvent($type)) { throw 'Research event classification broken' }
}
if ([CX_RAI.Services.ResearchProgressState]::IsProgressEvent('content')) { throw 'Final answer classified as progress' }
foreach ($text in @('before```rai_ask_user {"question":"secret-json"}', 'before```rai_ask_user {"question":"secret-json"}```after')) {
    $visible = [CX_RAI.Services.ChatPresentationPolicy]::StreamingText($text)
    if ($visible.Contains('secret-json') -or $visible.Contains('```rai_ask_user')) { throw 'Question JSON leaked into streaming UI' }
    if (-not $visible.StartsWith('before')) { throw 'Visible prefix lost' }
    if ($text.EndsWith('after') -and -not $visible.EndsWith('after')) { throw 'Text after complete question block lost' }
}
if ([CX_RAI.Services.ChatPresentationPolicy]::StreamingText('plain answer') -ne 'plain answer') { throw 'Normal answer modified' }

# Integration checks complement executable pure behavior above; they are not a device UI test.
$chat = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatService.cs')
$page = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
$dialog = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ResearchSettingsDialog.cs')
if ($chat.IndexOf('ResearchOptions.RequestFields(normalizedModel, researchOptions)') -lt $chat.IndexOf('bool customApiSucceeded = await SendCustomApiMessageAsync')) { throw 'Official research options reached custom API boundary' }
if (-not $chat.Contains('foreach (var field in researchFields) payload[field.Key] = JToken.FromObject(field.Value)')) { throw 'Tested policy not applied to actual request' }
foreach ($guard in @('configured == null','_researchAccount != FileLibraryService.AccountContext','_researchOptions = null','streamId != _activeStreamId || _streamActivityPanel == null','questions.OfType<JObject>()','values.Any(string.IsNullOrWhiteSpace)','ChatPresentationPolicy.StreamingText(content, UiText.T(')) {
    if (-not $page.Contains($guard)) { throw "Missing native boundary: $guard" }
}
if ($page.Contains('_lastReplyWrapper.Children.Add(card)') -or $page.Contains('_lastReplyWrapper.Children.Add(new Border { Child = content')) { throw 'First-turn tools/questions attached to a previous answer' }
foreach ($guard in @('ContentDialogResult.Primary ? selected : null','consent.IsChecked != true','AllowAutoRedirect = false, UseCookies = false','/api/model-availability','disabled.Contains(id)')) {
    if (-not $dialog.Contains($guard)) { throw "Missing explicit native consent/capability boundary: $guard" }
}
$server = Get-Content -Raw -Encoding UTF8 (Join-Path $WebRoot 'server.js')
$gateway = Get-Content -Raw -Encoding UTF8 (Join-Path $WebRoot 'lib/gpt-gateway.js')
$policy = Get-Content -Raw -Encoding UTF8 (Join-Path $WebRoot 'lib/chat-model-policy.js')
$expectedModels = @([regex]::Matches($policy,"id: '([^']+)'") | ForEach-Object { $_.Groups[1].Value })
if (Compare-Object ($expectedModels | Sort-Object -Unique) ([CX_RAI.Services.ResearchOptions]::AllowedModels | Sort-Object)) { throw 'Native allowlist drifted from the production server research contract' }
'PASS: explicit research, immutable snapshot, normal/custom isolation, bounded research progress, no raw question JSON, first-turn native activity host, consent and server-model contract.'
'Not covered here: real device interaction or paid model execution.'
