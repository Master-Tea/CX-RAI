using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.Media.Capture;
using Windows.UI.Xaml.Controls;

namespace System.Runtime.InteropServices.WindowsRuntime
{
    public static class TaskExtensions
    {
        public static byte[] AsBuffer(this byte[] value) { return value; }
        public static async Task AsTask(this Task task, CancellationToken token)
        {
            if (MediaCapture.IgnoreCancellation) { await task; return; }
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetCanceled()))
                await await Task.WhenAny(task, cancelled.Task);
        }
        public static async Task<T> AsTask<T>(this Task<T> task, CancellationToken token)
        {
            await ((Task)task).AsTask(token);
            return await task;
        }
    }
}
namespace Windows.Graphics.Imaging
{
    public enum BitmapPixelFormat { Bgra8 }
    public enum BitmapAlphaMode { Premultiplied }
    public sealed class SoftwareBitmap : IDisposable
    {
        public int PixelWidth = 2, PixelHeight = 2;
        public void CopyToBuffer(byte[] buffer) { }
        public void Dispose() { }
    }
    public sealed class BitmapDecoder
    {
        public uint PixelWidth = 2, PixelHeight = 2;
        public static Task<BitmapDecoder> CreateAsync(IDisposable input) { return Task.FromResult(new BitmapDecoder()); }
        public Task<SoftwareBitmap> GetSoftwareBitmapAsync(BitmapPixelFormat f, BitmapAlphaMode a) { return Task.FromResult(new SoftwareBitmap()); }
    }
}
namespace Windows.Media
{
    public sealed class VideoFrame : IDisposable
    {
        public static int Live;
        public Windows.Graphics.Imaging.SoftwareBitmap SoftwareBitmap = new Windows.Graphics.Imaging.SoftwareBitmap();
        public VideoFrame(Windows.Graphics.Imaging.BitmapPixelFormat f, int width, int height) { Live++; }
        public void Dispose() { Live--; }
    }
}
namespace Windows.Media.MediaProperties
{
    public enum MediaStreamType { VideoPreview }
    public sealed class VideoEncodingProperties { public uint Width = 640, Height = 480; }
}
namespace Windows.Media.Capture
{
    public enum StreamingCaptureMode { Video }
    public sealed class MediaCaptureInitializationSettings { public StreamingCaptureMode StreamingCaptureMode; }
    public sealed class DeviceController
    {
        readonly MediaCapture owner;
        public DeviceController(MediaCapture value) { owner = value; }
        public IEnumerable<object> GetAvailableMediaStreamProperties(Windows.Media.MediaProperties.MediaStreamType type)
        { owner.CheckLive(); return new object[] { new Windows.Media.MediaProperties.VideoEncodingProperties() }; }
        public Task SetMediaStreamPropertiesAsync(Windows.Media.MediaProperties.MediaStreamType type, object properties)
        { owner.CheckLive(); return owner.Operation("configure"); }
        public object GetMediaStreamProperties(Windows.Media.MediaProperties.MediaStreamType type)
        { owner.CheckLive(); return new Windows.Media.MediaProperties.VideoEncodingProperties { Width = MediaCapture.Oversized ? 4096U : 640U }; }
    }
    public sealed class MediaCapture : IDisposable
    {
        public static MediaCapture Latest;
        public static string Hold, Fail;
        public static bool IgnoreCancellation, Oversized, ThrowOnDispose;
        public int DisposeCalls, AfterDisposeCalls;
        public bool Closed;
        public TaskCompletionSource<bool> Pending;
        public string PendingStage;
        public readonly DeviceController VideoDeviceController;
        public MediaCapture() { Latest = this; VideoDeviceController = new DeviceController(this); }
        public static void Reset() { Hold = Fail = null; IgnoreCancellation = Oversized = ThrowOnDispose = false; }
        public void CheckLive() { if (Closed) { AfterDisposeCalls++; throw new ObjectDisposedException("camera"); } }
        public Task Operation(string stage)
        {
            CheckLive();
            if (stage == Fail) return Task.FromException(new InvalidOperationException("driver failed"));
            if (stage == Hold) { PendingStage = stage; Pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); return Pending.Task; }
            return Task.CompletedTask;
        }
        public Task InitializeAsync(MediaCaptureInitializationSettings settings) { return Operation("initialize"); }
        public Task StartPreviewAsync() { return Operation("preview"); }
        public async Task<Windows.Media.VideoFrame> GetPreviewFrameAsync(Windows.Media.VideoFrame frame) { await Operation("frame"); return frame; }
        public void Dispose() { DisposeCalls++; Closed = true; if (ThrowOnDispose) throw new InvalidOperationException("driver already closed"); }
    }
}
namespace Windows.UI.Xaml.Controls
{
    public sealed class CaptureElement { public MediaCapture Source { get; set; } }
}
namespace Windows.Storage
{
    public sealed class StorageFile
    {
        public sealed class Info { public ulong Size; }
        public Task<Info> GetBasicPropertiesAsync() { return Task.FromResult(new Info()); }
        public Task<IDisposable> OpenReadAsync() { return Task.FromResult<IDisposable>(null); }
    }
}
namespace Windows.Storage.Pickers
{
    public enum PickerLocationId { PicturesLibrary }
    public sealed class FileOpenPicker
    {
        public PickerLocationId SuggestedStartLocation;
        public List<string> FileTypeFilter = new List<string>();
        public Task<Windows.Storage.StorageFile> PickSingleFileAsync() { return Task.FromResult<Windows.Storage.StorageFile>(null); }
    }
}
namespace ZXing.Common
{
    public sealed class DecodingOptions { public List<ZXing.BarcodeFormat> PossibleFormats; public bool TryHarder, TryInverted; }
}
namespace ZXing
{
    public enum BarcodeFormat { QR_CODE }
    public sealed class RGBLuminanceSource { public enum BitmapFormat { BGRA32 } }
    public sealed class Result { public string Text = "recognized"; }
    public sealed class BarcodeReaderGeneric
    {
        public static TaskCompletionSource<bool> DecodeEntered, DecodeContinue;
        public bool AutoRotate; public Common.DecodingOptions Options;
        public Result Decode(byte[] bytes, int w, int h, RGBLuminanceSource.BitmapFormat format)
        { if (DecodeEntered != null) { DecodeEntered.TrySetResult(true); DecodeContinue.Task.GetAwaiter().GetResult(); } return new Result(); }
    }
}
public static class CameraCases
{
    static int assertions;
    static void Check(bool value, string reason) { assertions++; if (!value) throw new Exception(reason); }
    static async Task Reject(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(1500));
        Check(ReferenceEquals(winner,task),"closed scanner did not complete after the driver completed");
        try { await task; } catch (OperationCanceledException) { return; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; }
        throw new Exception("closed or failed operation completed successfully");
    }
    static async Task Run()
    {
        MediaCapture.Reset();
        var closedBeforeStart = new QrCameraScanner(); var priorCamera = MediaCapture.Latest;
        closedBeforeStart.Dispose(); await Reject(closedBeforeStart.StartAsync(new CaptureElement()));
        Check(ReferenceEquals(priorCamera, MediaCapture.Latest), "a closed scanner reacquired camera hardware");
        foreach (bool ignore in new[] { false, true })
        foreach (string stage in new[] { "initialize", "configure", "preview", "frame" })
        {
            MediaCapture.Reset(); MediaCapture.Hold = stage; MediaCapture.IgnoreCancellation = ignore;
            var preview = new CaptureElement(); var scanner = new QrCameraScanner();
            Task task = scanner.StartAsync(preview);
            if (stage == "frame") { await task; task = scanner.ReadAsync(); }
            var camera = MediaCapture.Latest;
            Check(camera.PendingStage == stage,"wrong driver stage held");
            var watch = System.Diagnostics.Stopwatch.StartNew(); var stopped = scanner.StopAsync();
            Check(stopped.IsCompleted && watch.ElapsedMilliseconds < 100,"shutdown waited for a stalled driver");
            Check(camera.Closed && camera.DisposeCalls == 1,"shutdown did not close hardware exactly once");
            Check(preview.Source == null,"shutdown retained the preview capture source");
            scanner.Dispose(); await scanner.StopAsync();
            Check(camera.DisposeCalls == 1,"repeated close double disposed hardware");
            camera.Pending.TrySetResult(true); await Reject(task);
            Check(camera.AfterDisposeCalls == 0 && preview.Source == null,"late driver result touched the released camera or preview");
            Check(await scanner.ReadAsync() == null,"stopped scanner read another frame");
            Check(Windows.Media.VideoFrame.Live == 0,"cancelled read leaked its frame");
        }
        foreach (string stage in new[] { "initialize", "configure", "preview", "properties" })
        {
            MediaCapture.Reset(); MediaCapture.Fail = stage; MediaCapture.Oversized = stage == "properties";
            var scanner = new QrCameraScanner(); var preview = new CaptureElement(); await Reject(scanner.StartAsync(preview));
            Check(MediaCapture.Latest.Closed && MediaCapture.Latest.DisposeCalls == 1 && preview.Source == null,"failed startup leaked hardware or preview");
        }
        MediaCapture.Reset(); var active = new QrCameraScanner(); var surface = new CaptureElement(); await active.StartAsync(surface);
        Check(await active.ReadAsync() == "recognized","normal scan stopped decoding");
        var original = MediaCapture.Latest; await Reject(active.StartAsync(surface));
        Check(ReferenceEquals(original,MediaCapture.Latest) && !original.Closed,"repeat start replaced or closed active capture");
        var replacement = new MediaCapture(); surface.Source = replacement; await active.StopAsync();
        Check(ReferenceEquals(surface.Source,replacement) && !replacement.Closed,"old scanner cleared a newer preview owner"); replacement.Dispose();
        MediaCapture.Reset(); active = new QrCameraScanner(); surface = new CaptureElement(); await active.StartAsync(surface);
        ZXing.BarcodeReaderGeneric.DecodeEntered = new TaskCompletionSource<bool>(); ZXing.BarcodeReaderGeneric.DecodeContinue = new TaskCompletionSource<bool>();
        var read = active.ReadAsync(); await ZXing.BarcodeReaderGeneric.DecodeEntered.Task;
        active.Dispose(); ZXing.BarcodeReaderGeneric.DecodeContinue.TrySetResult(true); await Reject(read);
        Check(Windows.Media.VideoFrame.Live == 0,"late decode leaked its frame");
        ZXing.BarcodeReaderGeneric.DecodeEntered = ZXing.BarcodeReaderGeneric.DecodeContinue = null;
        MediaCapture.Reset(); active = new QrCameraScanner(); surface = new CaptureElement(); await active.StartAsync(surface);
        MediaCapture.ThrowOnDispose = true; active.Dispose(); active.Dispose();
        Check(surface.Source == null && MediaCapture.Latest.Closed,"driver close exception escaped cleanup");
        MediaCapture.Reset(); active = new QrCameraScanner(); surface = new CaptureElement(); await active.StartAsync(surface);
        var lifetime = (CancellationTokenSource)typeof(QrCameraScanner).GetField("_lifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(active);
        lifetime.Token.Register(() => { throw new InvalidOperationException("broken driver cancellation"); });
        active.Dispose(); active.Dispose();
        Check(surface.Source == null && MediaCapture.Latest.DisposeCalls == 1,"driver cancellation exception escaped cleanup");
        Console.WriteLine("PASS: camera lifecycle " + assertions + " assertions; startup/configuration/preview/frame races, late decode, failure and repeated close");
    }
    public static int Main() { try { Run().GetAwaiter().GetResult(); return 0; } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; } }
}