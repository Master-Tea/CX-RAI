using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Helpers;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace NativeDiagramQa
{
    public sealed class MainPage : Page
    {
        private readonly StackPanel _body = new StackPanel { Spacing = 8, Margin = new Thickness(24) };
        private readonly StackPanel _diagram = new StackPanel();
        private readonly TextBlock _status = new TextBlock { Text = "Running native EdgeHTML renderer cases...", TextWrapping = TextWrapping.Wrap };
        private readonly JArray _results = new JArray();
        private bool _started;
        private ExtendedExecutionSession _lease;

        public MainPage()
        {
            App.Stage("Page ctor");
            MermaidRenderer.RenderFailed = error => App.Stage("RenderFailed " + error);
            MermaidRenderer.BrowserCreated = web =>
            {
                web.NavigationStarting += (sender, args) => App.Stage("NavigationStarting " + args.Uri);
                web.ContentLoading += (sender, args) => App.Stage("ContentLoading " + args.Uri);
                web.DOMContentLoaded += (sender, args) => App.Stage("DOMContentLoaded " + args.Uri);
                web.NavigationCompleted += async (sender, args) =>
                {
                    App.Stage("NavigationCompleted " + args.IsSuccess + " " + args.WebErrorStatus);
                    try { App.Stage("Loaded script state: " + await web.InvokeScriptAsync("eval", new[] { "JSON.stringify({ready:document.readyState,lib:typeof window.cxMermaid,render:typeof window.renderDiagram,notify:typeof window.external.notify,result:window.cxRenderResult&&{ok:window.cxRenderResult.ok,error:window.cxRenderResult.error},html:document.body.innerHTML.slice(0,1000)})" })); }
                    catch (Exception error) { App.Stage("Loaded inspection: " + error.Message); }
                };
                web.ScriptNotify += (sender, args) => App.Stage("ScriptNotify " + args.Value.Substring(0, Math.Min(100, args.Value.Length)));
            };
            _body.Children.Add(new TextBlock { Text = "CX RAI native diagram QA", FontSize = 24 });
            _body.Children.Add(_status);
            var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            foreach (string glyph in new[] { "\uE8A5", "\uEA86", "\uE945", "\uE774", "\uE7F8", "\uE74D", "\uE80A", "\uE786", "\uE756" })
                icons.Children.Add(MaterialSymbols.Create(glyph, new SolidColorBrush(Color.FromArgb(255, 66, 133, 244)), 24));
            _body.Children.Add(icons);
            _body.Children.Add(_diagram);
            Content = new ScrollViewer { Content = _body };
            Loaded += Run;
            App.Stage("Page ready");
        }

        private async void Run(object sender, RoutedEventArgs args)
        {
            if (_started) return;
            _started = true;
            App.Stage("Loaded");
            try
            {
                _lease = new ExtendedExecutionSession { Reason = ExtendedExecutionReason.Unspecified, Description = "Complete a finite offline Mermaid rendering regression" };
                _lease.Revoked += (session, revoked) => App.Stage("Execution lease revoked: " + revoked.Reason);
                var allowed = await _lease.RequestExtensionAsync();
                App.Stage("Execution lease: " + allowed);
                if (allowed != ExtendedExecutionResult.Allowed) throw new InvalidOperationException("Native QA background execution was denied");
                await Save(false);
                await VerifyWorkspace();
                var cases = JArray.Parse(await FileIO.ReadTextAsync(await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///cases.json"))));
                foreach (ElementTheme theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                    foreach (JObject test in cases)
                    {
                        RequestedTheme = theme;
                        Background = new SolidColorBrush(theme == ElementTheme.Dark ? Color.FromArgb(255, 32, 32, 32) : Colors.White);
                        _status.Foreground = new SolidColorBrush(theme == ElementTheme.Dark ? Colors.White : Colors.Black);
                        _diagram.Children.Clear();
                        string close = test.Value<string>("close") ?? "```";
                        string markdown = "Before diagram\n```mermaid\n" + test.Value<string>("code") +
                            (close.Length == 0 ? string.Empty : "\n" + close + "\n\nAfter diagram");
                        FrameworkElement view = MarkdownHelper.RenderMarkdown(markdown, normalizeCompactMarkdown: true);
                        var source = Descendants(view).OfType<Border>().FirstOrDefault();
                        _diagram.Children.Add(view);
                        var watch = Stopwatch.StartNew();
                        Image image = null;
                        bool failure = false;
                        bool inspected = false;
                        bool inspectedRender = false;
                        while (watch.Elapsed.TotalSeconds < 60)
                        {
                            await Task.Delay(30);
                            if (!inspectedRender && watch.Elapsed.TotalSeconds > 16)
                            {
                                inspectedRender = true;
                                var web = Descendants(view).OfType<WebView>().FirstOrDefault();
                                if (web != null)
                                    try { App.Stage("Render state: " + await web.InvokeScriptAsync("eval", new[] { "JSON.stringify({ready:document.readyState,lib:typeof window.cxMermaid,render:typeof window.renderDiagram,result:window.cxRenderResult&&{ok:window.cxRenderResult.ok,error:window.cxRenderResult.error},html:document.body.innerHTML.slice(0,1000)})" })); } catch { }
                            }
                            if (!inspected && watch.Elapsed.TotalSeconds > 2)
                            {
                                inspected = true;
                                var web = Descendants(view).OfType<WebView>().FirstOrDefault();
                                App.Stage("WebView source: " + web?.Source);
                                if (web != null)
                                {
                                    try { App.Stage("Script state: " + await web.InvokeScriptAsync("eval", new[] { "JSON.stringify({ready:document.readyState,url:location.href,lib:typeof window.cxMermaid,render:typeof window.renderDiagram,result:window.cxRenderResult})" })); }
                                    catch (Exception error) { App.Stage("Script inspection: " + error.Message); }
                                }
                            }
                            image = Descendants(view).OfType<Image>().FirstOrDefault(item => item.Source != null);
                            failure = Descendants(view).OfType<TextBlock>().Any(item => item.Text.StartsWith("Diagram could not", StringComparison.Ordinal));
                            if (image != null || failure) break;
                        }
                        bool rejected = test.Value<bool?>("reject") == true;
                        bool passed = rejected ? failure && source?.Visibility == Visibility.Visible : image != null;
                        if (passed && image != null)
                        {
                            var viewport = Descendants(view).OfType<ScrollViewer>().FirstOrDefault(item => item.Tag as string == "MermaidViewport");
                            passed &= viewport != null && viewport.MinZoomFactor < 1;
                            foreach (double width in new[] { 300d, 570d, 900d })
                            {
                                _diagram.Width = width;
                                _diagram.UpdateLayout();
                                await Task.Delay(80);
                                passed &= image.ActualWidth <= width + 1 && image.ActualHeight <= 521;
                            }
                            _diagram.Width = 570;
                            _diagram.UpdateLayout();
                        }
                        if (close.Length > 0)
                            passed &= Descendants(view).OfType<RichTextBlock>().Any(text => text.Blocks.OfType<Windows.UI.Xaml.Documents.Paragraph>()
                                .SelectMany(paragraph => paragraph.Inlines.OfType<Windows.UI.Xaml.Documents.Run>()).Any(run => run.Text.Contains("After diagram")));
                        string name = test.Value<string>("name");
                        if (passed && image != null && (name == "flowchart" || name == "pie-short-fence"))
                            passed = await SavePreview(image, theme, name);
                        if (passed && name == "flowchart")
                        {
                            _diagram.Children.Clear();
                            var cached = MarkdownHelper.RenderMarkdown(markdown, normalizeCompactMarkdown: true);
                            _diagram.Children.Add(cached);
                            var cacheWatch = Stopwatch.StartNew();
                            while (cacheWatch.Elapsed.TotalSeconds < 10 && !Descendants(cached).OfType<Image>().Any(item => item.Source != null)) await Task.Delay(20);
                            passed &= Descendants(cached).OfType<FrameworkElement>().Any(item => item.Tag as string == "MermaidCached");
                            App.Stage("Cache warm render " + theme + ": " + cacheWatch.ElapsedMilliseconds + "ms, passed=" + passed);
                        }
                        _results.Add(new JObject { ["name"] = test.Value<string>("name"), ["theme"] = theme.ToString(),
                            ["passed"] = passed, ["native_png"] = image != null, ["source_visible"] = source?.Visibility == Visibility.Visible,
                            ["milliseconds"] = watch.ElapsedMilliseconds });
                        _status.Text = string.Join("\n", _results.Select(row => (row.Value<bool>("passed") ? "PASS " : "FAIL ") + row.Value<string>("theme") + " " + row.Value<string>("name")));
                        await Save(false);
                        if (!passed) { await Save(true); return; }
                    }
                await Save(true);
                _status.Text += "\nRESULT " + _results.Count(row => row.Value<bool>("passed")) + "/" + _results.Count;
            }
            catch (Exception error)
            {
                _status.Text = error.ToString();
                await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("failure.txt", CreationCollisionOption.ReplaceExisting), error.ToString());
            }
            finally { _lease?.Dispose(); }
        }

        private async Task Save(bool complete)
        {
            await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("results.json", CreationCollisionOption.ReplaceExisting),
                new JObject { ["complete"] = complete, ["engine"] = "UWP SeparateThread WebView / EdgeHTML", ["results"] = _results }.ToString());
        }

        private static async Task VerifyWorkspace()
        {
            StorageFolder first = await SafeWorkspaceService.GetDefaultFolderAsync();
            if (!SafeWorkspaceService.CanExecute(first, "write_file", new JObject { ["file_id"] = "qa.txt" }))
            {
                foreach (string path in new[] { first.Path, System.IO.Path.GetDirectoryName(first.Path), ApplicationData.Current.LocalFolder.Path })
                    try { App.Stage("Workspace attribute probe: " + System.IO.File.GetAttributes(path)); }
                    catch (Exception error) { App.Stage("Workspace attribute probe denied: " + error.GetType().Name + " " + error.HResult); }
                throw new InvalidOperationException("Native default workspace denied a contained file");
            }
            StorageFile file = await first.CreateFileAsync("qa.txt", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, "isolated workspace round trip");
            if (await FileIO.ReadTextAsync(file) != "isolated workspace round trip") throw new InvalidOperationException("Native workspace round trip failed");
            CX_RAI.Models.ServerConfig.Scope = "offline-qa|account-b";
            StorageFolder second = await SafeWorkspaceService.GetDefaultFolderAsync();
            if (first.Path == second.Path || SafeWorkspaceService.CanExecute(first, "read_file", new JObject { ["file_id"] = "qa.txt" }))
                throw new InvalidOperationException("Native workspace crossed account scopes");
            CX_RAI.Models.ServerConfig.Scope = "offline-qa|account-a";
            App.Stage("PASS native workspace: StorageFolder, file round trip and account isolation");
        }

        private static async Task<bool> SavePreview(Image image, ElementTheme theme, string name)
        {
            await Task.Delay(30);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(image);
            byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
            if (bitmap.PixelWidth < 20 || bitmap.PixelHeight < 20 || pixels.Length < 1600) return false;
            var colors = new HashSet<uint>();
            int bluePixels = 0;
            int transparentPixels = 0;
            for (int offset = 0; offset + 3 < pixels.Length; offset += 4)
            {
                colors.Add(BitConverter.ToUInt32(pixels, offset));
                if (pixels[offset + 3] == 0) transparentPixels++;
                if (pixels[offset + 3] > 128 && pixels[offset] > pixels[offset + 2] + 40 && pixels[offset] > pixels[offset + 1] + 20)
                    bluePixels++;
            }
            if (colors.Count < 8 || transparentPixels < pixels.Length / 80 || (name == "flowchart" && bluePixels < 20)) return false;
            StorageFile output = await ApplicationData.Current.LocalFolder.CreateFileAsync(name + "-" + theme + ".png", CreationCollisionOption.ReplaceExisting);
            using (var stream = await output.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
                await encoder.FlushAsync();
            }
            App.Stage("PASS native PNG pixels " + theme + ": " + bitmap.PixelWidth + "x" + bitmap.PixelHeight + ", colors=" + colors.Count + ", visible node borders=" + bluePixels);
            return true;
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
    }
}
