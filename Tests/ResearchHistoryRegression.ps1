$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$stateSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ResearchProgressState.cs')
$chatSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatService.cs')
$chatSource = $chatSource.Replace("`r`n", "`n")
$pageSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
$policy = [regex]::Match($chatSource, '(?s)    public static class ResearchHistoryPolicy\s*\{.*?\n    \}\n\n    /// <summary>assistant tool_calls').Value
if (-not $policy) { throw 'Research merge policy not found' }
$policy = $policy.Substring(0, $policy.LastIndexOf('    /// <summary>assistant tool_calls'))
$stubs = @'
namespace CX_RAI.Services {
    public sealed class ResearchOptions { public static string Label(string id) { return id ?? ""; } }
    public sealed class ChatMessage {
        public string Id, Role, Content;
        public ResearchProgressRecord ResearchProgress;
        public Newtonsoft.Json.Linq.JToken ProcessTrace;
    }
}
'@
$jsonAssembly = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Add-Type -Path $jsonAssembly
Add-Type -ReferencedAssemblies @($jsonAssembly) -TypeDefinition ("using Newtonsoft.Json; using Newtonsoft.Json.Linq; using System.IO;" + [Environment]::NewLine + $stateSource + "
" + $stubs + "
namespace CX_RAI.Services {
" + $policy + "
}") -ErrorAction Stop
$update = [CX_RAI.Services.ResearchProgressUpdate]::new()
$state = [CX_RAI.Services.ResearchProgressState]::new()
if ($state.Capture() -ne $null) { throw 'Legacy/no-event turn fabricated a trace' }
$update.Type = 'agent_plan'; $update.MasterModel = 'flash'; $update.SelectedModels = [string[]]@('flash'); $state.Apply($update)
$update = [CX_RAI.Services.ResearchProgressUpdate]::new()
$update.Type = 'agent_draft_delta'; $update.StepId = 'worker'; $update.Role = 'worker'; $update.Content = 'one'; $state.Apply($update)
$update.Content = '-two'; $state.Apply($update)
$state.Finish($false)
$record = $state.Capture()
if ($record.Steps.Length -ne 1 -or $record.Steps[0].Content -ne 'one-two' -or $record.Steps[0].Status -ne 'stopped') { throw 'Interrupted process snapshot incomplete' }
$record.Steps[0].Content = 'changed'
if ($state.Snapshot()[0].Content -ne 'one-two') { throw 'Snapshot must be detached from live state' }
$record.Steps[0].Content = 'x' * 50000
$bounded = [CX_RAI.Services.ResearchProgressState]::Bounded($record)
if ($bounded.Steps[0].Content.Length -ne 12000) { throw 'Saved trace replay not bounded' }
function New-Turn([string]$id, [string]$content, $trace) {
    $turn = [CX_RAI.Services.ChatMessage]::new()
    $turn.Id = $id; $turn.Role = 'user'; $turn.Content = $content; $turn.ResearchProgress = $trace
    return $turn
}
$cached = [CX_RAI.Services.ChatMessage[]]@((New-Turn '1' 'same' $null), (New-Turn '2' 'same' $record))
$server = [CX_RAI.Services.ChatMessage[]]@((New-Turn '1' 'same' $null), (New-Turn '2' 'same' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($server, $cached)
if ($server[0].ResearchProgress -ne $null -or $server[1].ResearchProgress.Steps[0].Content.Length -ne 12000) { throw 'Matching server turn did not retain bounded local research' }
$wrongId = [CX_RAI.Services.ChatMessage[]]@((New-Turn '1' 'same' $null), (New-Turn '3' 'same' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($wrongId, $cached)
if ($wrongId[1].ResearchProgress -ne $null) { throw 'Metadata crossed edited/foreign turn id' }
$subset = [CX_RAI.Services.ChatMessage[]]@((New-Turn $null 'same' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($subset, $cached)
if ($subset[0].ResearchProgress -ne $null) { throw 'Ambiguous partial history fabricated a trace' }
$noIds = [CX_RAI.Services.ChatMessage[]]@((New-Turn $null 'same' $null), (New-Turn $null 'same' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($noIds, $cached)
if ($noIds[0].ResearchProgress -ne $null -or $noIds[1].ResearchProgress -ne $null) { throw 'Ambiguous duplicate prompts without IDs must not reuse a trace' }
$uniqueCached = [CX_RAI.Services.ChatMessage[]]@((New-Turn $null 'first' $record), (New-Turn $null 'second' $null))
$uniqueServer = [CX_RAI.Services.ChatMessage[]]@((New-Turn '101' 'first' $null), (New-Turn '102' 'second' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($uniqueServer, $uniqueCached)
if ($uniqueServer[0].ResearchProgress -eq $null) { throw 'Unambiguous legacy fallback lost' }
$reordered = [CX_RAI.Services.ChatMessage[]]@((New-Turn $null 'second' $null), (New-Turn $null 'first' $null))
[CX_RAI.Services.ResearchHistoryPolicy]::MergeHistory($reordered, $uniqueCached)
if ($reordered[1].ResearchProgress -ne $null) { throw 'Reordered history must not inherit local trace' }
$traceJson = @'
{
  "version": 1, "mode": "research_debate", "researchMode": "deep", "discussionRounds": 1,
  "consensusReached": true,
  "plan": {"type":"agent_plan","mode":"research_chat_debate","masterModel":"deepseek-flash","selectedModels":["deepseek-flash"],"discussionRounds":2},
  "tasks": [{"stepId":"research-flash","taskId":1,"role":"flash","status":"done","detail":"task","durationMs":120}],
  "statuses": [{"type":"agent_status","scope":"stage","stepId":"research-flash","taskId":1,"role":"flash","status":"done","detail":"completed","ts":1790000000000}],
  "drafts": [{"type":"agent_draft","taskId":1,"stepId":"research-flash","role":"flash","round":1,"speech":true,"summary":"final speech","content":"final speech"}],
  "metrics": {"type":"agent_metrics","discussionRounds":1},
  "discussion": {"mode":"research_chat_debate","rounds":[],"speeches":[],"initialResults":[],"userInterjections":[],"consensusReached":true,"masterDecisionReason":"done","master":null},
  "agentEvents": [{"type":"agent_plan","ts":1790000000000}],
  "draftDeltas": [{"type":"agent_draft_delta","stepId":"research-flash","role":"flash","round":1,"reset":true,"delta":"first","ts":1790000000001}],
  "trace": [{"kind":"agent_status","text":"completed","ts":1790000000002}],
  "tools": [], "flowSegments": [], "savedAt": "2026-09-29T00:00:00.000Z", "prompt_context": null
}
'@
$fromString = [CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace([Newtonsoft.Json.Linq.JValue]::new($traceJson))
$fromObject = [CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace([Newtonsoft.Json.Linq.JObject]::Parse($traceJson))
if ($fromString.Steps[0].Content -ne 'final speech' -or $fromObject.Steps[0].Content -ne 'final speech' -or $fromObject.Steps[0].Status -ne 'done') { throw 'Server string/object replay failed' }
$oversize = [Newtonsoft.Json.Linq.JValue]::new('x' * (2 * 1024 * 1024 + 1))
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace($oversize) -ne $null) { throw 'Oversize trace accepted' }
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace([Newtonsoft.Json.Linq.JValue]::new('{bad')) -ne $null) { throw 'Invalid JSON accepted' }
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace([Newtonsoft.Json.Linq.JValue]::new($traceJson + '{}')) -ne $null) { throw 'Trailing JSON accepted' }
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace([Newtonsoft.Json.Linq.JObject]::Parse('{"mode":"agent","tasks":[{"role":"agent"}]}')) -ne $null) { throw 'Non-research trace accepted' }
$assistant = New-Turn 'reply' 'final answer' $null; $assistant.Role = 'assistant'; $assistant.ProcessTrace = [Newtonsoft.Json.Linq.JObject]::Parse($traceJson)
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace($assistant.ProcessTrace) -eq $null) { throw 'Assistant history trace missing' }
$assistant.ProcessTrace = [Newtonsoft.Json.Linq.JValue]::new($traceJson)
if ([CX_RAI.Services.ResearchHistoryPolicy]::FromServerTrace($assistant.ProcessTrace) -eq $null) { throw 'String history trace missing' }
foreach ($guard in @('cx_research_progress', 'ResearchHistoryPolicy.MergeHistory(messages, cached)', 'var result = SessionMessageCache.CloneMessages(messages)')) {
    if (-not $chatSource.Contains($guard)) { throw "Missing cache/server path: $guard" }
}
$cacheSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ChatService.SessionCache.cs')
foreach ($guard in @('cache.TryStore(expected, messages, retainInMemory, out accepted, out snapshot)', 'return cache.PersistAsync(accepted, snapshot)')) {
    if (-not $cacheSource.Contains($guard)) { throw "Missing scoped snapshot metadata path: $guard" }
}
foreach ($guard in @('RenderSavedResearchProgress(msg.ResearchProgress)', 'ResearchHistoryPolicy.FromServerTrace(following.ProcessTrace) != null', 'if (!hasServerTrace) RenderSavedResearchProgress(msg.ResearchProgress)', 'RenderSavedResearchProgress(ResearchHistoryPolicy.FromServerTrace(msg.ProcessTrace))', '_researchProgress.Finish(completed)', 'researchRecord = _researchProgress.Capture()', 'originatingTurn.ResearchProgress = researchRecord', 'if (!completed || !string.IsNullOrEmpty(aiContent) || researchRecord != null)')) {
    if (-not $pageSource.Contains($guard)) { throw "Missing native save/replay path: $guard" }
}
if ($pageSource -notmatch '(?s)if \(!completed \|\| !string.IsNullOrEmpty\(aiContent\) \|\| researchRecord != null\)\s*\{\s*try \{ await SaveCurrentMessagesAsync\(\); \}') {
    throw 'Completed research and interrupted/no-answer streams must share the actual save path.'
}
$payload = $chatSource.Substring($chatSource.IndexOf('var requestBody = new', $chatSource.IndexOf('public async Task SendMessageAsync')), 1600)
if ($payload.Contains('ResearchProgress') -or $payload.Contains('ProcessTrace') -or $payload.Contains('process_trace')) { throw 'Research metadata entered official model request' }
$customPayload = $chatSource.Substring($chatSource.IndexOf('var requestMessages = new List<JObject>()'), 4500)
if ($customPayload.Contains('ProcessTrace') -or $customPayload.Contains('process_trace') -or $customPayload.Contains('ResearchProgress')) { throw 'Research metadata entered custom model request' }
$compressionSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ContextCompressionService.cs')
$transcriptStart = $compressionSource.IndexOf('private static string BuildTranscript(')
if ($transcriptStart -lt 0) { throw 'Compression transcript path missing' }
$transcript = $compressionSource.Substring($transcriptStart, [Math]::Min(3700, $compressionSource.Length - $transcriptStart))
if ($transcript.Contains('ProcessTrace') -or $transcript.Contains('ResearchProgress') -or $transcript.Contains('process_trace')) { throw 'Research metadata entered compression transcript' }
$toolSource = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ToolCallEngine.cs')
if ($toolSource.Contains('ProcessTrace') -or $toolSource.Contains('process_trace') -or $toolSource.Contains('ResearchProgress')) { throw 'Research metadata reached ToolCallEngine' }
'PASS: bounded server string/object research replay, invalid/oversize/legacy filtering, duplicate suppression, native fallback and request isolation.'
'Not covered: live cross-device account round-trip or a real Windows UI session.'
