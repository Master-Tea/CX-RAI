using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using Windows.Foundation.Metadata;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;
using Windows.Storage.Streams;
using Windows.Storage;
using CX_RAI.Models;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Helpers
{
    internal static class MermaidRenderer
    {
        private static readonly SemaphoreSlim RenderSlots = new SemaphoreSlim(DeviceCompatibilityService.IsWindowsMobile ? 1 : 2);
        private static readonly SemaphoreSlim CacheGate = new SemaphoreSlim(1, 1);
        private const string CacheRevision = "mermaid-12.2-transparent-1831-v1";
        private static readonly Uri RendererUri = new Uri("ms-appx-web://" +
            Windows.ApplicationModel.Package.Current.Id.Name.ToLowerInvariant() + "/Assets/Mermaid/index.html");
#if DEBUG
        internal static Action<WebView> BrowserCreated;
        internal static Action<string> RenderFailed;
#endif

        internal static FrameworkElement Create(string code, FrameworkElement source)
        {
            var panel = new StackPanel();
            var preview = new Grid { MinHeight = 100, Height = 260, MaxHeight = 520, Margin = new Thickness(0, 6, 0, 4) };
            var status = new TextBlock { Text = UiText.Get("正在绘制 Mermaid 图表…", "Rendering Mermaid diagram…", "正在繪製 Mermaid 圖表…"), TextWrapping = TextWrapping.Wrap };
            preview.Children.Add(status);
            var toggle = new Button { Content = UiText.Get("查看 Mermaid 源码", "View Mermaid source", "檢視 Mermaid 原始碼"),
                HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), Height = 28 };
            source.Visibility = Visibility.Collapsed;
            toggle.Click += (sender, args) => source.Visibility = source.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            var toolbar = new Grid { Tag = MarkdownHelper.NonSelectableTag };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var zoomControls = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            var smaller = CreateButton("-", UiText.Get("缩小图表", "Zoom out", "縮小圖表"));
            var larger = CreateButton("+", UiText.Get("放大图表", "Zoom in", "放大圖表"));
            var fit = CreateButton(UiText.Get("适合窗口", "Fit", "適合視窗"), UiText.Get("完整显示图表", "Fit the complete diagram", "完整顯示圖表"));
            var zoomText = new TextBlock { Text = "100%", FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 42, TextAlignment = TextAlignment.Center };
            zoomControls.Children.Add(smaller); zoomControls.Children.Add(zoomText); zoomControls.Children.Add(larger); zoomControls.Children.Add(fit);
            toolbar.Children.Add(zoomControls);
            Grid.SetColumn(toggle, 1);
            toolbar.Children.Add(toggle);
            Windows11VisualStyleService.StyleRoundedControl(toggle);
            panel.Children.Add(preview); panel.Children.Add(toolbar); panel.Children.Add(source);
            ScrollViewer viewport = null;
            Image diagramImage = null;
            double naturalWidth = 1, naturalHeight = 1;
            Action fitDiagram = () =>
            {
                if (diagramImage == null || viewport == null) return;
                double available = preview.ActualWidth;
                if (available <= 0) return;
                double scale = Math.Min(1, Math.Min(available / naturalWidth, 520 / naturalHeight));
                diagramImage.Width = Math.Max(1, naturalWidth * scale);
                diagramImage.Height = Math.Max(1, naturalHeight * scale);
                preview.Height = Math.Max(100, diagramImage.Height);
                viewport.ChangeView(0, 0, 1, true);
                zoomText.Text = "100%";
            };
            preview.SizeChanged += (sender, args) =>
            {
                if (Math.Abs(args.NewSize.Width - args.PreviousSize.Width) > .5) fitDiagram();
            };
            smaller.Click += (sender, args) => { if (viewport != null) viewport.ChangeView(null, null, Math.Max(.1f, viewport.ZoomFactor / 1.25f)); };
            larger.Click += (sender, args) => { if (viewport != null) viewport.ChangeView(null, null, Math.Min(8, viewport.ZoomFactor * 1.25f)); };
            fit.Click += (sender, args) => fitDiagram();
            CancellationTokenSource lifetime = null;
            bool rendered = false;
            bool loaded = false;
            bool ignoreCache = false;
            string theme = null;
            Func<Task> render = null;
            panel.Unloaded += (sender, args) => { loaded = false; lifetime?.Cancel(); };
            render = async () =>
            {
                if (rendered || lifetime != null) return;
                lifetime = new CancellationTokenSource();
                CancellationToken token = lifetime.Token;
                WebView browser = null;
                bool acquired = false;
                bool fromCache = false;
                try
                {
                    theme = ThemeCompatibilityService.GetElementTheme(panel) == ElementTheme.Dark ? "dark" : "light";
                    string cacheKey = GetCacheKey(code, theme);
                    JObject payload = ignoreCache ? null : await ReadCacheAsync(cacheKey);
                    fromCache = payload != null;
                    if (payload == null)
                    {
                        await RenderSlots.WaitAsync(token);
                        acquired = true;
                        token.ThrowIfCancellationRequested();
                        var result = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                        browser = new WebView(WebViewExecutionMode.SeparateThread) { Height = 260, IsHitTestVisible = false,
                            DefaultBackgroundColor = Colors.Transparent };
#if DEBUG
                        BrowserCreated?.Invoke(browser);
#endif
                        browser.NavigationStarting += (view, navigation) => navigation.Cancel = navigation.Uri != RendererUri;
                        browser.NewWindowRequested += (view, request) => request.Handled = true;
                        browser.NavigationCompleted += async (view, navigation) =>
                        {
                            if (!navigation.IsSuccess) { result.TrySetResult(new JObject()); return; }
                            try
                            {
                                if (!token.IsCancellationRequested)
                                    await view.InvokeScriptAsync("renderDiagram", new[] { code, theme });
                                // ms-appx-web intentionally has no window.external.notify bridge.
                                // Read only this packaged renderer's bounded PNG result.
                                while (!token.IsCancellationRequested && !result.Task.IsCompleted)
                                {
                                    string response = await view.InvokeScriptAsync("takeDiagramResult", Array.Empty<string>());
                                    if (!string.IsNullOrEmpty(response))
                                    {
                                        result.TrySetResult(response.Length <= 12 * 1024 * 1024 ? JObject.Parse(response) : new JObject());
                                        break;
                                    }
                                    await Task.Delay(50, token);
                                }
                            }
                            catch { result.TrySetResult(new JObject()); }
                        };
                        preview.Children.Add(browser);
                        browser.Navigate(RendererUri);
                        Task finished = await Task.WhenAny(result.Task, Task.Delay(TimeSpan.FromSeconds(45), token));
                        token.ThrowIfCancellationRequested();
                        payload = finished == result.Task ? await result.Task : new JObject();
                        result.TrySetResult(payload);
                    }
                    string data = payload.Value<string>("png");
                    if (payload.Value<bool?>("ok") != true || data == null || !data.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                    {
#if DEBUG
                        try { RenderFailed?.Invoke(await browser.InvokeScriptAsync("eval", new[] { "String(window.cxRenderFailure || 'no_result')" })); } catch { }
#endif
                        throw new InvalidOperationException("diagram_unavailable");
                    }
                    byte[] bytes = Convert.FromBase64String(data.Substring(22));
                    var bitmap = new BitmapImage();
                    using (var stream = new InMemoryRandomAccessStream())
                    {
                        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                        { writer.WriteBytes(bytes); await writer.StoreAsync(); }
                        stream.Seek(0);
                        await bitmap.SetSourceAsync(stream);
                    }
                    token.ThrowIfCancellationRequested();
                    naturalWidth = payload.Value<double?>("width") ?? bitmap.PixelWidth;
                    naturalHeight = payload.Value<double?>("height") ?? bitmap.PixelHeight;
                    if (double.IsNaN(naturalWidth) || double.IsInfinity(naturalWidth) || naturalWidth <= 0 ||
                        double.IsNaN(naturalHeight) || double.IsInfinity(naturalHeight) || naturalHeight <= 0)
                        throw new InvalidOperationException("diagram_bounds");
                    diagramImage = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                    Windows.UI.Xaml.Automation.AutomationProperties.SetName(diagramImage, UiText.Get("Mermaid 图表", "Mermaid diagram", "Mermaid 圖表"));
                    preview.Children.Clear();
                    viewport = new ScrollViewer { Content = diagramImage, ZoomMode = ZoomMode.Enabled,
                        Tag = "MermaidViewport", MinZoomFactor = .1f, MaxZoomFactor = 8,
                        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                    viewport.ViewChanged += (sender, args) => zoomText.Text = (viewport.ZoomFactor * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
                    preview.Children.Add(viewport);
                    zoomControls.Visibility = Visibility.Visible;
                    panel.Tag = fromCache ? "MermaidCached" : "MermaidRendered";
                    fitDiagram();
                    viewport.Loaded += (sender, args) => fitDiagram();
                    rendered = true;
                    if (!fromCache) await WriteCacheAsync(cacheKey, payload);
                }
                catch (OperationCanceledException) { }
                catch
                {
                    if (fromCache)
                    {
                        // A partial/corrupt cache entry must rebuild from the source.
                        ignoreCache = true;
                    }
                    else
                    {
                        preview.Children.Clear();
                        status.Text = UiText.Get("图表暂时无法绘制，请查看或复制源码。", "Diagram could not be rendered. View or copy the source.", "圖表暫時無法繪製，請檢視或複製原始碼。");
                        preview.Children.Add(status);
                        source.Visibility = Visibility.Visible;
                        rendered = true;
                    }
                }
                finally
                {
                    if (browser != null) { browser.Stop(); preview.Children.Remove(browser); }
                    if (acquired) RenderSlots.Release();
                    lifetime.Dispose(); lifetime = null;
                    if (!rendered && loaded) _ = render();
                }
            };
            panel.Loaded += (sender, args) =>
            {
                loaded = true;
                if (theme != null && theme != (ThemeCompatibilityService.GetElementTheme(panel) == ElementTheme.Dark ? "dark" : "light")) rendered = false;
                _ = render();
            };
            if (ApiInformation.IsEventPresent("Windows.UI.Xaml.FrameworkElement", "ActualThemeChanged"))
                panel.ActualThemeChanged += (sender, args) =>
                {
                    if (!loaded || theme == null || theme == (ThemeCompatibilityService.GetElementTheme(panel) == ElementTheme.Dark ? "dark" : "light")) return;
                    rendered = false;
                    lifetime?.Cancel();
                    if (lifetime == null) _ = render();
                };
            return panel;
        }

        private static Button CreateButton(string text, string name)
        {
            var button = new Button { Content = text, FontSize = 12, Height = 28, MinWidth = 28,
                Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 4, 0) };
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            Windows11VisualStyleService.StyleRoundedControl(button);
            return button;
        }

        private static string GetCacheKey(string code, string theme)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(CacheRevision + "\n" +
                    ServerConfig.GetCacheScope() + "\n" + theme + "\n" + code))).Replace("-", "").ToLowerInvariant();
        }

        private static async Task<JObject> ReadCacheAsync(string key)
        {
            await CacheGate.WaitAsync();
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("MermaidPreviews");
                var file = await folder.GetFileAsync(key + ".json");
                var properties = await file.GetBasicPropertiesAsync();
                if (properties.Size > 12 * 1024 * 1024 || DateTimeOffset.UtcNow - properties.DateModified > TimeSpan.FromDays(30)) return null;
                var payload = JObject.Parse(await FileIO.ReadTextAsync(file));
                return payload.Value<bool?>("ok") == true ? payload : null;
            }
            catch { return null; }
            finally { CacheGate.Release(); }
        }

        private static async Task WriteCacheAsync(string key, JObject payload)
        {
            await CacheGate.WaitAsync();
            try
            {
                string json = payload.ToString(Newtonsoft.Json.Formatting.None);
                if (json.Length > 12 * 1024 * 1024) return;
                var folder = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync("MermaidPreviews", CreationCollisionOption.OpenIfExists);
                var file = await folder.CreateFileAsync(key + ".json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, json);
                var entries = new System.Collections.Generic.List<Tuple<StorageFile, ulong, DateTimeOffset>>();
                foreach (var candidate in await folder.GetFilesAsync())
                {
                    var properties = await candidate.GetBasicPropertiesAsync();
                    entries.Add(Tuple.Create(candidate, properties.Size, properties.DateModified));
                }
                ulong total = 0;
                int count = 0;
                foreach (var entry in entries.OrderByDescending(item => item.Item3))
                {
                    total += entry.Item2;
                    if (++count > 64 || total > 64 * 1024 * 1024 || DateTimeOffset.UtcNow - entry.Item3 > TimeSpan.FromDays(30))
                        await entry.Item1.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
            }
            catch { /* Cache availability never blocks the rendered diagram. */ }
            finally { CacheGate.Release(); }
        }

        internal static async Task<int> ClearCacheAsync()
        {
            await CacheGate.WaitAsync();
            int removed = 0;
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync("MermaidPreviews");
                foreach (var file in await folder.GetFilesAsync())
                {
                    await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    removed++;
                }
            }
            catch (FileNotFoundException) { }
            finally { CacheGate.Release(); }
            return removed;
        }
    }
}
