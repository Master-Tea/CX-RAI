using System;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class FirstLightGuide : UserControl
    {
        [ThreadStatic] private static FirstLightGuide _active;
        private const int PageCount = 4;
        private const string Visit = "visit";
        private readonly Popup _popup = new Popup { IsLightDismissEnabled = false };
        private readonly AccessibilitySettings _accessibility = new AccessibilitySettings();
        private readonly UISettings _uiSettings = new UISettings();
        private readonly ApplicationView _view = ApplicationView.GetForCurrentView();
        private readonly InputPane _keyboard = InputPane.GetForCurrentView();
        private readonly SystemNavigationManager _navigation = SystemNavigationManager.GetForCurrentView();
        private readonly Control _previousFocus = FocusManager.GetFocusedElement() as Control;
        private readonly Action _continueLaunch;
        private Storyboard _turn;
        private int _page;
        private bool _attached;
        private bool _loaded;

        private static Windows.Foundation.Collections.IPropertySet History => ApplicationData.Current.LocalSettings
            .CreateContainer("FirstLight", ApplicationDataCreateDisposition.Always).Values;
        internal static bool IsOpen => _active != null;
        internal static string ReplayLabel => UiText.Get("重播首次引导 · First Light", "Replay First Light", "重播初次導覽 · First Light");

        internal static bool TryShowOnLaunch(Action continueLaunch)
        {
            if (IsOpen) return true;
            try
            {
                if (History.ContainsKey(Visit)) return false;
                new FirstLightGuide(continueLaunch).Open();
                return true;
            }
            catch (Exception error)
            {
                Interrupt();
                DiagnosticLog.Write("first-light", "open-failed", 0, error.HResult);
                return false;
            }
        }

        internal static void Replay()
        {
            if (!IsOpen) new FirstLightGuide(null).Open();
        }

        internal static void Interrupt() => _active?.Close(null, false);

        private FirstLightGuide(Action continueLaunch)
        {
            InitializeComponent();
            _continueLaunch = continueLaunch;
            Edition.Text = UiText.Get("初见  /  FIRST LIGHT", "FIRST LIGHT", "初見  /  FIRST LIGHT");
            SkipButton.Content = UiText.Get("跳过", "Skip", "略過");
            NameIcon(BackButton, UiText.Get("上一页", "Previous page", "上一頁"));
            DemoInput.Header = UiText.Get("练习草稿", "Practice draft", "練習草稿");
            DemoInput.Text = UiText.Get("把这份行程整理成出发清单。", "Turn this itinerary into a packing checklist.", "把這份行程整理成出發清單。");
            ListTitle.Text = UiText.Get("出发清单", "Packing checklist", "出發清單");
            Tickets.Content = UiText.Get("准备车票", "Pack the tickets", "準備車票");
            Map.Content = UiText.Get("下载离线地图", "Download the offline map", "下載離線地圖");
            Progress.Maximum = PageCount;
            UpdateAttachment();
            UpdateChecklist();
            ShowPage(0);
            Loaded += Guide_Loaded;
            Unloaded += Guide_Unloaded;
            _popup.Child = this;
            _popup.Closed += (sender, args) => Close(null, true);
        }

        private void Open()
        {
            FitToView(_keyboard.OccludedRect);
            _active = this;
            _popup.IsOpen = true;
        }

        private void Close(string outcome, bool returnToOwner)
        {
            if (_active != this) return;
            _active = null;
            try { if (outcome != null) History[Visit] = outcome; }
            finally
            {
                _popup.IsOpen = false;
                if (returnToOwner)
                {
                    _previousFocus?.Focus(FocusState.Programmatic);
                    _continueLaunch?.Invoke();
                }
            }
        }

        private void Guide_Loaded(object sender, RoutedEventArgs args)
        {
            _loaded = true;
            _view.VisibleBoundsChanged += VisibleBoundsChanged;
            _view.Consolidated += ViewConsolidated;
            _keyboard.Showing += KeyboardShowing;
            _keyboard.Hiding += KeyboardHiding;
            Window.Current.CoreWindow.VisibilityChanged += WindowVisibilityChanged;
            _navigation.BackRequested += Guide_BackRequested;
            _accessibility.HighContrastChanged += HighContrastChanged;
            ApplyContrast();
            NextButton.Focus(FocusState.Programmatic);
            MarkPresented(Window.Current.CoreWindow.Visible);
            AnimateTurn(1);
        }

        private void Guide_Unloaded(object sender, RoutedEventArgs args)
        {
            _loaded = false;
            _turn?.Stop();
            _view.VisibleBoundsChanged -= VisibleBoundsChanged;
            _view.Consolidated -= ViewConsolidated;
            _keyboard.Showing -= KeyboardShowing;
            _keyboard.Hiding -= KeyboardHiding;
            Window.Current.CoreWindow.VisibilityChanged -= WindowVisibilityChanged;
            _navigation.BackRequested -= Guide_BackRequested;
            _accessibility.HighContrastChanged -= HighContrastChanged;
        }

        private void MarkPresented(bool visible)
        {
            if (_active == this && visible && !History.ContainsKey(Visit))
                History[Visit] = "presented";
        }

        private void WindowVisibilityChanged(CoreWindow sender, VisibilityChangedEventArgs args) => MarkPresented(args.Visible);
        private void ViewConsolidated(ApplicationView sender, ApplicationViewConsolidatedEventArgs args) => Close(null, false);

        private void VisibleBoundsChanged(ApplicationView sender, object args) => FitToView(_keyboard.OccludedRect);
        private void KeyboardShowing(InputPane sender, InputPaneVisibilityEventArgs args) => FitToView(args.OccludedRect);
        private void KeyboardHiding(InputPane sender, InputPaneVisibilityEventArgs args) => FitToView(Rect.Empty);

        private void FitToView(Rect occluded)
        {
            Rect bounds = _view.VisibleBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) bounds = new Rect(0, 0, Window.Current.Bounds.Width, Window.Current.Bounds.Height);
            _popup.HorizontalOffset = bounds.X;
            _popup.VerticalOffset = bounds.Y;
            Width = bounds.Width;
            Height = Math.Max(1, (occluded.Height > 0 ? Math.Min(bounds.Bottom, occluded.Top) : bounds.Bottom) - bounds.Y);
            Cover.Height = Height < 450 ? 88 : Math.Min(252, Math.Min(Width * 0.46, Height * 0.32));
        }

        private void Cover_SizeChanged(object sender, SizeChangedEventArgs args) =>
            CoverClip.Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height);

        private async void HighContrastChanged(AccessibilitySettings sender, object args)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (_loaded) ApplyContrast(); });
        }

        private void ApplyContrast()
        {
            Artwork.Visibility = _accessibility.HighContrast ? Visibility.Collapsed : Visibility.Visible;
            if (_accessibility.HighContrast) _turn?.Stop();
        }

        private void ShowPage(int page)
        {
            int direction = Math.Sign(page - _page);
            _page = page;
            Composer.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
            Checklist.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
            BackButton.IsEnabled = page > 0;
            NextButton.Content = page == PageCount - 1 ? UiText.Get("完成", "Finish", "完成") : UiText.Get("下一页", "Next", "下一頁");
            Progress.Value = page + 1;
            Chapter.Text = UiText.FormatLanguages("第 {0} / {1} 页", "Page {0} of {1}", "第 {0} / {1} 頁", page + 1, PageCount);
            switch (page)
            {
                case 0:
                    Heading.Text = UiText.Get("周末出发", "A weekend away", "週末出發");
                    Body.Text = UiText.Get("手里有一份行程，还缺一张出发清单。用它试一次 CX RAI。", "You have an itinerary. What do you still need to pack? Try it in CX RAI.", "手裡有一份行程，還缺一張出發清單。用它試一次 CX RAI。");
                    Footnote.Text = UiText.Get("这是本地练习，不会发送消息或改动原草稿。退出后可在「设置 → 关于」重播。", "This local practice sends nothing and leaves your draft alone. Replay it in Settings → About.", "這是本機練習，不會傳送訊息或更動原草稿。離開後可在「設定 → 關於」重播。");
                    break;
                case 1:
                    Heading.Text = UiText.Get("把行程放进草稿", "Start with the itinerary", "把行程放進草稿");
                    Body.Text = UiText.Get("改一改问题，再点「＋」附上示例文件。真实对话里，输入框旁的「＋」可以选图片或文件。", "Edit the question, then use + to attach the sample. In a chat, + beside the message box lets you pick an image or file.", "改一改問題，再點「＋」附上範例檔案。在對話中，輸入框旁的「＋」可以選圖片或檔案。");
                    Footnote.Text = UiText.Get("不用发送，翻页看看清单。", "No need to send. Turn the page for the checklist.", "不用傳送，翻頁看看清單。");
                    break;
                case 2:
                    Heading.Text = UiText.Get("固定信息 · 交互卡", "Pinned information · interactive card", "固定資訊 · 互動卡");
                    Body.Text = UiText.Get("勾选已经准备好的事项。桌面宽屏可在右侧「固定信息」查看卡片；手机上直接在回复里操作。", "Check off what is ready. On a wide desktop, cards can live in Pinned information on the right. On a phone, use them in the reply.", "勾選已經準備好的事項。桌面寬螢幕可在右側「固定資訊」查看卡片；手機上直接在回覆裡操作。");
                    Footnote.Text = UiText.Get("这是示例卡，不会把选择带入你的下一条消息。", "This sample keeps your choices out of your next message.", "這是範例卡，不會把選擇帶入你的下一則訊息。");
                    break;
                default:
                    Heading.Text = UiText.Get("轮到你的行程了", "Your own itinerary is next", "輪到你的行程了");
                    Body.Text = UiText.Get("登录后，打开一段对话，写下「帮我做一张出发清单」。需要时再加附件，由你决定何时发送。", "Once signed in, open a chat and ask “Make me a packing checklist.” Add a file if you need one. You decide when to send.", "登入後，開啟一段對話，寫下「幫我做一張出發清單」。需要時再加附件，由你決定何時傳送。");
                    Footnote.Text = UiText.Get("练习到此结束。想再试一次？设置 → 关于 → 重播首次引导。", "Practice ends here. To try again: Settings → About → Replay First Light.", "練習到此結束。想再試一次？設定 → 關於 → 重播初次導覽。");
                    break;
            }
            string announcement = Chapter.Text + " · " + Heading.Text;
            AutomationProperties.SetName(Chapter, announcement);
            AutomationProperties.SetName(Progress, announcement);
            if (direction == 0) return;
            NextButton.Focus(FocusState.Programmatic);
            PageScroll.ChangeView(null, 0, null, true);
            Announce(Chapter);
            AnimateTurn(direction);
        }

        private void AnimateTurn(int direction)
        {
            _turn?.Stop();
            if (!_loaded || _accessibility.HighContrast || !_uiSettings.AnimationsEnabled) return;
            _turn = new Storyboard();
            PageFold.CenterOfRotationX = direction > 0 ? 0 : 1;
            AddMotion(FarPlane, "TranslateX", -12 * direction, 0, 460);
            AddMotion(FarPlane, "ScaleX", 1.06, 1, 460);
            AddMotion(FarPlane, "ScaleY", 1.06, 1, 460);
            AddMotion(NearPlane, "X", 38 * direction, 0, 330);
            AddMotion(PageFold, "RotationY", -18 * direction, 0, 370);
            AddMotion(Leaf, "Opacity", 0.55, 1, 240);
            _turn.Begin();
        }

        private void AddMotion(DependencyObject target, string property, double from, double to, int milliseconds)
        {
            var animation = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds),
                FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            _turn.Children.Add(animation);
        }

        private void NextButton_Click(object sender, RoutedEventArgs args)
        {
            if (_page == PageCount - 1) Close("completed", true);
            else ShowPage(_page + 1);
        }

        private void SkipButton_Click(object sender, RoutedEventArgs args) => Close("skipped", true);
        private void BackButton_Click(object sender, RoutedEventArgs args) => GoBack();
        private void GoBack()
        {
            if (_page > 0) ShowPage(_page - 1);
            else Close(null, true);
        }

        private void Guide_BackRequested(object sender, BackRequestedEventArgs args)
        {
            if (args.Handled || _active != this) return;
            args.Handled = true;
            GoBack();
        }

        private void Guide_KeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (args.Handled) return;
            if (args.Key == VirtualKey.Escape) GoBack();
            else if (FocusManager.GetFocusedElement() is TextBox) return;
            else if (args.Key == VirtualKey.Left && _page > 0) ShowPage(_page - 1);
            else if (args.Key == VirtualKey.Right && _page + 1 < PageCount) ShowPage(_page + 1);
            else return;
            args.Handled = true;
        }

        private void AttachButton_Click(object sender, RoutedEventArgs args)
        {
            _attached = !_attached;
            UpdateAttachment();
            Announce(AttachmentState);
        }

        private void UpdateAttachment()
        {
            AttachIcon.Glyph = _attached ? "\uE711" : "\uE710";
            NameIcon(AttachButton, _attached ? UiText.Get("移除示例附件", "Remove sample attachment", "移除範例附件") : UiText.Get("添加示例附件", "Add sample attachment", "新增範例附件"));
            AttachmentState.Text = _attached ? UiText.Get("已附上 · 行程.txt", "Attached · itinerary.txt", "已附上 · 行程.txt") : UiText.Get("无附件", "No attachment", "無附件");
        }

        private void Checklist_Changed(object sender, RoutedEventArgs args) { UpdateChecklist(); Announce(ListCount); }
        private void UpdateChecklist() => ListCount.Text = UiText.FormatLanguages("已准备 {0} / 2 项", "{0} of 2 ready", "已準備 {0} / 2 項", (Tickets.IsChecked == true ? 1 : 0) + (Map.IsChecked == true ? 1 : 0));

        private static void NameIcon(Button button, string name)
        {
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
        }

        private static void Announce(TextBlock text)
        {
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                FrameworkElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
