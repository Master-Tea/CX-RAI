$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'), [Text.Encoding]::UTF8)

function Get-SourceSection([string]$start, [string]$end) {
    $startIndex = $source.IndexOf($start, [StringComparison]::Ordinal)
    if ($startIndex -lt 0) { throw "Missing source section: $start" }
    $endIndex = $source.IndexOf($end, $startIndex + $start.Length, [StringComparison]::Ordinal)
    if ($endIndex -lt 0) { throw "Missing source section end: $end" }
    return $source.Substring($startIndex, $endIndex - $startIndex)
}

$display = Get-SourceSection 'private void DisplaySessionMessages(' 'private void CancelConversationRender()'
$batch = Get-SourceSection 'private void RenderConversationBatch(' 'private void FinishConversationRender('
$finish = Get-SourceSection 'private void FinishConversationRender(' 'private void RefreshEmptyState()'
$finalReply = Get-SourceSection 'private async System.Threading.Tasks.Task AddRenderedAiMessageToUI(' 'private async Task ApplyReplyDecorationsAsync('
$completion = Get-SourceSection 'private void ChatService_OnStreamCompleted(' 'private async System.Threading.Tasks.Task MarkRegeneratedPairIfPendingAsync('
$reload = Get-SourceSection 'private async System.Threading.Tasks.Task ReloadSessionMessagesAfterStreamAsync(' 'private void MarkReplyAsRead()'
$background = Get-SourceSection 'private void RefreshSessionAfterBackgroundStream(' 'private string AddSearchedImagesWhenMissing('
$refresh = Get-SourceSection 'public async void RefreshCurrentConversation(' 'private void SetCurrentChatRefreshEnabled('
$observed = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.LiveTurns.cs'))
$stream = Get-SourceSection 'private bool RenderStreamContent(' 'private void EnableStreamSelection('
$scrollQueue = Get-SourceSection 'private void CancelPendingConversationScroll()' 'private static string ContextCompressionNotice('
$scrollInput = Get-SourceSection 'private void MessageScrollViewer_WheelChanged(' 'private void CancelPendingConversationScroll()'
$view = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$viewport = $view.SelectSingleNode('//*[@*[local-name()="Name"]="MessageScrollViewer"]')
if ($viewport.ViewChanging -ne 'MessageScrollViewer_ViewChanging' -or !$source.Contains('new PointerEventHandler(MessageScrollViewer_WheelChanged), true')) { throw 'Reading gestures must reach the viewport before a queued live scroll.' }

if (!$display.Contains('bool preserveScrollPosition = false') -or
    !$display.Contains('new Windows.Foundation.Point(MessageScrollViewer.HorizontalOffset, MessageScrollViewer.VerticalOffset)')) {
    throw 'Normal history loads must keep their default follow behavior, and completion redraws must capture the current view.'
}
if (!$batch.Contains('bool scrollToBottom = !restoreScrollOffset.HasValue;') -or
    !$batch.Contains('AddContextSummaryMessageToUI(msg, scrollToBottom)') -or
    !$batch.Contains('AddUserMessageToUI(msg, scrollToBottom: scrollToBottom)') -or
    !$batch.Contains('if (scrollToBottom) ScrollToBottom();')) {
    throw 'A completion redraw must suppress the history renderer and its row-level scroll requests.'
}
if (!$finish.Contains('scrollToBottom: !restoreScrollOffset.HasValue') -or
    !$finish.Contains('Math.Min(offset.X, MessageScrollViewer.ScrollableWidth)') -or
    !$finish.Contains('Math.Min(offset.Y, MessageScrollViewer.ScrollableHeight), null, true')) {
    throw 'A completion redraw must restore the prior offsets without animation or artifact scrolling.'
}
$cancelAt = $completion.IndexOf('CancelPendingConversationScroll();')
$replaceAt = $completion.IndexOf('RemoveConversationRow(_currentAiContainer);')
if ($cancelAt -lt 0 -or $replaceAt -le $cancelAt -or
    !$completion.Contains('DisplaySessionMessages(_messages, preserveScrollPosition: true);') -or
    !$completion.Contains('AddRenderedAiMessageToUI(assistantMessage);') -or $finalReply.Contains('ScrollToBottom(')) {
    throw 'Assistant completion must cancel live scroll before replacing the reply and suppress final-render scrolling.'
}
if ($completion -notmatch '(?s)if \(completed && \(_isNavigatedAway \|\| !Window\.Current\.CoreWindow\.Visible\)\)\s*\{\s*if \(Window\.Current\.Content is Frame rootFrame && rootFrame\.Content is MainPage mainPage\)\s*mainPage\.NotifyUnviewedAiReply\(_sessionId\);\s*else\s*ReplyNotificationService\.NotifyUnviewedReply\(_sessionId\);' -or
    $completion.Contains('RefreshReplyNotificationIndicators(')) {
    throw 'Background completion must notify the affected sidebar row or record the unread reply if MainPage is unavailable.'
}
if (!$reload.Contains('DisplaySessionMessages(messages, preserveScrollPosition: true);') -or
    !$refresh.Contains('DisplaySessionMessages(messages, preserveScrollPosition: true);') -or
    !$background.Contains('LoadSessionMessagesAsync(preserveScrollPosition: true);') -or
    !$observed.Contains('var messages = SessionMessageCache.CloneMessages(owner._messages);') -or
    !$observed.Contains('DisplaySessionMessages(messages, preserveScrollPosition: true);')) {
    throw 'Server reconciliation and background completion must preserve the current conversation position.'
}
if ($completion -notmatch 'AddArtifactLinksAsync\(\w+, scrollToBottom: false\);' -or
    !$stream.Contains('ScrollToBottom();')) {
    throw 'Post-answer artifacts must not move the view, while live streaming must continue following new text.'
}

$harness = @"
using System;
using System.Collections.Generic;
using System.Linq;

namespace Windows.Foundation { public struct Point { public double Y; } }
namespace Windows.System { [Flags] public enum VirtualKeyModifiers { None = 0, Control = 1 } }

public sealed class ChatReplyScrollQueueTest
{
    private enum CoreDispatcherPriority { Low }
    private sealed class DispatchQueue
    {
        private readonly Queue<Action> callbacks = new Queue<Action>();
        public object RunAsync(CoreDispatcherPriority priority, Action callback)
        {
            callbacks.Enqueue(callback);
            return null;
        }
        public void Step() { callbacks.Dequeue()(); }
        public void Drain() { while (callbacks.Count > 0) Step(); }
    }
    private sealed class ScrollViewer
    {
        public int Scrolls;
        public double ScrollableHeight = 200, VerticalOffset = 200;
        public void UpdateLayout() { }
        public void ChangeView(double? x, double? y, float? zoom, bool disableAnimation = false) { if (!disableAnimation) throw new Exception("Animated auto-follow can outlive a reading gesture"); Scrolls++; VerticalOffset = y.Value; }
    }
    private sealed class ScrollViewerViewChangingEventArgs { public ScrollViewerViewChangingEventArgs NextView => this; public double VerticalOffset; public float ZoomFactor = 1; }
    private sealed class PointerRoutedEventArgs { public PointerRoutedEventArgs GetCurrentPoint(object viewer) => this; public PointerRoutedEventArgs Properties => this; public int MouseWheelDelta = 120; public bool IsHorizontalMouseWheel => false; public Windows.System.VirtualKeyModifiers KeyModifiers => Windows.System.VirtualKeyModifiers.None; }
    private sealed class FrameworkElement
    {
        public FrameworkElement TransformToVisual(object target) { return this; }
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) { return point; }
    }
    private sealed class Selection { public bool IsSelecting => false; }
    private sealed class Overview { public readonly List<FrameworkElement> Children = new List<FrameworkElement>(); }
    private readonly Selection ConversationSelection = new Selection();
    private readonly Overview ConversationOverviewTurns = new Overview();
    private readonly DispatchQueue Dispatcher = new DispatchQueue();
    private readonly ScrollViewer MessageScrollViewer = new ScrollViewer();
    private readonly bool _isNavigatedAway = false;
    private readonly bool _chatFlowEnabled = false;
    private FrameworkElement _chatNavigationTarget;
    private bool _revealChatFlowTurn;
    private bool _followingConversation = true, _changingChatView = false;
    private object _pendingScrollRequest;

    $scrollInput
    $scrollQueue

    public static void Main()
    {
        var page = new ChatReplyScrollQueueTest();
        page.MessageScrollViewer.VerticalOffset = 0;
        page.ScrollToBottom();
        page.CancelPendingConversationScroll();
        page.Dispatcher.Drain();
        if (page.MessageScrollViewer.Scrolls != 0) throw new Exception("A cancelled request reached the viewport");

        page.ScrollToBottom();
        page.Dispatcher.Step();
        page.CancelPendingConversationScroll();
        page.ScrollToBottom();
        page.Dispatcher.Step();
        if (page.MessageScrollViewer.Scrolls != 0) throw new Exception("An older callback scrolled a newer turn");
        page.Dispatcher.Drain();
        if (page.MessageScrollViewer.Scrolls != 1) throw new Exception("The live request did not scroll exactly once");

        page.ScrollToBottom(); page.Dispatcher.Step();
        page.MessageScrollViewer_WheelChanged(null, new PointerRoutedEventArgs());
        page.ScrollToBottom(); page.Dispatcher.Drain();
        if (page.MessageScrollViewer.Scrolls != 1) throw new Exception("Queued scroll beat the upward wheel gesture");
        page.MessageScrollViewer.VerticalOffset = 120;
        page.MessageScrollViewer.ScrollableHeight = 300;
        page.MessageScrollViewer_ViewChanging(null, new ScrollViewerViewChangingEventArgs { VerticalOffset = 180 });
        page.ScrollToBottom(); page.Dispatcher.Drain();
        if (page.MessageScrollViewer.VerticalOffset != 120) throw new Exception("Partial return or new text resumed follow");
        page.MessageScrollViewer_ViewChanging(null, new ScrollViewerViewChangingEventArgs { VerticalOffset = 300 });
        page.ScrollToBottom(); page.Dispatcher.Drain();
        if (page.MessageScrollViewer.VerticalOffset != 300) throw new Exception("Returning to the bottom did not resume follow");
        page.ScrollToBottom(); page.Dispatcher.Step();
        page.MessageScrollViewer_ViewChanging(null, new ScrollViewerViewChangingEventArgs { VerticalOffset = 230 });
        page.MessageScrollViewer.VerticalOffset = 230;
        page.MessageScrollViewer.ScrollableHeight = 370;
        page.ScrollToBottom(); page.Dispatcher.Drain();
        if (page.MessageScrollViewer.VerticalOffset != 230) throw new Exception("Dragging, touch or keyboard scroll lost its reading position");
    }
}
"@
$work = Join-Path $env:TEMP ('cxrai-scroll-queue-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
[IO.File]::WriteAllText("$work/Scroll.cs", $harness)
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /target:exe "/out:$work/Scroll.exe" "$work/Scroll.cs"
if ($LASTEXITCODE) { throw 'Production scroll queue harness failed to compile' }
& "$work/Scroll.exe"
if ($LASTEXITCODE) { throw 'Production scroll queue assertions failed' }
'PASS: final reply, history redraw and delayed updates preserve the reading position; cancelled callbacks cannot scroll, and a new live request still follows.'
