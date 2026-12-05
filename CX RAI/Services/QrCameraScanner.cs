using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Xaml.Controls;
using ZXing;

namespace CX_RAI.Services
{
    // Camera and still-image decoding run on the client; no image is uploaded.
    public sealed class QrCameraScanner : IDisposable
    {
        private MediaCapture _camera;
        private bool _previewing;
        private bool _disposed;
        private bool _started;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private CaptureElement _preview;
        private int _width, _height;
        private readonly BarcodeReaderGeneric _reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new ZXing.Common.DecodingOptions
            {
                PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
                TryHarder = true,
                TryInverted = true
            }
        };

        public async Task StartAsync(CaptureElement preview)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(QrCameraScanner));
            if (_started) throw new InvalidOperationException("The scanner has already started");
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            _started = true;
            var camera = new MediaCapture();
            var cancel = _lifetime.Token;
            _camera = camera; _preview = preview;
            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            try
            {
                startup.CancelAfter(TimeSpan.FromSeconds(15));
                await camera.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    StreamingCaptureMode = StreamingCaptureMode.Video
                }).AsTask(startup.Token);
                ThrowIfClosed(camera);
                // Bound frame size for older/mobile devices. Every asynchronous
                // driver operation is fenced before touching the preview again.
                var preferred = camera.VideoDeviceController.GetAvailableMediaStreamProperties(MediaStreamType.VideoPreview)
                    .OfType<VideoEncodingProperties>()
                    .Where(item => item.Width >= 320 && item.Width <= 1280 && item.Height >= 240 && item.Height <= 960)
                    .OrderBy(item => Math.Abs((int)item.Width - 640) + Math.Abs((int)item.Height - 480))
                    .FirstOrDefault();
                if (preferred != null)
                    await camera.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.VideoPreview, preferred).AsTask(startup.Token);
                ThrowIfClosed(camera);
                var properties = camera.VideoDeviceController.GetMediaStreamProperties(MediaStreamType.VideoPreview) as VideoEncodingProperties;
                if (properties == null || properties.Width == 0 || properties.Height == 0 ||
                    (long)properties.Width * properties.Height > 1280L * 960L) throw new InvalidOperationException("No camera preview");
                _width = checked((int)properties.Width); _height = checked((int)properties.Height);
                preview.Source = camera;
                await camera.StartPreviewAsync().AsTask(startup.Token);
                ThrowIfClosed(camera);
                _previewing = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void ThrowIfClosed(MediaCapture camera)
        {
            if (_disposed || !ReferenceEquals(_camera, camera)) throw new OperationCanceledException();
        }

        public async Task<string> ReadAsync()
        {
            if (!_previewing || _disposed) return null;
            var camera = _camera;
            var cancel = _lifetime.Token;
            using (var frame = new VideoFrame(BitmapPixelFormat.Bgra8, _width, _height))
            {
                var captured = await camera.GetPreviewFrameAsync(frame).AsTask(cancel);
                ThrowIfClosed(camera);
                var bitmap = captured.SoftwareBitmap;
                if (bitmap == null) return null;
                var text = await DecodeAsync(bitmap);
                ThrowIfClosed(camera);
                return text;
            }
        }
        public static async Task<string> PickImageAsync()
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp" })
                picker.FileTypeFilter.Add(extension);
            StorageFile file = await picker.PickSingleFileAsync();
            if (file == null) return null;
            var info = await file.GetBasicPropertiesAsync();
            if (info.Size > 10 * 1024 * 1024) throw new InvalidOperationException("QR image is too large");
            using (var input = await file.OpenReadAsync())
            {
                var decoder = await BitmapDecoder.CreateAsync(input);
                if (decoder.PixelWidth > 2048 || decoder.PixelHeight > 2048)
                    throw new InvalidOperationException("QR image is too large");
                using (var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied))
                {
                    var reader = new BarcodeReaderGeneric { AutoRotate = true,
                        Options = new ZXing.Common.DecodingOptions { PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }, TryHarder = true, TryInverted = true } };
                    return await DecodeAsync(bitmap, reader);
                }
            }
        }

        private Task<string> DecodeAsync(SoftwareBitmap bitmap) { return DecodeAsync(bitmap, _reader); }
        private static async Task<string> DecodeAsync(SoftwareBitmap bitmap, BarcodeReaderGeneric reader)
        {
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
            var pixels = new byte[checked(width * height * 4)];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            return await Task.Run(() => reader.Decode(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32)?.Text);
        }

        public Task StopAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

        // Single-use scanner. Close hardware before cancelling driver waiters;
        // a stalled Initialize/Read must never keep the camera or dialog alive.
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _previewing = false;
            var camera = _camera; _camera = null;
            var preview = _preview; _preview = null;
            try
            {
                if (preview != null && ReferenceEquals(preview.Source, camera)) preview.Source = null;
            }
            catch { /* A detached CaptureElement must not prevent hardware release. */ }
            finally
            {
                try { camera?.Dispose(); }
                catch { /* The driver may already have closed a pending operation. */ }
                finally
                {
                    try { _lifetime.Cancel(); }
                    catch { /* A driver cancellation callback cannot undo hardware release. */ }
                    finally { _lifetime.Dispose(); }
                }
            }
        }
    }
}