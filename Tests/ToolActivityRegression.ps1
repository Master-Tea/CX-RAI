param([switch]$VerifyMutations)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$sourcePath=Join-Path $root 'CX RAI/Services/ToolActivityState.cs'
$source=[IO.File]::ReadAllText($sourcePath)
$view=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$groups=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ToolActivities.cs'))
$live=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.LiveTurns.cs'))
$service=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$engine=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
$prompt=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/PromptPolicy.cs'))
$roundSignal=$engine.IndexOf('deltaCallback?.Invoke(null, "tool_round")', [StringComparison]::Ordinal)
$roundStatus=$engine.IndexOf('rai_tool_round_status', [StringComparison]::Ordinal)
if (!$source.Contains('minimumFinalMarkerOffset = contentLength') -or !$prompt.Contains('只给一次') -or
    $prompt.Contains('[RAI_FINAL]') -or $roundSignal -lt 0 -or $roundStatus -lt $roundSignal -or
    !$service.Contains('if (kind == "tool_round")') -or !$service.Contains('Type = "tool_round"')) {
 throw 'Only text emitted after the ninth completed tool batch can become a separate final summary'
}
foreach ($contract in @('chatEvent.Type == "search_status"','_toolActivities.RecordSearch(chatEvent.Status, chatEvent.Query','_toolActivities.RecordSearchSources(chatEvent.Sources)','if (activity != null || chatEvent.Type == "stream_warning" || chatEvent.Type == "stream_retry")','ChatPresentationPolicy.ToolLabel(activity.Tool)')) {
 if (!$view.Contains($contract)) { throw "Search tool lost streaming/history UI integration: $contract" }
}
foreach ($contract in @('AppendToolRow(ConversationRowsHost, ref group, activity, expanded)', 'AppendToolRow(_streamActivityPanel, ref _streamToolGroup, activity, _expandedStreamToolGroups)', 'RememberExpandedToolGroups(assistantMessage)', 'SetAssistantColumnWidth(wrapper)', 'SetAssistantColumnWidth(_streamActivityPanel)', 'MessagePanel.SizeChanged += UpdateAssistantColumnWidths')) {
 if (!$view.Contains($contract)) { throw "Missing aligned, grouped, durable tool UI integration: $contract" }
}
foreach ($contract in @('UiText.T("参数")', 'UiText.T("结果")', 'UiText.T("状态")', 'GetSkillDisplayNameCached(key)', 'bool expanded = expandedGroups.Contains(firstId)', 'Visibility = expanded ? Visibility.Visible : Visibility.Collapsed', 'if (group.Expanded) expandedGroups.Add(firstId); else expandedGroups.Remove(firstId);', 'SetToolActivityExpanded(group.Rows, group.Expanded)', 'column.HorizontalAlignment = HorizontalAlignment.Left', 'column.MaxWidth = 600')) {
 if (!$groups.Contains($contract)) { throw "Missing tool detail or grouping behavior: $contract" }
}
$xaml=[xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$style=$xaml.SelectSingleNode('//*[local-name()="Style" and @*[local-name()="Key"]="ToolActivityButtonStyle"]')
if (!$style -or $style.SelectNodes('.//*[local-name()="Border" and @Margin="0"]').Count -ne 2) { throw 'Tool hover/press surface must cover the full button without inset margins' }
foreach ($contract in @('ToolActivityButtonStyle','TimeSpan.FromMilliseconds(1500)','TimeSpan.FromMilliseconds(180)','AnimationsEnabled','ReferenceEquals(state.Animation, animation)','element.Loaded -= state.Loaded','element.Unloaded -= state.Unloaded','BeginActivityEntrance(group.Root)')) {
 if (!$groups.Contains($contract)) { throw "Missing nonblocking, reversible activity animation: $contract" }
}
if (!$view.Contains('BeginActivityEntrance(_currentAiContainer)') -or !$view.Contains('CompleteActivityEntrance(_currentAiContainer)') -or !$view.Contains('BeginActivityEntrance(card)')) { throw 'Thinking/tool entrances and early-answer cancellation must use the shared presentation path' }
if ($groups -match 'Task\.Delay|Thread\.Sleep|async |await ') { throw 'Activity animations must not wait or delay tool execution' }
if (!$service.Contains('await RestoreToolHistoryAsync(scope, sessionId, messages)') -or !$service.Contains('SaveToolHistoryAsync(scope, sessionId, messages)') -or !$service.Contains('ToolHistory.Value.DeleteAsync(scope, sessionId)')) { throw 'Tool details must survive server reload/cache eviction and be removed with the conversation' }
foreach ($contract in @('PublishClientToolResult(streamId, chatEvent, resultJson)', 'Parameters = pending.Parameters, ToolResult = result', 'ToolCallId = toolCallId', 'Parameters = args == null ? null : new JValue(args)', 'ToolResult = result == null ? null : new JValue(result)')) {
 if (!$service.Contains($contract)) { throw "Local/server tool paths lost parameters, results or correlation: $contract" }
}
if (!$engine.Contains('CurrentCallId = callId;') -or !$engine.Contains('return skillResult;') -or !$engine.Contains('return listed;')) { throw 'Custom API tool correlation/skill detail missing' }
if ($engine.Contains('_terminalProgressReported') -or !$engine.Contains('ReportToolProgress(FallbackToolStatus(result), name, SummarizeArgs(name, args), argsJson, result);') -or !$engine.Contains('return installed;')) { throw 'Every tool return must publish exactly one correlated terminal result' }
if (!$view.Contains('RenderSavedToolActivities(msg);') -or !$view.Contains('ProcessTrace = CaptureToolActivities()') -or !$live.Contains('AppendToolRow(_streamActivityPanel, ref _streamToolGroup, activity, _expandedStreamToolGroups)')) { throw 'New, observed and saved replies must share tool grouping without changing captured history' }
$record=$view.IndexOf('_toolActivities.Record(chatEvent.Tool, chatEvent.ToolCallId')
$away=$view.IndexOf('if (_isNavigatedAway) return;', $record)
if ($record -lt 0 -or $away -lt $record) { throw 'Background tool events must persist before leaving the UI path' }
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json=Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
if (-not (Test-Path -LiteralPath $json)) { throw 'Actual production Newtonsoft.Json dependency missing' }
$work=Join-Path ([IO.Path]::GetTempPath()) ('cx-tool-activity-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$begin=$groups.IndexOf('        private sealed class ToolDisclosure')
$end=$groups.IndexOf('        private ToolActivityGroup CreateToolActivityGroup', $begin)
if ($begin -lt 0 -or $end -le $begin) { throw 'Production activity animation extraction failed' }
$animation=$groups.Substring($begin,$end-$begin)
$animationTemplate=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ActivityAnimationHarness.cs'))
function Execute-Animation([string]$name,[string]$code,[bool]$expected) {
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
 [IO.File]::WriteAllText($path,$animationTemplate.Replace('/*PRODUCTION_ANIMATION_METHODS*/',$code),[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" $path
 if ($LASTEXITCODE) { throw "Activity animation harness compile failed: $name" }
 try {$ErrorActionPreference='Continue';$result=& $exe 2>&1;$exit=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if (($exit -eq 0) -ne $expected) { throw "Activity animation case failed: $name`n$result" }
 if ($expected) {$result} else {"PASS: caught animation mutation $name"}
}
Execute-Animation 'animation-production' $animation $true
if ($VerifyMutations) {
 foreach($mutation in @(
  @('wrong-entrance-duration','TimeSpan.FromMilliseconds(1500)','TimeSpan.FromMilliseconds(500)'),
  @('stale-disclosure-completion','if (!ReferenceEquals(state.Animation, animation)) return;',''),
  @('late-loaded-after-answer','element.Loaded -= state.Loaded;',''),
  @('ignore-reduced-motion','if (!ToolActivityAnimationsEnabled()) return;','')
 )) {
  $changed=$animation.Replace($mutation[1],$mutation[2]);if($changed -ceq $animation){throw "Animation mutation anchor missing: $($mutation[0])"}
  if ($mutation[0] -eq 'late-loaded-after-answer') { $changed=$changed.Replace('if (!_activityEntrances.TryGetValue(element, out ActivityEntrance current) || !ReferenceEquals(current, state)) return;','') }
  Execute-Animation $mutation[0] $changed $false
 }
}
function Execute([string]$name,[string]$path,[bool]$expected) {
 $exe=Join-Path $work ($name+'.exe')
 & $csc /nologo /target:exe "/out:$exe" "/r:$json" (Join-Path $PSScriptRoot 'ToolActivityHarness.cs') (Join-Path $root 'CX RAI/Services/ChatPresentationPolicy.cs') (Join-Path $root 'CX RAI/Services/ToolActivityArchive.cs') $path
 if ($LASTEXITCODE) { throw "Tool history harness compile failed: $name" }
 try {$ErrorActionPreference='Continue';$result=& $exe 2>&1;$code=$LASTEXITCODE} finally {$ErrorActionPreference='Stop'}
 if (($code -eq 0) -ne $expected) { throw "Tool history case $name failed: $result" }
 if ($expected) { $result } else { "PASS: caught tool history mutation $name" }
}
Execute 'production' $sourcePath $true
if ($VerifyMutations) {
 foreach ($mutation in @(
  @('missing-server-tools','var tools = trace["tools"] as JArray;','var tools = trace["wrong"] as JArray;'),
  @('terminal-regression','if (Terminal(row.Status) && !Terminal(status)) return row;',''),
  @('ambiguous-call','if (outstanding.Count == 1) row = outstanding[0];','if (outstanding.Count > 0) row = outstanding[0];'),
  @('unbounded-rows','private const int Limit = 64;','private const int Limit = 100;'),
  @('false-history-progress','Terminal(row.Status) ? row.Status : "unrecorded"','row.Status')
 )) {
  $changed=$source.Replace($mutation[1],$mutation[2]); if ($changed -ceq $source) { throw "Missing mutation anchor: $($mutation[0])" }
  if ($mutation[0] -eq 'false-history-progress') { $changed=$changed.Replace('Terminal(status) ? status : "unrecorded"','status') }
  $path=Join-Path $work ($mutation[0]+'.cs'); [IO.File]::WriteAllText($path,$changed,[Text.UTF8Encoding]::new($false))
  Execute $mutation[0] $path $false
 }
}
'LIMIT: production JSON parser and state machine; installed tool cards still require native acceptance.'
