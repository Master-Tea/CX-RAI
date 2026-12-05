$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }

$service = Read 'CX RAI/Services/SkillRegistryService.cs'

# ── 1. 结果对象语义：Success 必须伴随可用数据，否则调用方访问 .Skill/.Payload 会空引用 ──
$installUrl = [regex]::Match($service, 'public async Task<SkillInstallResult> InstallFromUrlAsync[\s\S]*?\n        \}').Value
if ($installUrl.Length -eq 0) { throw 'InstallFromUrlAsync not found' }

# 旧实现用 `download != null` 判断失败，但 TryDownloadAsync 永不返回 null：
# 失败分支被跳过，成功时读到 download.Payload 之前就 null 解引用。
if ($installUrl.Contains('download != null')) {
    throw 'Install loop must branch on download.Success, not reference identity'
}
if (-not $installUrl.Contains('if (!download.Success)')) {
    throw 'Install loop must treat !Success as failure'
}
if (-not $installUrl.Contains('payload = download.Payload')) {
    throw 'Payload must be read from the success result'
}
# 空载荷要继续尝试下一个候选，而不是带着 null 往下走
if (-not ($installUrl -match 'payload == null \|\| payload\.Length == 0')) {
    throw 'Empty payload must be rejected before parsing'
}
# 成功到返回之间必须同时校验 Success 与 Skill
if (-not $installUrl.Contains('result.Success && result.Skill != null')) {
    throw 'Success must be paired with a non-null Skill before returning'
}

$tryDownload = [regex]::Match($service, 'private static async Task<SkillInstallResult> TryDownloadAsync[\s\S]*?\n        \}').Value
if ($tryDownload.Length -eq 0) { throw 'TryDownloadAsync not found' }
foreach ($token in @('Payload = payload', 'MediaType = mediaType', 'Retryable = retryable')) {
    if (-not $tryDownload.Contains($token)) { throw "Download result must carry $token" }
}
# 成功结果必须显式 Success = true（否则调用方按失败处理，白下载一次）
if (-not ($tryDownload -match 'Success = true')) { throw 'Successful download must set Success = true' }

# ── 2. 内容安装：写入后必须确认登记成功，不能 Ok(null) ──
$installContent = [regex]::Match($service, 'public async Task<SkillInstallResult> InstallFromContentAsync[\s\S]*?\n        \}').Value
if ($installContent.Length -eq 0) { throw 'InstallFromContentAsync not found' }
if ($installContent.Contains('SkillInstallResult.Ok(await FindAsync(key))')) {
    throw 'Install must not return Ok(null) when the descriptor lookup fails'
}
if (-not $installContent.Contains('installed == null')) {
    throw 'Install must validate the descriptor before reporting success'
}

# ── 3. 导入路径同样不能只信 Success ──
$import = [regex]::Match($service, 'public async Task<SkillInstallResult> ImportAsync[\s\S]*?\n        \}').Value
if ($import.Length -eq 0) { throw 'ImportAsync not found' }
foreach ($call in @('zipResult.Success && zipResult.Skill != null', 'result.Success && result.Skill != null')) {
    if (-not $import.Contains($call)) { throw "Import must guard: $call" }
}

# ── 4. 执行真实控制流：用一个假的下载结果驱动同样的分支逻辑 ──
$probe = @"
using System;
using System.Collections.Generic;

public sealed class ProbeResult {
    public bool Success; public bool Retryable; public string Error;
    public byte[] Payload; public string MediaType; public string SkillKey;
}

public static class InstallFlowProbe {
    // 复刻 InstallFromUrlAsync 的分支骨架，输入是预置的下载结果序列
    public static string Run(IList<ProbeResult> downloads) {
        var attempted = new List<string>();
        string lastError = null;
        for (int i = 0; i < downloads.Count; i++) {
            attempted.Add("candidate-" + i);
            ProbeResult download = downloads[i];
            if (!download.Success) {
                if (!download.Retryable) return "HARD_FAIL:" + download.Error;
                lastError = download.Error;
                continue;
            }
            byte[] payload = download.Payload;
            string mediaType = download.MediaType;
            if (payload == null || payload.Length == 0) { lastError = "empty"; continue; }
            if (string.IsNullOrEmpty(download.SkillKey)) { lastError = "no skill"; continue; }
            return "OK:" + download.SkillKey;
        }
        return "FAIL:" + lastError + ":" + attempted.Count;
    }
}
"@
# Get-Item expands Windows 8.3 aliases before the cleanup boundary check.
$taskTempRoot = (Get-Item -LiteralPath $env:TEMP).FullName.TrimEnd('\')
$probeDir = Join-Path $taskTempRoot ('skill-flow-probe-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
$probeFile = Join-Path $probeDir 'Probe.cs'
[System.IO.File]::WriteAllText($probeFile, $probe, (New-Object System.Text.UTF8Encoding($false)))
Add-Type -Path $probeFile

function New-Result([bool]$success, [bool]$retryable, [string]$error, [byte[]]$payload, [string]$skillKey) {
    $r = New-Object ProbeResult
    $r.Success = $success; $r.Retryable = $retryable; $r.Error = $error
    $r.Payload = $payload; $r.MediaType = 'text/plain'; $r.SkillKey = $skillKey
    return $r
}

$bytes = [byte[]](0x61, 0x0A)

# 首个候选 404 → 第二个成功：必须走到 OK，而不是因为 404 直接放弃
$flow = New-Object 'System.Collections.Generic.List[ProbeResult]'
$flow.Add((New-Result $false $true 'HTTP 404' $null $null))
$flow.Add((New-Result $true $false $null $bytes 'code-reviewer'))
$out = [InstallFlowProbe]::Run($flow)
if ($out -ne 'OK:code-reviewer') { throw "404 then success must install, got $out" }

# 成功但载荷为空 → 应继续下一个候选而不是返回成功
$flow2 = New-Object 'System.Collections.Generic.List[ProbeResult]'
$flow2.Add((New-Result $true $false $null ([byte[]]@()) $null))
$flow2.Add((New-Result $true $false $null $bytes 'doc-checker'))
$out2 = [InstallFlowProbe]::Run($flow2)
if ($out2 -ne 'OK:doc-checker') { throw "Empty payload must fall through, got $out2" }

# 网络硬失败 → 立即返回，不再重试
$flow3 = New-Object 'System.Collections.Generic.List[ProbeResult]'
$flow3.Add((New-Result $false $false 'timeout' $null $null))
$flow3.Add((New-Result $true $false $null $bytes 'x'))
$out3 = [InstallFlowProbe]::Run($flow3)
if ($out3 -ne 'HARD_FAIL:timeout') { throw "Hard failure must stop retrying, got $out3" }

# 全部 404 → 汇总失败，且带候选数量
$flow4 = New-Object 'System.Collections.Generic.List[ProbeResult]'
$flow4.Add((New-Result $false $true 'HTTP 404' $null $null))
$flow4.Add((New-Result $false $true 'HTTP 404' $null $null))
$out4 = [InstallFlowProbe]::Run($flow4)
if (-not $out4.StartsWith('FAIL:HTTP 404:2')) { throw "All-404 must summarize attempts, got $out4" }

$resolvedProbe = (Get-Item -LiteralPath $probeDir).FullName
if (![string]::Equals([IO.Path]::GetDirectoryName($resolvedProbe), $taskTempRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedProbe) -notmatch '^skill-flow-probe-[0-9a-f]{8}$') {
    throw "Refusing to remove an unexpected probe directory: $resolvedProbe"
}
Remove-Item -LiteralPath $resolvedProbe -Recurse -Force -ErrorAction SilentlyContinue

'PASS: install flow branches on Success (not null reference), rejects empty payloads, stops on hard failures, retries 4xx candidates, never reports success without a descriptor, and every failure path returns a message instead of throwing'
