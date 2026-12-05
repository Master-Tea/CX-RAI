using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Helpers;
using CX_RAI.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        internal async Task ProbeDecisionInputsAsync()
        {
            var output = ApplicationData.Current.LocalFolder.Path;
            await Task.Delay(350);
            _isTemporaryChat = true;
            if (Windows.ApplicationModel.Package.Current.Id.Name.EndsWith(".FileDelivery", StringComparison.Ordinal))
            {
                await ProbeArtifactDeliveryAsync();
                return;
            }
            const string spec = "{\"type\":\"form\",\"id\":\"pc\",\"title\":\"400 元 PC\",\"submitLabel\":\"按这些条件给方案\",\"controls\":[{\"kind\":\"slider\",\"id\":\"budget\",\"label\":\"实际预算上限\",\"min\":300,\"max\":600,\"step\":100,\"value\":400,\"unit\":\"元\"}]}";
            var message = new ChatMessage { Role = "assistant", Content = "原位置\n```rai_visual\n" + spec + "\n```\n后文", DecisionChoices = JObject.Parse("{pc:{values:[300],pending:1}}") };
            if (!TrackDecisionVisuals(message)) throw new Exception("No native form");
            var reply = RenderDecisionReply(message, message.Content);
            MessagePanel.Children.Add(reply);
            var visual = _decisionVisuals.Single();
            var card = visual.Element;
            LayoutDecisionWorkspace();
            ToggleDecisionWorkspace();
            if (DecisionGrip.Visibility != Visibility.Collapsed || DecisionPane.Visibility != Visibility.Collapsed || DecisionColumn.Width.Value != 0 || !visual.Inline.Children.Contains(card)) throw new Exception("A conversation without pins exposed its pane or removed its inline card");
            var pins = JArray.Parse("[{id:1,source_message_id:'3',role:'assistant',content:'Snapshot'}]");
            RenderDecisionPins(pins); LayoutDecisionWorkspace();
            if (DecisionGrip.Visibility != Visibility.Visible || DecisionPane.Visibility != Visibility.Visible || DecisionColumn.Width.Value <= 0 || !_decisionCardHost.Children.Contains(card) || visual.Inline.Children.Count != 0) throw new Exception("First pin did not open the workspace with the same card");
            ToggleDecisionWorkspace();
            RenderDecisionPins(pins); LayoutDecisionWorkspace();
            if (DecisionGrip.Visibility != Visibility.Visible || DecisionColumn.Width.Value != 0 || !visual.Inline.Children.Contains(card) || _decisionCardHost.Children.Count != 0) throw new Exception("Refreshing pins overrode manual collapse");
            ToggleDecisionWorkspace();
            if (!_decisionCardHost.Children.Contains(card)) throw new Exception("Could not reopen pinned information");
            RenderDecisionPins(new JArray()); LayoutDecisionWorkspace();
            if (DecisionGrip.Visibility != Visibility.Collapsed || DecisionPane.Visibility != Visibility.Collapsed || DecisionColumn.Width.Value != 0 || !visual.Inline.Children.Contains(card)) throw new Exception("Removing the last pin failed to restore the full-width conversation");
            var submit = ((StackPanel)((Border)card).Child).Children.OfType<Button>().Single();
            ((IInvokeProvider)new ButtonAutomationPeer(submit).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(100);
            if (!TakeDecisionSummary().Contains("300 元") || TakeDecisionSummary() != "" || InputTextBox.Text != "") throw new Exception("Saved budget did not survive collapse or leaked into the draft");
            App.Stage("PASS pins: empty, first, manual collapse, refresh, reopen, last removed; inline choice preserved");
            await ProbeToolGroupsAsync();
            await ProbeReadingPositionAsync();
            await ProbeSkillActionsAsync();
            await ProbeServerAllocationAsync();
            RenderDecisionPins(pins); LayoutDecisionWorkspace(); ToggleDecisionWorkspace();
            var controls = new Control[] { new Button { Content = "Sidebar" }, new ToggleButton { Content = "Index" }, new RadioButton { Content = "Radio" }, new CheckBox { Content = "Check" } };
            var strip = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var control in controls) { control.Width = 92; control.Margin = new Thickness(4); strip.Children.Add(control); }
            MessagePanel.Children.Add(new Border { Height = 240 });
            MessagePanel.Children.Add(strip);
            var pair = new Grid();
            pair.ColumnDefinitions.Add(new ColumnDefinition()); pair.ColumnDefinitions.Add(new ColumnDefinition());
            ScrollViewer Table(int columns)
            {
                string row = "|" + string.Join("|", Enumerable.Range(1, columns)) + "|";
                string text = row + "\n|" + string.Join("|", Enumerable.Repeat("---", columns)) + "|\n" + string.Join("\n", Enumerable.Repeat(row, 45));
                var rendered = MarkdownHelper.RenderMarkdown(text);
                var table = (ScrollViewer)rendered.Children.Single();
                rendered.Children.Remove(table);
                return table;
            }
            var wide = Table(8); var fit = Table(2);
            Grid.SetColumn(fit, 1); pair.Children.Add(wide); pair.Children.Add(fit); MessagePanel.Children.Add(pair);
            UpdateLayout(); MessageScrollViewer.ChangeView(null, strip.TransformToVisual(MessagePanel).TransformPoint(new Point()).Y - 20, null, true);
            var root = Window.Current.Content;
            Point pointer = new Point(-1, -1);
            AddHandler(PointerMovedEvent, new PointerEventHandler((sender, args) => pointer = args.GetCurrentPoint(root).Position), true);
            Point PointOf(FrameworkElement target, double height) => target.TransformToVisual(root).TransformPoint(new Point(target.ActualWidth / 2, height));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            string last = null;
            timer.Tick += (sender, args) =>
            {
                var snapshot = JsonConvert.SerializeObject(new {
                    width = DecisionColumn.Width.Value, open = _decisionOpen, dragging = DecisionGrip.IsDragging, pointer,
                    grip = PointOf(DecisionGrip, DecisionGrip.ActualHeight / 2), scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel,
                    widePoint = PointOf(wide, 100), fitPoint = PointOf(fit, 100), controls = controls.Select(control => PointOf(control, 5)),
                    opacity = controls.Select(control => ElementCompositionPreview.GetElementChildVisual(control)?.Opacity ?? 0),
                    inner = wide.HorizontalOffset, limit = wide.ScrollableWidth, fit = fit.ScrollableWidth, outer = MessageScrollViewer.VerticalOffset,
                    sameCard = (_decisionOpen ? _decisionCardHost : visual.Inline).Children.Contains(card)
                });
                if (last != snapshot) { File.WriteAllText(Path.Combine(output, "interaction.json"), snapshot); last = snapshot; }
            };
            timer.Start();
            Unloaded += (sender, args) => timer.Stop();
            await FullPageSkillProbe.CaptureAsync((FrameworkElement)root, "decision-window.png");
        }

        private async Task ProbeSkillActionsAsync()
        {
            var commands = new[] { "quick_ask", "chat_flow", "conversation_overview" };
            var top = ((StackPanel)((ScrollViewer)_composerAttachSurface.Child).Content).Children.OfType<Button>().ToArray();
            if (top.Any(button => commands.Contains(button.Name)) || !_skillChatActions.Children.OfType<Button>().Select(button => button.Name).SequenceEqual(commands)) throw new Exception("The three conversation actions must occur only under Skills");
            _isStreaming = true;
            OpenComposerAttachMenu();
            var skills = top.Single(button => button.Name == "skills");
            ((IInvokeProvider)new ButtonAutomationPeer(skills).GetPattern(PatternInterface.Invoke)).Invoke();
            for (int frame = 0; frame < 50 && !_skillSuggestionOpen; frame++) await Task.Delay(20);
            if (!_skillSuggestionOpen || !_skillSuggestionUsesFlyout || _skillChatActions.Visibility != Visibility.Visible || _skillPickerOptions.Visibility != Visibility.Collapsed) throw new Exception("The explicit Skills flyout hid its actions or enabled skill changes during a reply");
            CloseSkillSuggestions(); _isStreaming = false;
            InputTextBox.Text = "@"; InputTextBox.SelectionStart = 1; await RefreshSkillSuggestionsAsync();
            if (!_skillSuggestionOpen || _skillSuggestionUsesFlyout || _skillChatActions.Visibility != Visibility.Collapsed) throw new Exception("A typed skill mention exposed unrelated menu commands");
            CloseSkillSuggestions(); InputTextBox.Text = "";
            App.Stage("PASS skill menu: three actions only under Skills, available during streaming, excluded from typed mentions");
        }

        private async Task ProbeArtifactDeliveryAsync()
        {
            var workspace = await SafeWorkspaceService.GetDefaultFolderAsync();
            string name = "交付回归 " + Guid.NewGuid().ToString("N") + ".pptx";
            string relative = "exports\\" + name;
            var cancel = System.Threading.CancellationToken.None;
            var output = JObject.Parse(await OfficialTools.ExecuteAsync("create_artifact", new JObject { ["file_name"] = relative,
                ["format"] = "pptx", ["content"] = "Test slide\nBody" }, workspace, cancel, true));
            var local = await ArtifactDelivery.ResolveAsync(workspace, relative);
            if (local == null || (string)output["artifact_path"] != local.Path || (await local.GetBasicPropertiesAsync()).Size == 0) throw new Exception("Nested Office delivery did not return the physical file");
            var copy = new JObject { ["from"] = relative, ["to"] = ArtifactDelivery.Downloads };
            var remote = JObject.Parse(await OfficialTools.ExecuteAsync("copy_file", copy, workspace, cancel));
            if ((bool)remote["success"]) throw new Exception("Remote tool escaped the approved folder");
            var exported = JObject.Parse(await OfficialTools.ExecuteAsync("copy_file", copy, workspace, cancel, true));
            var file = await ArtifactDelivery.ResolveAsync(workspace, (string)exported["artifact_path"]);
            if (file == null || file.Path == local.Path || !file.Path.EndsWith(name) || (await file.GetBasicPropertiesAsync()).Size != (await local.GetBasicPropertiesAsync()).Size) throw new Exception("Public export bytes or path missing: " + exported);
            try
            {
                var again = new JObject();
                await ArtifactDelivery.RecordOutputAsync(again, workspace, relative, true);
                var unique = await ArtifactDelivery.ResolveAsync(workspace, (string)again["artifact_path"]);
                if (unique == null || unique.Path == file.Path) throw new Exception("Second export overwrote the first");
                await unique.DeleteAsync();
                var card = await BuildArtifactLinkButtonAsync(file.Path, "delivery-probe") as Border;
                var panel = card?.Child as StackPanel;
                if (panel == null || !panel.Children.OfType<TextBlock>().Any(text => text.Text == file.Path) || ((Grid)panel.Children.Last()).Children.OfType<Button>().Count() != 3) throw new Exception("File card lacks its real path or actions");
                await SaveSessionArtifactBatchAsync("delivery-probe", "id:probe-reply", new System.Collections.Generic.List<string> { file.Path });
                var saved = await LoadSessionArtifactsAsync("delivery-probe");
                if (!saved.Item1["id:probe-reply"].Contains(file.Path)) throw new Exception("Reply lost its card on reload");
                var trace = new ToolActivityState();
                trace.Record("sandbox_exec", "legacy", "result", "", "{}", new JObject { ["success"] = true, ["exit_code"] = 0, ["stdout"] = local.Path }.ToString());
                if (ArtifactDelivery.ReferencedOutputs(name, trace.Capture()).Single() != local.Path || ArtifactDelivery.ReferencedOutputs("Nothing attached", trace.Capture()).Count != 0) throw new Exception("Legacy script output recovery");
                if (await BuildArtifactLinkButtonAsync("..\\outside.txt", "delivery-probe", true) != null ||
                    await BuildArtifactLinkButtonAsync(Path.Combine(workspace.Path, "missing.txt"), "delivery-probe", true) != null) throw new Exception("Unverified path rendered as a file");
                var noOpen = JObject.Parse(await ArtifactDelivery.TryOpenAsync("Invoke-Item -LiteralPath 'missing.txt'", workspace, cancel));
                if ((bool)noOpen["success"] || ArtifactDelivery.CanOpen("run.cmd") || !ArtifactDelivery.CanOpen(name)) throw new Exception("UI launch false success or unsafe file type");
                if (!ArtifactDelivery.ParseOpen("Start-Process -FilePath 'exports\\O''Brien.pptx'", out string parsed, out bool reveal) || reveal || parsed != "exports\\O'Brien.pptx" ||
                    ArtifactDelivery.ParseOpen("Invoke-Item 'file.txt'; another-command", out parsed, out reveal)) throw new Exception("A compound or misquoted command reached the Windows launcher");
                {
                    var opened = JObject.Parse(await ArtifactDelivery.TryOpenAsync("explorer.exe /select,\"" + file.Path + "\"", workspace, cancel));
                    if ((bool)opened["success"] != true) throw new Exception("Windows rejected file reveal: " + opened);
                    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("reveal.txt", CreationCollisionOption.ReplaceExisting), file.Path);
                    for (int wait = 0; wait < 100 && await ApplicationData.Current.LocalFolder.TryGetItemAsync("reveal-checked.txt") == null; wait++) await Task.Delay(200);
                    if (await ApplicationData.Current.LocalFolder.TryGetItemAsync("reveal-checked.txt") == null) throw new Exception("Explorer did not show the delivered file");
                    string textName = "CXRAI-visible-" + Guid.NewGuid().ToString("N") + ".txt";
                    var text = await workspace.CreateFileAsync(textName);
                    await FileIO.WriteTextAsync(text, "CX RAI visible delivery QA");
                    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("open.txt"), textName);
                    var textOpened = JObject.Parse(await ArtifactDelivery.TryOpenAsync("Invoke-Item -LiteralPath '" + textName + "'", workspace, cancel));
                    if ((bool)textOpened["success"] != true) throw new Exception("Windows rejected file open");
                    for (int wait = 0; wait < 100 && await ApplicationData.Current.LocalFolder.TryGetItemAsync("open-checked.txt") == null; wait++) await Task.Delay(200);
                    if (await ApplicationData.Current.LocalFolder.TryGetItemAsync("open-checked.txt") == null) throw new Exception("No visible default editor containing the QA file");
                }
                var frame = new Frame { Height = 400 };
                MessagePanel.Children.Add(frame);
                if (!frame.Navigate(typeof(SettingsAboutPage))) throw new Exception("About page navigation failed");
                var about = (SettingsAboutPage)frame.Content;
                about.RequestedTheme = ElementTheme.Dark;
                var cover = (Border)about.FindName("AboutBrandCard");
                var art = cover.Background as ImageBrush;
                var version = (TextBlock)about.FindName("AppVersionTextBlock");
                if (art == null || art.Stretch != Stretch.UniformToFill || !version.Text.StartsWith("CX RAI ") || !(about.FindName("VersionButton") is Button)) throw new Exception("Missing full-bleed About background or actionable native version");
                try
                {
                    foreach (int width in new[] { 320, 720 })
                    {
                        frame.Width = width; UpdateLayout();
                        var bitmap = (Windows.UI.Xaml.Media.Imaging.BitmapImage)art.ImageSource;
                        for (int wait = 0; bitmap.PixelWidth == 0 && wait < 50; wait++) await Task.Delay(50);
                        var replay = (Border)about.FindName("ReplayTile");
                        if (bitmap.PixelWidth == 0 || !bitmap.UriSource.AbsolutePath.EndsWith("/onboarding-saturn.png") || cover.ActualWidth < width - 62 || cover.ActualWidth > width || Grid.GetRow(replay) != (width == 320 ? 2 : 0) || Grid.GetColumn(replay) != (width == 320 ? 0 : 2)) throw new Exception("About artwork or responsive links failed at " + width + ": " + cover.ActualWidth);
                        var pixels = new Windows.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                        await pixels.RenderAsync((FrameworkElement)about.FindName("AboutWebSection"));
                        var target = await ApplicationData.Current.LocalFolder.CreateFileAsync("about-" + width + ".png", CreationCollisionOption.ReplaceExisting);
                        using (var stream = await target.OpenAsync(FileAccessMode.ReadWrite))
                        {
                            var png = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                            var buffer = await pixels.GetPixelsAsync();
                            using (var data = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
                            {
                                var bytes = new byte[buffer.Length]; data.ReadBytes(bytes);
                                png.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)pixels.PixelWidth, (uint)pixels.PixelHeight, 96, 96, bytes);
                                await png.FlushAsync();
                            }
                        }
                    }
                }
                finally { MessagePanel.Children.Remove(frame); }
                App.Stage("PASS delivery: actual nested PPT, remote isolation, two Downloads exports, card path/actions, persisted reply, legacy script, missing-file launch and About artwork");
            }
            finally { await file.DeleteAsync(); }
        }

        private async Task ProbeToolGroupsAsync()
        {
            const string first = "First report.", second = "Second report.", final = "Final answer.";
            var trace = new ToolActivityState();
            trace.Record("read_file", "one", "complete", "", "arg-one", "result-one", first.Length);
            trace.Record("run_command", "two", "complete", "", "arg-two", "result-two", first.Length);
            trace.Record("read_file", "three", "complete", "", "arg-three", "result-three", first.Length + second.Length);
            trace.MarkFinalAnswer(first.Length + second.Length);
            var message = new ChatMessage { Role = "assistant", Content = first + second + final, ProcessTrace = trace.Capture() };
            int start = MessagePanel.Children.Count;
            RenderSavedToolActivities(message);
            await AddRenderedAiMessageToUI(message);
            var rows = MessagePanel.Children.Skip(start).Cast<FrameworkElement>().ToArray();
            string Prose(FrameworkElement rendered) => string.Concat(((StackPanel)rendered).Children.OfType<RichTextBlock>().SelectMany(text => text.Blocks.OfType<Windows.UI.Xaml.Documents.Paragraph>()).SelectMany(paragraph => paragraph.Inlines.OfType<Windows.UI.Xaml.Documents.Run>()).Select(run => run.Text));
            StackPanel Group(int index) => (StackPanel)((Border)rows[index]).Child;
            StackPanel Details(int index) => (StackPanel)Group(index).Children[1];
            void Click(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            var answer = (StackPanel)((Border)((StackPanel)rows.Last()).Children[0]).Child;
            if (rows.Length != 5 || Prose(rows[0]) != first || Prose(rows[2]) != second || Prose((FrameworkElement)answer.Children.Last()) != final || Details(1).Children.Count != 2 || Details(3).Children.Count != 1 || Details(1).Visibility != Visibility.Collapsed || Details(3).Visibility != Visibility.Collapsed) throw new Exception("Tool groups hid prose, duplicated the final answer, or were not collapsed by default");
            Click((Button)Group(1).Children[0]); await Task.Delay(300);
            var tool = (StackPanel)((Border)Details(1).Children[1]).Child;
            Click((Button)tool.Children[0]); await Task.Delay(300);
            var detail = (TextBlock)tool.Children[1];
            if (Details(1).Visibility != Visibility.Visible || Details(3).Visibility != Visibility.Collapsed || detail.Visibility != Visibility.Visible || !detail.Text.Contains("arg-two") || !detail.Text.Contains("result-two")) throw new Exception("Expanding a tool group did not expose the matching arguments and result independently");
            foreach (var row in rows) RemoveConversationRow(row);
            RenderSavedToolActivities(message);
            rows = MessagePanel.Children.Skip(start).Cast<FrameworkElement>().ToArray();
            if (Details(1).Visibility != Visibility.Visible || Details(3).Visibility != Visibility.Collapsed) throw new Exception("Redrawing the answer reset a manually expanded group");
            foreach (var row in rows) RemoveConversationRow(row);
            App.Stage("PASS tool groups: visible reports and final answer, two separate collapsed groups, native click, parameters and result, expansion survives redraw");
        }

        private async Task ProbeReadingPositionAsync()
        {
            var longReply = new Border { Height = 2400 };
            MessagePanel.Children.Add(longReply); UpdateLayout();
            var viewer = MessageScrollViewer;
            bool AtBottom() => viewer.ScrollableHeight > 0 && Math.Abs(viewer.ScrollableHeight - viewer.VerticalOffset) <= 1;
            ScrollToBottom();
            for (int frame = 0; frame < 50 && !AtBottom(); frame++) await Task.Delay(20);
            if (!AtBottom()) throw new Exception("The live viewport did not initially follow");
            var scroll = (IScrollProvider)new ScrollViewerAutomationPeer(viewer).GetPattern(PatternInterface.Scroll);
            ScrollToBottom(); scroll.SetScrollPercent(-1, 30);
            bool AtReadingPoint() => Math.Abs(viewer.VerticalOffset - .3 * viewer.ScrollableHeight) <= 1;
            for (int frame = 0; frame < 75 && (_followingConversation || !AtReadingPoint()); frame++) await Task.Delay(20);
            if (_followingConversation || !AtReadingPoint()) throw new Exception($"A native upward scroll did not cancel a queued follow: offset={viewer.VerticalOffset}/{viewer.ScrollableHeight}, following={_followingConversation}");
            double reading = viewer.VerticalOffset;
            longReply.Height += 300; ScrollToBottom(); await Task.Delay(150);
            if (Math.Abs(viewer.VerticalOffset - reading) > 1) throw new Exception("New streamed layout reclaimed the reading position");
            scroll.SetScrollPercent(-1, 100);
            for (int frame = 0; frame < 75 && (!_followingConversation || !AtBottom()); frame++) await Task.Delay(20);
            longReply.Height += 300; ScrollToBottom(); await Task.Delay(150);
            if (!_followingConversation || !AtBottom()) throw new Exception("Returning to the native viewport bottom did not resume following");
            MessagePanel.Children.Remove(longReply);
            App.Stage("PASS scroll: native viewport follows, upward navigation cancels queued follow, layout growth stays put, return to bottom resumes");
        }

        private async Task ProbeServerAllocationAsync()
        {
            var fixture = await StorageFile.GetFileFromApplicationUriAsync(new Uri("ms-appx:///Fixtures/server-allocation-form.json"));
            string raw = await FileIO.ReadTextAsync(fixture);
            if (TrackDecisionVisuals(new ChatMessage { Role = "user", Content = raw })) throw new Exception("User examples must not create a card");
            var message = new ChatMessage { Role = "assistant", Content = raw };
            if (!TrackDecisionVisuals(message)) throw new Exception("Allocation form remained literal Markdown");
            var reply = RenderDecisionReply(message, message.Content);
            MessagePanel.Children.Add(reply);
            var visual = _decisionVisuals.Single(item => item.Source == message);
            var content = (StackPanel)((Border)visual.Element).Child;
            var groups = content.Children.OfType<StackPanel>().ToArray();
            var sliders = groups.SelectMany(group => group.Children.OfType<Slider>()).ToArray();
            var roles = groups.SelectMany(group => group.Children.OfType<Grid>()).SelectMany(grid => grid.Children.OfType<ToggleButton>()).ToArray();
            if (sliders.Length != 5 || sliders.Any(slider => slider.Value != 100 || slider.Maximum != 100 || slider.StepFrequency != 10) ||
                roles.Length != 4 || ((TextBlock)roles.Single(role => role.IsChecked == true).Content).Text != "容器与 Web 服务") throw new Exception("Incorrect allocation controls or defaults");
            sliders[0].Value = 30;
            var submit = content.Children.OfType<Button>().Single();
            ((IInvokeProvider)new ButtonAutomationPeer(submit).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(100);
            if (!TakeDecisionSummary().Contains("30 元") || TakeDecisionSummary() != "" || InputTextBox.Text != "") throw new Exception("Edited allocation was not carried into the next question");
            App.Stage("PASS allocation: five sliders, four roles, snapped defaults and edited selection submitted without changing the draft");
            UpdateLayout();
            await FullPageSkillProbe.CaptureAsync(content, "server-allocation-form.png");
            MessagePanel.Children.Remove(reply);
            _decisionVisuals.Remove(visual);
            _decisionBlocks.Remove(message);
        }
    }
}
