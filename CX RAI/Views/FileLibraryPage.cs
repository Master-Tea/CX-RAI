using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Helpers;
using CX_RAI.Services;
namespace CX_RAI.Views
{
    public sealed partial class FileLibraryPage : Page
    {
        private CancellationTokenSource Lifetime;
        private string Account;
        private int? Offset;
        private int Generation;
        private bool Busy;
        private MainPage _mobileCommandsOwner;
        private bool Active => Lifetime != null && !Lifetime.IsCancellationRequested && Account == FileLibraryService.AccountContext;
        public FileLibraryPage()
        {
            // A compiled Page is required for Frame navigation / XAML activation,
            // including Release .NET Native. Code-only pages lack that metadata.
            InitializeComponent();
            DiagnosticLog.Write("files", "page_constructed");
            UploadButton.Click += async (s, e) => await UploadAsync();
            RefreshButton.Click += async (s, e) => await LoadAsync(false);
            Mdl2FileBackButton.Click += Mdl2FileBackButton_Click;
            Mdl2UploadButton.Click += async (s, e) => await UploadAsync();
            Mdl2RefreshButton.Click += async (s, e) => await LoadAsync(false);
            if (UiStyleService.IsMdl2)
            {
                bool desktop = DeviceCompatibilityService.UseDesktopWinUi;
                UploadButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
                RefreshButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
                if (desktop)
                {
                    foreach (var button in new[] { UploadButton, RefreshButton })
                    {
                        button.ClearValue(Control.BackgroundProperty);
                        button.ClearValue(Control.BorderThicknessProperty);
                        Mdl2ControlStyles.TryApplyReveal(button, "ButtonRevealStyle");
                    }
                }
                Mdl2FileBackButton.Label = UiText.T("返回");
                Mdl2UploadButton.Label = UiText.T("上传文件");
                Mdl2RefreshButton.Label = UiText.T("刷新");
                FileLibraryTitle.ClearValue(TextBlock.FontSizeProperty);
                FileLibraryTitle.ClearValue(TextBlock.FontWeightProperty);
                FileLibraryTitle.Style = (Style)Application.Current.Resources["TitleTextBlockStyle"];
            }
            Files.ContainerContentChanging += (sender, args) =>
            {
                if (!UiStyleService.IsMdl2 || args.InRecycleQueue) return;
                Mdl2ControlStyles.TryApplyReveal(args.ItemContainer, "ListViewItemRevealStyle");
                args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            };
            Search.QuerySubmitted += async (s, e) => await LoadAsync(false);
            More.Click += async (s, e) => await LoadAsync(true);
            Loaded += FileLibraryPage_Loaded;
            Unloaded += FileLibraryPage_Unloaded;
        }
        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e); Lifetime = new CancellationTokenSource(); Account = FileLibraryService.AccountContext;
            AttachMobilePageCommands();
            DiagnosticLog.Write("files", "page_opened"); await LoadAsync(false);
        }
        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            DetachMobilePageCommands();
            Lifetime?.Cancel(); Lifetime?.Dispose(); Lifetime = null; Generation++;
            Progress.Visibility = Visibility.Collapsed; DiagnosticLog.Write("files", "page_closed"); base.OnNavigatedFrom(e);
        }

        private void FileLibraryPage_Loaded(object sender, RoutedEventArgs e)
        {
            AttachMobilePageCommands();
        }

        private void FileLibraryPage_Unloaded(object sender, RoutedEventArgs e)
        {
            DetachMobilePageCommands();
        }

        private void AttachMobilePageCommands()
        {
            if (!Active || !UiStyleService.IsMdl2 || DeviceCompatibilityService.UseDesktopWinUi)
                return;
            if (Window.Current.Content is Frame root && root.Content is MainPage main)
            {
                // XAML owns the child before Parent is populated during navigation.
                FileLibraryRoot.Children.Remove(Mdl2FileCommands);
                if (main.SetMobilePageCommands(Mdl2FileCommands))
                    _mobileCommandsOwner = main;
            }
        }

        private void DetachMobilePageCommands()
        {
            MainPage owner = _mobileCommandsOwner;
            _mobileCommandsOwner = null;
            owner?.ClearMobilePageCommands(Mdl2FileCommands);
            Mdl2FileCommands.Visibility = Visibility.Collapsed;
        }

        private void Mdl2FileBackButton_Click(object sender, RoutedEventArgs e)
        {
            _mobileCommandsOwner?.TryNavigateMobilePageBack(Mdl2FileCommands);
        }
        private async Task LoadAsync(bool append)
        {
            if (!Active) return;
            int generation = ++Generation;
            DiagnosticLog.Write("files", append ? "load_more_started" : "load_started");
            Progress.Visibility = Visibility.Visible; Status.Text = UiText.T("正在加载…");
            if (!append) { Files.Items.Clear(); Offset = null; More.Visibility = Visibility.Collapsed; }
            try
            {
                string query = Search.Text ?? "";
                var data = await FileLibraryService.RequestAsync(HttpMethod.Get, "?limit=50&offset=" + (append ? Offset ?? 0 : 0) + "&query=" + Uri.EscapeDataString(query), Lifetime.Token);
                if (!Active || generation != Generation) return;
                foreach (var item in data["files"] as JArray ?? new JArray()) Files.Items.Add(BuildRow((JObject)item));
                DiagnosticLog.Write("files", "load_completed", Files.Items.Count);
                Offset = data["nextOffset"]?.Type == JTokenType.Integer ? data.Value<int?>("nextOffset") : null;
                More.Visibility = Offset.HasValue ? Visibility.Visible : Visibility.Collapsed;
                var storage = data["storage"];
                Quota.Text = UiText.T("已用 ") + Size(storage?.Value<long>("usedBytes") ?? 0) + " / " + Size(storage?.Value<long>("limitBytes") ?? 0);
                Status.Text = Files.Items.Count == 0 ? UiText.T("没有匹配的文件，可上传文件或更换搜索词。") : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (Active && generation == Generation) { DiagnosticLog.Write("files", ex.GetType().Name, 0, ex.HResult); Status.Text = UiText.T("文件加载失败，请检查网络和登录状态后重试。"); } }
            finally { if (Active && generation == Generation) Progress.Visibility = Visibility.Collapsed; }
        }
        private FrameworkElement BuildRow(JObject file)
        {
            string fileName = file.Value<string>("fileName") ?? string.Empty;
            var row = new Grid { Padding = new Thickness(8, 12, 8, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(BuildFileIcon(fileName));
            var info = new StackPanel { Margin = new Thickness(4, 0, 12, 0) };
            var title = new TextBlock { Text = fileName, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 15 };
            var detail = new TextBlock { Text = Size(ReadFileSize(file)) + " · " + (file.Value<string>("createdAt") ?? ""), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Opacity = .65, Margin = new Thickness(0, 4, 0, 0) };
            Mdl2Presentation.ApplyTextStyle(title, "BodyTextBlockStyle");
            Mdl2Presentation.ApplyTextStyle(detail, "CaptionTextBlockStyle");
            if (UiStyleService.IsMdl2) detail.Opacity = 1;
            info.Children.Add(title);
            info.Children.Add(detail);
            Grid.SetColumn(info, 1); row.Children.Add(info);
            var more = new Button
            {
                Content = "\uE10C",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Flyout = CreateFileMenu(file)
            };
            if (UiStyleService.IsMdl2)
            {
                more.Width = 40;
                more.Height = 40;
                more.FontSize = 16;
                if (Mdl2ControlStyles.TryApplyReveal(more, "ButtonRevealStyle"))
                {
                    more.ClearValue(Control.BackgroundProperty);
                    more.ClearValue(Control.BorderThicknessProperty);
                }
            }
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(more, UiText.T("文件操作：") + file.Value<string>("fileName"));
            Grid.SetColumn(more, 2); row.Children.Add(more);
            row.RightTapped += (s, e) =>
            {
                try { CreateFileMenu(file).ShowAt(row, e.GetPosition(row)); e.Handled = true; }
                catch { }
            };
            return row;
        }
        private static FrameworkElement BuildFileIcon(string fileName)
        {
            return new FontIcon
            {
                Glyph = FileIconHelper.GetIconGlyph(fileName),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 28,
                Width = 32,
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static long ReadFileSize(JObject file)
        {
            var token = file?["size"];
            if (token == null || token.Type == JTokenType.Null)
                return 0;
            try
            {
                if (token.Type == JTokenType.Integer)
                    return token.Value<long>();
                if (token.Type == JTokenType.Float)
                    return (long)token.Value<double>();
                if (double.TryParse(token.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double parsed))
                    return (long)parsed;
            }
            catch { }
            return 0;
        }

        private MenuFlyout CreateFileMenu(JObject file)
        {
            var menu = new MenuFlyout();
            AddAction(menu, UiText.T("用于新对话"), async () => { Frame.Navigate(typeof(ChatPage), FileLibraryService.AsAttachment(file)); await Task.CompletedTask; });
            AddAction(menu, UiText.T("打开 / 预览"), () => DownloadAsync(file, true));
            AddAction(menu, UiText.T("另存为…"), () => DownloadAsync(file, false));
            AddAction(menu, UiText.T("删除"), () => DeleteAsync(file));
            return menu;
        }
        private void AddAction(MenuFlyout menu, string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (s, e) => { if (Busy || !Active) return; Busy = true; try { await action(); } catch (OperationCanceledException) { }
            catch (Exception ex) { if (Active) { DiagnosticLog.Write("files", ex.GetType().Name, 0, ex.HResult); Status.Text = UiText.T("操作未完成，请检查网络和登录状态后重试。"); } } finally { Busy = false; } };
            menu.Items.Add(item);
        }
        private async Task UploadAsync()
        {
            if (Busy || !Active) return; Busy = true;
            try
            {
                var picker = new FileOpenPicker(); picker.FileTypeFilter.Add("*");
                var file = await picker.PickSingleFileAsync(); if (file == null || !Active) return;
                Progress.Visibility = Visibility.Visible; Status.Text = UiText.T("上传中…");
                var result = await ChatService.Instance.UploadFileAsync(file, Lifetime.Token);
                if (!Active) return;
                if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? UiText.T("上传失败"));
                await LoadAsync(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (Active) { DiagnosticLog.Write("files", ex.GetType().Name, 0, ex.HResult); Status.Text = UiText.T("上传未完成，请检查网络、文件大小和登录状态后重试。"); } }
            finally { Busy = false; if (Active) Progress.Visibility = Visibility.Collapsed; }
        }
        private async Task DeleteAsync(JObject file)
        {
            var dialog = new ContentDialog { Title = UiText.T("删除文件？"), Content = UiText.T("删除“") + file.Value<string>("fileName") + UiText.T("”后，历史对话中的这个附件也将无法下载。"), PrimaryButtonText = UiText.T("删除"), SecondaryButtonText = UiText.T("取消") };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !Active) return;
            var attachment = FileLibraryService.AsAttachment(file);
            await FileLibraryService.RequestAsync(HttpMethod.Delete, "/" + Uri.EscapeDataString(attachment.FileId), Lifetime.Token);
            await LoadAsync(false);
        }
        private async Task DownloadAsync(JObject file, bool open)
        {
            var attachment = FileLibraryService.AsAttachment(file);
            string extension = System.IO.Path.GetExtension(attachment.FileName ?? "").ToLowerInvariant();
            var safePreview = new HashSet<string> { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".pdf", ".txt", ".csv", ".docx", ".xlsx", ".pptx" };
            if (open && !safePreview.Contains(extension)) throw new InvalidOperationException(UiText.T("该格式不自动打开，请选择另存为后自行检查。"));
            Status.Text = UiText.T("下载中…");
            var downloaded = await ChatService.Instance.DownloadFileToCacheAsync(CX_RAI.Models.ServerConfig.GetServerUrl().TrimEnd('/') + attachment.FilePath, attachment.FileName, null, Lifetime.Token);
            bool launched = false;
            try
            {
                if (!Active) return;
                if (open)
                {
                    launched = await Windows.System.Launcher.LaunchFileAsync(downloaded);
                    if (Active) Status.Text = launched ? UiText.T("已交给系统打开") : UiText.T("无法打开文件");
                    return;
                }
                var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(attachment.FileName) };
                picker.FileTypeChoices.Add(UiText.T("文件"), new List<string> { string.IsNullOrEmpty(extension) ? ".bin" : extension });
                var target = await picker.PickSaveFileAsync(); if (target == null || !Active) return;
                await downloaded.CopyAndReplaceAsync(target);
                if (Active) Status.Text = UiText.T("已保存");
            }
            finally { if (!launched) await downloaded.DeleteAsync(StorageDeleteOption.PermanentDelete); }
        }
        private static string Size(long bytes) => bytes >= 1024 * 1024 ? (bytes / (1024d * 1024)).ToString("0.0") + " MB" : (bytes / 1024d).ToString("0.0") + " KB";
    }
}
