param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
function Extract-Block([string]$source, [string]$anchor) {
    $start = $source.IndexOf($anchor, [StringComparison]::Ordinal)
    if ($start -lt 0) { throw "Production image anchor moved: $anchor" }
    $open = $source.IndexOf('{', $start); $end = $open + 1; $depth = 1
    while ($depth -gt 0 -and $end -lt $source.Length) {
        if ($source[$end] -eq '{') { $depth++ }
        if ($source[$end] -eq '}') { $depth-- }
        $end++
    }
    if ($depth -ne 0) { throw "Production image block is unbalanced: $anchor" }
    return $source.Substring($start, $end - $start)
}
$stateStart = $chat.IndexOf('        private sealed class GeneratedImagePreviewContext')
$stateEnd = $chat.IndexOf('        public ChatPage()', $stateStart)
if ($stateStart -lt 0 -or $stateEnd -le $stateStart) { throw 'Production image-state extraction failed' }
$state = $chat.Substring($stateStart, $stateEnd - $stateStart)
$methods = @(foreach ($anchor in @(
    '        private FrameworkElement RenderAiMessageContent(',
    '        private FrameworkElement CreateGeneratedImageControl(',
    '        private void GeneratedImagePreviewButton_Click(',
    '        private async Task<BitmapImage> LoadSearchImagePreviewAsync(',
    '        private async Task<BitmapImage> GetSearchImagePreviewAsync(',
    '        private async Task LoadGeneratedImageAsync(',
    '        private bool ShouldFollowImageLoad(',
    '        private void ScrollAfterImageLoad(',
    '        private static string GetGeneratedImageUrl(',
    '        private static string GetChatImageUrl('
)) { Extract-Block $chat $anchor }) -join "`n"
$regexField = [regex]::Match($chat, '(?m)^        private static readonly Regex MarkdownImageRegex = .*;\r?$').Value
if (!$regexField) { throw 'Production Markdown image parser field moved' }
$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'SearchImageAutoLoadHarness.cs'))
$production = $template.Replace('/*PRODUCTION_IMAGE_STATE*/', $state + "`n" + $regexField).Replace('/*PRODUCTION_IMAGE_METHODS*/', $methods)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-search-images-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-ImageCase([string]$name, [string]$source, [bool]$expected) {
    $file = Join-Path $work ($name + '.cs'); $exe = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($file, $source, [Text.UTF8Encoding]::new($false))
    & $compiler /nologo /target:exe /langversion:7.3 "/out:$exe" $file (Join-Path $root 'CX RAI/Services/PromptPolicy.cs') (Join-Path $root 'CX RAI/Services/ChatMediaUri.cs')
    if ($LASTEXITCODE -ne 0) { throw "Production search-image harness did not compile: $name" }
    $oldPreference = $ErrorActionPreference
    try { $ErrorActionPreference = 'Continue'; $output = & $exe 2>&1; $exitCode = $LASTEXITCODE }
    finally { $ErrorActionPreference = $oldPreference }
    [IO.File]::WriteAllText((Join-Path $work ($name + '.log')), ($output -join "`n"), [Text.UTF8Encoding]::new($false))
    if ($expected) { $output | Write-Output; if ($exitCode -ne 0) { throw "Production search-image assertions failed: $name" } }
    elseif ($exitCode -eq 0) { throw "Search-image mutation escaped: $name" }
    else { Write-Output "PASS: caught search-image mutation $name" }
}
Run-ImageCase 'production' $production $true
if ($VerifyMutations) {
    foreach ($mutation in @(
        @{ Name = 'stream-preview-gate'; From = 'loadSearchImages || isStreaming'; To = 'loadSearchImages' },
        @{ Name = 'dead-link-redraw-loop'; From = 'if (state.Failed && !retry) return null;'; To = 'if (false) return null;' },
        @{ Name = 'duplicate-preview-download'; From = 'if (state.Loading != null) return await state.Loading;'; To = '/* shared loading guard removed */' },
        @{ Name = 'history-image-jump'; From = 'MessageScrollViewer.ScrollableHeight - MessageScrollViewer.VerticalOffset <= 24'; To = 'true' },
        @{ Name = 'queued-scroll-steals-reader'; From = 'Math.Abs(MessageScrollViewer.VerticalOffset - previousOffset)'; To = '0d' }
    )) {
        if (!$production.Contains($mutation.From)) { throw "Image mutation anchor moved: $($mutation.Name)" }
        Run-ImageCase $mutation.Name ($production.Replace($mutation.From, $mutation.To)) $false
    }
}
$baseline = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/BaselinePromptService.cs'))
if (!$baseline.Contains('string baseline = PromptPolicy.Main;')) { throw 'Actual baseline builder must carry the tested image-source citation policy' }
$finalRenderer = Extract-Block $chat '        private async System.Threading.Tasks.Task AddRenderedAiMessageToUI('
$completion = Extract-Block $chat '        private void ChatService_OnStreamCompleted('
$decisionRenderer = Extract-Block ([IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.DecisionWorkspace.cs'))) '        private FrameworkElement RenderDecisionReply('
if (!$finalRenderer.Contains('rendered = RenderDecisionReply(message, finalBody);') -or
    !$decisionRenderer.Contains('return RenderAiMessageContent(content, IsCustomApiConversation());') -or
    !$completion.Contains('AddRenderedAiMessageToUI(assistantMessage)')) { throw 'Final/historical reply paths must use the automatic image renderer' }
Write-Output 'PASS: actual final/history renderer and baseline builder retain automatic image loading and image-source instructions'
$cacheRunner = Join-Path $PSScriptRoot 'RunSearchImageCacheHarness.ps1'
if (!(Test-Path -LiteralPath $cacheRunner)) { throw 'Required actual cache/HTTP harness is missing' }
$cacheArguments = @('-NoProfile','-ExecutionPolicy','Bypass','-File',$cacheRunner)
if ($VerifyMutations) { $cacheArguments += '-VerifyMutations' }
& powershell @cacheArguments
if ($LASTEXITCODE -ne 0) { throw 'Actual search-image cache/HTTP boundary assertions failed' }
Write-Output "Image UI evidence: $work"
