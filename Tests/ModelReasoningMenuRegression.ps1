param([switch]$VerifyMutations)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$controls=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ModelControls.cs'))
$menus=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
$page=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
foreach($contract in @('_composerModelFlyout = new MenuFlyout','CreateModelReasoningMenu(model, GetModelDisplayName(model))','back.Icon = new SymbolIcon(Symbol.Back)')){if(!$menus.Contains($contract)){throw "Native model menu integration missing: $contract"}}
if($controls -match 'new Popup|Storyboard|Task.Delay|thinkingHoverTimer' -or $page.Contains('CreateDesktopMenuButton("thinking_toggle"')){throw 'Model reasoning must use native submenu arrows/transitions without a standalone toggle'}
if(!$page.Contains('if (choice != null) ApplyModelReasoningChoice(choice);') -or !$page.Contains('if (choice != null && !IsModelReasoningChoiceSupported(choice)) return;')){throw 'Explicit model selection lost capability validation or the selected tier'}
$start=$controls.IndexOf('        private sealed class ModelReasoningChoice')
$end=$controls.IndexOf('        private void SynchronizeRuntimeModels()', $start)
if($start -lt 0 -or $end -le $start){throw 'Production model menu extraction moved'}
$methods=$controls.Substring($start,$end-$start)
$harness=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ModelReasoningMenuHarness.cs'))
$vs=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json=Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work=Join-Path $env:TEMP ('cx-model-submenu-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
function Execute([string]$name,[string]$source,[bool]$expected){
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
 [IO.File]::WriteAllText($path,$harness.Replace('/*PRODUCTION_MODEL_REASONING_METHODS*/',$source),[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" /r:System.Net.Http.dll "/r:$json" $path (Join-Path $root 'CX RAI/Services/RuntimeModelCatalog.cs')
 if($LASTEXITCODE){throw "Model submenu compile failed: $name"}
 try{$ErrorActionPreference='Continue';$output=& $exe 2>&1;$exit=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($exit -eq 0) -ne $expected){throw "Model submenu case failed: $name $output"}
 if($expected){$output}else{"PASS: caught model submenu mutation $name"}
}
Execute 'production' $methods $true
if($VerifyMutations){foreach($mutation in @(
 @('unsupported-off','if (offModel.CanDisableThinking)','if (true)'),
 @('lost-model-check','string.Equals(choice.Model, _selectedModel, StringComparison.OrdinalIgnoreCase)','true'),
 @('lost-explicit-effort','ServerConfig.SetReasoningProfile(choice.Effort);','ServerConfig.SetReasoningProfile("auto");'),
 @('stale-disabled-menu','model.Enabled &&','true &&')
)){
 $changed=$methods.Replace($mutation[1],$mutation[2]);if($changed -ceq $methods){throw "Missing model mutation anchor: $($mutation[0])"}
 if($mutation[0] -eq 'stale-disabled-menu'){$changed=$changed.Replace('RuntimeModelCatalog.Find(model.Id)?.Enabled == true','true')}
 Execute $mutation[0] $changed $false
}}
