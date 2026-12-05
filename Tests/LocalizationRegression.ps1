$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$english = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Strings/en-US/Resources.resw'))
$chinese = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Strings/zh-CN/Resources.resw'))
$catalog = [xml][IO.File]::ReadAllText((Join-Path $root 'Shared/Localization/English.xml'))
function Assert-UniqueKeys($entries, [string]$property) {
    $keys = @($entries | ForEach-Object { [string]$_.$property })
    if ($keys.Count -ne @($keys | Sort-Object -Unique).Count) { throw "Duplicate localization $property" }
    foreach ($entry in $entries) {
        if ([string]::IsNullOrWhiteSpace([string]$entry.$property) -or [string]::IsNullOrWhiteSpace([string]$entry.value)) {
            throw 'Localization keys and translations must be nonempty'
        }
    }
    return $keys
}
$englishKeys = Assert-UniqueKeys $english.root.data 'name'
$chineseKeys = Assert-UniqueKeys $chinese.root.data 'name'
if ($englishKeys.Count -lt 453 -or (Compare-Object $englishKeys $chineseKeys)) { throw 'Bilingual XAML resource keys drifted' }
if ($catalog.strings.string.Count -lt 1528) { throw 'Embedded English catalog is missing entries' }
Assert-UniqueKeys $catalog.strings.string 'source' | Out-Null
foreach ($entry in $catalog.strings.string) {
    $sourceSlots = @([regex]::Matches([string]$entry.source, '\{\d+(?:[^{}]*)\}') | ForEach-Object Value | Sort-Object)
    $targetSlots = @([regex]::Matches([string]$entry.value, '\{\d+(?:[^{}]*)\}') | ForEach-Object Value | Sort-Object)
    if (($sourceSlots -join '|') -ne ($targetSlots -join '|')) { throw "Format placeholders drifted: $($entry.source)" }
}
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$directory = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-localization-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    $exe = Join-Path $directory 'localization.exe'
    $chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
    $view = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
    $eventStart = $chat.IndexOf('    public class ChatEvent')
    $eventEnd = $chat.IndexOf('    public class RenameSessionResult', $eventStart)
    $noticeStart = $view.IndexOf('        private static string ContextCompressionNotice(')
    $noticeEnd = $view.IndexOf('        private void ChatService_OnEventReceived(', $noticeStart)
    if ($eventStart -lt 0 -or $eventEnd -le $eventStart -or $noticeStart -lt 0 -or $noticeEnd -le $noticeStart) { throw 'Compression event localization extraction failed' }
    $eventType = $chat.Substring($eventStart, $eventEnd - $eventStart)
    $notice = $view.Substring($noticeStart, $noticeEnd - $noticeStart).Replace('private static string ContextCompressionNotice(', 'public static string ContextCompressionNotice(')
    $probe = Join-Path $directory 'CompressionNoticeProbe.cs'
    [IO.File]::WriteAllText($probe, "using System.Collections.Generic; using Newtonsoft.Json; using Newtonsoft.Json.Linq; using CX_RAI.Services; namespace CX_RAI.Services { $eventType } namespace CX_RAI.Views { internal static class CompressionNoticeProbe { $notice } }", [Text.UTF8Encoding]::new($false))
    Copy-Item -LiteralPath $json -Destination $directory
    $sources = @('Tests/LocalizationHarness.cs', 'Shared/UiLanguagePolicy.cs', 'Shared/EnglishUiCatalog.cs', 'CX RAI/Services/UiText.cs', 'CXRAIHelper/HelperUiText.cs') | ForEach-Object { Join-Path $root $_ }
    & $compiler /nologo /target:exe "/out:$exe" /reference:System.Xml.Linq.dll "/reference:$json" "/resource:$root/Shared/Localization/English.xml,CXRAI.Localization.English.xml" $probe @sources
    if ($LASTEXITCODE -ne 0) { throw 'Real localization source compilation failed' }
    foreach ($scenario in @(@('saved-en','en'), @('saved-zh','zh-Hans'), @('system-en','en'), @('system-hant','zh-Hant'))) {
        & $exe $scenario[0] $scenario[1] $directory
        if ($LASTEXITCODE -ne 0) { throw "Localization scenario failed: $($scenario[0])" }
    }
    "PASS: $($englishKeys.Count) bilingual XAML keys, real embedded catalog and format placeholder parity"
} finally {
    $resolved = [IO.Path]::GetFullPath($directory)
    if (-not $resolved.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
