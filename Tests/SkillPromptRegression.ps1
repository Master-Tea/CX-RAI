param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { [IO.File]::ReadAllText((Join-Path $root $path)) }
$policy = Read 'CX RAI/Services/SkillPromptPolicy.cs'
$chat = Read 'CX RAI/Services/ChatService.cs'
$engine = Read 'CX RAI/Services/ToolCallEngine.cs'
$compression = Read 'CX RAI/Services/ContextCompressionService.cs'
foreach ($contract in @('messages = SkillPromptPolicy.PrepareHistory(messages)', 'client_skills = skillContext', 'SkillPromptPolicy.SelectedContext', 'PromptPolicy.WithoutSkillSelection', 'selectedSkillAnchor: selectedAnchor', 'ToolCallEngine.IsSkillTool(toolName)')) {
    if (-not $chat.Contains($contract)) { throw "Skill request integration missing: $contract" }
}
if (-not $engine.Contains('new SkillReadSession(allMessages, selectedSkills, selectedSkillAnchor)')) { throw 'Read deduplication must use actual live request contents' }
if (-not $engine.Contains('args.Value<int?>("offset")')) { throw 'Skill tool must support continuation offsets' }
if (-not $compression.Contains('SkillPromptPolicy.PrepareHistory(messages)')) { throw 'Summarization must not pay for old skill bodies' }
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path ([IO.Path]::GetTempPath()) ('cx-skill-prompt-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
function Execute([string]$name, [string]$source, [bool]$expected) {
    $file = Join-Path $work ($name + '.cs')
    [IO.File]::WriteAllText($file, $source, [Text.UTF8Encoding]::new($false))
    $exe = Join-Path $work ($name + '.exe')
    & $csc /nologo /target:exe "/out:$exe" "/r:$json" (Join-Path $PSScriptRoot 'SkillPromptHarness.cs') (Join-Path $root 'CX RAI/Services/SkillMentionPolicy.cs') $file
    if ($LASTEXITCODE -ne 0) { throw "Skill prompt compile failed: $name" }
    try { $ErrorActionPreference='Continue'; $output = & $exe 2>&1; $code=$LASTEXITCODE } finally { $ErrorActionPreference='Stop' }
    if (($code -eq 0) -ne $expected) { throw "Unexpected skill prompt result: $name $output" }
    if ($expected) { $output } else { "PASS: rejected skill prompt mutation $name" }
}
Execute 'production' $policy $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('unbounded-catalog', 'entries.ToString(Formatting.None).Length > MaxCatalogChars', 'false'),
        @('history-body-replay', 'Content = CompactResult(message.Content)', 'Content = message.Content'),
        @('duplicate-body-read', 'if (loaded == null)', 'if (true)'),
        @('stale-body-cache', '_messages.Contains(_selectedAnchor)', 'true'),
        @('disabled-catalog', 'skill != null && skill.IsEnabled &&', 'skill != null &&')
    )) {
        $changed=$policy.Replace($mutation[1],$mutation[2])
        if ($changed -ceq $policy) { throw "Missing mutation anchor: $($mutation[0])" }
        Execute $mutation[0] $changed $false
    }
}
'LIMIT: character budgets and mock/request policy are not exact billed tokens, cache usage, model adherence or installed UI acceptance.'
