$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Add-Type -Path (Join-Path $root 'CX RAI/Services/ChatPresentationPolicy.cs')
foreach ($fixture in @('Report ready[/TITLE]', 'Report ready[title]Report[/title]', 'Report ready[TITLE]unfinished', 'Report ready[/TiTlE]')) {
    for ($length = 1; $length -le $fixture.Length; $length++) {
        $visible = [CX_RAI.Services.ChatPresentationPolicy]::StreamingText($fixture.Substring(0, $length))
        if ($visible.Contains('[') -or $visible.Contains('TITLE') -or $visible.Contains('unfinished')) { throw 'Title protocol leaked at a streaming boundary' }
    }
    if ([CX_RAI.Services.ChatPresentationPolicy]::VisibleContent($fixture) -ne 'Report ready') { throw 'Title cleanup removed answer text or exposed metadata' }
}
if ([CX_RAI.Services.ChatPresentationPolicy]::VisibleContent('Data [1, 2] stays') -ne 'Data [1, 2] stays') { throw 'Normal bracketed content was changed' }
$json = '{"question":"查看桌面哪一部分？","options":["桌面文件","当前屏幕"],"placeholder":"也可以补充"}'
foreach ($fence in @('```','````','~~~')) {
    foreach ($closing in @($fence,'``','')) {
        $body = "开头`n" + $fence + "rai_ask_user`n" + $json + "`n" + $closing
        $blocks = [CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks($body)
        if ($blocks.Count -ne 1 -or $blocks[0].Json -ne $json) { throw 'Complete payload with truncated fence must become a question card' }
        $display = [CX_RAI.Services.ChatPresentationPolicy]::StreamingText($body)
        if ($display.Contains('"options"') -or $display.Contains('rai_ask_user')) { throw 'Question JSON leaked while streaming' }
        if (-not $display.Contains('开头') -or -not $display.Contains('问题选项')) { throw 'Surrounding text or placeholder missing' }
    }
}
$partial = '~~~rai_ask_user' + "`n" + '{"question":"未完'
$blocks = [CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks($partial)
if ($blocks.Count -ne 1 -or $null -ne $blocks[0].Json) { throw 'Partial payload must not become a submitted question' }
if ([CX_RAI.Services.ChatPresentationPolicy]::StreamingText($partial).Contains('未完')) { throw 'Partial JSON leaked' }
$escaped = '{"question":"literal } and ``` and \"quoted\"","questions":[{"question":"nested","options":["A","B"]}]}'
$blocks = [CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks('```rai_ask_user' + "`n" + $escaped)
if ($blocks.Count -ne 1 -or $blocks[0].Json -ne $escaped) { throw 'Strings, escapes and nested objects break JSON boundaries' }
$normal = '```json' + "`n" + $json + "`n" + '```'
if ([CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks($normal).Count -ne 0) { throw 'Ordinary JSON is not an interactive question' }
$multiple = '```rai_ask_user' + "`n" + $json + "`n" + '```' + "`nBetween`n~~~rai_ask_user`n" + $json + "`n~~~`nEnd"
$blocks = [CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks($multiple)
if ($blocks.Count -ne 2 -or -not [CX_RAI.Services.ChatPresentationPolicy]::StreamingText($multiple).Contains('End')) { throw 'Multiple cards lose surrounding content' }
$source = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
$workspace = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.DecisionWorkspace.cs')
if (-not $source.Contains('ChatPresentationPolicy.QuestionBlocks(content)') -or -not $source.Contains('rendered = RenderDecisionReply(message, finalBody);') -or -not $workspace.Contains('return RenderAiMessageContent(content, IsCustomApiConversation());') -or $source.Contains('ChatPresentationPolicy.QuestionBlocks(message.Content).Count == 0')) { throw 'Final replies must use the shared rich/question renderer even in compatibility mode, without a plaintext shortcut' }
$finalQuestion = 'Progress[RAI_FINAL]```rai_ask_user' + "`n" + $json + "`n" + '```'
$visibleFinal = [CX_RAI.Services.ChatPresentationPolicy]::VisibleContent($finalQuestion)
$finalOffset = [CX_RAI.Services.ChatPresentationPolicy]::FinalAnswerOffset($finalQuestion)
if ([CX_RAI.Services.ChatPresentationPolicy]::QuestionBlocks($visibleFinal.Substring($finalOffset)).Count -ne 1) { throw 'Separating the final answer lost its interactive question card' }
foreach ($contract in @('ownerSession != _sessionId', 'ownerAccount != FileLibraryService.AccountContext', 'values.Any(string.IsNullOrWhiteSpace)', '输入框中有未发送的草稿')) {
    if (-not $source.Contains($contract)) { throw "Question safety contract missing: $contract" }
}
'PASS: compiled native question parsing, closed/truncated/partial fences, nested JSON, streaming concealment and session-safe UI integration'
