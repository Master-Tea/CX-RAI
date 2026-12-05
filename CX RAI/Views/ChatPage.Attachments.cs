using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private const int MaximumAttachments = 9;
        private const int LongPasteTextThreshold = 4000;
        private readonly List<PendingAttachmentItem> _additionalAttachments = new List<PendingAttachmentItem>();

        private sealed class PendingAttachmentItem
        {
            internal ChatAttachment Attachment;
            internal StorageFile File;
            internal StorageFolder ClipboardFolder;
        }

        private List<PendingAttachmentItem> GetPendingAttachmentItems()
        {
            var items = new List<PendingAttachmentItem>();
            if (_pendingAttachment != null)
                items.Add(new PendingAttachmentItem { Attachment = _pendingAttachment, File = _pendingFile, ClipboardFolder = _clipboardAttachmentFolder });
            items.AddRange(_additionalAttachments);
            return items;
        }

        private static bool IsImageAttachment(StorageFile file)
        {
            return (file.ContentType ?? string.Empty).StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" }.Contains((file.FileType ?? string.Empty).ToLowerInvariant());
        }

        private async Task AddClipboardFilesAsync(IReadOnlyList<StorageFile> files)
        {
            if (_importingAttachment || _isSending || _isStreaming || _isNavigatedAway || files == null || files.Count == 0) return;
            int existing = GetPendingAttachmentItems().Count;
            if (files.Count + existing > MaximumAttachments)
            {
                await ShowClipboardAttachmentErrorAsync(UiText.Get("每条消息最多添加 9 个附件，请减少选择后重试。", "A message supports up to 9 attachments. Select fewer files and try again.", "每則訊息最多新增 9 個附件，請減少選擇後重試。"));
                return;
            }
            _importingAttachment = true;
            var staged = new List<PendingAttachmentItem>();
            bool committed = false;
            try
            {
                // Stage the complete batch first; one unreadable file must not leave
                // an unexpected partial selection or discard the previous draft.
                foreach (StorageFile source in files)
                {
                    if (ChatService.IsUploadFileNameTooLong(source.Name))
                    { await ShowClipboardAttachmentErrorAsync(ChatService.UploadFileNameHint()); return; }
                    var info = await source.GetBasicPropertiesAsync();
                    if (info.Size == 0 || info.Size > 20 * 1024 * 1024) throw new InvalidOperationException("Attachment exceeds 20 MB or is empty");
                    var item = new PendingAttachmentItem { ClipboardFolder = await CreateClipboardAttachmentFolderAsync() };
                    staged.Add(item);
                    item.File = await source.CopyAsync(item.ClipboardFolder, source.Name, NameCollisionOption.FailIfExists);
                    bool image = IsImageAttachment(source);
                    if (image) using (var stream = await item.File.OpenReadAsync())
                    {
                        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > 24L * 1024 * 1024)
                            throw new InvalidOperationException("Image dimensions are too large");
                    }
                    item.Attachment = new ChatAttachment { Type = image ? "image" : "file", FileName = item.File.Name, OriginalName = item.File.Name,
                        MimeType = item.File.ContentType, Size = (long)info.Size, LocalFile = item.File };
                }
                if (_isNavigatedAway || _isSending || _isStreaming) return;
                foreach (var item in staged)
                {
                    if (_pendingAttachment == null)
                    {
                        _pendingAttachment = item.Attachment;
                        _pendingFile = item.File;
                        _clipboardAttachmentFolder = item.ClipboardFolder;
                    }
                    else _additionalAttachments.Add(item);
                }
                committed = true;
                DismissClipboardSuggestion();
                await ShowAttachmentPreviewAsync(_pendingFile, _pendingAttachment.Type);
            }
            finally
            {
                if (!committed)
                    foreach (var item in staged) await DeleteClipboardAttachmentFolderAsync(item.ClipboardFolder);
                _importingAttachment = false;
            }
        }

        private async Task RefreshMultipleAttachmentPreviewAsync()
        {
            MultipleAttachmentThumbnails.Children.Clear();
            var items = GetPendingAttachmentItems();
            MultipleAttachmentPreview.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (items.Count <= 1) return;
            AttachmentTypeText.Text = UiText.Get("附件", "Attachments", "附件") + " " + items.Count + " / " + MaximumAttachments;
            AttachmentNameText.Text = string.Join(", ", items.Select(item => item.Attachment.OriginalName));
            OcrAttachmentButton.Visibility = Visibility.Collapsed;
            foreach (var item in items)
            {
                var panel = new Grid { Width = 72, Height = 72, Margin = new Thickness(0, 4, 8, 0) };
                var fileIcon = new FontIcon { Glyph = Helpers.FileIconHelper.GetIconGlyph(item.Attachment.FileName),
                    FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 40, Width = 44, Height = 44 };
                panel.Children.Add(fileIcon);
                try
                {
                    if (item.Attachment.Type == "image") using (var stream = await item.File.OpenReadAsync())
                    {
                        var bitmap = new BitmapImage { DecodePixelWidth = 100 };
                        await bitmap.SetSourceAsync(stream);
                        panel.Children.Add(new Image { Source = bitmap, Stretch = Stretch.UniformToFill });
                        fileIcon.Visibility = Visibility.Collapsed;
                    }
                }
                catch { }
                var remove = new Button { Content = "\u00D7", Width = 24, Height = 24, Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                Windows.UI.Xaml.Automation.AutomationProperties.SetName(remove, UiText.Get("移除附件 ", "Remove attachment ", "移除附件 ") + item.Attachment.OriginalName);
                remove.Click += async (sender, args) => await RemovePendingAttachmentAsync(item);
                panel.Children.Add(remove);
                MultipleAttachmentThumbnails.Children.Add(panel);
            }
        }

        private async Task AddPastedTextAttachmentAsync(string text)
        {
            if (_importingAttachment || _isSending || _isStreaming || _isNavigatedAway) return;
            if (GetPendingAttachmentItems().Count >= MaximumAttachments)
            {
                await ShowClipboardAttachmentErrorAsync(UiText.Get("每条消息最多添加 9 个附件，请移除一个后再粘贴。", "Remove an attachment before pasting; a message supports up to 9.", "每則訊息最多新增 9 個附件，請移除一個後再貼上。"));
                return;
            }
            _importingAttachment = true;
            StorageFolder folder = null;
            bool committed = false;
            try
            {
                if (System.Text.Encoding.UTF8.GetByteCount(text) > 20 * 1024 * 1024) throw new InvalidOperationException("Pasted text exceeds 20 MB");
                folder = await CreateClipboardAttachmentFolderAsync();
                var file = await folder.CreateFileAsync("PastedText.txt", CreationCollisionOption.FailIfExists);
                await FileIO.WriteTextAsync(file, text, Windows.Storage.Streams.UnicodeEncoding.Utf8);
                if (_isNavigatedAway) return;
                committed = await SetClipboardAttachmentAsync(file, folder);
            }
            finally
            {
                if (!committed && folder != null) await DeleteClipboardAttachmentFolderAsync(folder);
                _importingAttachment = false;
            }
        }

        private async Task RemovePendingAttachmentAsync(PendingAttachmentItem item)
        {
            if (_isSending || _isStreaming || _importingAttachment) return;
            if (!GetPendingAttachmentItems().Any(pending => ReferenceEquals(pending.Attachment, item.Attachment))) return;
            _importingAttachment = true;
            try
            {
                if (ReferenceEquals(item.Attachment, _pendingAttachment))
                {
                    if (_additionalAttachments.Count == 0) { await ClearPendingAttachmentAsync(); return; }
                    var next = _additionalAttachments[0];
                    _additionalAttachments.RemoveAt(0);
                    _pendingAttachment = next.Attachment;
                    _pendingFile = next.File;
                    _clipboardAttachmentFolder = next.ClipboardFolder;
                    if (_sharedFileStagingFolder != null)
                    {
                        await ShareTargetService.Instance.DeleteStagingFolderAsync(_sharedFileStagingFolder);
                        _sharedFileStagingFolder = null;
                    }
                }
                else _additionalAttachments.Remove(item);
                if (item.ClipboardFolder != null) await DeleteClipboardAttachmentFolderAsync(item.ClipboardFolder);
                await ShowAttachmentPreviewAsync(_pendingFile, _pendingAttachment.Type);
            }
            finally { _importingAttachment = false; }
        }
    }
}
