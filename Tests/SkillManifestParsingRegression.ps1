$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# 抽取真实的 ParseManifest 编译执行，用真实仓库里的写法验证
$lines = Get-Content -LiteralPath (Join-Path $root 'CX RAI/Services/SkillRegistryService.cs') -Encoding UTF8
$startLine = ($lines | Select-String -Pattern 'private sealed class SkillManifest').LineNumber
$endLine = ($lines | Select-String -Pattern '// ── 读取正文').LineNumber
if ($startLine -le 0 -or $endLine -le 0) { throw 'ParseManifest not found' }
$body = ($lines[($startLine-1)..($endLine-3)]) -join "`r`n"

$probe = @"
using System;
using System.Reflection;
public static class SkillManifestProbe {
    private const int MaxDescriptionLength = 300;
$body

    static string Field(string content, string property) {
        MethodInfo m = typeof(SkillManifestProbe).GetMethod("ParseManifest", BindingFlags.NonPublic | BindingFlags.Static);
        if (m == null) throw new InvalidOperationException("ParseManifest missing");
        object result = m.Invoke(null, new object[] { content, "fallback-name" });
        object value = result.GetType().GetProperty(property).GetValue(result);
        return value == null ? null : value.ToString();
    }

    public static string Name(string c) { return Field(c, "Name"); }
    public static string Description(string c) { return Field(c, "Description"); }
    public static string Version(string c) { return Field(c, "Version"); }
}
"@
# Get-Item expands Windows 8.3 aliases before the cleanup boundary check.
$taskTempRoot = (Get-Item -LiteralPath $env:TEMP).FullName.TrimEnd('\')
$probeDir = Join-Path $taskTempRoot ('skill-manifest-probe-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
$probeFile = Join-Path $probeDir 'Probe.cs'
[System.IO.File]::WriteAllText($probeFile, $probe, (New-Object System.Text.UTF8Encoding($false)))
Add-Type -Path @($probeFile, (Join-Path $PSScriptRoot 'UiTextTestDouble.cs'))

# 1. 标准 YAML front matter
$standard = "---`nname: plain-skill`ndescription: A simple skill`nversion: 1.0.0`n---`n`n# Body"
if ([SkillManifestProbe]::Name($standard) -ne 'plain-skill') { throw 'Standard front matter name lost' }
if ([SkillManifestProbe]::Description($standard) -ne 'A simple skill') { throw 'Standard front matter description lost' }
if ([SkillManifestProbe]::Version($standard) -ne '1.0.0') { throw 'Standard front matter version lost' }

# 2. front matter 内夹 YAML 注释与装饰线（真实仓库写法）——这是本次安装失败的直接原因
$commented = "---`n# ==========`n# CLAUDE OFFICE SKILL v2.0`n# ==========`n`n# Basic Information`nname: contract-review`ndescription: `"Analyze contracts for risks.`"`nversion: `"1.0.0`"`nauthor: someone`n`n# Categorization`ncategory: legal`n"
if ([SkillManifestProbe]::Name($commented) -ne 'contract-review') { throw 'Fields after YAML comments must still parse' }
if ([SkillManifestProbe]::Description($commented) -ne 'Analyze contracts for risks.') { throw 'Description after YAML comments must parse' }
if ([SkillManifestProbe]::Version($commented) -ne '1.0.0') { throw 'Version after YAML comments must parse' }

# 3. front matter 缺少结束分隔符（真实仓库也存在）
$unclosed = "---`nname: unclosed-skill`ndescription: no closing fence`n`n# Body`nmore body"
if ([SkillManifestProbe]::Name($unclosed) -ne 'unclosed-skill') { throw 'Unclosed front matter must still parse name' }
if ([SkillManifestProbe]::Description($unclosed) -ne 'no closing fence') { throw 'Unclosed front matter must still parse description' }

# 4. 无 front matter 的纯键值头部
$bare = "name: bare-skill`ndescription: bare kv`n`n# Body"
if ([SkillManifestProbe]::Name($bare) -ne 'bare-skill') { throw 'Bare key/value name lost' }
if ([SkillManifestProbe]::Description($bare) -ne 'bare kv') { throw 'Bare key/value description lost' }

# 5. Markdown 标题之后的正文不应被当成元数据
$noMeta = "# Just a title`n`nname: should-not-win`ndescription: nope"
if ([SkillManifestProbe]::Name($noMeta) -ne 'fallback-name') { throw 'Body content must not override metadata' }
if ([SkillManifestProbe]::Description($noMeta) -ne $null -and [SkillManifestProbe]::Description($noMeta) -ne '') {
    throw 'Body description must not leak into metadata'
}

# 6. 未知字段不应被误认为元数据
$unknown = "---`ntags:`n  - a`n  - b`nname: tagged`ndescription: has tags`n---"
if ([SkillManifestProbe]::Name($unknown) -ne 'tagged') { throw 'Unknown blocks must not break parsing' }
if ([SkillManifestProbe]::Description($unknown) -ne 'has tags') { throw 'Description after unknown block must parse' }

$resolvedProbe = (Get-Item -LiteralPath $probeDir).FullName
if (![string]::Equals([IO.Path]::GetDirectoryName($resolvedProbe), $taskTempRoot, [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedProbe) -notmatch '^skill-manifest-probe-[0-9a-f]{8}$') {
    throw "Refusing to remove an unexpected probe directory: $resolvedProbe"
}
Remove-Item -LiteralPath $resolvedProbe -Recurse -Force -ErrorAction SilentlyContinue

'PASS: SKILL.md metadata parsing handles standard front matter, YAML comments/decoration inside front matter, missing closing fences, bare key/value headers, unknown blocks, and never reads metadata out of the document body (verified against the real parsing code)'
