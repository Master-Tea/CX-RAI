$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$flow = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ChatFlow.cs'))
$cache = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.PresentationCache.cs'))
$workspace = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.DecisionWorkspace.cs'))
$xaml = [xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))

if (!$workspace.Contains('bool available = DecisionDesktop && _decisionPinHost.Children.Count > 0;') -or !$workspace.Contains('DecisionGrip.Visibility = available ? Visibility.Visible : Visibility.Collapsed;') -or !$workspace.Contains('DecisionColumn.Width = new GridLength(open ? Math.Min(_decisionWidth, DecisionMaxWidth) : 0);') -or !$workspace.Contains('CanPinDecisionMessage && !_decisionPinsChecked)')) {
    throw 'Look up actual pins without exposing an empty pane, triangle, or reserved width.'
}
if (!$page.Contains('TrackDecisionVisuals(assistantMessage);') -or !$workspace.Contains('if (!hadPins || _decisionPinHost.Children.Count == 0)') -or !$workspace.Contains('MoveDecisionVisual(visual, open ? _decisionCardHost : visual.Inline)') -or !$workspace.Contains('MoveDecisionVisual(visual, DecisionPane.Visibility == Visibility.Visible ? _decisionCardHost : visual.Inline)')) {
    throw 'Interactive visuals must stay inline after manual collapse, even when a new reply arrives.'
}

foreach ($contract in @(
    'private StackPanel ConversationRowsHost => _chatFlowEnabled ? EnsureChatFlowTurn() : MessagePanel;',
    '_chatFlowQuestions.Add(row)',
    'AddConversationRow(wrapper, question: true, indexContent:',
    'foreach (FrameworkElement row in rows.OfType<FrameworkElement>()) RemoveConversationRow(row);',
    'ConversationOverviewTurns.Children.OfType<Border>().SelectMany(turn => ((StackPanel)turn.Child).Children).ToArray()',
    'Grid.SetRow(card, row);',
    'Grid.SetColumn(card, index % columns);',
    'new CubicEase { EasingMode = EasingMode.EaseOut }',
    'MessageScrollViewer.ZoomMode = CanUseChatFlow || _chatFlowEnabled ? ZoomMode.Enabled : ZoomMode.Disabled;',
    'SetChatFlowMode(false);',
    'if (openOverview && CanUseChatFlow) SetChatFlowMode(true, target);',
    'ScrollToChatTurn(question);',
    'AddConversationRow(_streamActivityPanel);',
    'AddConversationRow(_currentAiContainer);',
    'RemoveConversationRow(_currentAiContainer);'
)) {
    if (!$flow.Contains($contract) -and !$page.Contains($contract)) { throw "ChatFlow contract missing: $contract" }
}

if (!$page.Contains('ScrollToBottom(revealChatFlowTurn: true);') -or
    !$page.Contains('if (_revealChatFlowTurn && ConversationOverviewTurns.Children.LastOrDefault() is FrameworkElement card)') -or
    !$page.Contains('MessageScrollViewer.ChangeView(null, Math.Max(0, top), null, true);') -or
    !$flow.Contains('MessageScrollViewer.ChangeView(0, ChatNavigationOffset(question), 1, true);')) {
    throw 'ChatFlow must reveal a newly sent turn vertically and navigate to the selected turn.'
}
if (!$cache.Contains('if (_chatFlowEnabled) return false;') -or !$cache.Contains('_chatFlowQuestions.UnionWith(cached.Questions);')) {
    throw 'The vertical presentation cache must not replace canvas layout or discard question boundaries.'
}

$messageArea = $xaml.SelectSingleNode('//*[@*[local-name()="Name"]="MessageArea"]')
$composerRow = $xaml.SelectSingleNode('//*[@*[local-name()="Name"]="ComposerInputGrid"]')
$scroll = $messageArea.SelectSingleNode('./*[@*[local-name()="Name"]="MessageScrollViewer"]')
$composer = $composerRow.SelectSingleNode('.//*[local-name()="ChatInputTextBox" and @*[local-name()="Name"]="InputTextBox"]')
$turns = $scroll.SelectSingleNode('.//*[local-name()="Grid" and @*[local-name()="Name"]="ConversationOverviewTurns"]')
if (!$composer -or !$turns -or $turns.Visibility -ne 'Collapsed' -or
    $scroll.HorizontalScrollMode -ne 'Disabled' -or $scroll.ViewChanged -ne 'MessageScrollViewer_ViewChanged') {
    throw 'ChatFlow must reuse the composer and place its initially hidden grid in the shared vertical scroll viewport.'
}
foreach ($id in @('PreviousChatTurnButton', 'NextChatTurnButton', 'CloseConversationOverviewButton')) {
    $button = $messageArea.SelectSingleNode(".//*[@*[local-name()='Name']='$id']")
    if (!$button -or !$button.Click -or !$button.SelectSingleNode("ancestor-or-self::*[@Grid.Column='1']")) {
        throw "Missing right-side ChatFlow navigation: $id"
    }
}
if ($composerRow.SelectSingleNode('.//*[@*[local-name()="Name"]="ChatFlowToggleButton"]') -or $flow.Contains('ChatFlowCanvas.')) {
    throw 'ChatFlow must be a temporary view outside the composer.'
}

'PASS: ChatFlow reuses streamed rows in a temporary grid overview with native zoom and right-side navigation.'

$vs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cx-visual-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination $work
$rapidClick = [regex]::Match($flow, '(?ms)^        private bool RegisterChatNavigationClick\(.*?^        \}').Value
if (!$rapidClick) { throw 'Cannot find the production navigation click timing method' }
$timingDriver = Join-Path $work 'ChatFlowTiming.cs'
[IO.File]::WriteAllText($timingDriver, @"
using System;
using System.Diagnostics;
class ChatFlowTiming
{
    private int _chatNavigationClicks;
    private long _lastChatNavigationClick;
$rapidClick
    static void Main()
    {
        var clicks = new ChatFlowTiming();
        long start = Stopwatch.Frequency * 10;
        long step = Stopwatch.Frequency * 3 / 4;
        if (clicks.RegisterChatNavigationClick(start) ||
            clicks.RegisterChatNavigationClick(start + step) ||
            !clicks.RegisterChatNavigationClick(start + 2 * step))
            throw new Exception("The third rapid navigation click must enter the canvas");
        if (clicks.RegisterChatNavigationClick(start + 3 * step + 1) ||
            clicks.RegisterChatNavigationClick(start + 4 * step + 1))
            throw new Exception("A pause longer than 750 ms must reset the click sequence");
        Console.WriteLine("PASS: rapid navigation counts three clicks and resets after a pause");
    }
}
"@)
& (Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe') /nologo /target:exe "/out:$work/ChatFlowTiming.exe" $timingDriver
if ($LASTEXITCODE) { throw 'ChatFlow timing regression did not compile' }
& (Join-Path $work 'ChatFlowTiming.exe')
if ($LASTEXITCODE) { throw 'ChatFlow timing regression failed' }

$driver = Join-Path $work 'VisualFixtures.cs'
[IO.File]::WriteAllText($driver, @'
using System;
using CX_RAI.Services;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
class VisualFixtures
{
    static void Check(bool pass, string description) { if (!pass) throw new Exception(description); }
    static void Main(string[] args)
    {
        const string comparison = "{\"type\":\"comparison\",\"id\":\"comparison\",\"title\":\"Budget\",\"unit\":\"USD\",\"items\":[{\"label\":\"Laptop\",\"value\":400}]}";
        const string form = "{\"type\":\"form\",\"id\":\"form\",\"title\":\"Preferences\",\"submitLabel\":\"Confirm\",\"controls\":[{\"kind\":\"button\",\"id\":\"button\",\"label\":\"OK\"}]}";
        const string heading = "\r\n## Recommendation\r\nUse **bold** text.";
        string fenced = "```rai_visual\r\n" + form + "\r\n```";
        string bare = "rai_visual\r\n" + comparison + "\r\n```";
        string message = "A paragraph.\r\n" + fenced + "\r\nBetween cards.\r\n" + bare + heading;
        var blocks = InteractiveVisualPolicy.Read(message);
        Check(blocks.Count == 2 && (string)blocks[0].Spec["id"] == "form" && (string)blocks[1].Spec["id"] == "comparison", "valid form and missing-opener comparison should both be recovered");
        Check(message.Substring(blocks[1].Start, blocks[1].End - blocks[1].Start) == bare && message.Substring(blocks[1].End) == heading, "only the recovered block is removed from the final Markdown, leaving the original offsets");
        Check(InteractiveVisualPolicy.HideStreamingBlocks(message) == "A paragraph.\r\n\r\nBetween cards.\r\n" + heading, "streaming retains all prose and markdown around both cards");
        string unfinished = "A paragraph.\nrai_visual\n{\"type\":";
        Check(InteractiveVisualPolicy.Read(unfinished).Count == 0 && InteractiveVisualPolicy.HideStreamingBlocks(unfinished) == "A paragraph.\n", "partial JSON is hidden but not activated");
        foreach (string literal in new[] { "rai_visual\nnot a card", "```json\n" + comparison + "\n```", "````text\n" + bare + "\n````", "~~~text\n" + bare + "\n~~~", bare.Replace("\"value\":400", "\"value\":\"invalid\"") })
            Check(InteractiveVisualPolicy.Read(literal).Count == 0 && InteractiveVisualPolicy.HideStreamingBlocks(literal) == literal, "ordinary code or an invalid schema must remain literal");
        Check(InteractiveVisualPolicy.Read("rai_visual\n{oops}\n" + fenced).Count == 1, "a malformed bare marker must not eat the next valid opening fence");
        string rawAllocation = File.ReadAllText(args[0]).Trim();
        string allocation = "```rai_visual\n" + rawAllocation + "\n```";
        var repaired = InteractiveVisualPolicy.Read(allocation).Single();
        var plain = InteractiveVisualPolicy.Read(" \n" + rawAllocation + "\n").Single();
        Check(plain.AdjustedSliderDefaults && JToken.DeepEquals(plain.Spec, repaired.Spec) && InteractiveVisualPolicy.HideStreamingBlocks(rawAllocation) == "", "the exact standalone assistant payload must also render");
        foreach (string literal in new[] { "Example:\n" + rawAllocation, rawAllocation + "\nExplanation", "```json\n" + rawAllocation + "\n```", rawAllocation.Substring(0, rawAllocation.Length - 1), "[" + rawAllocation + "]", comparison, rawAllocation.Replace("\"step\":10", "\"step\":0") })
            Check(InteractiveVisualPolicy.Read(literal).Count == 0 && InteractiveVisualPolicy.HideStreamingBlocks(literal) == literal, "do not interpret ordinary, partial, malformed or quoted JSON");
        var fields = repaired.Spec["controls"];
        Check(repaired.AdjustedSliderDefaults && fields.Count() == 6 && fields.Take(5).All(item => (decimal)item["value"] == 100 && (decimal)item["max"] == 100 && (decimal)item["step"] == 10), "all five allocation sliders must render within their declared bounds");
        Check((string)fields.Last["value"] == "docker" && fields.Last["options"].Count() == 4 && InteractiveVisualPolicy.HideStreamingBlocks(allocation) == "", "segmented options survive; final and streamed blocks agree");
        var edited = InteractiveVisualPolicy.RestoreChoices(repaired.Spec, new JArray(30, 40, 10, 10, 10, "nas"));
        Check(InteractiveVisualPolicy.ChoiceSummary(edited, "yes", "no", "budget").Contains("30 \u5143") && InteractiveVisualPolicy.Snapshot(new[] { edited }).Count == 1, "an adjusted card must remain selectable, restorable and submittable");
        Check((decimal)InteractiveVisualPolicy.RestoreChoices(repaired.Spec, new JArray(999, 0, 0, 0, 0, "db"))["controls"][0]["value"] == 100, "untrusted saved choices must still validate strictly");
        string offGrid = allocation.Replace("\"max\":100", "\"max\":96").Replace("\"value\":300", "\"value\":-20").Replace("\"value\":120", "\"value\":35");
        var snapped = InteractiveVisualPolicy.Read(offGrid).Single().Spec["controls"];
        Check((decimal)snapped[0]["value"] == 0 && (decimal)snapped[2]["value"] == 40 && (decimal)snapped[4]["value"] == 90, "snap relative to min and respect the highest selectable tick");
        foreach (string malformed in new[]{allocation.Replace("\"step\":10", "\"step\":0"), allocation.Replace("\"max\":100", "\"max\":-5"), allocation.Replace("\"value\":300", "\"value\":\"300\""), allocation.Replace("\"min\":0", "\"action\":\"bad\",\"min\":0")})
            Check(InteractiveVisualPolicy.Read(malformed).Count == 0, "malformed schemas must not be repaired");
        Check(!blocks[0].AdjustedSliderDefaults, "valid cards must not show a repair notice");
        Console.WriteLine("PASS: reported 5-slider + 4-option form, edits, restoration, rounding and rejected malformed inputs");
        Console.WriteLine("PASS: standard and recovered visual blocks preserve final/streaming Markdown without accepting ordinary code or invalid JSON");
    }
}
'@)
& (Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe') /nologo /target:exe "/out:$work/VisualFixtures.exe" "/r:$json" $driver (Join-Path $root 'CX RAI/Services/InteractiveVisualPolicy.cs')
if ($LASTEXITCODE) { throw 'Interactive visual regression did not compile' }
& (Join-Path $work 'VisualFixtures.exe') (Join-Path $root 'Tests/Fixtures/server-allocation-form.json')
if ($LASTEXITCODE) { throw 'Interactive visual regression failed' }
