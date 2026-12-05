$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$chat = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs')
$start = $chat.IndexOf('var cachedMessages = await ChatService.Instance.LoadSessionMessagesFromCacheAsync(sessionId);')
$server = $chat.IndexOf('var messages = await ChatService.Instance.GetSessionMessagesAsync(sessionId);', $start)
$display = $chat.IndexOf('DisplaySessionMessages(cachedMessages, deferRendering: true);', $start)
if ($start -lt 0 -or $server -lt 0 -or $display -lt 0 -or $display -gt $server) { throw 'Session restore must use authoritative server read when cache is empty' }
if ($chat.Substring($start, $server - $start) -notmatch 'cachedMessages.Count > 0') { throw 'Empty cache must not be treated as a complete conversation' }
# Decoration warm-up must patch the already-rendered rows. Rebuilding the whole message
# panel here would reintroduce the visible pause that this regression protects against.
$warmupStart = $chat.IndexOf('private async System.Threading.Tasks.Task WarmUpDecorationsAndRedisplayAsync(')
$warmupEnd = $chat.IndexOf('private void InvalidateDecorationCache(', $warmupStart)
if ($warmupStart -lt 0 -or $warmupEnd -le $warmupStart) { throw 'Decoration warm-up method moved' }
$warmup = $chat.Substring($warmupStart, $warmupEnd - $warmupStart)
if ($warmup.Contains('DisplaySessionMessages(_messages)')) { throw 'Decoration warm-up must not clear and rebuild the conversation' }
if (-not $warmup.Contains('ApplyReplyDecorationsAsync')) { throw 'Decoration warm-up must patch existing reply rows' }
# The assertion checks behavior, not comment wording.
$navigationStart = $chat.IndexOf('protected override void OnNavigatedFrom(')
$navigationEnd = $chat.IndexOf('private void ChatPage_ActualThemeChanged(', $navigationStart)
$navigation = $chat.Substring($navigationStart, $navigationEnd - $navigationStart)
if ($navigation.Contains('CancelStream(')) { throw 'Navigation must not cancel an active background stream' }
if (-not $navigation.Contains('if (_isStreaming && _activeStreamId != Guid.Empty)')) { throw 'Background stream must retain its event subscriptions' }
if ($chat -notmatch 'PersistBackgroundReplyAsync[\s\S]*?SaveSessionMessagesToCacheAsync') { throw 'Background completion must persist the reply' }
'PASS: empty-cache race reloads server messages and background streams survive conversation switching'
