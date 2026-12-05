$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }

$service = Read 'CX RAI/Services/SkillRegistryService.cs'

# 1. 候选生成必须覆盖「默认分支不确定」和「目录地址缺 SKILL.md」两类 404
if (-not $service.Contains('BuildDownloadCandidates')) { throw 'Multi-candidate download planning missing' }
if (-not $service.Contains('TryDownloadAsync')) { throw 'Per-candidate download attempt missing' }
if (-not $service.Contains('Retryable')) { throw '4xx candidates must be marked retryable' }

# 把真实实现抽出来编译执行，避免只做字符串断言
$lines = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Services/SkillRegistryService.cs') -Encoding UTF8
$startLine = ($lines | Select-String -Pattern 'public static IReadOnlyList<string> BuildDownloadCandidates').LineNumber
$dedupeLine = ($lines | Select-String -Pattern 'private static IReadOnlyList<string> Deduplicate').LineNumber
if ($startLine -le 0 -or $dedupeLine -le 0) { throw 'Candidate builder not found for execution probe' }
$endLine = 0
for ($i = $dedupeLine; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match '^\s{8}\}\s*$') { $endLine = $i + 1; break }
}
if ($endLine -le 0) { throw 'Candidate builder end not found' }
$body = ($lines[($startLine-1)..($endLine-1)]) -join "`r`n"

$probe = @"
using System;
using System.Collections.Generic;
using System.Linq;
public static class SkillUrlProbe {
    public const string SkillFileName = "SKILL.md";
$body

    public static List<string> Get(string url) { return new List<string>(BuildDownloadCandidates(url)); }
}
"@
# Get-Item expands Windows 8.3 aliases before the cleanup boundary check.
$taskTempRoot = (Get-Item -LiteralPath $env:TEMP).FullName.TrimEnd('\')
$probeDir = Join-Path $taskTempRoot ('skill-url-probe-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
$probeFile = Join-Path $probeDir 'Probe.cs'
[System.IO.File]::WriteAllText($probeFile, $probe, (New-Object System.Text.UTF8Encoding($false)))
Add-Type -Path $probeFile

$raw = 'https://raw.githubusercontent.com/owner/repo/'
$cases = @(
    @{ Url = 'https://github.com/owner/repo';                Must = @(($raw + 'main/SKILL.md'), ($raw + 'master/SKILL.md')); Desc = 'repo without ref must try both default branches' },
    @{ Url = 'https://github.com/owner/repo.git';            Must = @($raw + 'main/SKILL.md');                          Desc = '.git suffix must be stripped' },
    @{ Url = 'https://github.com/owner/repo/tree/main';      Must = @($raw + 'main/SKILL.md');                          Desc = 'tree without subpath must append SKILL.md' },
    @{ Url = 'https://github.com/owner/repo/tree/master/skills/foo'; Must = @($raw + 'master/skills/foo/SKILL.md');      Desc = 'tree directory must append SKILL.md' },
    @{ Url = 'https://github.com/owner/repo/tree/main/skills/foo/';  Must = @($raw + 'main/skills/foo/SKILL.md');        Desc = 'trailing slash must not break the tail' },
    @{ Url = 'https://github.com/owner/repo/blob/main/SKILL.md';     Must = @($raw + 'main/SKILL.md');                   Desc = 'blob file must be used verbatim' },
    @{ Url = 'https://github.com/owner/repo/blob/main/skills/foo/SKILL.md?plain=1'; Must = @($raw + 'main/skills/foo/SKILL.md'); Desc = 'query string must be dropped' },
    @{ Url = 'https://example.com/x/SKILL.md';               Must = @('https://example.com/x/SKILL.md');                 Desc = 'plain https link passes through' }
)
foreach ($case in $cases) {
    $url = $case.Url
    $got = [SkillUrlProbe]::Get($url)
    foreach ($expected in $case.Must) {
        if ($got -notcontains $expected) { throw ("{0}: missing candidate {1} (got: {2})" -f $case.Desc, $expected, ($got -join ', ')) }
    }
    # 不允许出现明显错误的候选（文件路径后又挂 SKILL.md、仓库名带 .git）
    foreach ($candidate in $got) {
        if ($candidate -match '\.git/') { throw "$($case.Desc): repo name kept .git -> $candidate" }
        if ($candidate -match 'SKILL\.md/SKILL\.md$') { throw "$($case.Desc): duplicated SKILL.md -> $candidate" }
    }
}

# 目录类 tree 地址的首选必须是「目录/SKILL.md」，不能直接拿目录当文件下载
$dirFirst = [SkillUrlProbe]::Get('https://github.com/owner/repo/tree/master/skills/foo')
if ($dirFirst[0] -notmatch '/skills/foo/SKILL\.md$') { throw 'Directory tree URL must try <dir>/SKILL.md first' }

# 仓库首页不得回退到 README：README 通常是技能索引，当成技能会把「地址指错」伪装成「正文超长」
foreach ($repoRoot in @('https://github.com/owner/repo', 'https://github.com/owner/repo/tree/main')) {
    $cands = [SkillUrlProbe]::Get($repoRoot)
    foreach ($c in $cands) {
        if ($c -match 'README') { throw "Repo root must not fall back to README: $c" }
    }
}

# blob 地址不应生成无意义的额外候选
$blob = [SkillUrlProbe]::Get('https://github.com/owner/repo/blob/main/SKILL.md')
if ($blob.Count -ne 1) { throw "Blob URL should yield exactly one candidate, got $($blob.Count)" }

# zip 归档地址要原样使用，不能被拼成 raw
$zip = [SkillUrlProbe]::Get('https://github.com/owner/repo/archive/refs/heads/main.zip')
if ($zip.Count -ne 1 -or $zip[0] -notlike '*archive*') { throw 'Archive URL must be downloaded as-is' }

# 2. 正文长度上下限要能容纳真实技能（官方 pptx 约 20.8k、skill-creator 约 33k）
$limitMatch = [regex]::Match($service, 'public const int MaxSkillContentLength = (\d+);')
if (-not $limitMatch.Success) { throw 'Content length limit missing' }
$limit = [int]$limitMatch.Groups[1].Value
if ($limit -lt 40000) { throw "Content limit $limit is too small for real skills (pptx ~20.8k, skill-creator ~33k)" }
if ($limit -gt 500000) { throw "Content limit $limit is too permissive" }
if (-not $service.Contains('MinSkillContentLength')) { throw 'Minimum content length missing' }
$minMatch = [regex]::Match($service, 'public const int MinSkillContentLength = (\d+);')
if (-not $minMatch.Success -or [int]$minMatch.Groups[1].Value -le 0) { throw 'Minimum content length must be positive' }
# 超限报错必须同时给出实际长度与下限，并提示「可能指错地址」
if (-not $service.Contains('超过上限 ')) { throw 'Oversize error must state the actual length and the limit' }
if (-not $service.Contains('请把地址指向具体技能目录')) { throw 'Oversize error should hint at a wrong repo-root URL' }

# 3. 失败信息要列出尝试过的地址，便于用户自查
if (-not $service.Contains('已尝试 ')) { throw 'Failure message must list attempted URLs' }

$resolvedProbe = (Get-Item -LiteralPath $probeDir).FullName
if (![string]::Equals([IO.Path]::GetDirectoryName($resolvedProbe), $taskTempRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedProbe) -notmatch '^skill-url-probe-[0-9a-f]{8}$') {
    throw "Refusing to remove an unexpected probe directory: $resolvedProbe"
}
Remove-Item -LiteralPath $resolvedProbe -Recurse -Force -ErrorAction SilentlyContinue

'PASS: GitHub URL resolution covers unknown default branch, .git suffix, directory trees needing SKILL.md, query strings, archive passthrough and blob passthrough, and failures report every attempted URL (live network download still needs a manual check)'
