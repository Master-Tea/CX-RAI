param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-agent-regression-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$sources = @('SkillModePolicy','OpenCodeEdit','PromptCachePolicy') | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" }
$exe = Join-Path $work 'agent.exe'
& $csc /nologo /target:exe "/out:$exe" "/reference:$json" $sources (Join-Path $root 'Tests/AgentModeHarness.cs')
if ($LASTEXITCODE) { throw 'Agent policy compilation failed' }
& $exe
if ($LASTEXITCODE) { throw 'Agent policy regression failed' }
$metadata = Get-ChildItem -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata') -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Windows.winmd')) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$metadata) { throw 'Windows SDK union metadata is required for real file-tool regression' }
$fileExe = Join-Path $work 'files.exe'
$framework = Join-Path $env:windir 'Microsoft.NET/Framework/v4.0.30319'
& $csc /nologo /target:exe "/out:$fileExe" "/reference:$json" "/reference:$(Join-Path $metadata.FullName 'Windows.winmd')" `
    "/reference:$(Join-Path $framework 'System.Runtime.WindowsRuntime.dll')" `
    "/reference:$(Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8/Facades/System.Runtime.dll')" `
    (Join-Path $root 'CX RAI/Services/AgentFileTools.cs') (Join-Path $root 'CX RAI/Services/PromptPolicy.cs') (Join-Path $root 'CX RAI/Services/OpenCodeEdit.cs') (Join-Path $root 'Tests/AgentFileToolsHarness.cs')
if ($LASTEXITCODE) { throw 'Agent file-tool compilation failed' }
$fixture = Join-Path $work 'workspace'
[void][IO.Directory]::CreateDirectory($fixture)
& $fileExe $fixture
if ($LASTEXITCODE) { throw 'Real Windows.Storage agent file-tool regression failed' }
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$menus = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$engine = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
if (!$menus.Contains('CreateComposerAction("agent_mode"') -or
    !$menus.Contains('_composerAgentAction = CreateComposerAction(') -or
    !$menus.Contains('actions.Children.Add(_composerAgentAction)') -or
    !$menus.Contains('SetDesktopMenuSelected(_composerAgentAction, _workingDirectoryEnabled)') -or
    $menus.Contains('Wait for agent')) { throw 'Agent mode must be a native row in + without a separate work surface' }
foreach ($contract in @('client_agent_mode = agentMode', '_agentModeStreams[streamId] = true', 'toolName == "enable_agent_mode"')) {
    if (!$chat.Contains($contract)) { throw "Missing Agent request/activation integration: $contract" }
}
foreach ($contract in @('Tool("enable_agent_mode"', '_agentMode = true', 'BuildRequestContextAsync(null, cancellationToken, true)', 'AgentFileTools.Definitions()')) {
    if (!$engine.Contains($contract)) { throw "Missing Agent loop integration: $contract" }
}
if ($page.Contains('已自动关闭本地电脑') -or $page.Contains('_desktopLocalComputerMenuButton')) { throw 'Old mode placement or thinking exclusion remains' }
'LIMIT: these executable policy checks and source contracts do not replace installed Windows folder-picker and live model acceptance.'
