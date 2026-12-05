using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace Windows.Storage
{
    public sealed class StorageFolder { }
    public sealed class FileProperties { public ulong Size; }
    public sealed class StorageFile
    {
        public string Name = "image.png", ContentType = "image/png";
        public bool FailProperties;
        public Task<FileProperties> GetBasicPropertiesAsync()
        {
            if (FailProperties) throw new InvalidOperationException("File access failed");
            return Task.FromResult(new FileProperties { Size = 100 });
        }
    }
}
namespace Windows.Foundation.Metadata
{
    public static class ApiInformation
    {
        public static bool ActualThemeSupported = true;
        public static bool IsPropertyPresent(string type, string property)
        { return type != "Windows.UI.Xaml.FrameworkElement" || property != "ActualTheme" || ActualThemeSupported; }
    }
}
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low }
    public enum CoreWindowActivationState { Deactivated, CodeActivated }
    public sealed class WindowActivatedEventArgs : EventArgs { public CoreWindowActivationState WindowActivationState; }
    public sealed class CoreDispatcher
    {
        readonly Queue<Action> pending = new Queue<Action>();
        public Task RunAsync(CoreDispatcherPriority priority, Action callback) { pending.Enqueue(callback); return Task.CompletedTask; }
        public void Drain() { while (pending.Count > 0) pending.Dequeue()(); }
    }
}
namespace Windows.UI.Xaml
{
    public enum ElementTheme { Default, Light, Dark }
    public enum ApplicationTheme { Light, Dark }
    public enum Visibility { Visible, Collapsed }
    public sealed class RoutedEventArgs : EventArgs { }
    public class DependencyObject { }
    public class UIElement : DependencyObject { public DependencyObject Parent; public object Tag; public Visibility Visibility; }
    public class FrameworkElement : UIElement
    {
        ElementTheme _actualTheme = ElementTheme.Dark;
        public ElementTheme RequestedTheme;
        public int ActualThemeReads;
        public ElementTheme ActualTheme
        {
            get
            {
                ActualThemeReads++;
                if (!Windows.Foundation.Metadata.ApiInformation.ActualThemeSupported)
                    throw new MissingMemberException("ActualTheme is unavailable on 14393");
                return _actualTheme;
            }
            set { _actualTheme = value; }
        }
    }
    public sealed class Application
    {
        public static Application Current = new Application();
        public ApplicationTheme RequestedTheme = ApplicationTheme.Dark;
        public readonly Dictionary<string, object> Resources = new Dictionary<string, object>();
    }
    public sealed class Window
    {
        public static Window Current = new Window();
        public DependencyObject Content;
        public event EventHandler<WindowActivatedEventArgs> Activated;
        public int ListenerCount { get { return Activated == null ? 0 : Activated.GetInvocationList().Length; } }
        public void Activate() { Activated?.Invoke(this, new WindowActivatedEventArgs { WindowActivationState = CoreWindowActivationState.CodeActivated }); }
    }
}
namespace Windows.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject GetParent(DependencyObject value) { return (value as UIElement)?.Parent; }
    }
}
namespace Windows.Storage.Streams
{
    public interface IRandomAccessStreamWithContentType : IDisposable { ulong Size { get; } void Seek(ulong offset); }
    public sealed class FakeStream : IRandomAccessStreamWithContentType
    {
        public ulong Size { get; set; }
        public uint Width = 400, Height = 300;
        public bool Disposed;
        public int Seeks;
        public void Seek(ulong offset) { Seeks++; }
        public void Dispose() { Disposed = true; }
    }
    public sealed class RandomAccessStreamReference
    {
        public FakeStream Stream;
        public Task<IRandomAccessStreamWithContentType> OpenReadAsync() { return Task.FromResult<IRandomAccessStreamWithContentType>(Stream); }
    }
}
namespace Windows.Graphics.Imaging
{
    public sealed class BitmapDecoder
    {
        public uint PixelWidth, PixelHeight;
        public static int Creates;
        public static Task<BitmapDecoder> CreateAsync(IRandomAccessStreamWithContentType value)
        {
            Creates++;
            var stream = (FakeStream)value;
            return Task.FromResult(new BitmapDecoder { PixelWidth = stream.Width, PixelHeight = stream.Height });
        }
    }
}
namespace Windows.UI.Xaml.Media.Imaging
{
    public sealed class BitmapImage
    {
        public static readonly List<BitmapImage> Created = new List<BitmapImage>();
        public static TaskCompletionSource<bool> SourceGate;
        public int DecodePixelWidth, DecodePixelHeight;
        public FakeStream Stream;
        public BitmapImage() { Created.Add(this); }
        public async Task SetSourceAsync(IRandomAccessStreamWithContentType stream)
        {
            Stream = (FakeStream)stream;
            var gate = SourceGate;
            SourceGate = null;
            if (gate != null) await gate.Task;
        }
    }
}
namespace Windows.ApplicationModel.DataTransfer
{
    public static class StandardDataFormats { public const string Bitmap = "Bitmap"; }
    public sealed class DataPackageView
    {
        public bool HasBitmap;
        public FakeStream Stream;
        public bool Contains(string format) { return HasBitmap && format == StandardDataFormats.Bitmap; }
        public Task<RandomAccessStreamReference> GetBitmapAsync() { return Task.FromResult(new RandomAccessStreamReference { Stream = Stream }); }
    }
    public static class Clipboard
    {
        public static DataPackageView Content;
        public static int Reads;
        public static event EventHandler<object> ContentChanged;
        public static int ListenerCount { get { return ContentChanged == null ? 0 : ContentChanged.GetInvocationList().Length; } }
        public static DataPackageView GetContent() { Reads++; return Content; }
        public static void RaiseChanged() { ContentChanged?.Invoke(null, null); }
        public static FakeStream Image(uint width, uint height, ulong size = 100)
        {
            var stream = new FakeStream { Width = width, Height = height, Size = size };
            Content = new DataPackageView { HasBitmap = true, Stream = stream };
            return stream;
        }
    }
}
namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        public static string Scope = "https://rai.example|one@example.invalid", Mode = "system";
        public static int HistoryLimit;
        public static bool Compatibility, Effects = true;
        public static string GetCacheScope() { return Scope; }
        public static int GetChatHistoryLimit() { return HistoryLimit; }
        public static bool Get14393CompatibilityModeEnabled() { return Compatibility; }
        public static bool GetWindows11VisualEffectsEnabled() { return Effects; }
        public static string GetMaterialEffectMode() { return Mode; }
    }
}
namespace CX_RAI.Services
{
    public static class UiStyleService { public static bool IsMdl2; }
    public static class ResearchOptions { public static string Label(string value) { return value; } }
    public static class AccentColorService { public static string Hex = "#0078D4"; public static string GetAccentHex() { return Hex; } }
}
namespace CX_RAI.Views
{
    public sealed class FakeChildren : Collection<UIElement>
    {
        readonly DependencyObject owner;
        public FakeChildren(DependencyObject value) { owner = value; }
        protected override void InsertItem(int index, UIElement item)
        {
            if (item.Parent != null) throw new InvalidOperationException("XAML child still belongs to another parent");
            item.Parent = owner;
            base.InsertItem(index, item);
        }
        protected override void ClearItems() { foreach (var item in this) item.Parent = null; base.ClearItems(); }
    }
    public sealed class FakePanel : FrameworkElement { public readonly FakeChildren Children; public FakePanel() { Children = new FakeChildren(this); } }
    public sealed class FakeImage { public object Source; }
    public sealed class FakeScroll
    {
        public double VerticalOffset;
        public int Changes;
        public bool? LastDisableAnimation;
        public void ChangeView(double? horizontal, double? vertical, float? zoom, bool disableAnimation)
        { VerticalOffset = vertical ?? VerticalOffset; Changes++; LastDisableAnimation = disableAnimation; }
    }
    public static class ConversationSelection { public static int Resets; public static void ResetSelection() { Resets++; } }
    public sealed partial class ChatPage : FrameworkElement
    {
        bool _isSending, _isStreaming, _isNavigatedAway;
        string _sessionId;
        List<ChatMessage> _messages = new List<ChatMessage>();
        ChatAttachment _pendingAttachment;
        StorageFile _pendingFile;
        StorageFolder _clipboardAttachmentFolder;
        const int MaximumAttachments = 9;
        sealed class PendingAttachmentItem { public StorageFile File; public StorageFolder ClipboardFolder; public ChatAttachment Attachment; }
        readonly List<PendingAttachmentItem> _additionalAttachments = new List<PendingAttachmentItem>();
        List<PendingAttachmentItem> GetPendingAttachmentItems()
        {
            var items = new List<PendingAttachmentItem>(_additionalAttachments);
            if (_pendingAttachment != null) items.Add(new PendingAttachmentItem { Attachment = _pendingAttachment });
            return items;
        }
        bool IsImageAttachment(StorageFile file) { return file.ContentType.StartsWith("image/"); }
        TaskCompletionSource<bool> previewGate;
        bool failPreview;
        async Task ShowAttachmentPreviewAsync(StorageFile file, string type)
        {
            if (previewGate != null) await previewGate.Task;
            if (failPreview) throw new InvalidOperationException("Thumbnail unavailable");
        }
        readonly Dictionary<string, int> _artifactDecorationCache = new Dictionary<string, int>();
        readonly Dictionary<string, int> _settingChangeDecorationCache = new Dictionary<string, int>();
        readonly Dictionary<ChatMessage, string> _messageFeedback = new Dictionary<ChatMessage, string>();
        readonly HashSet<UIElement> _chatFlowQuestions = new HashSet<UIElement>();
        readonly List<KeyValuePair<FrameworkElement, string>> _chatIndexContents = new List<KeyValuePair<FrameworkElement, string>>();
        readonly Dictionary<ChatMessage, List<object>> _decisionBlocks = new Dictionary<ChatMessage, List<object>>();
        readonly Dictionary<ChatMessage, FrameworkElement> _decisionSources = new Dictionary<ChatMessage, FrameworkElement>();
        readonly HashSet<string> _renderedArtifactFileIds = new HashSet<string>();
        bool _chatFlowEnabled;
        int _pendingDecorationBuilds;
        readonly FakePanel MessagePanel = new FakePanel();
        readonly FakeScroll MessageScrollViewer = new FakeScroll();
        readonly UIElement ClipboardImageSuggestion = new UIElement { Visibility = Visibility.Collapsed };
        readonly FakeImage ClipboardImageSuggestionThumbnail = new FakeImage();
        readonly CoreDispatcher Dispatcher = new CoreDispatcher();
        double ChatFontSize = 16;
        static bool IsMobileDevice;
        int emptyRefreshes, decorationApplications, attachmentClicks;
        void CancelConversationRender() { ++_messageRenderVersion; _conversationRenderPending = false; }
        void ClearConversationRows() { MessagePanel.Children.Clear(); _chatFlowQuestions.Clear(); _chatIndexContents.Clear(); }
        void LayoutDecisionWorkspace() { }
        bool TryApplyCachedDecorations(string value) { decorationApplications++; return true; }
        void RefreshEmptyState() { emptyRefreshes++; }
        void ClipboardAttachmentButton_Click(object sender, RoutedEventArgs args) { attachmentClicks++; }

        /*PRODUCTION_MESSAGE_LIMIT_METHODS*/
        /*PRODUCTION_ATTACHMENT_COMMIT*/

        static int assertions;
        static void Check(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
        static List<ChatMessage> Messages(int count = 2, string content = "question")
        {
            return Enumerable.Range(0, count).Select(index => new ChatMessage { Id = index.ToString(), Role = index % 2 == 0 ? "user" : "assistant", Content = content + index }).ToList();
        }
        void Render(string id, List<ChatMessage> messages)
        {
            EnsurePresentationCacheScope(); _sessionId = _renderedSessionId = id;
            ++_messageRenderVersion; _messages = new List<ChatMessage>(messages);
            TrimMessagesForMobile(); ClearConversationRows();
            foreach (var message in _messages)
            {
                var row = new FrameworkElement { Tag = message };
                MessagePanel.Children.Add(row);
                _chatIndexContents.Add(new KeyValuePair<FrameworkElement, string>(row, message.Content));
                if (message.Role == "user") _chatFlowQuestions.Add(row);
                _decisionSources[message] = row;
            }
        }
        bool Restore(string id, List<ChatMessage> messages) { _sessionId = id; return TryRestoreRenderedConversation(id, messages); }
        static void Reset()
        {
            UiStyleService.IsMdl2 = false;
            ServerConfig.Scope = "https://rai.example|one@example.invalid"; ServerConfig.Mode = "system";
            ServerConfig.HistoryLimit = 0; ServerConfig.Compatibility = false; ServerConfig.Effects = true;
            AccentColorService.Hex = "#0078D4"; Application.Current.Resources["SystemAccentColor"] = "blue";
            IsMobileDevice = false;
            Windows.Foundation.Metadata.ApiInformation.ActualThemeSupported = true;
            Application.Current.RequestedTheme = ApplicationTheme.Dark;
        }
        static void TestPresentation()
        {
            Reset(); var page = new ChatPage(); var data = Messages();
            page.Render("a", data); var node = page.MessagePanel.Children[0];
            page._renderedArtifactFileIds.Add("artifact-a"); page.MessageScrollViewer.VerticalOffset = 91;
            page.SaveRenderedConversation(); page.Render("b", Messages(content: "other"));
            Check(page.Restore("a", SessionMessageCache.CloneMessages(data)), "Equivalent warm conversation missed rendered cache");
            Check(ReferenceEquals(node, page.MessagePanel.Children[0]), "Warm restore rebuilt instead of reusing XAML children");
            Check(page._chatFlowQuestions.Contains(node), "Restored question lost its ChatFlow turn boundary");
            Check(page._chatIndexContents.Count == data.Count && ReferenceEquals(page._chatIndexContents[0].Key, node) && page._chatIndexContents[0].Value == data[0].Content, "Warm restore lost the original turn index or retained another conversation's entries");
            Check(ReferenceEquals(node, page._decisionSources[page._messages[0]]), "Restored pinned source lost its message anchor");
            Check(page._messages.IndexOf((ChatMessage)node.Tag) == 0, "Restored menu/selection action context lost ChatMessage identity");
            Check(ReferenceEquals(page._messages[0], data[0]), "Restored UI data objects were cloned away from event contexts");
            Check(page._renderedArtifactFileIds.SetEquals(new[] { "artifact-a" }), "Restored artifact deduplication IDs were lost");
            Check(page.decorationApplications == 1 && page.emptyRefreshes == 1, "Warm restore skipped dependent presentation state");
            page.Dispatcher.Drain();
            Check(page.MessageScrollViewer.VerticalOffset == 91 && page.MessageScrollViewer.Changes == 1, "Warm restore lost scroll offset");
            Check(page.MessageScrollViewer.LastDisableAnimation == true, "Deferred position restore unexpectedly animates jump");
            Check(page._renderedConversations.Count == 0, "Restored entry retained duplicate active XAML references");

            page.SaveRenderedConversation(); data[0].Content = "edited in place";
            page.Render("b", Messages());
            Check(!page.Restore("a", data), "In-place source mutation also changed detached comparison snapshot");

            var changed = Messages(); page.Render("c", changed); page.SaveRenderedConversation(); page.Render("d", Messages());
            changed = SessionMessageCache.CloneMessages(changed); changed[1].ReasoningContent = "changed reasoning";
            Check(!page.Restore("c", changed), "Changed message metadata restored stale rendered UI");

            foreach (Action<ChatPage> mutate in new Action<ChatPage>[] {
                p => p.ActualTheme = ElementTheme.Light,
                p => Application.Current.Resources["SystemAccentColor"] = "orange",
                p => AccentColorService.Hex = "#FEAA11", p => p.ChatFontSize = 22,
                p => ServerConfig.HistoryLimit = 20, p => ServerConfig.Compatibility = true,
                p => ServerConfig.Effects = false, p => ServerConfig.Mode = "on", p => UiStyleService.IsMdl2 = true })
            {
                Reset(); page = new ChatPage(); data = Messages(); page.Render("a", data); page.SaveRenderedConversation();
                page.Render("b", Messages()); mutate(page);
                Check(!page.Restore("a", data), "Changed appearance restored old theme/font/material/history");
            }

            Reset(); page = new ChatPage(); data = Messages(); page.Render("a", data); page.SaveRenderedConversation();
            page.Render("b", Messages()); Check(page.Restore("a", data), "Scroll race setup restore failed");
            page.Render("next", Messages()); page.Dispatcher.Drain();
            Check(page.MessageScrollViewer.Changes == 0, "Deferred scroll from previous session changed current conversation");
            page.Render("a", data); page.SaveRenderedConversation(); page.Render("b", Messages());
            Check(page.Restore("a", data), "Navigation race setup restore failed");
            page._isNavigatedAway = true; page.Dispatcher.Drain();
            Check(page.MessageScrollViewer.Changes == 0, "Deferred scroll touched navigated-away page");

            Reset(); page = new ChatPage(); page.Render("a", Messages()); page.SaveRenderedConversation();
            page._artifactDecorationCache["a"] = 1; page._settingChangeDecorationCache["a"] = 1;
            page._messageFeedback[page._messages[0]] = "good"; page._decorationCacheOrder.AddLast("a");
            int version = page._decorationCacheVersion;
            ServerConfig.Scope = "https://other.example|one@example.invalid";
            Check(!page.Restore("a", Messages()), "Different server/account restored previous account XAML");
            Check(page._artifactDecorationCache.Count == 0 && page._settingChangeDecorationCache.Count == 0 &&
                page._messageFeedback.Count == 0 && page._decorationCacheOrder.Count == 0 && page._decorationCacheVersion > version,
                "Scope change retained decoration, feedback or async generation state");

            foreach (bool mobile in new[] { false, true })
            {
                Reset(); IsMobileDevice = mobile; page = new ChatPage();
                for (int index = 0; index < 14; index++) { page.Render("s" + index, Messages()); page.SaveRenderedConversation(); }
                Check(page._renderedConversations.Count == (mobile ? 3 : 10), "Rendered XAML LRU exceeded device-specific capacity");
                Check(!page.Restore("s0", Messages()), "LRU retained oldest conversation");
                Check(page.Restore("s13", Messages()), "LRU evicted latest conversation");
            }
            Reset(); IsMobileDevice = true; ServerConfig.HistoryLimit = 3; page = new ChatPage(); data = Messages(12);
            page.Render("long", data); Check(page._messages.Count == 3, "Mobile production block trim setup failed");
            var lastNode = page.MessagePanel.Children[2]; page.SaveRenderedConversation(); page.Render("other", Messages());
            Check(page.Restore("long", SessionMessageCache.CloneMessages(data)), "Full memory snapshot misses trimmed mobile rendered cache");
            Check(page._messages.Count == 3 && ReferenceEquals(lastNode, page.MessagePanel.Children[2]), "Mobile restored wrong block or rebuilt last child");

            Reset(); page = new ChatPage(); page.Render("a", Messages()); page._isSending = true; page.SaveRenderedConversation();
            Check(page._renderedConversations.Count == 0, "Sending state entered rendered cache");
            page._isSending = false; page._isStreaming = true; page.SaveRenderedConversation();
            Check(page._renderedConversations.Count == 0, "Streaming state entered rendered cache");
            page._isStreaming = false; page._sessionId = "other"; page.SaveRenderedConversation();
            Check(page._renderedConversations.Count == 0, "Mismatched render/session state entered cache");
            page._sessionId = page._renderedSessionId = "pending"; page._pendingDecorationBuilds = 1;
            page.SaveRenderedConversation();
            Check(page._renderedConversations.Count == 0, "Pending artifact decoration entered rendered cache");
            page._pendingDecorationBuilds = 0; page._messageRenderVersion++;
            int currentVersion = page._messageRenderVersion; string currentScope = ServerConfig.Scope;
            Check(page.IsCurrentPresentationRender("pending", currentVersion, currentScope), "Current presentation render rejected");
            Check(!page.IsCurrentPresentationRender("other", currentVersion, currentScope), "Other session decoration accepted");
            Check(!page.IsCurrentPresentationRender("pending", currentVersion - 1, currentScope), "Stale render version accepted");
            ServerConfig.Scope = "https://rai.example|other@example.invalid";
            Check(!page.IsCurrentPresentationRender("pending", currentVersion, currentScope), "Old account decoration accepted");
            ServerConfig.Scope = currentScope; page._isNavigatedAway = true;
            Check(!page.IsCurrentPresentationRender("pending", currentVersion, currentScope), "Navigated-away decoration accepted");
        }
        static void TestLegacyPresentationTheme()
        {
            Reset();
            Windows.Foundation.Metadata.ApiInformation.ActualThemeSupported = false;
            try
            {
                var page = new ChatPage { RequestedTheme = ElementTheme.Light };
                var data = Messages();
                page.Render("legacy-a", data); page.SaveRenderedConversation(); page.Render("legacy-b", Messages());
                Check(page.Restore("legacy-a", data), "14393 requested theme missed equivalent rendered cache");
                Check(page.ActualThemeReads == 0, "14393 rendered cache invoked unsupported ActualTheme");
                page.SaveRenderedConversation(); page.Render("legacy-b", Messages());
                page.RequestedTheme = ElementTheme.Dark;
                Check(!page.Restore("legacy-a", data), "14393 requested theme change restored stale appearance");
                Check(page.ActualThemeReads == 0, "14393 theme invalidation invoked unsupported ActualTheme");
            }
            finally { Windows.Foundation.Metadata.ApiInformation.ActualThemeSupported = true; }
        }
        static async Task TestClipboard()
        {
            Reset(); var page = new ChatPage();
            foreach (var dimensions in new[] { new uint[] { 400, 300 }, new uint[] { 1, 40000000 }, new uint[] { 40000000, 1 }, new uint[] { 16, 8 } })
            {
                var stream = Clipboard.Image(dimensions[0], dimensions[1]);
                await page.RefreshClipboardSuggestionAsync();
                var bitmap = page.ClipboardImageSuggestionThumbnail.Source as BitmapImage;
                Check(page.ClipboardImageSuggestion.Visibility == Visibility.Visible && bitmap != null, "Valid bitmap suggestion not shown");
                Check(bitmap.DecodePixelWidth > 0 && bitmap.DecodePixelWidth <= 144 && bitmap.DecodePixelHeight > 0 && bitmap.DecodePixelHeight <= 144,
                    "Extreme aspect ratio bypassed bounded two-dimensional decode");
                Check(bitmap.DecodePixelWidth <= dimensions[0] && bitmap.DecodePixelHeight <= dimensions[1], "Thumbnail upscaled a tiny source");
                Check(stream.Disposed && stream.Seeks == 1, "Thumbnail stream not rewound/disposed");
            }
            foreach (var stream in new[] { Clipboard.Image(100, 100, 32UL * 1024 * 1024 + 1), new FakeStream { Width = 40000001, Height = 1 }, new FakeStream { Width = 0, Height = 100 } })
            {
                Clipboard.Content = new DataPackageView { HasBitmap = true, Stream = stream };
                int count = BitmapImage.Created.Count; await page.RefreshClipboardSuggestionAsync();
                Check(BitmapImage.Created.Count == count && page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed, "Oversize/invalid image reached thumbnail decoder");
                Check(stream.Disposed, "Rejected image leaked its stream");
            }
            Clipboard.Content = new DataPackageView(); await page.RefreshClipboardSuggestionAsync();
            Check(page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed, "Text-only clipboard retained visible image shortcut");
            Clipboard.Content = null; await page.RefreshClipboardSuggestionAsync();
            Check(page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed, "Empty clipboard retained shortcut");

            foreach (Action<ChatPage> busy in new Action<ChatPage>[] { p => p._isSending = true, p => p._isStreaming = true,
                p => p._isNavigatedAway = true, p => p._pendingAttachment = new ChatAttachment(), p => p._messages = Messages() })
            {
                page = new ChatPage(); Clipboard.Image(64, 64); int reads = Clipboard.Reads; busy(page);
                await page.RefreshClipboardSuggestionAsync();
                Check(Clipboard.Reads == reads && page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed,
                    "Busy/existing conversation unnecessarily read clipboard");
            }
            page = new ChatPage(); page._messages.Add(new ChatMessage { Role = "tool", ToolCallId = "t", Content = "hidden" });
            Clipboard.Image(64, 64); await page.RefreshClipboardSuggestionAsync();
            Check(page.ClipboardImageSuggestion.Visibility == Visibility.Visible, "Hidden tool history suppressed empty-home suggestion");
            page.ClipboardImageSuggestion_Click(null, new RoutedEventArgs());
            Check(page.attachmentClicks == 1, "Consent click failed to invoke existing attachment flow");

            page = new ChatPage(); Clipboard.Content = null; page.SubscribeClipboardSuggestion();
            Check(Clipboard.ListenerCount == 1 && Window.Current.ListenerCount == 1, "Clipboard subscriptions were not installed");
            page.SubscribeClipboardSuggestion();
            Check(Clipboard.ListenerCount == 1 && Window.Current.ListenerCount == 1, "Repeated subscribe leaked listeners");
            var gate = new TaskCompletionSource<bool>(); BitmapImage.SourceGate = gate;
            var original = Clipboard.Image(200, 100); var reading = page.RefreshClipboardSuggestionAsync();
            Check(!reading.IsCompleted && page._clipboardSuggestionReading, "Delayed decoder setup did not suspend");
            int before = Clipboard.Reads;
            var replacement = Clipboard.Image(100, 200); await page.RefreshClipboardSuggestionAsync(); await page.RefreshClipboardSuggestionAsync();
            Check(Clipboard.Reads == before && page._clipboardSuggestionPending, "Concurrent clipboard refresh was not coalesced");
            gate.SetResult(true); await reading;
            Check(((BitmapImage)page.ClipboardImageSuggestionThumbnail.Source).Stream == replacement,
                "Stale decoder overwrote newer clipboard suggestion");
            Check(Clipboard.Reads == before + 1 && !page._clipboardSuggestionReading && !page._clipboardSuggestionPending,
                "Coalesced refresh ran more than once or stuck reading");
            Check(original.Disposed && replacement.Disposed, "Coalesced read leaked stream");

            gate = new TaskCompletionSource<bool>(); BitmapImage.SourceGate = gate; Clipboard.Image(64, 64);
            reading = page.RefreshClipboardSuggestionAsync(); page.UnsubscribeClipboardSuggestion(); gate.SetResult(true); await reading;
            Check(page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed && page.ClipboardImageSuggestionThumbnail.Source == null,
                "Late decode published after unsubscribe");
            Check(Clipboard.ListenerCount == 0 && Window.Current.ListenerCount == 0, "Unsubscribe leaked window/clipboard listeners");
            before = Clipboard.Reads; Clipboard.RaiseChanged(); Window.Current.Activate(); page.Dispatcher.Drain();
            Check(Clipboard.Reads == before, "Late event read clipboard after unsubscribe");

            page = new ChatPage(); Clipboard.Image(64, 64); await page.RefreshClipboardSuggestionAsync();
            bool failed = false;
            try { await page.SetClipboardAttachmentAsync(new StorageFile { FailProperties = true }, new StorageFolder()); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed && page.ClipboardImageSuggestion.Visibility == Visibility.Visible && page._pendingAttachment == null,
                "Failed clipboard import removed the retry suggestion");
            page._isSending = true;
            Check(!await page.SetClipboardAttachmentAsync(new StorageFile(), new StorageFolder())
                && page.ClipboardImageSuggestion.Visibility == Visibility.Visible, "Uncommitted clipboard import removed the suggestion");
            page._isSending = false;
            page.previewGate = new TaskCompletionSource<bool>();
            var commit = page.SetClipboardAttachmentAsync(new StorageFile(), new StorageFolder());
            Check(!commit.IsCompleted && page._pendingAttachment != null && page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed
                && page.ClipboardImageSuggestionThumbnail.Source == null, "Successful import did not hide the suggestion before preview completed");
            page.failPreview = true; page.previewGate.SetResult(true);
            Check(await commit && page._pendingAttachment != null && page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed,
                "Preview failure restored a duplicate suggestion for an already sendable attachment");

            page = new ChatPage(); Clipboard.Image(64, 64);
            gate = new TaskCompletionSource<bool>(); BitmapImage.SourceGate = gate;
            reading = page.RefreshClipboardSuggestionAsync();
            page._clipboardSuggestionPending = true;
            int oldVersion = page._clipboardSuggestionVersion;
            Check(await page.SetClipboardAttachmentAsync(new StorageFile(), new StorageFolder()), "Delayed-preview clipboard import did not commit");
            Check(page._clipboardSuggestionVersion > oldVersion && !page._clipboardSuggestionPending,
                "Attachment commit did not invalidate pending clipboard work");
            page._pendingAttachment = null;
            gate.SetResult(true); await reading;
            Check(page.ClipboardImageSuggestion.Visibility == Visibility.Collapsed && page.ClipboardImageSuggestionThumbnail.Source == null,
                "Old asynchronous thumbnail reappeared after the committed attachment was removed");
        }
        public static int Main()
        {
            try
            {
                TestPresentation(); TestLegacyPresentationTheme(); TestClipboard().GetAwaiter().GetResult();
                Console.WriteLine("PASS: " + assertions + " production composer presentation/clipboard assertions: XAML identity, detached snapshot, mobile trim, scoped LRU, appearance invalidation, stale scroll/decode fences, bounded thumbnail, coalescing, consent and cleanup");
                Console.WriteLine("LIMIT: production partials and production message snapshot code compiled against deterministic WinRT/XAML doubles; native compositor pixels and physical WP gestures require installed-device acceptance.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
