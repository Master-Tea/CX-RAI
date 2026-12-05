[CmdletBinding()]
param([string]$CrtInclude)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = Join-Path $root ('artifacts/quick-ask-qa/' + [Guid]::NewGuid().ToString('N'))
$qa = Join-Path $output 'current'
$identity = 'CXRAI.FullPages.Current.QA1830.QuickAsk'
if (Get-AppxPackage -Name $identity) { throw 'An isolated activation QA package is already installed; close the other probe first.' }
& "$root/QuickAskShell/Build.ps1" -CrtInclude $CrtInclude -ProbeDirectory "$output/probe"
& "$PSScriptRoot/Mdl2FullPageNativeHarness.ps1" -OutputDirectory $output -UiStyle current -QaIdentitySuffix .QuickAsk
$app = Join-Path $qa 'App.xaml.cs'
$handler = @'
        protected override async void OnFileActivated(FileActivatedEventArgs args)
        {
            Window.Current.Content = new TextBlock(); Window.Current.Activate();
            var names = new System.Collections.Generic.List<string> { args.Verb };
            foreach (var item in args.Files) names.Add((item is StorageFolder ? "folder:" : "file:") + item.Name);
            try { await QuickAskLocalProbe.Run(args.Files, args.Verb == "rai.ask.here"); }
            catch (Exception error) { names.Add("FAIL: " + error); }
            var output = await ApplicationData.Current.LocalFolder.CreateFileAsync("activation.txt", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteLinesAsync(output, names);
            Exit();
        }
'@
$base = [IO.File]::ReadAllText($app)
[IO.File]::WriteAllText($app, $base.Replace('        protected override void OnLaunched', $handler + "`n        protected override void OnLaunched"))
$projectPath = Join-Path $qa 'FullPageQA.csproj'
$project = [xml][IO.File]::ReadAllText($projectPath)
$group = $project.CreateElement('ItemGroup', $project.DocumentElement.NamespaceURI)
$compile = $project.CreateElement('Compile', $project.DocumentElement.NamespaceURI)
$compile.SetAttribute('Include', (Join-Path $PSScriptRoot 'QuickAskLocalProbe.cs'))
[void]$group.AppendChild($compile); [void]$project.DocumentElement.AppendChild($group); $project.Save($projectPath)
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
& "$vs/MSBuild/Current/Bin/MSBuild.exe" "$qa/FullPageQA.csproj" /restore /t:Build /m:1 /nr:false /v:minimal *> "$output/build.log"
if ($LASTEXITCODE) { Get-Content "$output/build.log" -Tail 12; throw 'QA build failed' }
$pkg = Get-ChildItem -LiteralPath "$qa/AppPackages" -Recurse -Filter '*.appx' | Where-Object Name -like 'FullPageQA*' | Select-Object -First 1
$layout = Join-Path $output 'layout'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($pkg.FullName, $layout)
$manifest = Join-Path $layout 'AppxManifest.xml'
$xml = [xml][IO.File]::ReadAllText($manifest)
$appNode = $xml.Package.Applications.Application
if ($xml.Package.Identity.Name -ne $identity -or $xml.Package.Identity.Publisher -ne 'CN=CXRAI.FullPages.QA' -or $xml.Package.Capabilities -or $appNode.Extensions) { throw 'Refusing non-isolated QA identity' }
$appNode.SetAttribute('Id', 'App')
$assoc = $xml.CreateElement('Extensions', $xml.DocumentElement.NamespaceURI)
$assoc.InnerXml = '<uap:Extension xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" Category="windows.fileTypeAssociation"><uap:FileTypeAssociation Name="raiqa"><uap:SupportedFileTypes><uap:FileType>.cxrai-activation-qa</uap:FileType></uap:SupportedFileTypes></uap:FileTypeAssociation></uap:Extension>'
[void]$appNode.AppendChild($assoc)
$helper = $xml.CreateElement('Application', $xml.DocumentElement.NamespaceURI)
$helper.SetAttribute('Id','Helper'); $helper.SetAttribute('EntryPoint','Windows.FullTrustApplication'); $helper.SetAttribute('Executable','QuickAskShellProbe.exe')
$visual = $appNode.SelectSingleNode('*[local-name()="VisualElements"]').CloneNode($true); $visual.SetAttribute('AppListEntry','none'); [void]$helper.AppendChild($visual)
[void]$appNode.ParentNode.AppendChild($helper)
$extension = $xml.CreateElement('Extensions', $xml.DocumentElement.NamespaceURI)
$extension.InnerXml = '<com:Extension xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10" Category="windows.comServer"><com:ComServer><com:SurrogateServer DisplayName="Quick Ask QA"><com:Class Id="B24628B5-68E9-4665-B08B-9A34D671F94C" Path="QuickAskShell.dll" ThreadingModel="STA"/></com:SurrogateServer></com:ComServer></com:Extension>'
[void]$helper.AppendChild($extension)
$caps = $xml.CreateElement('Capabilities', $xml.DocumentElement.NamespaceURI)
$caps.InnerXml = '<rescap:Capability xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities" Name="runFullTrust"/>'
[void]$xml.DocumentElement.AppendChild($caps)
$xml.Save($manifest)
Copy-Item -LiteralPath "$output/probe/QuickAskShell.dll" -Destination $layout
Copy-Item -LiteralPath "$output/probe/QuickAskShellProbe.exe" -Destination $layout
& "$vs/MSBuild/Current/Bin/MSBuild.exe" "$root/CXRAIHelper/CXRAIHelper.csproj" /p:Configuration=Release /p:Platform=AnyCPU /nr:false /v:quiet
if ($LASTEXITCODE) { throw 'Could not build the packaged icon resource' }
Copy-Item -LiteralPath "$root/CXRAIHelper/bin/Release/CXRAIHelper.exe" -Destination $layout
$files = [IO.Directory]::CreateDirectory("$output/selection")
foreach ($name in @('first.rai-qa-one','second.rai-qa-two')) { [IO.File]::WriteAllText((Join-Path $files.FullName $name), 'isolated QA') }
try {
    Add-AppxPackage -Register $manifest
    $registered = Get-AppxPackage -Name $identity
    if ($registered.InstallLocation -ne [IO.Path]::GetFullPath($layout)) { throw 'Wrong QA layout' }
    $result = Join-Path $env:LOCALAPPDATA "Packages/$($registered.PackageFamilyName)/LocalState/activation.txt"
    foreach ($group in @(@('first.rai-qa-one'), @('first.rai-qa-one','second.rai-qa-two'), @('selection'), @('--background','selection'))) {
        $paths = @($group | ForEach-Object { if ($_ -eq 'selection') { $files.FullName } elseif ($_ -eq '--background') { $_ } else { Join-Path $files.FullName $_ } })
        $expected = if ($group -contains '--background') { @('rai.ask.here','folder:selection') } else { @('rai.ask') + @($group | ForEach-Object { if ($_ -eq 'selection') { "folder:$_" } else { "file:$_" } }) }
        if (Test-Path -LiteralPath $result) { Remove-Item -LiteralPath $result }
        & "$output/probe/QuickAskShellProbe.exe" @paths
        if ($LASTEXITCODE) { throw "Activation refused for $group" }
        $until = (Get-Date).AddSeconds(20)
        do { Start-Sleep -Milliseconds 150; if ((Test-Path -LiteralPath $result) -and ((Get-Content -LiteralPath $result) -join '|' ) -eq ($expected -join '|')) { break } } while ((Get-Date) -lt $until)
        if ((Get-Date) -ge $until) { if (Test-Path -LiteralPath $result) { Get-Content -LiteralPath $result }; throw "App did not complete $group" }
        Write-Output "PASS actual OnFileActivated: $expected"
        Start-Sleep -Milliseconds 300
    }
    $marker = Join-Path $env:LOCALAPPDATA "Packages/$($registered.PackageFamilyName)/LocalCache/quick-ask-off-explorer"
    [IO.File]::WriteAllBytes($marker, [byte[]]@())
    & "$output/probe/QuickAskShellProbe.exe" --hidden $files.FullName
    if ($LASTEXITCODE) { throw 'Disabled command was not hidden or refused' }
    Write-Output 'PASS disabled Explorer entry is hidden and rejects invocation'
} finally { $installed = Get-AppxPackage -Name $identity; if ($installed -and $installed.InstallLocation -eq [IO.Path]::GetFullPath($layout)) { Remove-AppxPackage -Package $installed.PackageFullName } }
