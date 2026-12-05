using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;

namespace Windows.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum HorizontalAlignment { Left }
    public enum VerticalAlignment { Center }
    public enum TextWrapping { Wrap }
    public struct Thickness { public Thickness(double a, double b, double c, double d) { } }
    public class RoutedEventArgs : EventArgs { }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public class FrameworkElement
    {
        public object Tag;
        public double MaxWidth, MaxHeight, Width, Height, FontSize;
        public Thickness Margin;
        public Visibility Visibility = Visibility.Visible;
        public HorizontalAlignment HorizontalAlignment;
        public VerticalAlignment VerticalAlignment;
        public event RoutedEventHandler Loaded;
        public void Load()
        {
            if (Loaded != null) Loaded(this, new RoutedEventArgs());
            var panel = this as StackPanel;
            if (panel != null) foreach (var child in panel.Children.ToArray()) child.Load();
        }
    }
}
namespace Windows.UI.Xaml.Controls
{
    public enum Orientation { Horizontal }
    public class StackPanel : FrameworkElement
    {
        public readonly List<FrameworkElement> Children = new List<FrameworkElement>();
        public Orientation Orientation;
    }
    public class TextBlock : FrameworkElement { public string Text; public TextWrapping TextWrapping; }
    public class ProgressRing : FrameworkElement { public bool IsActive; }
    public class Image : FrameworkElement { public BitmapImage Source; public Stretch Stretch; }
    public class Button : FrameworkElement
    {
        public object Content;
        public Thickness Padding;
        public event RoutedEventHandler Click;
        public void Invoke() { if (Click != null) Click(this, new RoutedEventArgs()); }
    }
    public static class ToolTipService { public static void SetToolTip(FrameworkElement element, string text) { } }
    public class ScrollProbe
    {
        public double ScrollableHeight = 1000, VerticalOffset = 1000;
        public int Changes;
        public Action Layout;
        public void UpdateLayout() { if (Layout != null) Layout(); }
        public void ChangeView(object x, double y, object z, bool disableAnimation) { if (!disableAnimation) throw new Exception("Image follow must not animate past reading input"); Changes++; VerticalOffset = y; }
    }
}
namespace Windows.UI.Xaml.Media { public enum Stretch { Uniform } }
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low }
    public class DispatcherProbe
    {
        readonly Queue<Action> pending = new Queue<Action>();
        public Task RunAsync(CoreDispatcherPriority priority, Action action) { pending.Enqueue(action); return Task.CompletedTask; }
        public void Flush() { while (pending.Count != 0) pending.Dequeue()(); }
    }
}
namespace Windows.Storage.Streams
{
    public interface IRandomAccessStream : IDisposable { }
    public sealed class ImageStream : IRandomAccessStream { public void Dispose() { } }
}
namespace Windows.Storage
{
    public enum FileAccessMode { Read }
    public enum StorageDeleteOption { PermanentDelete }
    public class StorageFile
    {
        public bool Deleted;
        public Task<IRandomAccessStream> OpenAsync(FileAccessMode mode) { return Task.FromResult<IRandomAccessStream>(new ImageStream()); }
        public Task DeleteAsync(StorageDeleteOption option) { Deleted = true; return Task.CompletedTask; }
    }
}
namespace Windows.UI.Xaml.Media.Imaging
{
    public class BitmapImage
    {
        public static int Decodes;
        public static bool Fail;
        public int DecodePixelWidth;
        public Task SetSourceAsync(IRandomAccessStream stream)
        {
            Decodes++;
            if (Fail) throw new InvalidDataException("invalid image bytes");
            return Task.CompletedTask;
        }
    }
}
namespace Newtonsoft.Json.Linq { public class JObject { public static JObject Parse(string text) { return new JObject(); } } }
namespace CX_RAI.Services
{
    public static class UiText { public static string T(string text) { return text; } }
    public static class InteractiveVisualPolicy { public static string HideStreamingBlocks(string text) { return text; } }
    public static class ServerConfig
    {
        public static string Scope = "account-a";
        public static string GetServerUrl() { return "https://rai.example.test"; }
        public static string GetCacheScope() { return Scope; }
    }
    public class Question { public int Index, Length; public string Json; }
    public static class ChatPresentationPolicy { public static List<Question> QuestionBlocks(string text) { return new List<Question>(); } }
    public static class MarkdownHelper
    {
        public static List<int> FindCodeSpans(string text) { return new List<int>(); }
        public static bool IsInsideCodeSpan(List<int> spans, int index) { return false; }
        public static FrameworkElement RenderMarkdown(string text, double size, bool normalize, bool streaming) { return new TextBlock { Text = text }; }
    }
    public class ImageDownloadResult { public StorageFile File = new StorageFile(); }
    public class ChatService
    {
        public static ChatService Instance = new ChatService();
        public int SearchCalls, GeneratedCalls;
        public bool Fail;
        public TaskCompletionSource<ImageDownloadResult> Gate;
        public ImageDownloadResult Next = new ImageDownloadResult();
        public Task<ImageDownloadResult> GetSearchImageAsync(string url, IProgress<int> progress = null)
        {
            SearchCalls++;
            if (Fail) throw new IOException("network unavailable");
            return Gate == null ? Task.FromResult(Next) : Gate.Task;
        }
        public Task<ImageDownloadResult> GetGeneratedImageAsync(string url, IProgress<int> progress = null)
        {
            GeneratedCalls++;
            return Task.FromResult(Next);
        }
    }
}
namespace CX_RAI.Views
{
    public sealed class SelectionProbe { public bool IsSelecting; }
    public sealed partial class ChatPage
    {
        private bool _chatFlowEnabled, _followingConversation = true;
        public string _sessionId = "session-a";
        public int _messageRenderVersion = 1;
        public bool _isNavigatedAway;
        public readonly SelectionProbe ConversationSelection = new SelectionProbe();
        public readonly ScrollProbe MessageScrollViewer = new ScrollProbe();
        public readonly DispatcherProbe Dispatcher = new DispatcherProbe();
        double ChatFontSize { get { return 16; } }
        /*PRODUCTION_IMAGE_STATE*/
        /*PRODUCTION_IMAGE_METHODS*/
        public FrameworkElement Render(string text, bool streaming = false) { return RenderAiMessageContent(text, false, !streaming, streaming); }
        public FrameworkElement Create(string url) { return CreateGeneratedImageControl(url, "image", true); }
        public static Image Picture(FrameworkElement root) { return Descendants(root).OfType<Image>().First(); }
        public static Button Preview(FrameworkElement root) { return Descendants(root).OfType<Button>().First(); }
        public Task LoadNow(FrameworkElement root, bool retry = false) { return LoadGeneratedImageAsync((GeneratedImagePreviewContext)Preview(root).Tag, retry); }
        public bool IsBusy(FrameworkElement root) { return ((GeneratedImagePreviewContext)Preview(root).Tag).IsLoading; }
        public bool HasReleasedLoading(string url) { return _searchImagePreviews[url].Loading == null; }
        public bool HasWeakBitmap(string url) { return _searchImagePreviews[url].Bitmap != null; }
        public void ReclaimBitmap(string url) { _searchImagePreviews[url].Bitmap = new WeakReference<BitmapImage>(null); }
        bool IsCurrentPresentationRender(string session, int version, string scope)
        {
            return !_isNavigatedAway && session == _sessionId && version == _messageRenderVersion && scope == ServerConfig.GetCacheScope();
        }
        void GeneratedImageSaveButton_Click(object sender, RoutedEventArgs args) { }
        string NormalizeAiOrdinalEmojis(string text, bool markdown) { return text; }
        FrameworkElement CreateGeneratedFileControl(string url, string file) { return new TextBlock(); }
        FrameworkElement CreateNativeQuestionCard(Newtonsoft.Json.Linq.JObject question) { return new TextBlock(); }
        static IEnumerable<FrameworkElement> Descendants(FrameworkElement root)
        {
            yield return root;
            var panel = root as StackPanel;
            if (panel != null) foreach (var child in panel.Children) foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
class SearchImageAutoLoadHarness
{
    const string Url = "https://images.example.test/photo.png";
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static CX_RAI.Views.ChatPage Page()
    {
        ChatService.Instance = new ChatService();
        ServerConfig.Scope = "account-a";
        BitmapImage.Decodes = 0; BitmapImage.Fail = false;
        return new CX_RAI.Views.ChatPage();
    }
    static async Task Wait(Func<bool> finished)
    {
        for (int i = 0; i < 1000 && !finished(); i++) await Task.Delay(1);
        if (!finished()) throw new Exception("asynchronous image case timed out");
    }
    static async Task Run()
    {
        var page = Page();
        var stream = page.Render("Before\n![photo](" + Url + ")\nAfter", true);
        Check(ChatService.Instance.SearchCalls == 0, "Unattached streaming content must not start network work.");
        stream.Load(); await Wait(() => !page.IsBusy(stream));
        Check(ChatService.Instance.SearchCalls == 1 && CX_RAI.Views.ChatPage.Picture(stream).Visibility == Visibility.Visible, "Complete streaming image tokens must load without clicking preview.");
        Check(CX_RAI.Views.ChatPage.Preview(stream).Visibility == Visibility.Collapsed, "Successful automatic loads must not leave a preview gate.");
        stream.Load(); Check(ChatService.Instance.SearchCalls == 1, "Repeated Loaded must not re-download a completed control.");
        var final = page.Render("![photo](" + Url + ")"); final.Load(); await Wait(() => !page.IsBusy(final));
        Check(ReferenceEquals(CX_RAI.Views.ChatPage.Picture(stream).Source, CX_RAI.Views.ChatPage.Picture(final).Source), "Stream completion must reuse the realized bitmap.");
        Check(ChatService.Instance.SearchCalls == 1 && BitmapImage.Decodes == 1, "Final rich rendering must not repeat HTTP or decoding while a bitmap is alive.");
        for (int i = 0; i < 100; i++) { var redraw = page.Render("![photo](" + Url + ") tail " + i, true); redraw.Load(); await Wait(() => !page.IsBusy(redraw)); }
        Check(ChatService.Instance.SearchCalls == 1 && BitmapImage.Decodes == 1, "Per-character rich redraw must not repeatedly download or decode.");
        Check(page.HasReleasedLoading(Url) && page.HasWeakBitmap(Url), "Completed preview state must release its strong loading task and keep only a weak bitmap.");
        page.ReclaimBitmap(Url);
        var recovered = page.Render("![photo](" + Url + ")"); recovered.Load(); await Wait(() => !page.IsBusy(recovered));
        Check(ChatService.Instance.SearchCalls == 2 && BitmapImage.Decodes == 2, "A reclaimed weak bitmap must rehydrate through the existing service disk-cache path.");

        page = Page(); ChatService.Instance.Gate = new TaskCompletionSource<ImageDownloadResult>();
        var one = page.Render("![photo](" + Url + ")", true); var two = page.Render("![photo](" + Url + ")", true);
        one.Load(); two.Load(); CX_RAI.Views.ChatPage.Preview(one).Invoke(); CX_RAI.Views.ChatPage.Preview(one).Invoke();
        Check(ChatService.Instance.SearchCalls == 1, "Concurrent redraws/clicks must share one in-flight search image load.");
        ChatService.Instance.Gate.SetResult(new ImageDownloadResult());
        await Wait(() => !page.IsBusy(one) && !page.IsBusy(two));
        Check(BitmapImage.Decodes == 1 && ReferenceEquals(CX_RAI.Views.ChatPage.Picture(one).Source, CX_RAI.Views.ChatPage.Picture(two).Source), "Concurrent views must share one decoded bitmap.");

        page = Page(); ChatService.Instance.Fail = true;
        var failed = page.Render("![photo](" + Url + ")", true); failed.Load(); await Wait(() => !page.IsBusy(failed));
        Check(CX_RAI.Views.ChatPage.Preview(failed).Visibility == Visibility.Visible && CX_RAI.Views.ChatPage.Preview(failed).Content.ToString().Contains("重试"), "A failed automatic image must show an explicit retry.");
        for (int i = 0; i < 30; i++) { var redraw = page.Render("![photo](" + Url + ") " + i, true); redraw.Load(); await Wait(() => !page.IsBusy(redraw)); }
        Check(ChatService.Instance.SearchCalls == 1, "Failed URLs must not loop on rich redraw or Loaded.");
        ChatService.Instance.Fail = false; CX_RAI.Views.ChatPage.Preview(failed).Invoke(); await Wait(() => !page.IsBusy(failed));
        Check(ChatService.Instance.SearchCalls == 2 && CX_RAI.Views.ChatPage.Picture(failed).Visibility == Visibility.Visible, "Explicit retry must make a new attempt and recover.");

        page = Page(); BitmapImage.Fail = true;
        var invalidFile = ChatService.Instance.Next.File;
        var invalid = page.Create(Url); invalid.Load(); await Wait(() => !page.IsBusy(invalid));
        Check(invalidFile.Deleted && CX_RAI.Views.ChatPage.Preview(invalid).Visibility == Visibility.Visible, "Decoder failure must invalidate the corrupt disk entry and offer retry.");
        BitmapImage.Fail = false; ChatService.Instance.Next = new ImageDownloadResult(); CX_RAI.Views.ChatPage.Preview(invalid).Invoke(); await Wait(() => !page.IsBusy(invalid));
        Check(ChatService.Instance.SearchCalls == 2 && CX_RAI.Views.ChatPage.Picture(invalid).Source != null, "Retry after bad bytes must recover instead of reusing corrupt cache forever.");

        page = Page(); var history = page.Render("![history](" + Url + ")"); history.Load(); await Wait(() => !page.IsBusy(history));
        Check(ChatService.Instance.SearchCalls == 1 && CX_RAI.Views.ChatPage.Picture(history).Source != null, "History/restored replies must automatically re-enter the shared cache loader.");
        Check(page.Create("file:///C:/private.png") == null && page.Create("data:image/png;base64,AAAA") == null, "External images must keep the HTTP(S) URL boundary.");
        var generated = page.Create("/generated-images/image.png"); generated.Load();
        Check(ChatService.Instance.GeneratedCalls == 0, "Search-image automatic loading must preserve generated-image preview semantics.");
        CX_RAI.Views.ChatPage.Preview(generated).Invoke(); await Wait(() => !page.IsBusy(generated));
        Check(ChatService.Instance.GeneratedCalls == 1, "Same-origin generated images must keep the generated-image service route.");

        page = Page(); page.MessageScrollViewer.VerticalOffset = 100; var above = page.Create(Url); above.Load(); await Wait(() => !page.IsBusy(above)); page.Dispatcher.Flush();
        Check(page.MessageScrollViewer.Changes == 0 && page.MessageScrollViewer.VerticalOffset == 100, "History images must not pull a reader down from older messages.");
        page = Page(); ChatService.Instance.Gate = new TaskCompletionSource<ImageDownloadResult>();
        var moving = page.Create(Url); moving.Load(); page.MessageScrollViewer.VerticalOffset = 300; ChatService.Instance.Gate.SetResult(new ImageDownloadResult()); await Wait(() => !page.IsBusy(moving)); page.Dispatcher.Flush();
        Check(page.MessageScrollViewer.Changes == 0, "Scrolling upward during image download must cancel bottom-follow.");
        page = Page(); var queued = page.Create(Url); queued.Load(); await Wait(() => !page.IsBusy(queued)); page.MessageScrollViewer.VerticalOffset = 400; page.Dispatcher.Flush();
        Check(page.MessageScrollViewer.Changes == 0, "A queued image callback must recheck the user's current scroll position.");
        page = Page(); page.MessageScrollViewer.Layout = () => page.MessageScrollViewer.ScrollableHeight = 1200;
        var pinned = page.Create(Url); pinned.Load(); await Wait(() => !page.IsBusy(pinned)); page.Dispatcher.Flush();
        Check(page.MessageScrollViewer.Changes == 1 && page.MessageScrollViewer.VerticalOffset == 1200, "An unchanged bottom-pinned viewport should follow image layout growth.");
        foreach (int stale in new[] { 0, 1, 2, 3 })
        {
            page = Page(); ChatService.Instance.Gate = new TaskCompletionSource<ImageDownloadResult>(); var old = page.Create(Url); old.Load();
            if (stale == 0) page._sessionId = "session-b";
            if (stale == 1) page._messageRenderVersion++;
            if (stale == 2) ServerConfig.Scope = "account-b";
            if (stale == 3) page.ConversationSelection.IsSelecting = true;
            ChatService.Instance.Gate.SetResult(new ImageDownloadResult()); await Wait(() => !page.IsBusy(old)); page.Dispatcher.Flush();
            Check(page.MessageScrollViewer.Changes == 0, "Stale session/render/account or selection must block auto-scroll: " + stale);
        }
        Check(PromptPolicy.Main.Length <= 800, "Image citations must retain the compact baseline character budget.");
        Check(PromptPolicy.Main.Contains("逐张附[图片来源](真实来源URL)") && PromptPolicy.Main.Contains("无来源页标明原图链接，严禁编造"), "The actual embedded prompt must require per-image real source citations and an honest fallback.");
        Console.WriteLine("PASS: " + checks + " actual production search-image renderer/loader cases; streaming/final/history autostart, shared task/weak bitmap lifecycle, retry, URL routing and scroll ownership; compact citation prompt.");
        Console.WriteLine("LIMIT: XAML/HTTP/decoder/dispatcher doubles execute the actual production image methods. Disk/HTTP/cache boundaries run separately; real native pixels and model citation adherence require device/provider acceptance.");
    }
    static int Main() { try { Run().GetAwaiter().GetResult(); return 0; } catch (Exception error) { Console.Error.WriteLine(error); return 1; } }
}
