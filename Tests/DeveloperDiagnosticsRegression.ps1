param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-developer-diagnostics-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination $work
$names = @('PromptPolicy','ResearchOptions','DiagnosticPolicy','DiagnosticRecord','DiagnosticTrace','StreamDiagnostics','DiagnosticStreamScope','DeveloperRequestDiagnostics')
$files = $names | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" }
$view = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsServerPage.xaml.cs'))
$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsServerPage.xaml'))
$log = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/DiagnosticLog.cs'))
$engine = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ToolCallEngine.cs'))
foreach ($name in @('RequestDiagnosticsToggleSwitch','RequestUsageToggleSwitch','RequestDiagnosticsComboBox','RequestDiagnosticsDetailTextBox','ExportRequestDiagnosticsButton')) {
    if (!$xaml.Contains($name)) { throw "Developer UI missing: $name" }
}
if (!$view.Contains('_diagnosticTimer.Stop();') -or !$log.Contains('DeveloperRequestDiagnostics.Publish')) { throw 'Live request observer or navigation cleanup missing' }
if (!$engine.Contains('ServerConfig.GetDeveloperRequestUsageEnabled()') -or !$engine.Contains('options["include_usage"] = true;')) { throw 'Opt-in usage request missing' }
if (!$engine.Contains('DiagnosticPolicy.RetryWithoutTools(sendTools, statusCode, requestUsage)')) { throw 'Usage parameter errors must not enter the generic tools fallback' }
function Execute([string]$name, [string[]]$sources, [bool]$expected) {
    $exe = Join-Path $work ($name + '.exe')
    & $csc /nologo /target:exe "/out:$exe" "/reference:$json" /reference:System.Net.Http.dll (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') (Join-Path $PSScriptRoot 'DeveloperDiagnosticsHarness.cs') $sources
    if ($LASTEXITCODE) { throw "Developer diagnostics compile failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    if (($code -eq 0) -ne $expected) { throw "Unexpected developer diagnostics result: $name $output" }
    if ($expected) { $output } else { "PASS: caught developer diagnostics mutation $name" }
}
Execute 'production' $files $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('usage-post-replay','DiagnosticPolicy','sendTools && !requestUsage &&','sendTools &&'),
        @('cache-denominator','StreamDiagnostics','cachedTokens.Value * 10000 / inputTokens.Value','cachedTokens.Value * 10000 / (inputTokens.Value + cachedTokens.Value)'),
        @('cumulative-double-count','StreamDiagnostics','outputTokens = output ?? outputTokens','outputTokens = output.HasValue ? (outputTokens ?? 0) + output.Value : outputTokens'),
        @('request-cache-retention','StreamDiagnostics','cachedTokens = cached;','cachedTokens = cached ?? cachedTokens;'),
        @('request-input-retention','StreamDiagnostics','inputTokens = input;','inputTokens = input ?? inputTokens;'),
        @('request-total-retention','StreamDiagnostics','totalTokens = total;','totalTokens = total ?? totalTokens;'),
        @('unmarked-partial-replaces','DiagnosticStreamScope','type == "usage" && Text(obj["usage_scope"]) == "request"','type == "usage"'),
        @('focused-empty-choices','DiagnosticStreamScope','(obj["choices"] as JArray)?.First as JObject','obj["choices"]?[0] as JObject'),
        @('anthropic-input-loss','DiagnosticStreamScope','input += (cached ?? 0) + (cacheWrite ?? 0)','input += 0'),
        @('missing-responses-usage','DiagnosticStreamScope','obj["usage"] ?? response?["usage"]','obj["usage"]'),
        @('opt-out-retention','DeveloperRequestDiagnostics','if (!enabled) Entries.Clear();',''),
        @('unbounded-history','DeveloperRequestDiagnostics','if (Entries.Count > Capacity) Entries.RemoveAt(Entries.Count - 1);',''),
        @('mutable-snapshot','DeveloperRequestDiagnostics','(JObject)item.Record.DeepClone()','item.Record')
    )) {
        $original = Join-Path $root ('CX RAI/Services/' + $mutation[1] + '.cs')
        $text = [IO.File]::ReadAllText($original)
        if (!$text.Contains($mutation[2])) { throw "Mutation anchor missing: $($mutation[0])" }
        $path = Join-Path $work ($mutation[0] + '.cs')
        [IO.File]::WriteAllText($path, $text.Replace($mutation[2], $mutation[3]))
        $sources = $files | ForEach-Object { if ($_ -eq $original) { $path } else { $_ } }
        Execute $mutation[0] $sources $false
    }
}
