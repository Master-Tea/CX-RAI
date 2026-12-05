using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Foundation.Metadata;
using Windows.Graphics.Display;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using CompositionTarget = Windows.UI.Xaml.Media.CompositionTarget;

namespace CX_RAI.Services
{
    // DWM owns and continuously updates the pixels. Only geometry is maintained
    // here; recreating the multi-window source every frame causes black flashes.
    internal sealed class LiveDesktopBackdrop : IDisposable
    {
        internal static bool IsSupported => DeviceCompatibilityService.IsWindows11 &&
            ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "CreateVisualSurface");

        [ComImport, System.Runtime.InteropServices.Guid("45D64A29-A63E-4CB6-B498-5781D298CB4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICoreWindowInterop { [PreserveSig] int GetWindowHandle(out IntPtr handle); }
        [DllImport("dwmapi.dll", EntryPoint = "#163")]
        private static extern int CreateShared(IntPtr destination, IntPtr device, out IntPtr visual, out IntPtr thumbnail);
        [DllImport("dwmapi.dll", EntryPoint = "#164")]
        private static extern int UpdateShared(IntPtr thumbnail, IntPtr include, uint includeCount, [In] IntPtr[] exclude, uint excludeCount, ref Rect source, ref Size destination, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionData data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public IntPtr Data; public IntPtr Size; }
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddNativeVisual(IntPtr owner, IntPtr visual, int above, IntPtr reference);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateNativeVisual(IntPtr device, out IntPtr visual);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CommitNativeDevice(IntPtr device);

        private readonly Window _window;
        private readonly FrameworkElement _element;
        private readonly IntPtr _core;
        private IntPtr _destination, _thumbnail, _lastFrame;
        private ContainerVisual _container;
        private Visual _position;
        private CompositionVisualSurface _surface;
        private Rect _lastSource;
        private Vector3 _lastOffset;
        private Vector2 _lastSize;
        private float _lastScale;
        private bool _configured, _rendering, _disposed;
        internal CompositionSurfaceBrush Brush { get; private set; }

        internal LiveDesktopBackdrop(Compositor compositor, FrameworkElement element)
        {
            _window = Window.Current;
            _element = element;
            Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)_window.CoreWindow).GetWindowHandle(out _core));
            IntPtr unknown = IntPtr.Zero, device = IntPtr.Zero, visual = IntPtr.Zero;
            try
            {
                unknown = Marshal.GetIUnknownForObject(compositor);
                Guid deviceId = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref deviceId, out device));
                _destination = CreateWindowEx(0x08200080, "STATIC", "CXRAI.LiveBackdrop.Source", 0x98000000,
                    -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (_destination == IntPtr.Zero) throw new COMException("Cannot create backdrop destination", Marshal.GetHRForLastWin32Error());
                // The destination must be excluded from live preview before DWM
                // accepts a multi-window source. Never modify the actual app HWND.
                IntPtr enabled = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    Marshal.WriteInt32(enabled, 1);
                    var data = new CompositionData { Attribute = 13, Data = enabled, Size = new IntPtr(sizeof(int)) };
                    if (!SetWindowCompositionAttribute(_destination, ref data))
                        throw new COMException("Cannot configure backdrop destination", unchecked((int)0x80004005));
                }
                finally { Marshal.FreeHGlobal(enabled); }
                Marshal.ThrowExceptionForHR(CreateShared(_destination, device, out visual, out _thumbnail));
                _container = compositor.CreateContainerVisual();
                _container.Clip = compositor.CreateInsetClip();
                _position = CreateContainer(device, visual);
                _container.Children.InsertAtBottom(_position);
                _surface = compositor.CreateVisualSurface();
                _surface.SourceVisual = _container;
                Brush = compositor.CreateSurfaceBrush(_surface);
                Marshal.ThrowExceptionForHR(Method<CommitNativeDevice>(device, 3)(device));
                RefreshGeometry();
                _window.VisibilityChanged += Window_VisibilityChanged;
                _window.Closed += Window_Closed;
                SetRendering(_window.Visible);
            }
            catch { Dispose(); throw; }
            finally
            {
                if (visual != IntPtr.Zero) Marshal.Release(visual);
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (unknown != IntPtr.Zero) Marshal.Release(unknown);
            }
        }

        private static T Method<T>(IntPtr owner, int slot) where T : class
        {
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(owner), slot * IntPtr.Size));
        }

        private static Visual CreateContainer(IntPtr device, IntPtr source)
        {
            IntPtr owner = IntPtr.Zero, projection = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(Method<CreateNativeVisual>(device, 6)(device, out owner));
                Marshal.ThrowExceptionForHR(Method<AddNativeVisual>(owner, 16)(owner, source, 0, IntPtr.Zero));
                Guid visualId = new Guid("117E202D-A859-4C89-873B-C2AA566788E3");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(owner, ref visualId, out projection));
                return (Visual)Marshal.GetObjectForIUnknown(projection);
            }
            finally
            {
                if (projection != IntPtr.Zero) Marshal.Release(projection);
                if (owner != IntPtr.Zero) Marshal.Release(owner);
            }
        }

        private void RefreshGeometry()
        {
            var source = new Rect { Left = GetSystemMetrics(76), Top = GetSystemMetrics(77) };
            var size = new Size { Width = GetSystemMetrics(78), Height = GetSystemMetrics(79) };
            source.Right = source.Left + size.Width;
            source.Bottom = source.Top + size.Height;
            IntPtr frame = GetAncestor(_core, 2);
            if (!_configured || frame != _lastFrame || source.Left != _lastSource.Left || source.Top != _lastSource.Top ||
                source.Right != _lastSource.Right || source.Bottom != _lastSource.Bottom)
            {
                var exclude = new[] { frame, _destination };
                Marshal.ThrowExceptionForHR(UpdateShared(_thumbnail, IntPtr.Zero, 0, exclude, (uint)exclude.Length, ref source, ref size, 1));
                _configured = true;
                _lastFrame = frame;
                _lastSource = source;
            }
            var origin = new Point();
            if (!ClientToScreen(_core, ref origin)) return;
            float scale = (float)DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            var offset = new Vector3((source.Left - origin.X) / scale, (source.Top - origin.Y) / scale, 0);
            var bounds = new Vector2((float)Math.Max(1, _element.ActualWidth), (float)Math.Max(1, _element.ActualHeight));
            if (_lastScale != scale) { _position.Scale = new Vector3(1 / scale, 1 / scale, 1); _lastScale = scale; }
            if (_lastOffset != offset) { _position.Offset = offset; _lastOffset = offset; }
            if (_lastSize != bounds) { _container.Size = bounds; _surface.SourceSize = bounds; _lastSize = bounds; }
        }

        private void Rendering(object sender, object args)
        {
            if (_disposed) return;
            try { RefreshGeometry(); }
            catch (Exception error)
            {
                SetRendering(false);
                DiagnosticLog.Write("material", "live-backdrop-refresh-failed", 0, error.HResult);
            }
        }

        private void SetRendering(bool enabled)
        {
            if (enabled == _rendering) return;
            _rendering = enabled;
            if (enabled) CompositionTarget.Rendering += Rendering;
            else CompositionTarget.Rendering -= Rendering;
        }

        private void Window_VisibilityChanged(object sender, Windows.UI.Core.VisibilityChangedEventArgs args)
        {
            if (!_disposed) SetRendering(args.Visible);
        }
        private void Window_Closed(object sender, Windows.UI.Core.CoreWindowEventArgs args) { Dispose(); }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SetRendering(false);
            _window.VisibilityChanged -= Window_VisibilityChanged;
            _window.Closed -= Window_Closed;
            Brush?.Dispose();
            _surface?.Dispose();
            _container?.Children.RemoveAll();
            _position?.Dispose();
            _container?.Dispose();
            // This ID is not a public DwmRegisterThumbnail handle. Its lifetime
            // belongs to the native visual and destination, not DwmUnregisterThumbnail.
            _thumbnail = IntPtr.Zero;
            if (_destination != IntPtr.Zero) { DestroyWindow(_destination); _destination = IntPtr.Zero; }
        }
    }
}
