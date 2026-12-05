using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;

namespace CX_RAI
{
    internal static class FullPageSkillProbe
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static object Field(object page, string name) => page.GetType().GetField(name, Private).GetValue(page);
        private static object Invoke(object page, string name, params object[] args) => page.GetType().GetMethod(name, Private).Invoke(page, args);

        internal static async Task RunAsync(Frame host, Action<string> report)
        {
            var log = new StringBuilder("Production ChatPage XAML and event dispatch; isolated offline QA identity.\n");
            int checks = 0;
            Action<bool, string> check = (ok, message) => { checks++; log.AppendLine((ok ? "PASS " : "FAIL ") + message); if (!ok) throw new InvalidOperationException(message); };
            try
            {
                host.Navigate(typeof(ChatPage));
                await Task.Delay(600);
                var page = (ChatPage)host.Content;
                Invoke(page, "UnsubscribeClipboardSuggestion");
                check(!ServerConfig.GetThinkingModeEnabled(), "Fresh client starts with thinking disabled");
                var input = (TextBox)page.FindName("InputTextBox");
                input.Text = "@"; input.SelectionStart = 1;
                await (Task)Invoke(page, "RefreshSkillSuggestionsAsync");
                var buttons = (Dictionary<string, Button>)Field(page, "_desktopSkillButtons");
                var keys = buttons.Keys.Take(3).ToArray();
                check(keys.Length == 3, "Three real enabled registry skills are available");
                var rows = (IDictionary)Field(page, "_mdl2SkillRows");
                foreach (string key in keys)
                {
                    var row = (ListViewItem)rows[buttons[key]];
                    check(ReferenceEquals(Invoke(page, "ResolveMdl2SkillCommand", row.Content), buttons[key]), "Content-form native ItemClick resolves " + key);
                    check(ReferenceEquals(Invoke(page, "ResolveMdl2SkillCommand", row), buttons[key]), "Container-form native ItemClick resolves " + key);
                    Invoke(page, "LegacyMenuButton_Click", buttons[key], new RoutedEventArgs());
                }
                var selected = (List<string>)Field(page, "_selectedSkills");
                check(selected.SequenceEqual(keys), "Three clicks select three independent skills in one picker");
                check(input.Text == "", "Committed @ query is replaced by persistent selected-skill chips");
                check((bool)Field(page, "_skillSuggestionOpen"), "Picker remains open for multi-selection");
                Invoke(page, "LegacyMenuButton_Click", buttons[keys[0]], new RoutedEventArgs());
                check(selected.Count == 2 && !selected.Contains(keys[0]), "Clicking a checked skill removes only that selection");
                Invoke(page, "LegacyMenuButton_Click", buttons[keys[0]], new RoutedEventArgs());
                Invoke(page, "CloseSkillSuggestions");
                ServerConfig.SetThinkingModeEnabled(true);
                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("Workspace-with-a-long-directory-name", CreationCollisionOption.OpenIfExists);
                await (Task)Invoke(page, "BindWorkingDirectoryAsync", folder);
                check(ServerConfig.GetThinkingModeEnabled(), "Binding the local computer preserves enabled thinking");
                Invoke(page, "LegacyMenuButton_Click", new Button { Tag = "thinking_toggle" }, new RoutedEventArgs());
                check(!ServerConfig.GetThinkingModeEnabled() && (bool)Field(page, "_workingDirectoryEnabled"), "Turning thinking off retains the local computer");
                Invoke(page, "LegacyMenuButton_Click", new Button { Tag = "thinking_toggle" }, new RoutedEventArgs());
                check(ServerConfig.GetThinkingModeEnabled() && (bool)Field(page, "_workingDirectoryEnabled"), "Turning thinking on retains the local computer and selected skills");
                check(selected.Count == 3, "Binding a local directory preserves all selected skills");
                check(((TextBlock)page.FindName("WorkingDirectoryPathText")).Text == folder.Name, "Directory chip shows the short name");
                check(((MenuFlyoutItem)page.FindName("WorkingDirectoryFullPathItem")).Text == folder.Path, "Native directory menu retains the complete path");
                var bar = (Grid)page.FindName("ComposerContextBar");
                var skills = (StackPanel)page.FindName("SelectedSkillPreview");
                var directory = (Border)page.FindName("WorkingDirectoryPreview");
                var chips = (StackPanel)page.FindName("SelectedSkillChipsPanel");
                var composer = (Grid)page.FindName("ComposerInputGrid");
                var scroller = (ScrollViewer)page.FindName("SelectedSkillsScrollViewer");
                ServerConfig.SetAppThemeMode("light"); AppThemeService.ApplyToAllWindows();
                foreach (double width in new[] { 320d, 360d, 760d })
                {
                    page.Width = width;
                    page.UpdateLayout();
                    await Task.Delay(600);
                    check(bar.Visibility == Visibility.Visible && skills.Visibility == Visibility.Visible && directory.Visibility == Visibility.Visible, "Both contexts are visible at " + width);
                    check(bar.ActualHeight >= 30 && bar.ActualHeight <= 34, "Both contexts occupy a single 32px row at " + width + "; actual=" + bar.ActualHeight);
                    check(bar.ActualWidth <= width && chips.Children.Count == 3, "Three skill chips fit the horizontal scrolling context area at " + width);
                    Rect contextBounds = bar.TransformToVisual(page).TransformBounds(new Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
                    Rect inputBounds = composer.TransformToVisual(page).TransformBounds(new Rect(0, 0, composer.ActualWidth, composer.ActualHeight));
                    check(contextBounds.Bottom <= inputBounds.Top + .5, "Context row sits above the input without overlap at " + width);
                    check(chips.ActualWidth > 0 && scroller.ViewportWidth > 0 && scroller.ExtentWidth >= scroller.ViewportWidth,
                        "Real skill chips have measured width inside the scrollable context area at " + width);
                    foreach (Border chip in chips.Children)
                    {
                        var remove = ((Grid)chip.Child).Children.OfType<Button>().Single();
                        check(chip.ActualWidth >= 60 && chip.ActualHeight >= 30 && chip.ActualHeight <= 34 && remove.ActualWidth == 30 && remove.ActualHeight == 30,
                            "A measured skill chip retains its compact label and native 30px remove target at " + width + "; " + remove.Tag);
                        Rect removeBounds = remove.TransformToVisual(scroller).TransformBounds(new Rect(0, 0, remove.ActualWidth, remove.ActualHeight));
                        scroller.ChangeView(Math.Max(0, scroller.HorizontalOffset + removeBounds.Right - scroller.ViewportWidth), null, null, true);
                        page.UpdateLayout(); await Task.Delay(100);
                        removeBounds = remove.TransformToVisual(scroller).TransformBounds(new Rect(0, 0, remove.ActualWidth, remove.ActualHeight));
                        check(removeBounds.Left >= -.5 && removeBounds.Right <= scroller.ViewportWidth + .5,
                            "Horizontal scrolling reveals the complete remove target at " + width + "; " + remove.Tag);
                        var point = remove.TransformToVisual(Window.Current.Content).TransformPoint(new Point(remove.ActualWidth / 2, remove.ActualHeight / 2));
                        check(VisualTreeHelper.FindElementsInHostCoordinates(point, Window.Current.Content as UIElement).Contains(remove),
                            "Native hit testing reaches the visible skill remove button at " + width + "; " + remove.Tag);
                    }
                    scroller.ChangeView(0, null, null, true);
                }
                string context = PromptPolicy.FormatSkills(selected);
                check(PromptPolicy.SkillsFromContext(PromptPolicy.UserContext(DateTimeOffset.Now, true, context)).Count == 3, "All three selected skills survive the actual turn-context serialization");
                var realRemoveButton = ((Grid)((Border)chips.Children[1]).Child).Children.OfType<Button>().Single();
                var removePeer = new ButtonAutomationPeer(realRemoveButton);
                ((IInvokeProvider)removePeer.GetPattern(PatternInterface.Invoke)).Invoke();
                await Task.Delay(100);
                check(selected.Count == 2 && directory.Visibility == Visibility.Visible, "Removing a skill keeps the directory active");
                Invoke(page, "ClearSelectedSkillButton_Click", null, new RoutedEventArgs());
                check(skills.Visibility == Visibility.Collapsed && bar.Visibility == Visibility.Visible, "Clearing skills keeps the one-row directory chip");
                await (Task)Invoke(page, "ClearWorkingDirectoryAsync");
                check(bar.Visibility == Visibility.Collapsed, "Removing the last context releases its entire row");
                var clipboardSuggestion = (Button)page.FindName("ClipboardImageSuggestion");
                var clipboardThumbnail = (Image)page.FindName("ClipboardImageSuggestionThumbnail");
                clipboardSuggestion.Visibility = Visibility.Visible;
                clipboardThumbnail.Source = new BitmapImage();
                int clipboardVersion = (int)Field(page, "_clipboardSuggestionVersion");
                var attachmentFile = await ApplicationData.Current.LocalFolder.CreateFileAsync("Clipboard-qa.txt", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(attachmentFile, "Offline attachment UI verification");
                check(await (Task<bool>)Invoke(page, "SetClipboardAttachmentAsync", attachmentFile, null), "The actual production attachment commit accepts a local QA file");
                check(clipboardSuggestion.Visibility == Visibility.Collapsed && clipboardThumbnail.Source == null,
                    "A committed attachment immediately hides and releases the native clipboard suggestion");
                check((int)Field(page, "_clipboardSuggestionVersion") > clipboardVersion && Field(page, "_pendingAttachment") != null,
                    "The committed file remains sendable while older clipboard thumbnail work is invalidated");
                await (Task)Invoke(page, "ClearPendingAttachmentAsync");
                // Open the real picker again before recreating the screenshot fixture.
                // CommitSkillMention correctly refuses clicks after a dismissed @ query.
                Invoke(page, "SkillsMenuItem_Click", null, new RoutedEventArgs());
                await Task.Delay(100);
                await (Task)Invoke(page, "RefreshSkillSuggestionsAsync");
                foreach (string key in keys) Invoke(page, "LegacyMenuButton_Click", buttons[key], new RoutedEventArgs());
                Invoke(page, "CloseSkillSuggestions");
                await (Task)Invoke(page, "BindWorkingDirectoryAsync", folder);
                check(selected.SequenceEqual(keys) && chips.Children.Count == 3, "The real picker restores all three selected chips before the screenshots");
                await Task.Delay(3600); // Let the production transient mode hint finish.
                check(selected.SequenceEqual(keys) && chips.Children.Count == 3 && skills.Visibility == Visibility.Visible && directory.Visibility == Visibility.Visible,
                    "All three selected skills and the local directory remain visible after asynchronous work settles");
                log.AppendLine("PASS assertions=" + checks);
                File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "qa-skills-directory-results.txt"), log.ToString());
                report("PASS skill and directory context: " + checks);
                try
                {
                    // Screenshots are secondary evidence. Persist all production assertions
                    // before the compositor can delay an offscreen subtree capture.
                    ServerConfig.SetAppThemeMode("light"); AppThemeService.ApplyToAllWindows();
                    foreach (double width in new[] { 320d, 360d, 760d })
                    {
                        page.Width = width; page.UpdateLayout(); await Task.Delay(200);
                        await CaptureAsync(page.Content as FrameworkElement ?? page, "qa-skills-directory-" + width + "-light.png");
                        await CaptureAsync(bar, "qa-context-row-" + width + "-light.png");
                    }
                    ServerConfig.SetAppThemeMode("dark"); AppThemeService.ApplyToAllWindows();
                    await Task.Delay(100);
                    await CaptureAsync(page.Content as FrameworkElement ?? page, "qa-skills-directory-dark.png");
                    log.AppendLine("SCREENSHOTS captured with the inherited solid theme background.");
                }
                catch (Exception screenshotError) { log.AppendLine("SCREENSHOT unavailable: " + screenshotError); }
            }
            catch (Exception error) { log.AppendLine("FAIL " + error); report("FAIL skill context: " + error.Message); }
            finally { ServerConfig.SetThinkingModeEnabled(false); }
            var output = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-skills-directory-results.txt", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(output, log.ToString());
        }

        internal static async Task CaptureAsync(FrameworkElement element, string name)
        {
            var page = element as Page;
            var panel = element as Panel;
            Brush original = page != null ? page.Background : panel?.Background;
            bool dark = ThemeCompatibilityService.GetElementTheme(element) == ElementTheme.Dark;
            var background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 32, 32, 32) : Windows.UI.Colors.White);
            // The production surfaces inherit the window background. RenderTargetBitmap
            // only captures this subtree, so supply that same solid theme background.
            if (page != null) page.Background = background;
            else if (panel != null) panel.Background = background;
            try
            {
                var bitmap = new RenderTargetBitmap();
                var renderAction = bitmap.RenderAsync(element);
                var render = renderAction.AsTask();
                if (await Task.WhenAny(render, Task.Delay(6000)) != render)
                {
                    renderAction.Cancel();
                    throw new TimeoutException("Native subtree screenshot did not finish: " + name);
                }
                await render;
                var pixelsOperation = bitmap.GetPixelsAsync();
                var pixelsTask = pixelsOperation.AsTask();
                if (await Task.WhenAny(pixelsTask, Task.Delay(6000)) != pixelsTask)
                {
                    pixelsOperation.Cancel();
                    throw new TimeoutException("Native subtree pixels did not finish: " + name);
                }
                var pixels = await pixelsTask;
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
                using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
                    await encoder.FlushAsync();
                }
            }
            finally
            {
                if (page != null) page.Background = original;
                else if (panel != null) panel.Background = original;
            }
        }
    }
}
