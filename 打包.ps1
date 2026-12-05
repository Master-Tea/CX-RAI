<#
.SYNOPSIS
  CX RAI 一键打包脚本：生成桌面版（x86/x64）、WP 版（ARM）和桌面安装器。

.DESCRIPTION
  用法：
    powershell -ExecutionPolicy Bypass -File "打包.ps1" -Version 1.8.3
    powershell -ExecutionPolicy Bypass -File "打包.ps1" -Version 1.8.3 -Configuration Debug

  流程：
    1. 把版本号写入 Package.appxmanifest 与 Package.Mobile.appxmanifest
    2. 清理所选配置的 ARM/x86/x64 输出与 AppPackages，并恢复 NuGet 包；保留其他配置
    3. 依次构建 ARM / x86 / x64 三个平台的 appx
    4. 合成两个 appxbundle，与全部架构依赖一起按 [架构依赖] 前缀重命名后
       放入脚本同目录 "发布包\<版本号>" 文件夹
    5. 将桌面 bundle、x86/x64 依赖和签名证书嵌入单个 32 位双架构安装器
    6. 使用 Windows SDK signtool 为安装器添加 SHA-256 Authenticode 签名

  产物（发布包\<版本号>\）：
    CX RAI_<版本>_arm.appxbundle                 WP（无 runFullTrust，可安装）
    CX RAI_<版本>_x86_x64.appxbundle             桌面（含 fullTrustProcess，本地电脑模式正常）
    [arm依赖]Microsoft.NET.CoreRuntime.1.1.appx  WP 依赖
    [arm依赖]Microsoft.VCLibs.ARM.14.00.appx     WP 依赖
    [X86依赖]Microsoft.VCLibs.x86.14.00.appx     桌面 x86 依赖
    [X64依赖]Microsoft.VCLibs.x64.14.00.appx     桌面 x64 依赖
    CX RAI_<版本>_Setup.exe                        32 位双架构桌面安装器（已签名）

  说明：桌面版与 WP 版必须分开打包（bundle 要求各包 capabilities 一致，
        而 WP 拒绝 runFullTrust，两者不可合入同一个 bundle）。
#>
param(
    [Parameter(Mandatory = $true, Position = 0, HelpMessage = "版本号，例如 1.8.3")]
    [string]$Version,
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$SkipInstaller,
    [switch]$SkipInstallerSigning,
    [string]$SigningPfx = "",
    [string]$SigningThumbprint = "398AC054219A8089BB8F98E7E0C55AA6054C3866",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

$projectDir = Join-Path $PSScriptRoot "CX RAI"
$project = Join-Path $projectDir "CX RAI.csproj"
$desktopManifest = Join-Path $projectDir "Package.appxmanifest"
$mobileManifest = Join-Path $projectDir "Package.Mobile.appxmanifest"
$installerProject = Join-Path $PSScriptRoot "CXRAIInstaller\CXRAIInstaller.csproj"
$outputDir = Join-Path $PSScriptRoot "发布包"
$certificateFile = Join-Path $outputDir "zhengshu.cer"

# ---------- 1. 定位 MSBuild ----------
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = $null
if (Test-Path $vswhere) {
    $vsPath = (& $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1)
}
if (-not $vsPath -or -not (Test-Path (Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"))) {
    $vsPath = "C:\Program Files\Microsoft Visual Studio\2022\Community"
}
$msbuild = Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"
if (-not (Test-Path $msbuild)) {
    throw "找不到 MSBuild.exe（请确认已安装 Visual Studio 及 UWP 开发工作负载）"
}

# ---------- 2. 校验版本号 ----------
if ($Version -notmatch '^1\.8\.[0-9]{1,2}$') {
    throw "版本号格式无效：$Version（当前仅支持 1.8.x）"
}
$parts = $Version.Split('.')
while ($parts.Count -lt 4) { $parts += "0" }
$fullVersion = $parts -join '.'
$publicVersion = $Version

Write-Host "`n== CX RAI 打包开始：版本 $publicVersion（清单内部版本 $fullVersion，$Configuration）" -ForegroundColor Green
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

# 版本号命名的发布目录：发布包\<版本号>\，bundle 与全部架构依赖都在里面
$versionDir = Join-Path $outputDir $publicVersion
New-Item -ItemType Directory -Force -Path $versionDir | Out-Null

# ---------- 3. 版本号写入两个清单 ----------
foreach ($manifest in @($desktopManifest, $mobileManifest)) {
    if (-not (Test-Path -LiteralPath $manifest)) {
        throw "缺少清单文件：$manifest"
    }
    $content = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8
    if ($content -notmatch '<Identity[^>]*Version="[^"]+"') {
        throw "清单中未找到 Identity 版本号：$manifest"
    }
    # 只替换 <Identity> 元素里的版本号（区分大小写，避免误伤 XML 声明里的 version="1.0"）
    $content = [System.Text.RegularExpressions.Regex]::Replace(
        $content,
        '(<Identity[^>]*?Version=")[0-9]+(\.[0-9]+){1,3}(")',
        '${1}' + $fullVersion + '${3}')
    Set-Content -LiteralPath $manifest -Value $content -Encoding UTF8 -NoNewline
    Write-Host "已更新 $([System.IO.Path]::GetFileName($manifest)) -> $fullVersion" -ForegroundColor Cyan
}

# ---------- 4. 清理所选配置并恢复 ----------
# Keep the other configuration's app alive (for example, a Debug session during a
# Release package build). Never delete binaries loaded by a client in this configuration.
$workspacePrefix = [System.IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\') + '\'
$configurationSegment = '\' + $Configuration + '\'
$activeClients = @(Get-Process -Name 'CX RAI' -ErrorAction SilentlyContinue | Where-Object {
    try {
        $executable = [System.IO.Path]::GetFullPath($_.Path)
        $executable.StartsWith($workspacePrefix, [System.StringComparison]::OrdinalIgnoreCase) -and
            $executable.IndexOf($configurationSegment, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
    } catch { $false }
})
if ($activeClients.Count -gt 0) {
    throw "关闭工作区内正在运行的 $Configuration 客户端后再打包；其他配置的客户端不会被打断。"
}
$workspaceHelpers = @(Get-Process -Name 'CXRAIHelper', 'CXRAIHelperAdmin' -ErrorAction SilentlyContinue | Where-Object {
    try {
        $executable = [System.IO.Path]::GetFullPath($_.Path)
        $executable.StartsWith($workspacePrefix, [System.StringComparison]::OrdinalIgnoreCase) -and
            $executable.IndexOf($configurationSegment, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
    } catch { $false }
})
if ($workspaceHelpers.Count -gt 0) {
    throw "工作区内有正在运行的 $Configuration helper；请先自行退出后重试，打包不会强退用户进程。"
}
$cleanPaths = @(
    (Join-Path $projectDir "AppPackages"),
    (Join-Path $PSScriptRoot "CXRAIHelper\bin\$Configuration"),
    (Join-Path $PSScriptRoot "CXRAIHelperAdmin\bin\$Configuration")
)
foreach ($platform in @("ARM", "x86", "x64")) {
    $cleanPaths += (Join-Path $projectDir "obj\$platform\$Configuration")
    $cleanPaths += (Join-Path $projectDir "bin\$platform\$Configuration")
}
foreach ($path in $cleanPaths) {
    if (Test-Path -LiteralPath $path) {
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            try {
                Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
                break
            }
            catch {
                Start-Sleep -Seconds 1
                if ($attempt -eq 5) {
                    throw "无法清理目录（可能被其他进程占用）：$path"
                }
            }
        }
    }
}
Write-Host "已清理 $Configuration 配置的 ARM/x86/x64 输出、Helper 输出和 AppPackages（保留其他配置）" -ForegroundColor Cyan

function Invoke-MsBuild {
    param(
        [string]$Targets = "Build",
        [string[]]$Properties
    )
    Write-Host "`n>> msbuild /t:$Targets $($Properties -join ' ')" -ForegroundColor Yellow
    & $msbuild $project "/t:$Targets" "/v:m" "/nologo" @($Properties)
    if ($LASTEXITCODE -ne 0) {
        throw "构建失败：msbuild /t:$Targets $($Properties -join ' ')"
    }
}

$common = @("/p:Configuration=$Configuration", "/p:AppxAutoIncrementPackageRevision=False")

Invoke-MsBuild -Targets "Restore" -Properties @("/p:Configuration=$Configuration")

# ---------- 5. ARM 平台（WP 包，先构建并立即转存，避免被后续桌面构建覆盖） ----------
Invoke-MsBuild -Properties @($common + "/p:Platform=ARM" + "/p:AppxBundle=Always" + "/p:AppxBundlePlatforms=arm")

$armBundle = Get-ChildItem (Join-Path $projectDir "AppPackages") -Recurse -Filter "*_arm.appxbundle" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $armBundle) {
    throw "ARM bundle 未生成，请检查上面的构建日志。"
}
$armBundleOutputName = $armBundle.Name.Replace($fullVersion, $publicVersion)
Copy-Item -LiteralPath $armBundle.FullName -Destination (Join-Path $versionDir $armBundleOutputName) -Force
Write-Host "已转存 WP 包：$armBundleOutputName" -ForegroundColor Cyan

# ---------- 6. x86 / x64 平台 ----------
Invoke-MsBuild -Properties @($common + "/p:Platform=x86" + "/p:AppxBundle=Always" + "/p:AppxBundlePlatforms=x86")
Invoke-MsBuild -Properties @($common + "/p:Platform=x64" + "/p:AppxBundle=Always" + "/p:AppxBundlePlatforms=x64")

# ---------- 7. 合成桌面 bundle（显式限定 x86/x64，不包含 ARM） ----------
Invoke-MsBuild -Properties @($common + "/p:Platform=x64" + "/p:AppxBundlePlatforms=x86|x64")

# ---------- 8. 收集产物 ----------
$desktopBundle = Get-ChildItem (Join-Path $projectDir "AppPackages") -Recurse -Filter "*_x86_x64.appxbundle" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $desktopBundle) {
    throw "桌面 bundle 未生成，请检查上面的构建日志。"
}
$desktopBundleOutputName = $desktopBundle.Name.Replace($fullVersion, $publicVersion)
Copy-Item -LiteralPath $desktopBundle.FullName -Destination (Join-Path $versionDir $desktopBundleOutputName) -Force
Write-Host "已转存桌面包：$desktopBundleOutputName" -ForegroundColor Cyan

# ---------- 8.5 收集全部架构依赖（arm / x86 / x64），重命名为 [架构依赖]原名 ----------
function Copy-ArchDependencies {
    param(
        [string]$Arch,
        [string]$Label,
        [string]$TargetDir
    )
    $deps = Get-ChildItem (Join-Path $projectDir "AppPackages") -Recurse -Filter "*.appx" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "\\Dependencies\\$Arch\\" }
    $seen = @{}
    foreach ($dep in $deps) {
        if ($seen.ContainsKey($dep.Name)) { continue }
        $seen[$dep.Name] = $true
        # ${Label} 显式限定变量名，避免 "依赖" 被并入变量名导致前缀为空
        $renamed = "[${Label}依赖]" + $dep.Name
        Copy-Item -LiteralPath $dep.FullName -Destination (Join-Path $TargetDir $renamed) -Force
        Write-Host "  依赖：$renamed" -ForegroundColor Gray
    }
    return $seen.Count
}

$armDepCount = Copy-ArchDependencies -Arch "ARM" -Label "arm" -TargetDir $versionDir
$x86DepCount = Copy-ArchDependencies -Arch "x86" -Label "X86" -TargetDir $versionDir
$x64DepCount = Copy-ArchDependencies -Arch "x64" -Label "X64" -TargetDir $versionDir
Write-Host "已转存全部架构依赖（arm=$armDepCount，x86=$x86DepCount，x64=$x64DepCount）" -ForegroundColor Cyan

# ---------- 9. 内容自检 ----------
Write-Host "`n== 产物自检 ==" -ForegroundColor Green
$verifyFailed = $false
foreach ($bundle in Get-ChildItem -LiteralPath $versionDir -Filter "*.appxbundle") {
    Write-Host ">> $($bundle.Name)" -ForegroundColor Yellow
    $manifestXml = $null
    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $bz = [System.IO.Compression.ZipFile]::OpenRead($bundle.FullName)
        $appxEntry = $bz.Entries | Where-Object {
            $decodedName = [Uri]::UnescapeDataString($_.FullName)
            $decodedName -match "\.appx$" -and $decodedName -notmatch "scale" -and
                (($bundle.Name -match "_arm" -and $decodedName -match "_ARM\.appx$") -or
                 ($bundle.Name -notmatch "_arm" -and $decodedName -match "_x64\.appx$"))
        } | Select-Object -First 1
        $ms = New-Object System.IO.MemoryStream
        $s = $appxEntry.Open()
        $s.CopyTo($ms)
        $s.Close()
        $ms.Position = 0
        $az = New-Object System.IO.Compression.ZipArchive($ms, [System.IO.Compression.ZipArchiveMode]::Read)
        $me = $az.Entries | Where-Object { $_.FullName -eq "AppxManifest.xml" }
        $reader = New-Object System.IO.StreamReader($me.Open())
        $manifestXml = $reader.ReadToEnd()
        $reader.Close()
        $az.Dispose()
        $ms.Dispose()
        $bz.Dispose()
    }
    catch {
        Write-Host "无法读取 bundle 内容：$_" -ForegroundColor Red
        $verifyFailed = $true
        continue
    }

    if ($manifestXml -notmatch 'Version="[0-9]+(\.[0-9]+){1,3}"') {
        Write-Host "  警告：未找到版本号" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($manifestXml -match 'MinVersion="[^1]') {
        Write-Host "  警告：MinVersion 异常（应为 10.0.14393.0）" -ForegroundColor Red
        $verifyFailed = $true
    }
    # 开始菜单按 PackageFamilyName!App 激活，清单必须提供 Id="App" 的应用入口，
    # 且入口要带 uap:VisualElements 并允许出现在应用列表（AppListEntry 不能是 none）。
    if ($manifestXml -notmatch '<Application\s+Id="App"') {
        Write-Host "  警告：清单缺少 <Application Id=`"App`"，开始菜单 !App 无法启动" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($manifestXml -notmatch 'EntryPoint="CX_RAI\.App"') {
        Write-Host "  警告：EntryPoint 不是 CX_RAI.App，与 App.xaml.cs 命名空间不一致" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($manifestXml -notmatch '<uap:VisualElements') {
        Write-Host "  警告：Application 缺少 uap:VisualElements，开始菜单入口无效" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($manifestXml -match 'AppListEntry="none"') {
        Write-Host "  警告：AppListEntry=none，应用不会出现在开始菜单" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($bundle.Name -match "_arm" -and $manifestXml -match "runFullTrust|fullTrustProcess") {
        Write-Host "  警告：ARM 包含 runFullTrust/fullTrustProcess，WP 无法安装！" -ForegroundColor Red
        $verifyFailed = $true
    }
    if ($bundle.Name -notmatch "_arm" -and $manifestXml -notmatch "fullTrustProcess") {
        Write-Host "  警告：桌面包缺少 fullTrustProcess（本地电脑模式不可用）" -ForegroundColor Red
        $verifyFailed = $true
    }
}

Write-Host "`n== AppX 打包完成 ==" -ForegroundColor Green
Write-Host "产物目录：$versionDir" -ForegroundColor Cyan
Get-ChildItem -LiteralPath $versionDir | ForEach-Object {
    $size = if ($_.PSIsContainer) { "" } else { "  ({0:N1} MB)" -f ($_.Length / 1MB) }
    Write-Host ("{0}{1}" -f $_.Name, $size) -ForegroundColor Cyan
}
if ($verifyFailed) {
    Write-Host "存在自检警告，请检查上面的日志后再分发。" -ForegroundColor Red
} else {
    Write-Host "自检全部通过。发布时请把 $versionDir 下两个 bundle 一起上传（WP 更新检查只匹配 _arm 包，桌面匹配含 x86/x64 的包）。" -ForegroundColor Yellow
}

# ---------- 10. 编译桌面安装器 ----------
if ($SkipInstaller) {
    Write-Host "已跳过桌面安装器编译（-SkipInstaller）。" -ForegroundColor Yellow
}
else {
    if (-not (Test-Path -LiteralPath $installerProject)) {
        throw "缺少安装器项目：$installerProject"
    }
    if (-not (Test-Path -LiteralPath $certificateFile)) {
        throw "缺少签名证书：$certificateFile"
    }
    $dotnetCommand = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $dotnetCommand) {
        throw "找不到 dotnet.exe，无法编译自包含桌面安装器。请安装 .NET 8 SDK。"
    }

    function Find-SignTool {
        $candidates = @()
        $fromPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
        if ($fromPath) {
            $candidates += $fromPath.Source
        }
        foreach ($root in @(
            (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"),
            (Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Shared\NuGetPackages")
        )) {
            if (Test-Path -LiteralPath $root) {
                $candidates += Get-ChildItem -LiteralPath $root -Recurse -Filter "signtool.exe" -File -ErrorAction SilentlyContinue |
                    Where-Object { $_.FullName -match "\\x86\\signtool\.exe$" } |
                    Select-Object -ExpandProperty FullName
            }
        }
        $signTool = $candidates |
            Where-Object { $_ } |
            Sort-Object -Unique -Descending |
            Select-Object -First 1
        if (-not $signTool) {
            throw "找不到 signtool.exe，无法为安装器签名。请安装 Windows SDK。"
        }
        return $signTool
    }

    function Sign-InstallerFile {
        param(
            [string]$FilePath,
            [string]$SignToolPath
        )
        $identityArguments = @()
        $hasTimestamp = -not [string]::IsNullOrWhiteSpace($TimestampUrl)

        if (-not [string]::IsNullOrWhiteSpace($SigningPfx)) {
            if (-not (Test-Path -LiteralPath $SigningPfx)) {
                throw "签名 PFX 不存在：$SigningPfx"
            }
            $pfxPassword = [Environment]::GetEnvironmentVariable("CXRAI_SIGNING_PFX_PASSWORD")
            if ($null -eq $pfxPassword) {
                throw "使用 PFX 签名时必须设置环境变量 CXRAI_SIGNING_PFX_PASSWORD，不能把密码写入脚本。"
            }
            $identityArguments += @("/f", $SigningPfx, "/p", $pfxPassword)
        }
        elseif (-not [string]::IsNullOrWhiteSpace($SigningThumbprint)) {
            # /sha1 从当前用户证书存储调用带私钥的代码签名证书。
            $identityArguments += @("/sha1", $SigningThumbprint)
        }
        else {
            throw "未配置代码签名证书。请传入 -SigningPfx 或 -SigningThumbprint。"
        }

        $signArguments = @("sign", "/fd", "SHA256") +
            $(if ($hasTimestamp) { @("/tr", $TimestampUrl, "/td", "SHA256") } else { @() }) +
            $identityArguments + $FilePath
        Write-Host "正在为安装器添加 SHA-256 Authenticode 签名..." -ForegroundColor Yellow
        & $SignToolPath @signArguments
        $signExitCode = $LASTEXITCODE
        if ($signExitCode -ne 0 -and $hasTimestamp) {
            Write-Warning "时间戳签名首次失败，先重试基础 Authenticode 签名，再单独补加时间戳。"
            $signArguments = @("sign", "/fd", "SHA256") + $identityArguments + $FilePath
            & $SignToolPath @signArguments
            $signExitCode = $LASTEXITCODE
            if ($signExitCode -eq 0) {
                Start-Sleep -Milliseconds 500
                & $SignToolPath timestamp /tr $TimestampUrl /td SHA256 $FilePath
                if ($LASTEXITCODE -eq 0) {
                    Write-Host "已补加 RFC3161 时间戳。" -ForegroundColor Cyan
                }
                else {
                    Write-Warning "无法补加时间戳，保留无时间戳签名。"
                }
            }
        }
        if ($signExitCode -ne 0) {
            throw "安装器数字签名失败。"
        }

        $signature = Get-AuthenticodeSignature -FilePath $FilePath
        if (-not $signature.SignerCertificate -or $signature.Status -eq "NotSigned") {
            throw "签名命令已返回成功，但未检测到有效的嵌入式签名。"
        }
        if ($signature.Status -ne "Valid") {
            Write-Warning "安装器已签名，但证书链状态为 $($signature.Status)。若要避免 Defender/SmartScreen 警告，请使用受信任 CA 的 OV/EV 代码签名证书。"
        }
        Write-Host "已签名：$($signature.SignerCertificate.Subject)（状态：$($signature.Status)）" -ForegroundColor Cyan
    }

    $signToolPath = $null
    if (-not $SkipInstallerSigning) {
        $signToolPath = Find-SignTool
    }

    $installerPayloadDir = Join-Path $versionDir ".installer-payload"
    if (Test-Path -LiteralPath $installerPayloadDir) {
        Remove-Item -LiteralPath $installerPayloadDir -Recurse -Force
    }
    foreach ($stalePublishDir in @(
        (Join-Path $versionDir ".installer-publish-x86"),
        (Join-Path $versionDir ".installer-publish-x64")
    )) {
        if (Test-Path -LiteralPath $stalePublishDir) {
            Remove-Item -LiteralPath $stalePublishDir -Recurse -Force
        }
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $installerPayloadDir "Dependencies\x86") | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $installerPayloadDir "Dependencies\x64") | Out-Null
    Get-ChildItem -LiteralPath $versionDir -File -Filter "*_Setup*.exe" -ErrorAction SilentlyContinue |
        Remove-Item -Force -ErrorAction SilentlyContinue

    try {
        Copy-Item -LiteralPath $desktopBundle.FullName -Destination (Join-Path $installerPayloadDir "CX RAI.appxbundle") -Force
        Copy-Item -LiteralPath $certificateFile -Destination (Join-Path $installerPayloadDir "CX RAI.cer") -Force

        function Stage-InstallerDependencies {
            param(
                [string]$Label,
                [string]$Architecture
            )
            $prefix = "[${Label}依赖]"
            $targetDir = Join-Path $installerPayloadDir "Dependencies\$Architecture"
            $dependencies = Get-ChildItem -LiteralPath $versionDir -File -Filter "*.appx" |
                Where-Object { $_.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) }
            if (-not $dependencies) {
                throw "未找到安装器需要的 $Architecture 架构依赖。"
            }
            foreach ($dependency in $dependencies) {
                $dependencyName = $dependency.Name.Substring($prefix.Length)
                Copy-Item -LiteralPath $dependency.FullName -Destination (Join-Path $targetDir $dependencyName) -Force
            }
            Write-Host "已准备安装器依赖：$Architecture（$($dependencies.Count) 个）" -ForegroundColor Cyan
        }

        Stage-InstallerDependencies -Label "X86" -Architecture "x86"
        Stage-InstallerDependencies -Label "X64" -Architecture "x64"

        function Publish-DesktopInstaller {
            # 安装器本身固定为 x86，避免在 x86 系统上出现第二个安装包；
            # 运行时仍根据系统架构选择 x86/x64 AppX 依赖。
            $architecture = "x86"
            $publishDir = Join-Path $versionDir ".installer-publish-$architecture"
            if (Test-Path -LiteralPath $publishDir) {
                Remove-Item -LiteralPath $publishDir -Recurse -Force
            }
            New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

            Write-Host "`n>> 编译 32 位双架构桌面安装器" -ForegroundColor Yellow
            & $dotnetCommand.Source publish $installerProject `
                --configuration $Configuration `
                --runtime "win-$architecture" `
                --self-contained true `
                --output $publishDir `
                "/p:InstallerPayloadDir=$installerPayloadDir" `
                "/p:InstallerVersion=$fullVersion" `
                "/p:PublishSingleFile=true" `
                "/p:IncludeAllContentForSelfExtract=true" `
                "/p:EnableCompressionInSingleFile=true"
            if ($LASTEXITCODE -ne 0) {
                throw "桌面安装器编译失败"
            }

            $installerBinary = Join-Path $publishDir "CXRAIInstaller.exe"
            if (-not (Test-Path -LiteralPath $installerBinary)) {
                throw "安装器编译完成但未找到 EXE：$installerBinary"
            }
            $installerOutput = Join-Path $versionDir "CX RAI_${publicVersion}_Setup.exe"
            Copy-Item -LiteralPath $installerBinary -Destination $installerOutput -Force
            Remove-Item -LiteralPath $publishDir -Recurse -Force
            if ($SkipInstallerSigning) {
                Write-Warning "已跳过安装器数字签名（-SkipInstallerSigning）。"
            }
            else {
                Sign-InstallerFile -FilePath $installerOutput -SignToolPath $signToolPath
            }
            Write-Host "已生成桌面安装器：$([System.IO.Path]::GetFileName($installerOutput))" -ForegroundColor Cyan
        }

        Publish-DesktopInstaller
    }
    finally {
        if (Test-Path -LiteralPath $installerPayloadDir) {
            Remove-Item -LiteralPath $installerPayloadDir -Recurse -Force
        }
    }
}

Write-Host "`n== 最终产物 ==" -ForegroundColor Green
Get-ChildItem -LiteralPath $versionDir | ForEach-Object {
    $size = if ($_.PSIsContainer) { "" } else { "  ({0:N1} MB)" -f ($_.Length / 1MB) }
    Write-Host ("{0}{1}" -f $_.Name, $size) -ForegroundColor Cyan
}

Write-Host "`nWP 侧载安装顺序（重要）：先装 $versionDir 下 [arm依赖]* 的依赖，再装 _arm.appxbundle。" -ForegroundColor Yellow
Write-Host "32 位双架构桌面安装器会自动安装证书、打开旁加载、选择系统架构依赖并安装 CX RAI；安装成功后会询问是否删除安装包。" -ForegroundColor Yellow
