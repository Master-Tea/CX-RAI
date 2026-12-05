param([string]$LogDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\remote-regression'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$LogDirectory = [IO.Path]::GetFullPath($LogDirectory)
New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null
$programFilesX86 = [Environment]::GetFolderPath('ProgramFilesX86')
$vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($vs)) { throw 'MSBuild/Visual Studio Build Tools not installed; executable regression is required' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
$kitsRoot = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -ErrorAction SilentlyContinue).KitsRoot10
if ([string]::IsNullOrWhiteSpace($kitsRoot)) { $kitsRoot = Join-Path $programFilesX86 'Windows Kits\10' }
$metadata = Get-ChildItem -LiteralPath (Join-Path $kitsRoot 'UnionMetadata') -Directory | Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Windows.winmd')) } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if ($null -eq $metadata) { throw 'Windows SDK union metadata not installed; do not skip the executable regression' }
$sdkArg = '/p:WindowsSdkMetadataPath=' + (Join-Path $metadata.FullName 'Windows.winmd')
"MSBuild=$msbuild"; "WindowsSdkMetadataPath=$(Join-Path $metadata.FullName 'Windows.winmd')"
& $msbuild (Join-Path $PSScriptRoot 'CxRemoteHelperHarness.csproj') $sdkArg /t:Build /v:minimal /nologo *> (Join-Path $LogDirectory 'harness-build.log')
if ($LASTEXITCODE -ne 0) { throw "Regression harness build failed: $LogDirectory" }
& $msbuild (Join-Path $root 'CXRAIHelper\CXRAIHelper.csproj') $sdkArg /t:Build /p:Configuration=Release /p:Platform=AnyCPU /v:minimal /nologo *> (Join-Path $LogDirectory 'helper-build.log')
if ($LASTEXITCODE -ne 0) { throw "Helper build failed: $LogDirectory" }
& $msbuild (Join-Path $root 'CXRAIHelperAdmin\CXRAIHelperAdmin.csproj') /t:Build /p:Configuration=Release /p:Platform=AnyCPU /v:minimal /nologo *> (Join-Path $LogDirectory 'admin-helper-build.log')
if ($LASTEXITCODE -ne 0) { throw "Admin helper build failed: $LogDirectory" }
$exe = Join-Path $PSScriptRoot 'bin\RemoteHelper\CxRemoteHelperHarness.exe'
# Execute the actual ServerConfig token methods with a fake vault/invalidation sink.
$config = Get-Content -LiteralPath (Join-Path $root 'CX RAI\Models\ServerConfig.cs') -Raw -Encoding UTF8
$methodStart = $config.IndexOf('        public static void SetToken(string token)')
$methodEnd = $config.IndexOf('        public static void ClearAccessToken()', $methodStart)
if ($methodStart -lt 0 -or $methodEnd -le $methodStart) { throw 'Production token method extraction failed' }
$template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CxRemoteTokenUpdateHarness.cs') -Raw -Encoding UTF8
$source = $template.Replace('/*SERVER_CONFIG_TOKEN_METHODS*/', $config.Substring($methodStart, $methodEnd - $methodStart))
$parts = @($source, (Get-Content -LiteralPath (Join-Path $root 'Shared\RemoteDeviceSnapshot.cs') -Raw -Encoding UTF8), (Get-Content -LiteralPath (Join-Path $root 'Shared\RemoteCredentialPolicy.cs') -Raw -Encoding UTF8))
$usings = foreach ($part in $parts) { [regex]::Matches($part, '(?m)^using [^\r\n]+;') | ForEach-Object { $_.Value } }
$bodies = foreach ($part in $parts) { [regex]::Replace($part, '(?m)^using [^\r\n]+;', '') }
$source = (($usings | Select-Object -Unique) -join [Environment]::NewLine) + [Environment]::NewLine + ($bodies -join [Environment]::NewLine)
Add-Type -TypeDefinition $source -ReferencedAssemblies @('System.dll','System.Core.dll','System.Xml.dll','System.Runtime.Serialization.dll') -WarningAction SilentlyContinue
[RemoteTokenUpdateHarness]::Run() | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-token-update.log')
# Keep nested synthetic package/bridge paths below .NET Framework MAX_PATH, regardless of log nesting.
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('cxr-' + [Guid]::NewGuid().ToString('N'))
"SyntheticScratchDirectory=$scratch"
# Only fabricated credentials and synthetic lifetime state; never start/stop/install the real user app.
& $exe *> (Join-Path $LogDirectory 'behavior.log')
if ($LASTEXITCODE -ne 0) { throw "Behavior assertions failed: $LogDirectory" }
& $exe write $scratch *> (Join-Path $LogDirectory 'protection-write.log')
if ($LASTEXITCODE -ne 0) { throw "Windows protected write failed: $LogDirectory" }
& $exe read $scratch *> (Join-Path $LogDirectory 'protection-read.log')
if ($LASTEXITCODE -ne 0) { throw "Cross-process protection/tamper tests failed: $LogDirectory" }
& $exe lifetime (Join-Path $root 'CXRAIHelper\bin\Release\CXRAIHelper.exe') (Join-Path $scratch 'lifetime') *> (Join-Path $LogDirectory 'lifetime.log')
if ($LASTEXITCODE -ne 0) { throw "Actual helper lifetime tests failed: $LogDirectory" }
& $exe bridge (Join-Path $root 'CXRAIHelperAdmin\bin\Release\CXRAIHelperAdmin.exe') (Join-Path $scratch 'admin-bridge') *> (Join-Path $LogDirectory 'admin-bridge.log')
if ($LASTEXITCODE -ne 0) { throw "Actual admin bridge tests failed: $LogDirectory" }
foreach ($file in @('behavior.log','native-token-update.log','protection-write.log','protection-read.log','lifetime.log','admin-bridge.log')) { Get-Content -LiteralPath (Join-Path $LogDirectory $file) }
