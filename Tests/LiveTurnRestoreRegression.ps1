$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$vs=& "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json=Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work=Join-Path $env:TEMP ('cxrai-live-turn-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item -LiteralPath $json -Destination $work
$sources=@('Tests/LiveTurnRestoreHarness.cs','CX RAI/Views/ChatPage.LiveTurns.cs','CX RAI/Views/ChatPage.StreamOwnership.cs','CX RAI/Services/ToolActivityState.cs','CX RAI/Services/ChatPresentationPolicy.cs','CX RAI/Services/ResearchProgressState.cs','CX RAI/Services/StreamTextReveal.cs') | ForEach-Object {Join-Path $root $_}
& $csc /nologo /warn:0 /target:exe "/r:$json" "/out:$work/live.exe" @sources
if($LASTEXITCODE){throw 'Live-turn production harness did not compile'}
& "$work/live.exe"
if($LASTEXITCODE){throw 'Live-turn restoration regressed'}
