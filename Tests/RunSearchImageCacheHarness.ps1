param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourcePath = Join-Path $root 'CX RAI/Services/ChatService.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$harnessPath = Join-Path $PSScriptRoot 'SearchImageCacheHarness.cs'
$start = $source.IndexOf('        public async Task<ImageDownloadResult> GetGeneratedImageAsync(', [StringComparison]::Ordinal)
$end = $source.IndexOf('        public string LastSessionCreationError', $start, [StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Cannot locate the complete production image-cache methods.' }
$methods = $source.Substring($start, $end - $start)
$start = $source.IndexOf('        public async Task<Windows.Storage.StorageFile> DownloadFileToCacheAsync(', [StringComparison]::Ordinal)
$end = $source.IndexOf('        /// <param name="onPartial">', $start, [StringComparison]::Ordinal)
$methods += $source.Substring($start, $end - $start)
$request = [regex]::Match($source, '(?s)        private HttpRequestMessage CreateRequest\(HttpMethod method, string url\).*?\r?\n        \}')
$result = [regex]::Match($source, '(?s)    public class ImageDownloadResult\s*\{.*?\r?\n    \}')
if (-not $request.Success -or -not $result.Success) { throw 'Cannot locate the actual production request factory or image result.' }
$constants = foreach ($name in @('MaximumGeneratedImageSize', 'GeneratedImageCacheFolderName', 'GeneratedImageCacheContentTypeKeyPrefix', 'MaximumUploadSize', 'FileDownloadCacheFolderName')) {
    $match = [regex]::Match($source, '(?m)^        private const [^\r\n]*\b' + $name + '\b[^\r\n]*;')
    if (-not $match.Success) { throw ('Missing production image-cache constant: ' + $name) }
    $match.Value
}
$prefix = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
namespace CX_RAI.Services
{
'@
$production = $prefix + "`n" + $result.Value + "`npublic partial class ChatService {`n" + ($constants -join "`n") + "`n" + $request.Value + "`n" + $methods + "`n} }`n"
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($vs)) { throw 'A Visual Studio C# compiler is required for the independent cache harness.' }
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-image-cache-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Run-Case([string]$name, [string]$productionSource, [bool]$shouldPass) {
    $casePath = Join-Path $work ($name + '.cs')
    $exePath = Join-Path $work ($name + '.exe')
    [IO.File]::WriteAllText($casePath, $productionSource, [Text.UTF8Encoding]::new($false))
    & $compiler /nologo /target:exe /langversion:7.3 /r:System.Net.Http.dll "/out:$exePath" $casePath $harnessPath (Join-Path $root 'CX RAI/Services/ChatMediaUri.cs')
    if ($LASTEXITCODE -ne 0) { throw "Image cache harness did not compile: $name" }
    $previousErrorPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $output = & $exePath 2>&1
        $exitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousErrorPreference }
    [IO.File]::WriteAllText((Join-Path $work ($name + '.log')), ($output -join "`n"), [Text.UTF8Encoding]::new($false))
    if ($shouldPass) {
        $output | Write-Output
        if ($exitCode -ne 0) { throw "Actual production image cache assertions failed: $name" }
    } elseif ($exitCode -eq 0) { throw "Image cache mutation escaped: $name" }
    else { "PASS: caught image cache mutation $name" }
}
Run-Case 'production' $production $true
if ($VerifyMutations) {
    $mutations = @(
        @{ Name = 'external-account-client'; From = 'downloadResponse = await _externalImageHttpClient.GetAsync('; To = 'downloadResponse = await _httpClient.GetAsync(' },
        @{ Name = 'publish-partial-image'; From = 'cacheKey + "." + Guid.NewGuid().ToString("N") + ".part"'; To = 'cacheKey + ".img"' },
        @{ Name = 'ignore-stream-size-limit'; From = 'if (receivedBytes > MaximumGeneratedImageSize)'; To = 'if (false)' }
    )
    foreach ($mutation in $mutations) {
        if (-not $production.Contains($mutation.From)) { throw ('Image cache mutation anchor missing: ' + $mutation.Name) }
        Run-Case $mutation.Name ($production.Replace($mutation.From, $mutation.To)) $false
    }
}
"LIMIT: actual extracted production cache/request methods; in-memory WinRT storage, SHA256, and controlled HTTP doubles. No network, installed-device disk, or UI claims."
"Evidence: $work"
