using System;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using BackdropBridge;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Storage;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace NativeBackdropQa
{
    internal sealed class SharedBackdropSource : IDisposable
    {
        private readonly FrameworkElement _element;
        private readonly string _request;
        private readonly DispatcherTimer _timer;
        private IntPtr _device, _context, _mutex, _texture;
        private CanvasDevice _canvas;
        private CanvasBitmap _bitmap;
        private CompositionGraphicsDevice _graphics;
        private CompositionDrawingSurface _surface;
        private CompositionSurfaceBrush _brush;
        private SpriteVisual _visual;
        private bool _reported;
        private int _frames;
        private bool _visible = true;

        internal SharedBackdropSource(FrameworkElement element, string request)
        {
            _element = element; _request = request;
            Marshal.ThrowExceptionForHR(Gpu.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _device, IntPtr.Zero, out _context));
            using (var direct = Gpu.WrapDevice(_device)) _canvas = CanvasDevice.CreateFromDirect3D11Device(direct);
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += Render;
            _timer.Start();
        }

        private static void Log(string text)
        {
            File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "bridge-consumer.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + text + "\n");
        }

        private void Bind()
        {
            string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "bridge-source.txt");
            if (!File.Exists(path)) return;
            string[] fields = File.ReadAllLines(path);
            if (fields.Length != 5 || fields[0] != _request) return;
            var handle = new IntPtr(long.Parse(fields[2], CultureInfo.InvariantCulture));
            int width = int.Parse(fields[3], CultureInfo.InvariantCulture), height = int.Parse(fields[4], CultureInfo.InvariantCulture);
            if (width < 1 || height < 1 || width > 16384 || height > 16384) throw new InvalidDataException("Invalid shared texture dimensions");
            IntPtr device1 = Gpu.Query(_device, "a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
            try
            {
                var id = Gpu.TextureId;
                Marshal.ThrowExceptionForHR(Gpu.Method<Gpu.OpenTexture>(device1, 48)(device1, handle, ref id, out _texture));
                Gpu.CloseHandle(handle);
            }
            finally { Marshal.Release(device1); }
            _mutex = Gpu.Query(_texture, "9d8e1289-d7b3-465f-8126-250e349af85d");
            IntPtr nativeSurface = Gpu.Query(_texture, "cafcb56c-6ac3-4889-bf47-9e23bbd260ec"), inspectable = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(Gpu.CreateDirect3D11SurfaceFromDXGISurface(nativeSurface, out inspectable));
                using (var directSurface = (IDirect3DSurface)Marshal.GetObjectForIUnknown(inspectable))
                    _bitmap = CanvasBitmap.CreateFromDirect3D11Surface(_canvas, directSurface);
            }
            finally { Marshal.Release(nativeSurface); if (inspectable != IntPtr.Zero) Marshal.Release(inspectable); }
            var compositor = ElementCompositionPreview.GetElementVisual(_element).Compositor;
            _graphics = CanvasComposition.CreateCompositionGraphicsDevice(compositor, _canvas);
            _surface = _graphics.CreateDrawingSurface(new Size(width, height), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
            _brush = compositor.CreateSurfaceBrush(_surface);
            _brush.Stretch = CompositionStretch.Fill;
            _visual = compositor.CreateSpriteVisual();
            _visual.Brush = _brush;
            _visual.Opacity = _visible ? 1 : 0;
            ElementCompositionPreview.SetElementChildVisual(_element, _visual);
            Log("shared-texture-opened " + width + "x" + height);
        }

        private void Render(object sender, object args)
        {
            try
            {
                if (!_visible) return;
                if (_bitmap == null) { Bind(); if (_bitmap == null) return; }
                if (Gpu.Method<Gpu.AcquireTexture>(_mutex, 8)(_mutex, 0, 0) != 0) return;
                try
                {
                    if (_frames == 10)
                    {
                        byte[] pixels = _bitmap.GetPixelBytes();
                        long rgb = 0, alpha = 0;
                        for (int i = 0; i < pixels.Length; i += 4) { rgb += pixels[i] + pixels[i + 1] + pixels[i + 2]; alpha += pixels[i + 3]; }
                        Log("source-pixel-totals rgb=" + rgb + "; alpha=" + alpha + "; count=" + pixels.Length / 4);
                    }
                    using (var drawing = CanvasComposition.CreateDrawingSession(_surface)) drawing.DrawImage(_bitmap);
                    Gpu.Method<Gpu.FlushDevice>(_context, 111)(_context);
                }
                finally { Marshal.ThrowExceptionForHR(Gpu.Method<Gpu.ReleaseTexture>(_mutex, 9)(_mutex, 0)); }
                _visual.Size = new Vector2((float)_element.ActualWidth, (float)_element.ActualHeight);
                if (++_frames == 1 || _frames % 300 == 0) Log("rendered-frames=" + _frames);
                _reported = false;
            }
            catch (Exception error)
            {
                if (!_reported) Log(error.ToString());
                _reported = true;
            }
        }

        internal void SetVisible(bool visible)
        {
            _visible = visible;
            if (_visual == null) return;
            _visual.Opacity = visible ? 1 : 0;
            if (visible) ElementCompositionPreview.SetElementChildVisual(_element, _visual);
        }

        public void Dispose()
        {
            _timer.Stop();
            ElementCompositionPreview.SetElementChildVisual(_element, null);
            _visual?.Dispose(); _brush?.Dispose(); _surface?.Dispose(); _graphics?.Dispose(); _bitmap?.Dispose(); _canvas?.Dispose();
            foreach (IntPtr pointer in new[] { _mutex, _texture, _context, _device }) if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            _mutex = _texture = _context = _device = IntPtr.Zero;
        }
    }
}
