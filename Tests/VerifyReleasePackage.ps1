<#
.SYNOPSIS
Read-only release preflight or signed package audit. Never builds, signs, installs or exports keys.
.DESCRIPTION
Preflight checks source manifests, SDK/tools, current-user signing certificate metadata,
and the public CER required by the existing packaging script. A missing CER is a failure.
Packages inspects actual bundle/application manifests, helpers (PE + CLR flags), signatures,
SHA256 and makepri resource maps. Outputs are confined to artifacts/release-audit/<unique run>.
A successful audit is artifact evidence, NOT installed-device or performance acceptance.
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File Tests\VerifyReleasePackage.ps1 -Mode Preflight -Version 1.8.22
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File Tests\VerifyReleasePackage.ps1 -Mode Packages -Version 1.8.22
#>
[CmdletBinding()]
param(
    [ValidateSet('Preflight','Packages')][string]$Mode = 'Preflight',
    [ValidatePattern('^1\.8\.\d{1,2}$')][string]$Version = '1.8.22',
    [string]$PackageDirectory = '',
    [ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$SigningThumbprint = '398AC054219A8089BB8F98E7E0C55AA6054C3866',
    [string]$SdkVersion = '10.0.19041.0'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$root = Split-Path $PSScriptRoot -Parent
$fullVersion = "$Version.0"
if (!$PackageDirectory) { $PackageDirectory = Join-Path $root "发布包\$Version" }
$PackageDirectory = [IO.Path]::GetFullPath($PackageDirectory)
$audit = Join-Path $root ('artifacts\release-audit\{0}-{1}-{2}' -f $Mode,(Get-Date -Format 'yyyyMMdd-HHmmss'),[Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $audit -Force | Out-Null
$checks = New-Object 'System.Collections.Generic.List[object]'
$evidence = New-Object 'System.Collections.Generic.List[object]'
function Check([bool]$OK, [string]$Name, [string]$Detail = '') {
    $checks.Add([pscustomobject]@{Name=$Name; Passed=$OK; Detail=$Detail})
    Write-Host (('{0}: {1} {2}' -f $(if($OK){'PASS'}else{'FAIL'}),$Name,$Detail))
}
function Inspect([string]$Name, [scriptblock]$Action) {
    try { & $Action } catch { Check $false $Name $_.Exception.Message }
}
function Load-Xml([string]$Text) {
    $doc = New-Object Xml.XmlDocument
    $doc.XmlResolver = $null
    $doc.LoadXml($Text)
    return ,$doc
}
function Check-Manifest($Doc, [bool]$Mobile, [string]$Label, [string]$Arch = '') {
    $identity = $Doc.SelectSingleNode('/*[local-name()="Package"]/*[local-name()="Identity"]')
    Check ($identity.GetAttribute('Version') -eq $fullVersion) "$Label version" $identity.GetAttribute('Version')
    Check ($identity.GetAttribute('Name') -eq 'CX-Work-CX-RAI-RICK') "$Label identity"
    Check ($identity.GetAttribute('Publisher') -eq 'CN=CX-RAI-MasterTea') "$Label publisher"
    if ($Arch) { Check ($identity.GetAttribute('ProcessorArchitecture') -eq $Arch) "$Label architecture" $Arch }
    $caps = @($Doc.SelectNodes('//*[local-name()="Capabilities"]/*') | ForEach-Object { $_.GetAttribute('Name') })
    $fullTrust = @($Doc.SelectNodes('//*[local-name()="Extension" and @Category="windows.fullTrustProcess"]'))
    if ($Mobile) {
        Check (@($caps | Where-Object { $_ -in @('runFullTrust','confirmAppClose','allowElevation','broadFileSystemAccess') }).Count -eq 0) "$Label no desktop capabilities"
        Check ($fullTrust.Count -eq 0) "$Label no fullTrustProcess"
        Check (@($Doc.SelectNodes('//*[local-name()="Extension" and contains(@Executable,"CXRAIHelper")]')).Count -eq 0) "$Label no helper extension"
    } else {
        Check ($caps -contains 'runFullTrust') "$Label runFullTrust"
        Check (@($fullTrust | Where-Object { $_.GetAttribute('Executable') -eq 'CXRAIHelper.exe' }).Count -gt 0) "$Label helper entrypoint"
        $helperApp = $Doc.SelectSingleNode('//*[local-name()="Application" and @Id="Helper"]')
        Check ($null -ne $helperApp -and $helperApp.GetAttribute('Executable') -eq 'CXRAIHelper.exe' -and $helperApp.GetAttribute('EntryPoint') -eq 'Windows.FullTrustApplication') "$Label separate Helper application identity"
        Check ($null -ne $helperApp -and $null -ne $helperApp.SelectSingleNode('*[local-name()="VisualElements" and @AppListEntry="none"]')) "$Label background Helper hidden from app list"
        $chatFlowApp = $Doc.SelectSingleNode('//*[local-name()="Application" and @Id="ChatFlow"]')
        Check ($null -ne $chatFlowApp -and $chatFlowApp.GetAttribute('Executable') -eq 'CXRAIChatFlow.exe' -and $chatFlowApp.GetAttribute('EntryPoint') -eq 'Windows.FullTrustApplication') "$Label separate ChatFlow application identity"
        Check ($null -ne $chatFlowApp -and $null -ne $chatFlowApp.SelectSingleNode('*[local-name()="VisualElements" and @AppListEntry="none"]')) "$Label ChatFlow hidden from app list"
        Check (@($fullTrust | Where-Object { $_.ParentNode.ParentNode.GetAttribute('Id') -eq 'ChatFlow' -and $_.GetAttribute('Executable') -eq 'CXRAIChatFlow.exe' }).Count -eq 1) "$Label ChatFlow full-trust entrypoint"
        Check (@($fullTrust | Where-Object { $_.ParentNode.ParentNode.GetAttribute('Id') -notin @('Helper','ChatFlow') }).Count -eq 0) "$Label full-trust launch uses explicit app identities"
    }
    $app = $Doc.SelectSingleNode('//*[local-name()="Application" and @Id="App"]')
    Check ($null -ne $app -and $app.GetAttribute('EntryPoint') -eq 'CX_RAI.App') "$Label application entrypoint"
    if ($Arch) {
        Check ($null -ne $app -and $app.GetAttribute('Executable') -eq 'CX RAI.exe') "$Label production executable"
    }
    $family = $Doc.SelectSingleNode('//*[local-name()="TargetDeviceFamily"]')
    Check ($family.GetAttribute('MinVersion') -eq '10.0.14393.0') "$Label minimum OS"
}
function Find-Entry($Zip, [string]$Name) {
    $entry = $Zip.GetEntry($Name)
    if ($entry) { return $entry }
    # APPX uses OPC part names: spaces may be percent-encoded in the ZIP.
    $matches = @($Zip.Entries | Where-Object { [Uri]::UnescapeDataString($_.FullName) -ceq $Name })
    if ($matches.Count -gt 1) { throw "Ambiguous archive part: $Name" }
    if ($matches.Count -eq 1) { return $matches[0] }
    return $null
}
function Read-ZipXml($Zip, [string]$Name) {
    $entry = Find-Entry $Zip $Name
    if (!$entry) { throw "Archive missing $Name" }
    $reader = New-Object IO.StreamReader($entry.Open())
    try { return Load-Xml ($reader.ReadToEnd()) } finally { $reader.Dispose() }
}
function Copy-Entry($Zip, [string]$EntryName, [string]$Destination) {
    $entry = Find-Entry $Zip $EntryName
    if (!$entry) { throw "Archive missing $EntryName" }
    # Destination is constructed by this script, never from an untrusted archive path.
    $inputStream = $entry.Open()
    $outputStream = [IO.File]::Create($Destination)
    try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose(); $inputStream.Dispose() }
}
function Check-OfflineAssets($Zip, [string]$Label) {
    foreach ($directory in @('Mermaid','MaterialSymbols','ThirdParty','FirstLight')) {
        $sourceDirectory = Join-Path $root "CX RAI\Assets\$directory"
        foreach ($file in Get-ChildItem -LiteralPath $sourceDirectory -File -Recurse) {
            $relative = $file.FullName.Substring($sourceDirectory.Length + 1).Replace('\','/')
            $entry = Find-Entry $Zip "Assets/$directory/$relative"
            $actual = ''
            if ($entry) {
                $stream = $entry.Open()
                $sha = [Security.Cryptography.SHA256]::Create()
                try { $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
                finally { $sha.Dispose(); $stream.Dispose() }
            }
            $expected = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            Check ($null -ne $entry -and $actual -ceq $expected) "$Label offline asset $directory/$relative" $actual
        }
    }
    $unverifiedIcons = @($Zip.Entries | Where-Object { [Uri]::UnescapeDataString($_.FullName) -match '^Assets/File icon/' })
    Check ($unverifiedIcons.Count -eq 0) "$Label excludes file icons without verified provenance"
}
function Get-PE([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $r = New-Object IO.BinaryReader($stream)
    try {
        if ($r.ReadUInt16() -ne 0x5a4d) { throw 'Missing DOS header' }
        $stream.Position=0x3c; $pe=$r.ReadUInt32(); $stream.Position=$pe
        if ($r.ReadUInt32() -ne 0x4550) { throw 'Missing PE header' }
        $machine=$r.ReadUInt16(); $sections=$r.ReadUInt16()
        $stream.Position=$pe+20; $optionalSize=$r.ReadUInt16()
        $optional=$pe+24; $stream.Position=$optional; $magic=$r.ReadUInt16()
        if ($magic -notin @(0x10b,0x20b)) { throw 'Invalid optional header' }
        $dirOffset = if($magic -eq 0x10b){96}else{112}
        $stream.Position=$optional+$dirOffset+14*8; $clrRva=$r.ReadUInt32()
        $flags=[uint32]0
        if ($clrRva) {
            $found=$false
            for($i=0;$i -lt $sections;$i++) {
                $stream.Position=$optional+$optionalSize+$i*40+8
                $virtualSize=$r.ReadUInt32(); $rva=$r.ReadUInt32(); $rawSize=$r.ReadUInt32(); $raw=$r.ReadUInt32()
                if($clrRva -ge $rva -and $clrRva -lt $rva+[Math]::Max($virtualSize,$rawSize)) {
                    $stream.Position=$raw+($clrRva-$rva)+16; $flags=$r.ReadUInt32(); $found=$true; break
                }
            }
            if(!$found){throw 'CLR header outside PE sections'}
        }
        $kind = switch($machine) {
            0x14c { if($clrRva -and ($flags -band 1)) { if($flags -band 0x20000){'AnyCPU-Prefer32Bit'}elseif($flags -band 2){'x86'}else{'AnyCPU'} } else {'x86'} }
            0x8664 {'x64'}
            0x1c4 {'ARM'}
            0xaa64 {'ARM64'}
            default {'Unknown'}
        }
        return [pscustomobject]@{Path=$Path; Machine=('0x{0:X4}' -f $machine); ClrFlags=('0x{0:X8}' -f $flags); Architecture=$kind}
    } finally { $r.Dispose() }
}
$sdkBin = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin\$SdkVersion\x64"
$makepri = Join-Path $sdkBin 'makepri.exe'
$signtool = Join-Path $sdkBin 'signtool.exe'
function Check-Signature([string]$Path, [string]$Label) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    Check ($sig.Status -eq 'Valid') "$Label Authenticode" ([string]$sig.Status)
    Check ($null -ne $sig.SignerCertificate -and $sig.SignerCertificate.Thumbprint -eq $SigningThumbprint) "$Label signer"
    $evidence.Add([pscustomobject]@{File=$Path; Signature=[string]$sig.Status; Timestamped=($null -ne $sig.TimeStamperCertificate)})
    & $signtool verify /pa /all /v $Path *> (Join-Path $audit "$Label-signature.log")
    Check ($LASTEXITCODE -eq 0) "$Label signtool verification"
}
function Check-Pri($Zip, [string]$Label) {
    $pri = Join-Path $audit "$Label-resources.pri"
    Copy-Entry $Zip 'resources.pri' $pri
    $dump = Join-Path $audit "$Label-pri.xml"
    & $makepri dump /if $pri /of $dump /dt detailed /o *> (Join-Path $audit "$Label-makepri.log")
    if ($LASTEXITCODE -ne 0) { throw "makepri failed: $LASTEXITCODE" }
    $doc = Load-Xml ([IO.File]::ReadAllText($dump))
    $qaResources = @($doc.SelectNodes('//NamedResource') | Where-Object {
        $_.GetAttribute('uri') -match '(?i)(FullPageQA|ChatRichQA|NativeHarness|/HarnessPage\.(xaml|xbf)$)'
    })
    Check ($qaResources.Count -eq 0) "$Label PRI excludes QA pages" (($qaResources | ForEach-Object { $_.GetAttribute('uri') }) -join ', ')
    # Use actual PRI named resources; a loose search for page names can match framework strings.
    foreach ($page in $script:requiredPages) {
        $xbf = $page -replace '\.xaml$','.xbf'
        $suffix = '/Files/' + $xbf
        $nodes = @($doc.SelectNodes('//NamedResource') | Where-Object { $_.GetAttribute('uri').EndsWith($suffix,[StringComparison]::OrdinalIgnoreCase) })
        Check ($nodes.Count -gt 0) "$Label PRI $page"
        foreach ($node in $nodes) {
            $candidates = @($node.SelectNodes('Candidate'))
            Check ($candidates.Count -gt 0) "$Label PRI candidates" $page
            foreach ($candidate in $candidates) {
                if ($candidate.GetAttribute('type') -eq 'EmbeddedData') {
                    $data = [Convert]::FromBase64String($candidate.SelectSingleNode('Base64Value').InnerText)
                    Check ($data.Length -gt 4 -and $data[0] -eq 0x58 -and $data[1] -eq 0x42 -and $data[2] -eq 0x46 -and $data[3] -eq 0) "$Label embedded XBF" $page
                } elseif ($candidate.GetAttribute('type') -eq 'Path') {
                    $value = $candidate.SelectSingleNode('Value').InnerText
                    $backing = Find-Entry $Zip ($value.Replace('\','/'))
                    Check ($null -ne $backing -and $backing.Length -gt 0) "$Label PRI backing" $value
                } else { Check $false "$Label unsupported PRI candidate" $candidate.GetAttribute('type') }
            }
        }
    }
    # Both selectable UI languages must be present in the application package itself;
    # a language-only resource package is not enough for a manual language override.
    $languageHeader = @($doc.SelectNodes('//NamedResource') | Where-Object {
        $_.GetAttribute('uri').EndsWith('/Resources/UiLanguagePicker/Header',[StringComparison]::OrdinalIgnoreCase)
    })
    $languageCandidates = @($languageHeader | ForEach-Object { $_.SelectNodes('Candidate') })
    $languageValues = @($languageCandidates | ForEach-Object {
        $_.SelectNodes('QualifierSet/Qualifier[@name="Language"]') | ForEach-Object { $_.GetAttribute('value').ToUpperInvariant() }
    })
    Check ($languageValues -contains 'ZH-CN') "$Label PRI Chinese UI language"
    Check ($languageValues -contains 'EN-US') "$Label PRI English UI language"
}
function Check-XamlActivationMetadata([string]$Arch, [string]$Label) {
    if ($Arch -notin @('arm','x86','x64')) { throw "Unsupported Release metadata architecture: $Arch" }
    $metadataPath = Join-Path $root "CX RAI\obj\$Arch\Release\XamlTypeInfo.g.cs"
    if (!(Test-Path -LiteralPath $metadataPath -PathType Leaf)) {
        Check $false "$Label Release XAML metadata exists" $metadataPath
        return
    }
    $metadata = [IO.File]::ReadAllText($metadataPath)
    $evidence.Add([pscustomobject]@{File=$metadataPath; Architecture=$Arch; SHA256=(Get-FileHash -LiteralPath $metadataPath -Algorithm SHA256).Hash; Kind='Generated Release XAML activation metadata'})
    # XBF presence alone does not register Frame navigation activators in Release.
    $create = [regex]::Match($metadata, '(?s)\bCreateXamlType\s*\(\s*int\s+typeIndex\s*\)\s*\{(?<body>.*?)\breturn\s+xamlType\s*;\s*\}')
    Check $create.Success "$Label Release XAML type factory"
    foreach ($page in $script:requiredPages) {
        $xaml = Load-Xml ([IO.File]::ReadAllText((Join-Path (Join-Path $root 'CX RAI') $page)))
        # Theme dictionaries are compiled resources, not Frame navigation targets.
        if ($xaml.DocumentElement.LocalName -eq 'ResourceDictionary') { continue }
        $type = $xaml.DocumentElement.GetAttribute('Class','http://schemas.microsoft.com/winfx/2006/xaml')
        if ($xaml.DocumentElement.LocalName -notin @('Page','UserControl') -or [string]::IsNullOrWhiteSpace($type)) {
            Check $false "$Label registered XAML x:Class" $page
            continue
        }
        $escapedType = [regex]::Escape($type)
        $names = [regex]::Matches($metadata, '\b_typeNameTable\s*\[\s*(?<index>\d+)\s*\]\s*=\s*"' + $escapedType + '"\s*;')
        if ($names.Count -ne 1) {
            Check $false "$Label XAML activation $type" 'Missing or ambiguous name-table entry'
            continue
        }
        $index = $names[0].Groups['index'].Value
        $types = [regex]::Matches($metadata, '\b_typeTable\s*\[\s*' + $index + '\s*\]\s*=\s*typeof\s*\(\s*(?<type>[^)]+)\s*\)\s*;')
        $typeOK = $types.Count -eq 1 -and $types[0].Groups['type'].Value.Trim() -ceq "global::$type"
        $cases = [regex]::Matches($create.Groups['body'].Value, '(?ms)^\s*case\s+' + $index + '\s*:(?<body>.*?)(?=^\s*(?:case\s+\d+\s*:|default\s*:)|\z)')
        if ($xaml.DocumentElement.LocalName -eq 'UserControl') {
            $bindingPath = Join-Path (Split-Path $metadataPath) ([IO.Path]::ChangeExtension($page, '.g.i.cs'))
            $binding = [IO.File]::ReadAllText($bindingPath)
            $baseOK = $cases.Count -eq 1 -and $cases[0].Value.Contains('GetXamlTypeByName("Windows.UI.Xaml.Controls.UserControl")')
            $loaderOK = $binding.Contains('"ms-appx:///' + $page + '"') -and $binding.Contains('LoadComponent(this, resourceLocator,')
            Check ($typeOK -and $baseOK -and $loaderOK) "$Label XAML control binding $type" "index=$index type=$typeOK base=$baseOK loader=$loaderOK"
            continue
        }
        $activators = @()
        if ($cases.Count -eq 1) {
            $activators = @([regex]::Matches($cases[0].Groups['body'].Value, '\buserType\.Activator\s*=\s*(?<method>[A-Za-z_]\w*)\s*;'))
        }
        $constructorOK = $false
        if ($activators.Count -eq 1) {
            $method = [regex]::Escape($activators[0].Groups['method'].Value)
            $constructors = [regex]::Matches($metadata, '\bprivate\s+object\s+' + $method + '\s*\(\s*\)\s*\{\s*return\s+new\s+global::' + $escapedType + '\s*\(\s*\)\s*;\s*\}')
            $constructorOK = $constructors.Count -eq 1
        }
        Check ($typeOK -and $cases.Count -eq 1 -and $activators.Count -eq 1 -and $constructorOK) "$Label XAML activation $type" "index=$index type=$typeOK case=$($cases.Count) activator=$($activators.Count) constructor=$constructorOK"
    }
}
# Page inventory follows the current project, not historical filename assumptions.
$projectXml = Load-Xml ([IO.File]::ReadAllText((Join-Path $root 'CX RAI\CX RAI.csproj')))
$requiredPages = @($projectXml.SelectNodes('//*[local-name()="Page"]') | ForEach-Object { $_.GetAttribute('Include').Replace('\','/') })
Check ($requiredPages.Count -ge 20) 'source page inventory' ([string]$requiredPages.Count)
Check (Test-Path -LiteralPath $makepri) 'makepri tool' $makepri
Check (Test-Path -LiteralPath $signtool) 'signtool tool' $signtool
if ($Mode -eq 'Preflight') {
    Inspect 'desktop source manifest' { Check-Manifest (Load-Xml ([IO.File]::ReadAllText((Join-Path $root 'CX RAI\Package.appxmanifest')))) $false 'desktop source' }
    Inspect 'mobile source manifest' { Check-Manifest (Load-Xml ([IO.File]::ReadAllText((Join-Path $root 'CX RAI\Package.Mobile.appxmanifest')))) $true 'mobile source' }
    Inspect 'signing metadata' {
        $thumb = $projectXml.SelectSingleNode('//*[local-name()="PackageCertificateThumbprint"]').InnerText.Trim()
        $keyFile = $projectXml.SelectSingleNode('//*[local-name()="PackageCertificateKeyFile"]').InnerText.Trim()
        Check ($thumb -eq $SigningThumbprint) 'project signing thumbprint'
        Check ([string]::IsNullOrWhiteSpace($keyFile)) 'project uses certificate store, not PFX'
        Check ($projectXml.SelectSingleNode('//*[local-name()="AppxPackageSigningEnabled"]').InnerText -eq 'True') 'package signing enabled'
        $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$SigningThumbprint"
        $evidence.Add([pscustomobject]@{Subject=$cert.Subject; Thumbprint=$cert.Thumbprint; NotBefore=$cert.NotBefore; NotAfter=$cert.NotAfter; HasPrivateKey=$cert.HasPrivateKey})
        Check ($cert.Subject -eq 'CN=CX-RAI-MasterTea') 'certificate matches publisher'
        Check ($cert.HasPrivateKey) 'store certificate HasPrivateKey'
        Check ((Get-Date) -ge $cert.NotBefore -and (Get-Date) -lt $cert.NotAfter) 'certificate validity'
        Check (@($cert.EnhancedKeyUsageList | Where-Object { [string]$_.ObjectId -eq '1.3.6.1.5.5.7.3.3' }).Count -gt 0) 'code signing EKU'
        $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
        try { $chain.ChainPolicy.RevocationMode='NoCheck'; Check ($chain.Build($cert)) 'local certificate chain (offline, no revocation check)' } finally { $chain.Dispose() }
    }
    Inspect 'installer public certificate' {
        $cerPath = Join-Path $root '发布包\zhengshu.cer'
        Check (Test-Path -LiteralPath $cerPath) 'installer public CER exists' $cerPath
        if (Test-Path -LiteralPath $cerPath) {
            $cer = New-Object Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
            try { Check ($cer.Thumbprint -eq $SigningThumbprint -and !$cer.HasPrivateKey) 'installer public CER identity' } finally { $cer.Dispose() }
        }
    }
    Inspect 'build tools' {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
        Check (Test-Path -LiteralPath (Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe')) 'MSBuild'
        $sdks = @(& dotnet --list-sdks)
        Check ($LASTEXITCODE -eq 0 -and @($sdks | Where-Object { $_ -match '^(8|9|[1-9][0-9])\.' }).Count -gt 0) 'SDK supports net8 installer' ($sdks -join '; ')
        foreach ($arch in @('arm','x86','x64')) {
            Check (Test-Path -LiteralPath (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\Lib\$SdkVersion\um\$arch")) "SDK $arch libraries"
        }
    }
} else {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Inspect 'release directory' {
        if (!(Test-Path -LiteralPath $PackageDirectory -PathType Container)) { throw "No release artifacts: $PackageDirectory" }
        foreach ($file in Get-ChildItem -LiteralPath $PackageDirectory -File) {
            if ($file.Extension -in @('.appxbundle','.appx','.exe','.cer')) {
                $evidence.Add([pscustomobject]@{File=$file.FullName; Length=$file.Length; SHA256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash})
            }
        }
        foreach ($arch in @('arm','X86','X64')) {
            foreach($name in @('Microsoft.NET.CoreRuntime.1.1.appx',"Microsoft.VCLibs.$arch.14.00.appx")) {
                Check (Test-Path -LiteralPath (Join-Path $PackageDirectory "[${arch}依赖]$name")) "dependency $arch $name"
            }
        }
    }
    foreach ($variant in @('arm','x86_x64')) {
        Inspect "$variant bundle" {
            $path = Join-Path $PackageDirectory "CX RAI_${Version}_${variant}.appxbundle"
            Check-Signature $path $variant
            $zip = [IO.Compression.ZipFile]::OpenRead($path)
            try {
                $manifest = Read-ZipXml $zip 'AppxMetadata/AppxBundleManifest.xml'
                $identity = $manifest.SelectSingleNode('/*[local-name()="Bundle"]/*[local-name()="Identity"]')
                Check ($identity.GetAttribute('Version') -eq $fullVersion) "$variant bundle version"
                Check ($identity.GetAttribute('Name') -eq 'CX-Work-CX-RAI-RICK' -and $identity.GetAttribute('Publisher') -eq 'CN=CX-RAI-MasterTea') "$variant bundle identity"
                $packages = @($manifest.SelectNodes('//*[local-name()="Package" and @Type="application"]'))
                $languagePackages = @($manifest.SelectNodes('//*[local-name()="Package" and @Type="resource"]') | Where-Object {
                    [Uri]::UnescapeDataString($_.GetAttribute('FileName')) -match '(?i)(^|[_-])language([_-]|\.)'
                })
                Check ($languagePackages.Count -eq 0) "$variant no language-only resource package"
                $arches = @($packages | ForEach-Object { $_.GetAttribute('Architecture') } | Sort-Object)
                $expected = if($variant -eq 'arm'){'arm'}else{'x64,x86'}
                Check (($arches -join ',') -eq $expected) "$variant application architecture set" ($arches -join ',')
                foreach ($pkg in $packages) {
                    $arch = $pkg.GetAttribute('Architecture'); $label = "$variant-$arch"
                    Inspect "$label package" {
                        Check ($pkg.GetAttribute('Version') -eq $fullVersion) "$label bundle package version"
                        $appx = Join-Path $audit "$label.appx"
                        Copy-Entry $zip $pkg.GetAttribute('FileName') $appx
                        $inner = [IO.Compression.ZipFile]::OpenRead($appx)
                        try {
                            $qaEntries = @($inner.Entries | Where-Object {
                                [Uri]::UnescapeDataString($_.FullName) -match '(?i)(FullPageQA|ChatRichQA|NativeHarness|(^|/)HarnessPage\.(xaml|xbf)$)'
                            })
                            Check ($qaEntries.Count -eq 0) "$label excludes QA payload" (($qaEntries | ForEach-Object { $_.FullName }) -join ', ')
                            $appManifest = Read-ZipXml $inner 'AppxManifest.xml'
                            Check-Manifest $appManifest ($arch -eq 'arm') $label $arch
                            if ([version]$fullVersion -ge [version]'1.8.79.0') {
                                $shell = $inner.GetEntry('QuickAskShell.dll')
                                $contextMenus = $appManifest.SelectSingleNode('//*[local-name()="Extension" and @Category="windows.fileExplorerContextMenus"]')
                                if ($arch -eq 'arm') { Check (!$shell -and !$contextMenus) "$label excludes desktop shell extension and registration" }
                                else {
                                    Check ($null -ne $shell -and $null -ne $contextMenus) "$label includes packaged Explorer command and registration"
                                    $types = @($contextMenus.SelectNodes('.//*[local-name()="ItemType"]') | ForEach-Object { $_.GetAttribute('Type') })
                                    Check (($types -contains '*') -and ($types -contains 'Directory') -and ($types -contains 'Directory\Background')) "$label has file, folder and background entries"
                                    $dest = Join-Path $audit "$label-QuickAskShell.dll"; Copy-Entry $inner 'QuickAskShell.dll' $dest
                                    $pe = Get-PE $dest; $evidence.Add($pe)
                                    Check ($pe.Architecture -eq $arch -and $pe.ClrFlags -eq '0x00000000') "$label shell is native $arch" $pe.Machine
                                }
                            }
                            Check-XamlActivationMetadata $arch $label
                            $helpers = @($inner.Entries | Where-Object { $_.FullName -match '(^|/)CXRAIHelper[^/]*\.exe$' })
                            if($arch -eq 'arm') { Check ($helpers.Count -eq 0) "$label no helper payload" }
                            else {
                                foreach($helper in @('CXRAIHelper.exe','CXRAIHelperAdmin.exe')) {
                                    $dest=Join-Path $audit "$label-$helper"
                                    Copy-Entry $inner $helper $dest
                                    $pe=Get-PE $dest; $evidence.Add($pe)
                                    # AnyCPU is intentional for both desktop packages. Do not equate I386 PE with x86 CLR.
                                    Check ($pe.Architecture -in @('AnyCPU','AnyCPU-Prefer32Bit','x86',$arch)) "$label $helper architecture" $pe.Architecture
                                    Check (([Convert]::ToUInt32($pe.ClrFlags.Substring(2), 16) -band 1) -ne 0) "$label $helper retains desktop CLR entrypoint" $pe.ClrFlags
                                }
                            }
                            Check-Pri $inner $label
                            Check-OfflineAssets $inner $label
                        } finally { $inner.Dispose() }
                    }
                }
            } finally { $zip.Dispose() }
        }
    }
    Inspect 'Setup' {
        $setup = Join-Path $PackageDirectory "CX RAI_${Version}_Setup.exe"
        Check-Signature $setup 'Setup'
        $pe=Get-PE $setup; $evidence.Add($pe)
        Check ($pe.Architecture -eq 'x86') 'Setup dual-desktop installer is x86' $pe.Architecture
        $actualVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($setup).FileVersion
        Check ($actualVersion -eq $fullVersion) 'Setup file version' $actualVersion
    }
}
$failed = @($checks | Where-Object { !$_.Passed })
$report = [pscustomobject]@{
    Mode=$Mode; Version=$fullVersion; Root=$root; PackageDirectory=$PackageDirectory
    Utc=[DateTime]::UtcNow.ToString('o'); Passed=($failed.Count -eq 0)
    Checks=@($checks.ToArray()); Evidence=@($evidence.ToArray())
    Limitations='Does not use the private key, sign, install, launch, verify SmartScreen reputation or prove installed UI/performance. Generated Release metadata describes local build outputs, not package provenance. Preflight does not prove signing provider access or online restore.'
}
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $audit 'report.json') -Encoding UTF8
Write-Host "Report: $audit\report.json"
Write-Host "$($checks.Count - $failed.Count)/$($checks.Count) checks passed. Mode=$Mode"
if ($failed.Count) { exit 1 }
exit 0
