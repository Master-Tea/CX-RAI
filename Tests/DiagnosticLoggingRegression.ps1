$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'Visual Studio C# compiler is required' }
$json = Join-Path $env:USERPROFILE '.nuget\packages\newtonsoft.json\13.0.3\lib\net45\Newtonsoft.Json.dll'
$dir = Join-Path $env:TEMP ('cxrai-diagnostic-policy-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$dll = Join-Path $dir 'DiagnosticRegression.dll'
$files = @('PromptPolicy','ResearchOptions','DiagnosticPolicy','DiagnosticRecord','DiagnosticTrace','StreamDiagnostics','DiagnosticStreamScope','ChatTurnDiagnostics') | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" }
& $csc /nologo /target:library "/out:$dll" "/reference:$json" /reference:System.Net.Http.dll $files
if ($LASTEXITCODE -ne 0) { throw 'Diagnostic regression compilation failed' }
Add-Type -Path $json
Add-Type -Path $dll
$canary = 'PRIVATE-CANARY-email@example.invalid-token-message-file-url'
$id = [Guid]::NewGuid().ToString('D')
$bad = @{ time='2026-09-29T00:00:00Z'; run=$canary; category=$canary; action=$canary; body=$canary; url=$canary; token=$canary; model=$canary; operationId=$canary; clientRequestId=$id; chatRequestId=$canary; contentChars=$canary; method=$canary; endpoint=$canary; inputTokens=-1; status=-2147024891; firstContentMs=-1 }
$safe = [CX_RAI.Services.DiagnosticRecord]::Sanitize([Newtonsoft.Json.Linq.JObject]::Parse(($bad | ConvertTo-Json)))
if ($safe.ToString().Contains($canary)) { throw 'Export leaked a hostile canary' }
if ([string]$safe['clientRequestId'] -ne $id) { throw 'Safe correlation UUID was lost' }
if ($null -ne $safe['body'] -or $null -ne $safe['url'] -or $null -ne $safe['token'] -or $null -ne $safe['inputTokens']) { throw 'Sensitive/invalid fields survived' }
if ([long]$safe['status'] -ne -2147024891 -or [long]$safe['firstContentMs'] -ne -1) { throw 'HResult/timing sentinel lost' }
$valid = [Newtonsoft.Json.Linq.JObject]::Parse('{"time":"2026-09-29T00:00:00Z","category":"stream","action":"completed","model":"deepseek-flash","chatRequestId":"req_1790650000000_0123456789abcdef","contentChars":12,"cachedTokens":5}')
$clean = [CX_RAI.Services.DiagnosticRecord]::Sanitize($valid)
if ([string]$clean['model'] -ne 'deepseek-flash' -or [long]$clean['contentChars'] -ne 12 -or [long]$clean['cachedTokens'] -ne 5) { throw 'Useful model/usage metadata lost' }
if ($null -ne [CX_RAI.Services.DiagnosticRecord]::Sanitize([Newtonsoft.Json.Linq.JObject]::Parse('{"time":"not a date"}'))) { throw 'Malformed date retained' }
$hostile = [Newtonsoft.Json.Linq.JObject]::Parse('{"time":"2026-09-29T00:00:00Z","category":{"token":"secret"},"seq":9999999999999999999999999999999999}')
if ($null -ne [CX_RAI.Services.DiagnosticRecord]::Sanitize($hostile)['seq']) { throw 'Unbounded integer retained' }
foreach ($uri in @('https://other.test/api/chat','https://rai.test/beta/api-evil/chat','https://rai.test/api/chat')) {
 if ([CX_RAI.Services.DiagnosticPolicy]::IsServerApi([Uri]$uri,'https://rai.test/beta')) { throw 'Correlation headers can leak to another API' }
}
if ([CX_RAI.Services.DiagnosticPolicy]::Endpoint([Uri]'https://rai.test/beta/api/auth/qr/confirm','https://rai.test/beta') -ne 'auth') { throw 'Endpoint family classification wrong' }
if ([CX_RAI.Services.DiagnosticPolicy]::Endpoint([Uri]'https://rai.test/beta/api/PRIVATE-CANARY','https://rai.test/beta') -ne 'other') { throw 'Untrusted route retained' }
$stream = [CX_RAI.Services.StreamDiagnostics]::new();$stream.Observe('reasoning',5,0);$stream.Observe('done',0,0)
if ($stream.Outcome($false) -ne 'incomplete' -or $stream.Metrics()['reasoningChars'] -ne 5) { throw 'Reasoning-only stream reported as successful' }
$stream = [CX_RAI.Services.StreamDiagnostics]::new();$stream.Observe('content',5,0)
if ($stream.Outcome($false) -ne 'incomplete') { throw 'EOF without done reported as successful' }
$stream.Observe('done',0,0);if ($stream.Outcome($false) -ne 'completed') { throw 'Completed stream misclassified' }
if ($stream.Outcome($true) -ne 'cancelled') { throw 'Cancellation lost' }
$stream.Observe('error',0,0);if ($stream.Outcome($false) -ne 'error') { throw 'Error lost' }
foreach ($qrAction in @('create','poll','image','consume','cancel')) {
 if ([CX_RAI.Services.DiagnosticPolicy]::Label('qr_' + $qrAction) -ne ('qr_' + $qrAction)) { throw "QR $qrAction diagnostic lost its fixed action" }
}
$chatSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$toolSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$compressSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ContextCompressionService.cs'))
if ($compressSource.Contains('LogToolEvent("context_compress_fallback", ex.Message)') -or [CX_RAI.Services.DiagnosticPolicy]::Label('context_compressed') -eq 'other') { throw 'Context compression diagnostics are unsafe or unclassified' }
if ($chatSource.Contains('LogStreamEvent("tool_pending_client", toolName +') -or $chatSource.Contains('LogStreamEvent("tool_result", toolName +') -or $toolSource.Contains('LogToolEvent("tool_call", name +') -or $toolSource.Contains('LogToolEvent("tool_result", name +') -or $toolSource.Contains('LogToolEvent("tools_rejected", "status="')) { throw 'Raw tool payload was concatenated for metadata logging' }
$auth = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AuthService.cs'))
if ($auth -match 'Debug\.WriteLine[^\r\n]*(ex\.Message|serverMessage|uri=)' -or $auth -match 'await (_httpClient|_qrHttpClient)\.SendAsync\(' -or $auth -match 'await _webSessionHttpClient\.SendRequestAsync\(') { throw 'Auth bypasses safe diagnostic transport or leaks raw debug fields' }
$apiHelper = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ApiRequestHelper.cs'))
if ($apiHelper -notmatch 'ex is OperationCanceledException \? "cancelled" : "error"') { throw 'Request cancellation must not be logged as generic failure' }
$transport = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/DiagnosticTransport.cs'))
if ($transport -match 'await .*TryRefresh|ApiRequestHelper\.Send|ReadAsStringAsync') { throw 'Auth diagnostics may not retry, refresh, or read bodies' }
Write-Host 'Diagnostic regression PASS: actual compiled canary sanitizer, useful IDs/model/metrics, hostile JSON/bounds, trusted API classification, stream outcomes, auth logging/transport safety contracts'

$script:scopeEvents = @()
$trace = [CX_RAI.Services.DiagnosticTrace]::new(); $trace.OperationId = $id
$scope = [CX_RAI.Services.DiagnosticStreamScope]::new($trace, [Threading.CancellationToken]::None, {
 param($action,$duration,$context,$metrics)
 $script:scopeEvents += @{ action=$action; model=$context.Model; values=$metrics }
})
$scope.ObserveLine('data: {"type":"model_info","model":"deepseek-flash"}')
$scope.ObserveLine('data: {"choices":[{"delta":{"content":"hello","reasoning_content":"think"}}],"usage":{"prompt_tokens":20,"completion_tokens":2,"prompt_tokens_details":{"cached_tokens":15}}}')
$scope.ObserveLine('data: [DONE]'); $scope.Dispose(); $scope.Dispose()
if ($script:scopeEvents.Count -ne 1 -or $script:scopeEvents[0].action -ne 'completed' -or $script:scopeEvents[0].model -ne 'deepseek-flash' -or $script:scopeEvents[0].values['cachedTokens'] -ne 15 -or $script:scopeEvents[0].values['contentChars'] -ne 5) { throw 'Real SSE/usage scope failed or duplicated final summary' }
$roundtrip = [CX_RAI.Services.DiagnosticRecord]::Sanitize([Newtonsoft.Json.Linq.JObject]::Parse($clean.ToString()))
if ($null -eq $roundtrip -or [string]$roundtrip['model'] -ne 'deepseek-flash') { throw 'JSONL date coercion dropped reloaded records' }
Write-Host 'Diagnostic stream scope PASS: actual SSE/upstream JSON/usage parsing, one final summary, canonical model and JSONL export roundtrip'

$script:turnClock = 0
$script:turnEvents = @()
$turn = [CX_RAI.Services.ChatTurnDiagnostics]::new('gpt-6.1-sol', {
 param($action,$duration,$context,$metrics)
 $script:turnEvents += @{ action=$action; duration=$duration; server=$context.ServerRequestId; operation=$context.OperationId; values=$metrics }
}, { $script:turnClock })
$script:turnClock=120; $turn.Prepared(); $turn.Prepared()
$responseTrace=[CX_RAI.Services.DiagnosticTrace]::new()
$responseTrace.OperationId=$turn.OperationId.ToString('D'); $responseTrace.ServerRequestId=$id
$script:turnClock=330; $turn.AttachResponse($responseTrace)
$script:turnClock=360; $turn.Received($true,$false)
$script:turnClock=400; $turn.Received($true,$false)
$script:turnClock=410; $turn.Visible($true)
$script:turnClock=800; $turn.Received($false,$true)
$script:turnClock=820; $turn.Visible($false)
$script:turnClock=900; $turn.Visible($false); $turn.Visible($true)
if ($script:turnEvents.Count -ne 7) { throw 'Turn milestones duplicated or lost' }
$last=$script:turnEvents[-1]
if ($last.server -ne $id -or $last.operation -ne $turn.OperationId.ToString('D')) { throw 'UI timings lost request correlation' }
foreach ($expected in @{firstRequestPreparedMs=120;firstReceivedReasoningMs=360;firstUiReasoningMs=410;reasoningUiDelayMs=50;firstReceivedContentMs=800;firstUiContentMs=820;contentUiDelayMs=20}.GetEnumerator()) {
 if ($last.values[$expected.Key] -ne $expected.Value) { throw "Wrong send-to-UI clock: $($expected.Key)" }
}
$record=[Newtonsoft.Json.Linq.JObject]::Parse('{"time":"2026-11-02T12:00:00Z","category":"chat_latency","action":"visible","firstRequestPreparedMs":120,"firstReceivedContentMs":800,"firstUiContentMs":820,"contentUiDelayMs":20,"firstUiReasoningMs":-1,"content":"PRIVATE-CANARY-email@example.invalid-token-message-file-url"}')
$safe=[CX_RAI.Services.DiagnosticRecord]::Sanitize($record)
if ($safe.ToString().Contains($canary) -or [string]$safe['category'] -ne 'chat_latency' -or [long]$safe['firstUiContentMs'] -ne 820 -or [long]$safe['firstUiReasoningMs'] -ne -1) { throw 'UI latency metadata was dropped or leaked payload' }
Write-Host 'Turn latency PASS: exact send/preparation/receive/UI timings, no duplicate milestones, response correlation and payload-free sanitization'
$script:activityEvents = @()
[CX_RAI.Services.DiagnosticStreamScope]::ActivityObserver = {
 param($action,$context,$fields,$control,$stage)
 $script:activityEvents += @{ action=$action; trace=$context; fields=$fields; control=$control; stage=$stage }
}
$activityTrace = [CX_RAI.Services.DiagnosticTrace]::new()
$activityTrace.SessionId = 'owned'
$activityScope = [CX_RAI.Services.DiagnosticStreamScope]::new($activityTrace, [Threading.CancellationToken]::None, { })
$activityScope.ObserveLine('data: {"type":"model_info","model":"gpt-6-luna","actualModel":"gpt-6-luna-2026","reasoningProfile":"high","content":"PRIVATE-BODY"}')
$activityScope.ObserveLine('data: {"type":"tool_status","tool":"read_skill","skill":"ponytail","status":"complete","result":"PRIVATE-RESULT"}')
$activityScope.Dispose()
if ($script:activityEvents.Count -ne 2 -or [string]$script:activityEvents[0].fields['actualModel'] -ne 'gpt-6-luna-2026' -or [string]$script:activityEvents[0].fields['actualReasoningProfile'] -ne 'high' -or $script:activityEvents[1].trace.SessionId -ne 'owned' -or [string]$script:activityEvents[1].fields['loadedSkills'][0] -ne 'ponytail') { throw 'Server activity lost model/effort/skill or conversation metadata' }
if (($script:activityEvents.fields | ForEach-Object { $_.ToString() }) -match 'PRIVATE-') { throw 'Activity observer retained response content or tool payloads' }
$script:activityEvents = @()
$usageTrace = [CX_RAI.Services.DiagnosticTrace]::new()
$usageScope = [CX_RAI.Services.DiagnosticStreamScope]::new($usageTrace, [Threading.CancellationToken]::None, { })
$usageScope.ObserveLine('data: {"model":"gpt-6-luna","usage":{"input_tokens":12000,"output_tokens":50,"input_tokens_details":{"cached_tokens":4000,"cache_write_tokens":7000,"cache_write_tokens_details":{"ttl_30m_tokens":5000,"ttl_12h_tokens":2000}},"total_cost":0.25,"currency":"USD","private":"PRIVATE-CANARY"}}')
$usageScope.Dispose(); $usageScope.Dispose()
$billed = $script:activityEvents | Where-Object { $_.action -eq 'token_usage' }
if (@($billed).Count -ne 1 -or [long]$billed.fields['tokenUsage']['cacheWrite12hTokens'] -ne 2000 -or [long]$billed.fields['tokenUsage']['cacheReadTokens'] -ne 4000 -or [decimal]$billed.fields['tokenUsage']['reportedCost'] -ne 0.25 -or $billed.fields.ToString().Contains('PRIVATE-CANARY')) { throw 'Compiled native usage lost billed cache lifetime counters or retained arbitrary fields' }
[CX_RAI.Services.DiagnosticStreamScope]::ActivityObserver = $null
Write-Host 'User activity scope PASS: compiled model/effort/skill events retain their conversation trace without response or tool bodies'
