using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private bool _clipboardSuggestionSubscribed;
        private int _clipboardSuggestionVersion;
        private bool _clipboardSuggestionPending;
        private bool _clipboardSuggestionReading;

        private void DismissClipboardSuggestion()
        {
            ++_clipboardSuggestionVersion;
            _clipboardSuggestionPending = false;
            ClipboardImageSuggestion.Visibility = Visibility.Collapsed;
            ClipboardImageSuggestionThumbnail.Source = null;
        }

        private void SubscribeClipboardSuggestion()
        {
            if (_clipboardSuggestionSubscribed) return;
            _clipboardSuggestionSubscribed = true;
            Clipboard.ContentChanged += ClipboardSuggestion_ContentChanged;
            Window.Current.Activated += ClipboardSuggestion_WindowActivated;
            _ = RefreshClipboardSuggestionAsync();
        }

        private void UnsubscribeClipboardSuggestion()
        {
            DismissClipboardSuggestion();
            if (!_clipboardSuggestionSubscribed) return;
            _clipboardSuggestionSubscribed = false;
            Clipboard.ContentChanged -= ClipboardSuggestion_ContentChanged;
            Window.Current.Activated -= ClipboardSuggestion_WindowActivated;
        }

        private void ClipboardSuggestion_WindowActivated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState != CoreWindowActivationState.Deactivated)
                _ = RefreshClipboardSuggestionAsync();
        }

        private async void ClipboardSuggestion_ContentChanged(object sender, object args)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (_clipboardSuggestionSubscribed && !_isNavigatedAway)
                        _ = RefreshClipboardSuggestionAsync();
                });
            }
            catch { }
        }

        private bool CanShowClipboardSuggestion => !_isNavigatedAway && !_isSending && !_isStreaming &&
            _pendingAttachment == null && (_messages == null || !_messages.Exists(message => message != null && !message.IsToolHistory));

        private async Task RefreshClipboardSuggestionAsync()
        {
            int version = ++_clipboardSuggestionVersion;
            ClipboardImageSuggestion.Visibility = Visibility.Collapsed;
            if (!CanShowClipboardSuggestion)
            {
                ClipboardImageSuggestionThumbnail.Source = null;
                return;
            }
            if (_clipboardSuggestionReading)
            {
                _clipboardSuggestionPending = true;
                return;
            }
            _clipboardSuggestionReading = true;
            try
            {
                var content = Clipboard.GetContent();
                if (content == null || !content.Contains(StandardDataFormats.Bitmap)) return;
                var reference = await content.GetBitmapAsync();
                using (var stream = await reference.OpenReadAsync())
                {
                    if (stream.Size > 32 * 1024 * 1024) return;
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 ||
                        (ulong)decoder.PixelWidth * decoder.PixelHeight > 40000000) return;
                    double scale = Math.Min(1.0, 144.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                    var bitmap = new BitmapImage
                    {
                        DecodePixelWidth = Math.Max(1, (int)(decoder.PixelWidth * scale)),
                        DecodePixelHeight = Math.Max(1, (int)(decoder.PixelHeight * scale))
                    };
                    stream.Seek(0);
                    await bitmap.SetSourceAsync(stream);
                    if (version != _clipboardSuggestionVersion || !CanShowClipboardSuggestion) return;
                    ClipboardImageSuggestionThumbnail.Source = bitmap;
                    ClipboardImageSuggestion.Visibility = Visibility.Visible;
                }
            }
            catch { ClipboardImageSuggestionThumbnail.Source = null; }
            finally
            {
                _clipboardSuggestionReading = false;
                if (_clipboardSuggestionPending)
                {
                    _clipboardSuggestionPending = false;
                    if (_clipboardSuggestionSubscribed && !_isNavigatedAway) _ = RefreshClipboardSuggestionAsync();
                }
            }
        }

        private void ClipboardImageSuggestion_Click(object sender, RoutedEventArgs args)
        {
            // Re-read only after consent; the preview never uploads clipboard contents.
            ClipboardAttachmentButton_Click(sender, args);
        }
    }
}
