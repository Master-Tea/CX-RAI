using System;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private FrameworkElement CreateUserAttachmentCards(ChatMessage message)
        {
            var attachments = message?.Attachments?.Where(a => a != null).ToList();
            if (attachments == null || attachments.Count == 0) return null;
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6), MaxWidth = 456, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var attachment in attachments) grid.Children.Add(CreateUserAttachmentCard(attachment));
            Action<double> layout = width => {
                int columns = Math.Max(1, Math.Min(3, (int)Math.Floor(Math.Max(144, width) / 152)));
                grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
                for (int col = 0; col < columns; col++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (int row = 0; row < (grid.Children.Count + columns - 1) / columns; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int index = 0; index < grid.Children.Count; index++) { Grid.SetColumn((FrameworkElement)grid.Children[index], index % columns); Grid.SetRow((FrameworkElement)grid.Children[index], index / columns); }
            };
            Action<double> resize = width =>
            {
                double available = Math.Max(144, Math.Min(456, width - 40));
                grid.Width = available;
                layout(available);
            };
            resize(MessageArea.ActualWidth > 0 ? MessageArea.ActualWidth : 340);
            SizeChangedEventHandler resizeHandler = (sender, args) => resize(args.NewSize.Width);
            MessageArea.SizeChanged += resizeHandler;
            grid.Unloaded += (sender, args) => MessageArea.SizeChanged -= resizeHandler;
            return grid;
        }

        private FrameworkElement CreateUserAttachmentCard(ChatAttachment attachment)
        {
            string name = attachment.OriginalName ?? attachment.FileName ?? attachment.FileId ?? UiText.T("附件");
            string server = ServerConfig.GetServerUrl();
            bool imageAttachment = string.Equals(attachment.Type, "image", StringComparison.OrdinalIgnoreCase) &&
                !ChatMediaUri.IsArtifact(server, ChatMediaUri.Web(server, attachment.FilePath));
            var content = new StackPanel();
            var image = new Image { Width = 128, Height = 92, Stretch = Stretch.UniformToFill };
            var fallback = new FontIcon { Glyph = FileIconHelper.GetIconGlyph(name), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 32, Height = 92 };
            var preview = new Grid { Height = 92 };
            preview.Children.Add(fallback);
            if (imageAttachment) preview.Children.Add(image);
            content.Children.Add(preview);
            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            content.Children.Add(label);
            var button = new Button { Content = content, Width = 144, Height = 130, Padding = new Thickness(8), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Tag = attachment };
            RestoreMdl2Command(button);
            button.Width = 144; button.Height = 130; button.Padding = new Thickness(8);
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, name + " · " + (imageAttachment ? UiText.T("预览图片") : UiText.T("另存为")));
            var card = Mdl2ThemeResources.Apply(new Border { Child = button, CornerRadius = MessageCorner(8), BorderThickness = new Thickness(1), Margin = new Thickness(4),
                Background = GetThemeBrush("SystemControlBackgroundBaseLowBrush", Windows.UI.Colors.Transparent), BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Windows.UI.Colors.Gray) },
                "Background", "SystemControlBackgroundBaseLowBrush", "BorderBrush", "SystemControlForegroundBaseLowBrush");
            if (imageAttachment)
            {
                bool loaded = false;
                string scope = ServerConfig.GetCacheScope();
                button.Loaded += async (sender, args) => {
                    if (loaded) return; loaded = true;
                    try
                    {
                        var bitmap = await LoadAttachmentBitmapAsync(attachment, 256);
                        if (scope != ServerConfig.GetCacheScope() || _isNavigatedAway) return;
                        image.Source = bitmap; fallback.Visibility = Visibility.Collapsed;
                    }
                    catch { /* Keep a usable file card; preview click can retry an expired/local miss. */ }
                };
                button.Click += async (sender, args) => {
                    if (_isNavigatedAway || scope != ServerConfig.GetCacheScope()) return;
                    button.IsEnabled = false;
                    try
                    {
                        var bitmap = await LoadAttachmentBitmapAsync(attachment, 1600);
                        if (_isNavigatedAway || scope != ServerConfig.GetCacheScope()) return;
                        var full = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxWidth = 1000, MaxHeight = 700 };
                        await new ContentDialog { Title = name, Content = new ScrollViewer { Content = full, ZoomMode = ZoomMode.Enabled, MinZoomFactor = 1, MaxZoomFactor = 5 }, PrimaryButtonText = UiText.T("关闭") }.ShowAsync();
                    }
                    catch { if (!_isNavigatedAway) await ShowClipboardAttachmentErrorAsync(UiText.Get("无法预览此附件，请重试或从文件菜单保存。", "Unable to preview this attachment. Retry or save it from the file menu.", "無法預覽此附件，請重試或從檔案選單儲存。")); }
                    finally { button.IsEnabled = true; }
                };
                var menu = new MenuFlyout();
                var save = new MenuFlyoutItem { Text = UiText.T("另存为") };
                save.Click += (sender, args) => MessageAttachmentSaveButton_Click(new Button { Tag = attachment, Content = UiText.T("另存为") }, args);
                menu.Items.Add(save);
                if (IsContextFlyoutAvailable) button.ContextFlyout = menu;
            }
            else button.Click += (sender, args) => MessageAttachmentSaveButton_Click(new Button { Tag = attachment, Content = UiText.T("另存为") }, args);
            return card;
        }

        private async Task<BitmapImage> LoadAttachmentBitmapAsync(ChatAttachment attachment, int decodeWidth)
        {
            string scope = ServerConfig.GetCacheScope();
            StorageFile file = attachment.LocalFile;
            using (var lease = file == null ? AttachmentCacheService.Acquire(attachment.LocalPath) : null)
            {
                if (lease != null)
                    try { file = await StorageFile.GetFileFromPathAsync(lease.Path); } catch (System.IO.FileNotFoundException) { }
                if (file == null && !string.IsNullOrWhiteSpace(attachment.FilePath) && !attachment.FilePath.StartsWith("/") && !attachment.FilePath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    file = await LocalComputerService.Instance.ResolveWorkingDirectoryFileAsync(_sessionId ?? string.Empty, attachment.FilePath);
                StorageFile temporary = null;
                try
                {
                    if (file == null)
                    {
                        string url = ChatService.Instance.ResolveAttachmentUrl(attachment);
                        if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException();
                        file = temporary = await ChatService.Instance.DownloadFileToCacheAsync(url, attachment.OriginalName ?? attachment.FileName);
                    }
                    if (scope != ServerConfig.GetCacheScope()) throw new OperationCanceledException();
                    using (IRandomAccessStream stream = await file.OpenReadAsync())
                    {
                        var bitmap = new BitmapImage { DecodePixelWidth = decodeWidth };
                        await bitmap.SetSourceAsync(stream);
                        return bitmap;
                    }
                }
                finally { if (temporary != null) await temporary.DeleteAsync(StorageDeleteOption.PermanentDelete); }
            }
        }
    }
}
