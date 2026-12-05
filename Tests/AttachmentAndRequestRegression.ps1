$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -Raw -Encoding UTF8 (Join-Path $root $path) }
$chat = Read 'CX RAI/Views/ChatPage.xaml.cs'
$xaml = Read 'CX RAI/Views/ChatPage.xaml'
$service = Read 'CX RAI/Services/ChatService.cs'
$camera = Read 'CX RAI/Services/QrCameraScanner.cs'
$qr = Read 'CX RAI/Views/MainPage.QrApproval.cs'
foreach ($token in @('Paste="InputTextBox_Paste"','Drop="InputTextBox_Drop"','AllowDrop="True"')) { if (-not $xaml.Contains($token)) { throw "Missing composer binding: $token" } }
foreach ($token in @('e.GetDeferral()','deferral.Complete()','_importingAttachment','AddClipboardFilesAsync(files)','input.Size > 20 * 1024 * 1024','decoder.PixelWidth * decoder.PixelHeight','text.Length > LongPasteTextThreshold','PickMultipleFilesAsync()')) { if (-not $chat.Contains($token)) { throw "Missing attachment guard: $token" } }
if ($service -notmatch '(?s)SendMessageAsync.*?JsonConvert.DeserializeObject<List<ChatMessage>>.*?JsonConvert.SerializeObject\(messages') { throw 'Requests must snapshot mutable history' }
if ($service -match 'Content\s*=\s*workingDirectoryContext\s*\+') { throw 'Workspace metadata must not be authored user text' }
if ($chat -notmatch '(?s)OnWorkingDirectoryRequestedHandler.*?OnToolPermissionRequestedHandler.*?PickWorkingDirectoryAsync') { throw 'Folder picker requires in-app permission first' }
if ($camera -match 'GetAwaiter\(\)\.GetResult\(\)|\.Wait\(') { throw 'Camera cleanup must not block UWP async' }
if ($camera -notmatch '_disposed \|\| !ReferenceEquals\(_camera, camera\)') { throw 'Late camera initialization must be released' }
if ($qr -notmatch '_qrCamera\?\.Dispose\(\)') { throw 'Closing scanner must immediately release hardware' }
'PASS: drag/paste bounds, history snapshot, trusted metadata, consent-before-picker and camera-close race'
