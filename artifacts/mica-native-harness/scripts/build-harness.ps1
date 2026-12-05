param(
    [ValidateSet('Baseline','Current','Both')]
    [string]$Variant = 'Current',
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Debug',
    [ValidateSet('x64')][string]$Platform = 'x64',
    [string]$CurrentRevision = '51a63f5',
    [string]$CurrentSourceRoot = '',
    [string]$QaVersion = '0.1.2.0'
)
$ErrorActionPreference = 'Stop'
$harnessRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $harnessRoot 'src\MicaNativeHarness\MicaNativeHarness.csproj'
$safeVariant = $Variant.ToLowerInvariant()
$logDir = Join-Path $harnessRoot 'reports\buildlogs'
if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }

$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw "Visual Studio discovery failed: vswhere.exe not found at $vswhere" }
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($vs)) { throw 'Visual Studio or Build Tools with Microsoft.Component.MSBuild was not found' }
$msbuild = Join-Path $vs 'MSBuild/Current/Bin/MSBuild.exe'
if (!(Test-Path -LiteralPath $msbuild -PathType Leaf)) { throw "MSBuild executable not found: $msbuild" }
$results = @()
foreach ($one in @('Baseline','Current')) {
    if ($Variant -ne 'Both' -and $Variant -ne $one) { continue }
    $log = Join-Path $logDir ("build-{0}-{1}-{2}.log" -f $safeVariant,$one.ToLowerInvariant(),$Configuration.ToLowerInvariant())
    $variantLower = $one.ToLowerInvariant()
    & (Join-Path $PSScriptRoot 'prepare-snapshots.ps1') -Variant $one -CurrentRevision $CurrentRevision -CurrentSourceRoot $CurrentSourceRoot | Out-Null
    $manifestPath = Join-Path $harnessRoot 'src/MicaNativeHarness/Package.appxmanifest'
    [xml]$manifestXml = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
    $manifestXml.Package.Identity.Name = 'MicaNativeHarness.QA.' + $one
    $manifestXml.Package.Identity.Version = $QaVersion
    $manifestXml.Save($manifestPath)
    $normalizedRoot = $harnessRoot.Replace('\', '/') + '/'
    $msbuildArguments = @(
        $project,
        '/t:Restore;Rebuild',
        "/p:Configuration=$Configuration",
        "/p:Platform=$Platform",
        "/p:HarnessRoot=$normalizedRoot",
        "/p:HarnessSnapshotVariant=$variantLower",
        '/p:AppxPackageSigningEnabled=false',
        '/p:GenerateTestArtifacts=false',
        '/p:GenerateAppxPackageOnBuild=true',
        '/nodeReuse:false',
        "/p:AppxPackageDir=${normalizedRoot}build/$variantLower-packages/",
        '/v:minimal',
        '/nologo'
    )
    & $msbuild @msbuildArguments 2>&1 | Tee-Object -FilePath $log
    if ($LASTEXITCODE -ne 0) { throw "MSBuild failed for $one; see $log" }
    & (Join-Path $PSScriptRoot 'prepare-layout.ps1') -Variant $one -ExpectedVersion $QaVersion | Out-Null
    $results += [pscustomobject]@{ Variant=$one; Log=$log; ExitCode=$LASTEXITCODE }
}
$results | Format-Table -AutoSize | Out-String -Width 250