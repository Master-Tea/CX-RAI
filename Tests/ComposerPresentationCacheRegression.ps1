param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$presentationPath = Join-Path $root 'CX RAI/Views/ChatPage.PresentationCache.cs'
$clipboardPath = Join-Path $root 'CX RAI/Views/ChatPage.ClipboardSuggestion.cs'
$presentation = [IO.File]::ReadAllText($presentationPath)
$clipboard = [IO.File]::ReadAllText($clipboardPath)
function Method([string]$first, [string]$next) {
    $begin = $page.IndexOf('        private ' + $first)
    $end = $page.IndexOf('        private ' + $next, $begin + 1)
    if ($begin -lt 0 -or $end -le $begin) { throw "Production method extraction failed: $first" }
    $page.Substring($begin, $end - $begin)
}
$limits = (Method 'static int GetMessageLimit(' 'static List<ChatMessage> GetRecentMessages(') +
    (Method 'void TrimMessagesForMobile(' 'bool ShouldRefreshMessageDisplay(')
$attachmentCommit = Method 'async System.Threading.Tasks.Task<bool> SetClipboardAttachmentAsync(' 'static async System.Threading.Tasks.Task<StorageFolder> CreateClipboardAttachmentFolderAsync('
$harness = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ComposerPresentationCacheHarness.cs')).Replace('/*PRODUCTION_MESSAGE_LIMIT_METHODS*/', $limits).Replace('/*PRODUCTION_ATTACHMENT_COMMIT*/', $attachmentCommit)
$service = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$begin = $service.IndexOf('    public class ChatAttachment')
$end = $service.IndexOf('    public class UserConfig', $begin)
if ($begin -lt 0 -or $end -le $begin) { throw 'Production model extraction failed' }
$models = 'using System;using System.Collections.Generic;using System.Linq;using System.IO;using Newtonsoft.Json;using Newtonsoft.Json.Linq;namespace CX_RAI.Services {' + $service.Substring($begin, $end - $begin) + '}'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-composer-presentation-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText((Join-Path $work 'Harness.cs'), $harness, $utf8)
[IO.File]::WriteAllText((Join-Path $work 'Models.cs'), $models, $utf8)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
function Execute([string]$name, [string]$viewPath, [string]$imagePath, [bool]$expected) {
    $exe = Join-Path $work ($name + '.exe')
    & $csc /nologo /target:exe "/out:$exe" "/r:$json" (Join-Path $work 'Harness.cs') (Join-Path $work 'Models.cs') $viewPath $imagePath (Join-Path $root 'CX RAI/Services/SessionMessageCache.cs') (Join-Path $root 'CX RAI/Services/ResearchProgressState.cs') (Join-Path $root 'CX RAI/Services/ThemeCompatibilityService.cs')
    if ($LASTEXITCODE) { throw "Composer presentation harness compile failed: $name" }
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $exit = $LASTEXITCODE } finally { $ErrorActionPreference = 'Stop' }
    if (($exit -eq 0) -ne $expected) { throw "Composer presentation case failed: $name`n$output" }
    if ($expected) { $output } else { "PASS: rejected composer mutation $name" }
}
Execute 'production' $presentationPath $clipboardPath $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('lose-ui-message-identity', 'view', '_messages = new List<ChatMessage>(cached.Messages);', '_messages = SessionMessageCache.CloneMessages(cached.Messages);'),
        @('alias-comparison-snapshot', 'view', 'Snapshot = SessionMessageCache.CloneMessages(_messages)', 'Snapshot = new List<ChatMessage>(_messages)'),
        @('lose-mobile-normalization', 'view', 'if (IsMobileDevice && limit > 0 && messages.Count > limit * 2)', 'if (false)'),
        @('lose-scroll-version', 'view', '!_isNavigatedAway && version == _messageRenderVersion && _sessionId == sessionId', 'true'),
        @('lose-clipboard-version', 'image', 'version != _clipboardSuggestionVersion || !CanShowClipboardSuggestion', '!CanShowClipboardSuggestion'),
        @('unbounded-thumbnail-height', 'image', 'DecodePixelHeight = Math.Max(1, (int)(decoder.PixelHeight * scale))', 'DecodePixelHeight = 0'),
        @('lose-account-scope', 'view', 'if (string.Equals(scope, _presentationScope, StringComparison.Ordinal)) return;', 'if (_presentationScope != null) return;'),
        @('lose-ui-style', 'view', 'UiStyleService.IsMdl2 + "|mdl2-chat-1"', 'false + "|mdl2-chat-1"'),
        @('read-unsupported-theme', 'view', 'ThemeCompatibilityService.GetElementTheme(this)', 'ActualTheme')
    )) {
        $original = if ($mutation[1] -eq 'view') { $presentation } else { $clipboard }
        $changed = $original.Replace($mutation[2], $mutation[3])
        if ($changed -ceq $original) { throw "Composer mutation anchor missing: $($mutation[0])" }
        $path = Join-Path $work ($mutation[0] + '.cs')
        [IO.File]::WriteAllText($path, $changed, $utf8)
        if ($mutation[1] -eq 'view') { Execute $mutation[0] $path $clipboardPath $false }
        else { Execute $mutation[0] $presentationPath $path $false }
    }
}
Write-Output "Evidence: $work"
