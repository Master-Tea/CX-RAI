param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$engine = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$view = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
function Block([string]$source, [int]$start) {
    $masked = [regex]::Replace($source, '(?s)//[^\r\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''', [Text.RegularExpressions.MatchEvaluator]{param($m) ' ' * $m.Length})
    $open = $masked.IndexOf('{', $start); $depth = 1; $end = $open + 1
    while ($depth -gt 0 -and $end -lt $masked.Length) {
        if ($masked[$end] -eq '{') { $depth++ }
        if ($masked[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($open -lt 0 -or $depth) { throw 'Unbalanced production block' }
    $source.Substring($start, $end - $start)
}
function Method([string]$source, [string]$name) {
    $match = [regex]::Match($source, '(?m)^\s*(?:private|internal|public) [^\r\n;=]*\b' + [regex]::Escape($name) + '\s*\(')
    if (!$match.Success) { throw "Missing production method: $name" }
    Block $source $match.Index
}
$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ToolStreamFailureHarness.cs'))
$methods = @('RunAsync','AppendInterjections','ReadStreamRoundAsync','ParseChunk','NormalizeToolArguments','GetFirstText','GetText','ExtractApiErrorMessage','BuildToolSignature','CapToolResult','ExecuteToolAsync','FallbackToolStatus') | ForEach-Object { Method $engine $_ }
$types = @('ToolApiException','ToolCallAccumulator','ToolCallInfo','StreamRoundResult','ConversationResult') | ForEach-Object {
    $match = [regex]::Match($engine, '(?:private|public) sealed class ' + $_ + '\b')
    if (!$match.Success) { throw "Missing production type: $_" }
    Block $engine $match.Index
}
$template = $template.Replace('__ENGINE__', ($methods + $types -join "`n"))
$pumpStart = $chat.IndexOf('using (var streamDiagnostic = DiagnosticLog.Stream(diagnosticTrace, ct))', $chat.IndexOf('public async Task SendMessageAsync'))
if ($pumpStart -lt 0) { throw 'Missing production official stream pump' }
$template = $template.Replace('__PUMP__', (Block $chat $pumpStart))
$template = $template.Replace('__READ_LINE__', (Method $chat 'ReadSseLineAsync'))
$template = $template.Replace('__WITH_CONTEXT__', (Method $chat 'WithUserContext'))
$historyFilter = [regex]::Match($chat, 'messages = messages\.Where\(m => m != null && !\(m\.IsInterrupted[\s\S]*?;')
if (!$historyFilter.Success) { throw 'Missing production history filter' }
$template = $template.Replace('__HISTORY_FILTER__', $historyFilter.Value)
$send = Method $chat 'SendMessageAsync'
$catchStart = $send.LastIndexOf('            catch (OperationCanceledException)')
$catchEnd = $send.IndexOf('            finally', $catchStart)
if ($catchStart -lt 0 -or $catchEnd -lt $catchStart) { throw 'Missing production stream completion/error handlers' }
$template = $template.Replace('__CATCH__', $send.Substring($catchStart, $catchEnd - $catchStart))
$template = $template.Replace('__EXECUTE_PENDING__', (Method $chat 'ExecutePendingClientToolAsync'))
$template = $template.Replace('__POST__', (Method $chat 'PostAgentToolResultAsync'))
$template = $template.Replace('__BOUND__', ((Method $chat 'BoundClientToolResult') + "`n" + (Method $chat 'BoundClientToolValue')))
$template = $template.Replace('__DELIVER__', (Method $chat 'PostClientToolResultAsync'))
$exceptionStart = $chat.IndexOf('private sealed class ClientToolDeliveryException')
$template = $template.Replace('__DELIVERY_EXCEPTION__', (Block $chat $exceptionStart))
$template = $template.Replace('__NOTIFY__', (Method $chat 'NotifyStreamError'))
$template = $template.Replace('__ERROR__', (Method $view 'ChatService_OnError'))
$complete = Method $view 'ChatService_OnStreamCompleted'
$guardStart = $complete.IndexOf('                if (!_isStreaming || streamId != _activeStreamId || _finalizingStreamId == streamId)')
$guardEnd = $complete.IndexOf('                try', $guardStart)
$template = $template.Replace('__COMPLETE_GUARD__', $complete.Substring($guardStart, $guardEnd - $guardStart))
$snapshotStart = $complete.IndexOf('                string aiContent;')
$snapshotEnd = $complete.IndexOf('                if (completed)' + [Environment]::NewLine, $snapshotStart)
$template = $template.Replace('__SNAPSHOT__', $complete.Substring($snapshotStart, $snapshotEnd - $snapshotStart))
$persistStart = $complete.IndexOf('                // Reasoning without a final answer')
$persistEnd = $complete.IndexOf('                lock (_streamContentLock)', $persistStart)
if (@($guardStart,$guardEnd,$snapshotStart,$snapshotEnd,$persistStart,$persistEnd) | Where-Object { $_ -lt 0 }) { throw 'Production completion test anchor moved' }
$template = $template.Replace('__PERSIST__', $complete.Substring($persistStart, $persistEnd - $persistStart))
if (!$view.Contains('if (!hasContent && string.IsNullOrWhiteSpace(error)) return;') -or !$view.Contains('Visibility = hasContent ? Visibility.Visible : Visibility.Collapsed')) { throw 'Blank assistant bubble guard missing' }
if (!(Method $chat 'HandlePendingClientToolAsync').Contains('catch (ClientToolDeliveryException) { throw; }')) { throw 'Failed delivery must not be converted into an execution error and posted twice' }
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-tool-stream-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination $work
$source = Join-Path $work 'Harness.cs'
[IO.File]::WriteAllText($source, $template, [Text.UTF8Encoding]::new($false))
$exe = Join-Path $work 'Harness.exe'
$production = @('SseLineReader','ResumableChatReader','TaskCancellation','ToolActivityState','ChatPresentationPolicy') | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" }
& $csc /nologo /nowarn:0649,0414 /target:exe /r:System.Net.Http.dll "/r:$json" "/out:$exe" $source (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') $production
if ($LASTEXITCODE) { throw "Production tool stream harness compile failed: $source" }
& $exe
if ($LASTEXITCODE) { throw "Production tool stream regression failed: $source" }
