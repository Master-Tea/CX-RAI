$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$exe = Join-Path $env:TEMP ('cxrai-crf-media-' + [Guid]::NewGuid().ToString('N') + '.exe')
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /langversion:7.3 /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'CrfMediaReviewHarness.cs') (Join-Path $PSScriptRoot 'UiTextTestDouble.cs') (Join-Path $root 'CX RAI/Services/ChatMediaUri.cs') (Join-Path $root 'CX RAI/Services/CrfConversationService.cs')
if ($LASTEXITCODE) { throw 'CRF media regression did not compile' }
& $exe
if ($LASTEXITCODE) { throw 'CRF media regression failed' }
$main = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
$start = $main.IndexOf('private async System.Threading.Tasks.Task RestoreImportedWorkingDirectoryAsync(')
$end = $main.IndexOf('private static async System.Threading.Tasks.Task<CrfTamperedImportAction>', $start)
$restore = $main.Substring($start, $end - $start)
if ($restore -match 'FutureAccessList|GetFolderFromPathAsync' -or $restore -notmatch '(?s)ContentDialogResult.Primary.*PickWorkingDirectoryAsync\(\).*generation == ServerConfig.AuthGeneration.*SaveWorkingDirectory\(session.Id, picked\)') { throw 'CRF import must require an explicit folder selection by the same login' }
