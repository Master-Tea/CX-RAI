[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $CompilerPath) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    $CompilerPath = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
$work = Join-Path $env:TEMP ('cxrai-material-policy-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$exe = Join-Path $work 'MaterialPolicyRunner.exe'
$background = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs'))
$support = [regex]::Match($background, '(?s)public static bool IsSidebarMaterialSupported\s*=>[^;]+;').Value
$side = [regex]::Match($background, '(?s)public static void ApplySidebarSurface\(.*?if \((IsSidebarMaterialSupported.*?)\)\s*\{').Groups[1].Value
$overlay = [regex]::Match($background, '(?s)public static void ApplySidebarOverlayBackground\(.*?(IsSidebarMaterialSupported.*?)\? MaterialEffectService.CreateSidebarBrush').Groups[1].Value.Trim()
if (-not $support -or -not $side -or -not $overlay) { throw 'Production sidebar material policy extraction failed' }
$gate = 'using CX_RAI.Models; namespace CX_RAI.Services { internal static class MaterialSidebarGateProbe {' + $support + ' internal static bool Side => ' + $side + '; internal static bool Overlay => ' + $overlay + '; } }'
$gatePath = Join-Path $work 'ProductionSidebarMaterialGate.cs'
[IO.File]::WriteAllText($gatePath, $gate, [Text.UTF8Encoding]::new($false))
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror /define:REAL_MATERIAL_POLICY "/out:$exe" (Join-Path $PSScriptRoot 'MicaSurfaceRuntimeHarness.Doubles.cs') (Join-Path $root 'CX RAI/Services/Windows11VisualStyleService.cs') (Join-Path $root 'CX RAI/Services/MaterialEffectService.cs') (Join-Path $root 'CX RAI/Services/ThemeCompatibilityService.cs') (Join-Path $PSScriptRoot 'MaterialKindPolicyRuntimeHarness.cs') $gatePath
if ($LASTEXITCODE -ne 0) { throw "Material policy compilation failed: $work" }
& $exe
if ($LASTEXITCODE -ne 0) { throw "Material policy runtime failed: $work" }
$config = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Models/ServerConfig.cs') -Raw -Encoding UTF8
$start = $config.IndexOf('public static string GetMaterialEffectMode()')
$end = $config.IndexOf('public static string GetUiStylePreference()', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Production material preferences are missing' }
$fields = [regex]::Matches($config, '(?m)^\s*private (?:const string (?:Material\w+Key|Windows11MicaEffectEnabledKey) = [^;]+;|static readonly object MaterialAppearanceLock = [^;]+;)') | ForEach-Object { $_.Value }
$preferences = 'using System; using Windows.Storage; using CX_RAI.Services; namespace CX_RAI.Models { public static class ServerConfig {' + ($fields -join "`r`n") + $config.Substring($start, $end - $start) + ' public static void SetLegacyMicaForTest(bool enabled) { ApplicationData.Current.LocalSettings.Values[Windows11MicaEffectEnabledKey] = enabled; } } }'
$preferencesPath = Join-Path $work 'ProductionMaterialPreferences.cs'
[IO.File]::WriteAllText($preferencesPath, $preferences, [Text.UTF8Encoding]::new($false))
$preferenceExe = Join-Path $work 'MaterialPreferenceRunner.exe'
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$preferenceExe" $preferencesPath (Join-Path $PSScriptRoot 'MaterialPreferenceRuntimeHarness.cs')
if ($LASTEXITCODE -ne 0) { throw "Material preference compilation failed: $work" }
& $preferenceExe
if ($LASTEXITCODE -ne 0) { throw "Material preference runtime failed: $work" }
$jsonDll = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
if (-not (Test-Path -LiteralPath $jsonDll)) { throw 'Newtonsoft.Json 13.0.3 net45 is required for the full production backup regression' }
Copy-Item -LiteralPath $jsonDll -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$backupExe = Join-Path $work 'MaterialBackupRunner.exe'
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror /main:MaterialBackupRunner "/reference:$jsonDll" "/out:$backupExe" $preferencesPath (Join-Path $PSScriptRoot 'MaterialPreferenceRuntimeHarness.cs') (Join-Path $PSScriptRoot 'MaterialBackupRuntimeHarness.cs') (Join-Path $root 'CX RAI/Services/SettingsBackupService.cs') (Join-Path $root 'CX RAI/Services/UiStylePolicy.cs')
if ($LASTEXITCODE -ne 0) { throw "Material backup compilation failed: $work" }
& $backupExe
if ($LASTEXITCODE -ne 0) { throw "Material backup runtime failed: $work" }
$backdropExe = Join-Path $work 'BackdropBrushRuntimeRunner.exe'
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$backdropExe" (Join-Path $root 'CX RAI/Services/ForcedBackdropBrush.cs') (Join-Path $PSScriptRoot 'BackdropBrushRuntimeHarness.cs')
if ($LASTEXITCODE -ne 0) { throw 'Production backdrop brush compilation failed' }
& $backdropExe
if ($LASTEXITCODE -ne 0) { throw 'Production backdrop source/radius/lifetime runtime failed' }
if ($config -notmatch '(?s)GetThinkingModeEnabled\(\).*?\?\? true' -or $config -notmatch '(?s)GetReasoningProfile\(\).*?: RuntimeModelCatalog.SmartEffort;' -or $config -notmatch '(?s)NormalizeReasoningProfile\(string profile\).*?case "auto":.*?case "low": return "low";.*?default: return "auto";') { throw 'Server smart default or explicit adaptive/low profile persistence regressed' }
'PASS: material regression compiles production preference policy, material service, visual material entry points and compositor graph; no production application build'
