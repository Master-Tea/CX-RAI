using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Windows.UI.Core {
 public enum CoreDispatcherPriority { Low, Normal }
 public sealed class CoreDispatcher {
  readonly Queue<Action> pending = new Queue<Action>();
  public Task RunAsync(CoreDispatcherPriority priority, Action callback) { pending.Enqueue(callback); return Task.CompletedTask; }
  public void Drain() { while (pending.Count > 0) pending.Dequeue()(); }
 }
}
namespace Windows.UI.Xaml {
 public class FrameworkElement { }
}
namespace Windows.UI.Xaml.Controls {
 public class Page : FrameworkElement {
  public NavigationCacheMode NavigationCacheMode;
  protected virtual void OnNavigatingFrom(NavigatingCancelEventArgs e) { }
 }
 public class TextBlock : FrameworkElement { public string Text; }
 public class Button : FrameworkElement { public object Content; public bool IsEnabled; }
 public class TextBox : FrameworkElement { public bool IsEnabled; }
 public class StackPanel : FrameworkElement { public readonly List<FrameworkElement> Children = new List<FrameworkElement>(); }
}
namespace Windows.UI.Xaml.Navigation {
 public enum NavigationCacheMode { Enabled, Disabled }
 public class NavigatingCancelEventArgs : EventArgs { }
}
namespace CX_RAI.Models { public static class ServerConfig { public static string Scope = "server|alice"; public static string GetCacheScope() { return Scope; } } }
namespace CX_RAI.Services {
 public class ChatMessage { public string Role, Content; }
 public static class SessionMessageCache {
  public static List<ChatMessage> CloneMessages(List<ChatMessage> messages) { return messages.Select(m => new ChatMessage { Role = m.Role, Content = m.Content }).ToList(); }
 }
 public static class UiText { public static string T(string text) { return text; } }
 public static class ResearchOptions { public static string Label(string text) { return text; } }
}
namespace CX_RAI.Views {
 public sealed partial class ChatPage : Page {
  readonly CoreDispatcher Dispatcher;
  bool _isSending, _isStreaming, _isNavigatedAway, _richStreamRenderDirty;
  Guid _activeStreamId;
  string _sessionId;
  List<ChatMessage> _messages = new List<ChatMessage>();
  readonly object _streamContentLock = new object();
  readonly StringBuilder _currentAiContent = new StringBuilder(), _currentAiReasoning = new StringBuilder();
  readonly ToolActivityState _toolActivities = new ToolActivityState();
  readonly ResearchProgressState _researchProgress = new ResearchProgressState();
  readonly StreamTextReveal _streamTextReveal = new StreamTextReveal();
  object _activeTurnDiagnostics;
  TaskCompletionSource<bool> _conversationRenderCompletion;
  readonly TextBox InputTextBox = new TextBox();
  readonly Button SendButton = new Button();
  StackPanel _streamActivityPanel;
  StackPanel _streamToolGroup;
  readonly HashSet<string> _expandedStreamToolGroups = new HashSet<string>();
  ChatMessage expandedReply;
  readonly Dictionary<string, Tuple<TextBlock, TextBlock>> _streamToolRows = new Dictionary<string, Tuple<TextBlock, TextBlock>>();
  string rendered;
  int paints;
  void DisplaySessionMessages(List<ChatMessage> messages, bool deferRendering = false, bool preserveScrollPosition = false) { _messages = messages; _conversationRenderCompletion = new TaskCompletionSource<bool>(); _conversationRenderCompletion.SetResult(true); }
  void SetCurrentChatRefreshEnabled(bool enabled) { }
  void StartThinkingAnimation() { _streamActivityPanel = new StackPanel(); }
  void ClearStreamState(bool all) { _currentAiContent.Clear(); _currentAiReasoning.Clear(); }
  void FlushStreamProgress(int offset) { }
  Tuple<TextBlock, TextBlock> AppendToolRow(StackPanel panel, ref StackPanel group, ToolActivity activity, HashSet<string> expanded) {
   if (group == null) { group = new StackPanel(); panel.Children.Add(group); }
   var title = new TextBlock(); group.Children.Add(title); return Tuple.Create(title, new TextBlock());
  }
  void RememberExpandedToolGroups(ChatMessage message) { if (_expandedStreamToolGroups.Count > 0 && message.Role == "assistant") expandedReply = message; }
  string DescribeToolActivity(ToolActivity tool) { return tool.Status + "|" + tool.Result; }
  void RenderResearchProgress() { }
  bool RenderStreamContent(bool restore) { paints++; rendered = _streamTextReveal.Advance(_currentAiContent.ToString()); return true; }
  void ScheduleStreamRender() { }
  ChatPage(CoreDispatcher dispatcher, string id) { Dispatcher = dispatcher; _sessionId = id; }
  static int checks;
  static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
  void Begin(bool streaming = true) {
   _isSending = !streaming; _isStreaming = streaming; _activeStreamId = streaming ? Guid.NewGuid() : Guid.Empty;
   _messages.Add(new ChatMessage { Role = "user", Content = "latest question" }); BeginOwnedChatTurn();
  }
  public static async Task Run() {
   var dispatcher = new CoreDispatcher();
   var owner = new ChatPage(dispatcher, "A"); owner.Begin(); owner._isNavigatedAway = true;
   owner._currentAiContent.Append("already received answer"); owner._currentAiReasoning.Append("thinking");
   owner._toolActivities.Record("read_file", "call-1", "calling", "reading", "args", "partial result", 10);
   owner._toolActivities.MarkFinalAnswer(20);
   owner._researchProgress.Apply(new ResearchProgressUpdate { Type = "agent_status", StepId = "s1", Detail = "working" });
   var follower = new ChatPage(dispatcher, "A");
   Check(await follower.TryRestoreLiveTurnAsync(), "Running turn was not found after returning");
   Check(follower._messages.Single().Content == "latest question", "Newest user turn disappeared");
   Check(follower.rendered == "already received answer", "Returned view replayed typing or hid received text");
   Check(follower._currentAiReasoning.ToString() == "thinking", "Thinking snapshot was lost");
   Check(follower._streamToolRows.Single().Value.Item2.Text == "calling|partial result", "Active tool state/result was lost");
   Check(follower._toolActivities.FinalAnswerOffset == 20 && follower._streamToolGroup.Children.Count == 1, "Restored view lost the final boundary or tool count");
   follower._expandedStreamToolGroups.Add(follower._streamToolRows.Keys.Single());
   Check(follower._researchProgress.Snapshot().Single().Detail == "working", "Research progress was lost");
   owner._currentAiContent.Append(" and next delta");
   follower.ScheduleObservedTurnRefresh(); follower.ScheduleObservedTurnRefresh(); int before = follower.paints; dispatcher.Drain();
   Check(follower.paints == before + 1 && follower._currentAiContent.ToString().EndsWith("next delta") && follower._streamToolGroup.Children.Count == 1, "Deltas were duplicated or queued without coalescing");
   Check(owner._isStreaming && owner._activeStreamId == follower._activeStreamId, "Follower replaced/cancelled the owner");
   Task finishing = follower.FinishObservingTurnAsync(owner);
   Check(!finishing.IsCompleted, "Follower refreshed before the owner saved");
   owner._messages.Add(new ChatMessage { Role = "assistant", Content = "complete answer" }); owner._isStreaming = false; owner.CompleteOwnedChatTurn(); await finishing;
   Check(follower._messages.Last().Content == "complete answer" && !follower._isStreaming, "Final answer was not restored from the saved owner");
   Check(ReferenceEquals(follower.expandedReply, follower._messages.Last()), "The observed reply lost its manually expanded groups at completion");
   Check(!await new ChatPage(dispatcher, "A").TryRestoreLiveTurnAsync(), "Completed turn remained registered");
   owner = new ChatPage(dispatcher, "B"); owner.Begin(); follower = new ChatPage(dispatcher, "B"); await follower.TryRestoreLiveTurnAsync();
   follower.DetachObservedTurn(); follower._isNavigatedAway = true;
   Check(owner._isStreaming && owner._ownedTurnSaved.Task.IsCompleted == false, "Leaving an observed turn stopped its background owner");
   Check(!await new ChatPage(new CoreDispatcher(), "B").TryRestoreLiveTurnAsync(), "XAML stream state crossed window dispatchers");
   CX_RAI.Models.ServerConfig.Scope = "server|bob";
   Check(!await new ChatPage(dispatcher, "B").TryRestoreLiveTurnAsync(), "Another account observed a private live turn");
   CX_RAI.Models.ServerConfig.Scope = "server|alice";
   owner = new ChatPage(dispatcher, "preparing"); owner.Begin(false); follower = new ChatPage(dispatcher, "preparing");
   Check(await follower.TryRestoreLiveTurnAsync(), "A send preparing attachments disappeared");
   owner._activeStreamId = Guid.NewGuid(); owner._isSending = false; owner._isStreaming = true; owner._currentAiContent.Append("first delta");
   follower.ScheduleObservedTurnRefresh(); dispatcher.Drain();
   Check(follower._activeStreamId == owner._activeStreamId && follower._currentAiContent.ToString() == "first delta", "Prepared send failed to adopt its eventual stream ID");
   owner = new ChatPage(dispatcher, "failed-preparation"); owner.Begin(false); follower = new ChatPage(dispatcher, "failed-preparation");
   await follower.TryRestoreLiveTurnAsync();
   owner._messages.Clear(); owner._isSending = false; owner.CompleteOwnedChatTurn();
   await follower.FinishObservingTurnAsync(owner);
   Check(!follower._isStreaming && follower._messages.Count == 0 && follower.InputTextBox.IsEnabled, "A failed preparation left its follower waiting forever");
   owner = new ChatPage(dispatcher, "saving"); owner.Begin(); owner._isStreaming = false;
   owner._messages.Add(new ChatMessage { Role = "assistant", Content = "saving answer" });
   follower = new ChatPage(dispatcher, "saving");
   Check(await follower.TryRestoreLiveTurnAsync(), "Returning during final persistence read an old disk snapshot");
   Check(follower._messages.Last().Content == "saving answer", "The final answer vanished during persistence");
   Task completion = follower.FinishObservingTurnAsync(owner);
   Check(ReferenceEquals(completion, follower.FinishObservingTurnAsync(owner)), "Repeated completion events raced separate UI rebuilds");
   owner.CompleteOwnedChatTurn(); await completion;
   Check(!follower._isStreaming && follower._messages.Last().Content == "saving answer", "Persisted final turn did not settle");
   Console.WriteLine("PASS: " + checks + " production live-turn restoration assertions (text, tools, research, no replay, save ordering, navigation and scope isolation)");
  }
 }
}
class Program { static int Main() { try { CX_RAI.Views.ChatPage.Run().GetAwaiter().GetResult(); return 0; } catch (Exception e) { Console.Error.WriteLine(e); return 1; } } }
