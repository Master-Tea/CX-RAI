param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts/file-delivery-qa' }
$out = Join-Path $OutputDirectory 'delivery-native'
$name = 'CXRAI.FullPages.Current.QA1830.FileDelivery'
if (Get-AppxPackage -Name $name) { throw 'Existing QA registration will not be replaced' }
& (Join-Path $root 'Tests/Mdl2FullPageNativeHarness.ps1') -OutputDirectory $out -UiStyle current -QaIdentitySuffix '.FileDelivery' -RunDecisionProbeOnLoad -Build
$app = Get-ChildItem -LiteralPath $out -Recurse -File -Filter 'FullPageQA_*_x64_Debug.appx' | Select-Object -First 1
if (!$app) { throw 'Missing QA appx' }
$layout = Join-Path $OutputDirectory ('run-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($app.FullName, $layout)
$manifest = Join-Path $layout 'AppxManifest.xml'
$xml = [xml][IO.File]::ReadAllText($manifest)
if ($xml.Package.Identity.Name -cne $name -or $xml.Package.Identity.Publisher -cne 'CN=CXRAI.FullPages.QA' -or $xml.Package.Capabilities -or $xml.Package.Applications.Application.Extensions) { throw 'Incorrect/offline-only QA identity required' }
$qa=$null
try {
    Add-AppxPackage -Register $manifest
    $qa=Get-AppxPackage -Name $name
    if (!$qa -or $qa.InstallLocation -ne $layout) { throw 'Incorrect QA registration' }
    $state=Join-Path $env:LOCALAPPDATA "Packages/$($qa.PackageFamilyName)/LocalState"
    $shell=New-Object -ComObject Shell.Application
    Add-Type 'using System; using System.Runtime.InteropServices; public static class DeliveryWindow { [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr handle); }'
    Start-Process explorer.exe -WindowStyle Hidden -ArgumentList ("shell:AppsFolder\"+$qa.PackageFamilyName+'!QA')
    $stages=Join-Path $state 'qa-startup-stages.txt'
    $checked=Join-Path $state 'reveal-checked.txt'
    $editorChecked=Join-Path $state 'open-checked.txt'
    $oldEditors=@(Get-Process -Name Notepad -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    foreach ($attempt in 1..160) {
        Start-Sleep -Milliseconds 500
        if (!(Test-Path -LiteralPath $stages)) { continue }
        try { $log=[IO.File]::ReadAllText($stages) } catch [IO.IOException] { continue }
        if ($log -match 'probes-failed|launch-failed|constructor-failed') { break }
        if (!(Test-Path -LiteralPath $checked) -and (Test-Path -LiteralPath (Join-Path $state 'reveal.txt'))) {
            try { $file=[IO.File]::ReadAllText((Join-Path $state 'reveal.txt')) } catch [IO.IOException] { continue }
            foreach ($window in @($shell.Windows())) {
                if (!$window -or ![DeliveryWindow]::IsWindowVisible([IntPtr]([long]$window.HWND))) {continue}
                try {$selected=@($window.Document.SelectedItems() | ForEach-Object {$_.Path})}catch{continue}
                if ($selected -contains $file) {[IO.File]::WriteAllText($checked,"Explorer showed selected QA file: $file"); break}
            }
        }
        if (!(Test-Path -LiteralPath $editorChecked) -and (Test-Path -LiteralPath (Join-Path $state 'open.txt'))) {
            try { $fileName=[IO.File]::ReadAllText((Join-Path $state 'open.txt')) } catch [IO.IOException] { continue }
            if ($fileName -match '^CXRAI-visible-[a-f0-9]{32}\.txt$') {
                foreach ($editor in (Get-Process | Where-Object MainWindowTitle -like "*$([IO.Path]::GetFileNameWithoutExtension($fileName))*")) {
                    if ($editor.MainWindowTitle.Contains([IO.Path]::GetFileNameWithoutExtension($fileName)) -and [DeliveryWindow]::IsWindowVisible($editor.MainWindowHandle)) {
                        [IO.File]::WriteAllText($editorChecked,'Visible editor: '+$editor.MainWindowTitle)
                        if ($editor.ProcessName -eq 'Notepad' -and $editor.Id -notin $oldEditors) { [void]$editor.CloseMainWindow() }
                        break
                    }
                }
            }
        }
        if ($log.Contains('PASS delivery:')) { break }
    }
    Copy-Item -LiteralPath $stages -Destination (Join-Path $layout 'results.txt')
    foreach ($file in 'reveal-checked.txt','open-checked.txt','about-320.png','about-720.png') { $from=Join-Path $state $file; if(Test-Path -LiteralPath $from){Copy-Item -LiteralPath $from -Destination $layout} }
    if (!(Test-Path -LiteralPath $checked) -or !(Test-Path -LiteralPath $editorChecked) -or !$log.Contains('PASS delivery:')) { throw $log }
    [IO.File]::ReadAllText($checked); [IO.File]::ReadAllText($editorChecked)
    $log.Split("`n") | Select-String 'PASS delivery:'
} finally { if ($qa -and $qa.Name -ceq $name -and $qa.InstallLocation -eq $layout) {Remove-AppxPackage -Package $qa.PackageFullName} }
