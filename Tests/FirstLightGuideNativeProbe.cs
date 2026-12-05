using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using CX_RAI.Views;
using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI
{
    public sealed class FullPageQaShell : Page
    {
        private readonly TextBox _draft = new TextBox { Text = "fixture: unsent draft" };
        private readonly SettingsAboutPage _about = new SettingsAboutPage();
        private readonly StringBuilder _report = new StringBuilder();
        private bool _started;
        private static bool Offscreen => Package.Current.Id.Name.EndsWith(".Offscreen", StringComparison.Ordinal);
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        public FullPageQaShell()
        {
            var owner = new StackPanel();
            owner.Children.Add(_draft);
            owner.Children.Add(_about);
            Content = owner;
            if (Offscreen) Run(null, null);
            else Loaded += Run;
        }

        private async void Run(object sender, RoutedEventArgs args)
        {
            if (_started) return;
            _started = true;
            var id = Package.Current.Id;
            if (!id.Name.StartsWith("CXRAI.FullPages.Current.QA1830.FL.", StringComparison.Ordinal) || id.Publisher != "CN=CXRAI.FullPages.QA")
                throw new InvalidOperationException("Wrong QA identity");
            var version = id.Version;
            string build = $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
            _report.Append(build + "\n");
            var local = ApplicationData.Current.LocalSettings;
            var history = local.CreateContainer("FirstLight", ApplicationDataCreateDisposition.Always).Values;
            bool relaunch = Equals(local.Values["FirstLightProbeBuild"], build);
            try
            {
                if (relaunch)
                    Check(Equals(history["visit"], "completed") && !FirstLightGuide.TryShowOnLaunch(null), "completed visit survived real process restart");
                else
                {
                    _report.AppendLine(Offscreen ? "Headless native XAML: simulated visibility, direct routed handlers, no physical input or pixels." : "Native popup visual tree, automation peers and RenderTargetBitmap.");
                    history.Remove("visit");
                    int resumes = 0;
                    _draft.Focus(FocusState.Programmatic);
                    Check(FirstLightGuide.TryShowOnLaunch(() => ++resumes), "first ordinary launch opens");
                    if (Offscreen)
                    {
                        Present(false);
                        Check(!history.ContainsKey("visit"), "not visible does not consume first launch");
                        FirstLightGuide.Interrupt();
                        Check(resumes == 0 && FirstLightGuide.TryShowOnLaunch(() => ++resumes), "interruption before presentation leaves the next launch eligible");
                        Present(true);
                    }
                    else await WaitFor(() => VisualTreeHelper.GetOpenPopups(Window.Current).Any(popup => (popup.Child as FirstLightGuide)?.ActualWidth > 0), "popup attached and measured");
                    bool presented = Offscreen || Window.Current.CoreWindow.Visible || history.ContainsKey("visit");
                    if (presented) await WaitFor(() => Equals(history["visit"], "presented"), "visible popup marked as presented");
                    else Check(!history.ContainsKey("visit"), "OS-hidden window with a rendered popup does not consume first launch");
                    var first = CurrentGuide();
                    Check(FirstLightGuide.TryShowOnLaunch(() => resumes += 10) && ReferenceEquals(first, CurrentGuide()), "repeat launch cannot stack or replace continuation");
                    FirstLightGuide.Interrupt();
                    Check(resumes == 0, "interruption yields to external activation");
                    if (presented) Check(Equals(history["visit"], "presented") && !FirstLightGuide.TryShowOnLaunch(null), "interrupted presented visit does not reoffer or complete");
                    else Check(!history.ContainsKey("visit"), "interrupted hidden popup leaves the next launch eligible");
                    history.Remove("visit");
                    Check(FirstLightGuide.TryShowOnLaunch(() => ++resumes), "unseen fixture opens again");
                    if (Offscreen) Present(true);
                    else await WaitFor(() => VisualTreeHelper.GetOpenPopups(Window.Current).Any(popup => (popup.Child as FirstLightGuide)?.ActualWidth > 0), "second popup attached and measured");
                    await Click(CurrentGuide(), "SkipButton");
                    Check(resumes == 1 && Equals(history["visit"], "skipped") && !FirstLightGuide.TryShowOnLaunch(null), "explicit skip continues once and persists");
                    foreach (string term in new[] { "首次引导", "初次導覽", "replay guide", "onboarding" })
                        Check(SettingsSearchService.Search(term).Any(result => result.PageType == typeof(SettingsAboutPage)), "search " + term);
                    var replay = (Button)_about.FindName("ReplayFirstLightButton");
                    bool replayFocused = replay.Focus(FocusState.Programmatic) && ReferenceEquals(FocusManager.GetFocusedElement(), replay);
                    await Click(_about, "ReplayFirstLightButton");
                    var guide = CurrentGuide();
                    Check(PageNumber(guide) == 1 && !((Button)guide.FindName("BackButton")).IsEnabled, "About opens at page one");
                    var art = (BitmapImage)((ImageBrush)((Border)guide.FindName("Artwork")).Background).ImageSource;
                    if (!Offscreen)
                    {
                        await WaitFor(() => art.PixelWidth > 0, "Saturn artwork decoded");
                        await Snapshot(guide, "first-light-welcome.png");
                    }
                    await Click(guide, "NextButton");
                    var input = (TextBox)guide.FindName("DemoInput");
                    var practice = UiText.Get("把周末行程整理成三项清单。", "Make a three-item weekend packing list.", "把週末行程整理成三項清單。");
                    input.Text = practice;
                    await Click(guide, "AttachButton");
                    Check(((TextBlock)guide.FindName("AttachmentState")).Text.Contains(".txt"), "attachment added without opening any real file");
                    if (!Offscreen) await Snapshot(guide, "first-light-composer.png");
                    await Click(guide, "AttachButton");
                    Check(!((TextBlock)guide.FindName("AttachmentState")).Text.Contains(".txt"), "attachment removed");
                    await Click(guide, "NextButton");
                    guide.Width = 320;
                    guide.Height = 460;
                    var ticket = (CheckBox)guide.FindName("Tickets");
                    if (Offscreen) ticket.IsChecked = true;
                    else ((IToggleProvider)new CheckBoxAutomationPeer(ticket)).Toggle();
                    await WaitFor(() => ((TextBlock)guide.FindName("ListCount")).Text.Contains("1"), "checklist count updated");
                    if (Offscreen)
                    {
                        guide.Measure(new Windows.Foundation.Size(320, 460));
                        guide.Arrange(new Windows.Foundation.Rect(0, 0, 320, 460));
                    }
                    else
                    {
                        guide.UpdateLayout();
                        var scroll = (ScrollViewer)guide.FindName("PageScroll");
                        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                        await WaitFor(() => scroll.ScrollableHeight - scroll.VerticalOffset < 1, "compact checklist scrolled into view");
                        await Snapshot(guide, "first-light-card-320.png");
                    }
                    var next = (Button)guide.FindName("NextButton");
                    var corner = next.TransformToVisual(guide).TransformPoint(new Windows.Foundation.Point(next.ActualWidth, next.ActualHeight));
                    Check(next.ActualWidth >= 44 && next.ActualHeight >= 44 && corner.X <= guide.ActualWidth + 1 && corner.Y <= guide.ActualHeight + 1, "navigation fits at 320 x 460");
                    await Click(guide, "BackButton");
                    Check(PageNumber(guide) == 2 && input.Text == practice, "back preserves the practice draft");
                    await Click(guide, "NextButton");
                    Check(ticket.IsChecked == true, "checklist state survives a page turn");
                    await Click(guide, "NextButton");
                    if (!Offscreen)
                    {
                        guide.Width = Window.Current.Bounds.Width;
                        guide.Height = Window.Current.Bounds.Height;
                        guide.UpdateLayout();
                        await Snapshot(guide, "first-light-finish.png");
                    }
                    await Click(guide, "NextButton");
                    Check(Equals(history["visit"], "completed") && !FirstLightGuide.IsOpen && !FirstLightGuide.TryShowOnLaunch(null), "explicit finish persists");
                    Check(_draft.Text == "fixture: unsent draft", "owner draft untouched");
                    if (!Offscreen && (replayFocused || Window.Current.CoreWindow.Visible)) Check(ReferenceEquals(FocusManager.GetFocusedElement(), replay), "focus returned to About");
                    else if (!Offscreen) _report.AppendLine("NOT OBSERVED: OS-hidden owner has no XAML keyboard focus.");
                    await Click(_about, "ReplayFirstLightButton");
                    var fresh = CurrentGuide();
                    Check(PageNumber(fresh) == 1 && !ReferenceEquals(guide, fresh) && ((TextBox)fresh.FindName("DemoInput")).Text != input.Text && ((CheckBox)fresh.FindName("Tickets")).IsChecked != true, "replay resets page, practice text and checklist");
                    FirstLightGuide.Interrupt();
                    Check(Equals(history["visit"], "completed"), "interrupted replay preserves previous explicit outcome");
                    local.Values["FirstLightProbeBuild"] = build;
                }
                _report.AppendLine("PASS ALL " + UiText.CurrentLanguage);
            }
            catch (Exception error)
            {
                _report.AppendLine("FAIL " + error);
                var open = VisualTreeHelper.GetOpenPopups(Window.Current);
                var popup = open.Select(item => item.Child).OfType<FirstLightGuide>().FirstOrDefault();
                _report.AppendLine($"Window.Visible={Window.Current.Visible}; bounds={Window.Current.Bounds}; popups={open.Count}; guide={popup?.ActualWidth}x{popup?.ActualHeight}; visit={history["visit"]}");
            }
            string resultPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, relaunch ? "first-light-relaunch.txt" : "first-light-results.txt");
            File.WriteAllText(resultPath, _report.ToString());
            Application.Current.Exit();
        }

        private void Check(bool pass, string name)
        {
            if (!pass) throw new InvalidOperationException(name);
            _report.AppendLine("PASS " + name);
        }

        private static FirstLightGuide CurrentGuide() => Offscreen
            ? (FirstLightGuide)typeof(FirstLightGuide).GetField("_active", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null)
            : VisualTreeHelper.GetOpenPopups(Window.Current).Select(popup => popup.Child).OfType<FirstLightGuide>().Single();

        private static void Present(bool visible) => typeof(FirstLightGuide).GetMethod("MarkPresented", Private).Invoke(CurrentGuide(), new object[] { visible });
        private static double PageNumber(FirstLightGuide guide) => ((ProgressBar)guide.FindName("Progress")).Value;

        private static async Task WaitFor(Func<bool> ready, string state)
        {
            for (int tick = 0; tick < 200 && !ready(); ++tick) await Task.Delay(30);
            if (!ready()) throw new TimeoutException(state);
        }

        private static async Task Click(FrameworkElement owner, string name)
        {
            var button = (Button)owner.FindName(name);
            if (Offscreen)
            {
                owner.GetType().GetMethod(name + "_Click", Private).Invoke(owner, new object[] { button, null });
                return;
            }
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            await Task.Delay(80);
        }

        private async Task Snapshot(FirstLightGuide guide, string name)
        {
            var turn = (Storyboard)typeof(FirstLightGuide).GetField("_turn", Private).GetValue(guide);
            var leaf = (FrameworkElement)guide.FindName("Leaf");
            var fold = (PlaneProjection)leaf.Projection;
            bool reducedFixture = Package.Current.Id.Name.EndsWith(".RM", StringComparison.Ordinal);
            bool animationsEnabled = new UISettings().AnimationsEnabled;
            bool highContrast = new AccessibilitySettings().HighContrast;
            if (name == "first-light-welcome.png")
            {
                _report.AppendLine($"OS AnimationsEnabled={animationsEnabled}; HighContrast={highContrast}; simulated reduced motion={reducedFixture}; CoreWindow.Visible={Window.Current.CoreWindow.Visible}");
                if (reducedFixture || highContrast || !animationsEnabled) Check(turn == null, "motion suppression creates no storyboard");
                else
                {
                    Check(turn != null, "system animations permit the production page turn");
                    turn.Begin();
                    turn.Pause();
                    turn.SeekAlignedToLastTick(TimeSpan.Zero);
                    await CaptureFrame(guide, "first-light-motion.png", false);
                }
            }
            turn?.Stop();
            var progress = (ProgressBar)guide.FindName("Progress");
            VisualStateManager.GoToState(progress, "Updating", false);
            VisualStateManager.GoToState(progress, "Determinate", false);
            await guide.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => guide.UpdateLayout());
            Check(Math.Abs(leaf.Opacity - 1) < 0.001 && Math.Abs(fold.RotationY) < 0.001 && Math.Abs(((TranslateTransform)leaf.RenderTransform).X) < 0.001,
                $"{name}: resting opacity={leaf.Opacity:F2}, rotation={fold.RotationY:F2}, translation={((TranslateTransform)leaf.RenderTransform).X:F2}");
            await CaptureFrame(guide, name, true);
        }

        private async Task CaptureFrame(FirstLightGuide guide, string name, bool resting)
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(guide);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
                await encoder.FlushAsync();
            }
            var text = (TextBlock)guide.FindName(name == "first-light-card-320.png" ? "ListTitle" : "Body");
            var bounds = text.TransformToVisual(guide).TransformBounds(new Rect(0, 0, text.ActualWidth, text.ActualHeight));
            double scaleX = bitmap.PixelWidth / guide.ActualWidth, scaleY = bitmap.PixelHeight / guide.ActualHeight;
            var color = ((SolidColorBrush)text.Foreground).Color;
            int peak = 0, matching = 0;
            for (int row = Math.Max(0, (int)(bounds.Top * scaleY)); row < Math.Min(bitmap.PixelHeight, bounds.Bottom * scaleY); ++row)
                for (int column = Math.Max(0, (int)(bounds.Left * scaleX)); column < Math.Min(bitmap.PixelWidth, bounds.Right * scaleX); ++column)
                {
                    int offset = 4 * (row * bitmap.PixelWidth + column);
                    int blue = pixels[offset], green = pixels[offset + 1], red = pixels[offset + 2];
                    peak = Math.Max(peak, Math.Min(red, Math.Min(blue, green)));
                    if (Math.Abs(blue - color.B) <= 4 && Math.Abs(green - color.G) <= 4 && Math.Abs(red - color.R) <= 4) ++matching;
                }
            string measurement = $"{name}: {text.Name} RGB={color.R}/{color.G}/{color.B}, rendered peak={peak}/255, matching glyph pixels={matching}";
            if (resting) Check(matching >= 16, measurement);
            else _report.AppendLine("Animation frame " + measurement);
        }
    }
}
