using System;
using System.Numerics;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Graphics.Display;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace NativeBackdropQa
{
    // Experimental DWM source. Frames stay in the compositor and are never read
    // into application memory, saved or sent anywhere.
    internal sealed class RawDesktopSource : IDisposable
    {
        [ComImport, Guid("45D64A29-A63E-4CB6-B498-5781D298CB4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICoreWindowInterop { [PreserveSig] int GetWindowHandle(out IntPtr handle); }
        [DllImport("dwmapi.dll", EntryPoint = "#163")]
        private static extern int CreateShared(IntPtr destination, IntPtr device, out IntPtr visual, out IntPtr thumbnail);
        [DllImport("dwmapi.dll", EntryPoint = "#164")]
        private static extern int UpdateShared(IntPtr thumbnail, IntPtr include, uint includeCount, [In] IntPtr[] exclude, uint excludeCount, ref Rect source, ref Size destination, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionData data);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice3(IntPtr renderingDevice, ref Guid iid, out IntPtr device);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

        private IntPtr _thumbnail;
        private IntPtr _destinationWindow;
        private readonly IntPtr _core, _frame;
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AddNativeVisual(IntPtr owner, IntPtr visual, int above, IntPtr reference);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateNativeVisual(IntPtr device, out IntPtr visual);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CommitNativeDevice(IntPtr device);
        private readonly Visual _position;
        private readonly ContainerVisual _container;
        private readonly FrameworkElement _element;
        private readonly DispatcherTimer _timer;
        private IntPtr[] _exclude;
        private Rect _lastSource;
        private IntPtr _lastFrame;
        private Vector3 _lastOffset;
        private float _lastScale;
        private Vector2 _lastSize;
        private CompositionVisualSurface _surface;
        internal CompositionSurfaceBrush Brush { get; private set; }

        internal RawDesktopSource(FrameworkElement element)
        {
            _element = element;
            Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)Window.Current.CoreWindow).GetWindowHandle(out _core));
            _frame = GetAncestor(_core, 2);
            var compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
            IntPtr unknown = IntPtr.Zero, device = IntPtr.Zero, sourceDevice = IntPtr.Zero, nativeVisual = IntPtr.Zero;
            string stage = "start";
            try
            {
                unknown = Marshal.GetIUnknownForObject(compositor);
                Guid deviceId = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
                Check(Marshal.QueryInterface(unknown, ref deviceId, out device), "query-desktop-device");
                // A UWP CoreWindow is not a normal desktop DWM destination.
                // Probe an isolated native destination owned by this process.
                _destinationWindow = CreateWindowEx(0x00200080, "STATIC", "CXRAI.RawBackdrop.Source", 0x90000000, -10000, -10000, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                IntPtr exclusion = Marshal.AllocHGlobal(4);
                bool localPolicy;
                try
                {
                    Marshal.WriteInt32(exclusion, 1);
                    var policy = new CompositionData { Attribute = 13, Data = exclusion, Size = 4 };
                    localPolicy = SetWindowCompositionAttribute(_destinationWindow, ref policy);
                    File.AppendAllText(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "raw-probe.log"), "local-destination-policy=" + localPolicy + "\n");
                }
                finally { Marshal.FreeHGlobal(exclusion); }
                string policyToken = Guid.NewGuid().ToString("N");
                string local = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                File.WriteAllText(Path.Combine(local, "raw-policy.txt"), _destinationWindow.ToInt64() + "\n" + policyToken);
                for (int i = 0; !localPolicy && i < 50; i++)
                {
                    string ready = Path.Combine(local, "raw-policy-ready.txt");
                    if (File.Exists(ready) && File.ReadAllText(ready) == policyToken) break;
                    System.Threading.Tasks.Task.Delay(20).GetAwaiter().GetResult();
                }
                File.AppendAllText(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "raw-probe.log"), "native-destination=" + _destinationWindow + "; error=" + Marshal.GetLastWin32Error() + "\n");
                int created = CreateShared(_destinationWindow == IntPtr.Zero ? _frame : _destinationWindow, device, out nativeVisual, out _thumbnail);
                if (created < 0) created = CreateShared(_frame, device, out nativeVisual, out _thumbnail);
                Check(created, "create-raw-desktop");
                File.AppendAllText(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "raw-probe.log"),
                    "create=" + created.ToString("X8") + "; multi-window-id=" + _thumbnail + "\n");
                stage = "attach-read-only-dwm-visual";
                _container = compositor.CreateContainerVisual();
                _container.Clip = compositor.CreateInsetClip();
                _position = CreateContainer(device, nativeVisual);
                stage = "insert-native-container";
                _container.Children.InsertAtBottom(_position);
                stage = "attach-xaml-container";
                _surface = compositor.CreateVisualSurface();
                _surface.SourceVisual = _container;
                Brush = compositor.CreateSurfaceBrush(_surface);
                stage = "update-desktop";
                var commit = Marshal.GetDelegateForFunctionPointer<CommitNativeDevice>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(device), 3 * IntPtr.Size));
                Check(commit(device), "commit-native-device");
                DwmFlush();
                Refresh();
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (sender, args) =>
                {
                    try { Refresh(); }
                    catch { Dispose(); }
                };
                _timer.Start();
            }
            catch (Exception error)
            {
                Dispose();
                throw new COMException(stage + ": " + error.Message, error.HResult);
            }
            finally
            {
                if (nativeVisual != IntPtr.Zero) Marshal.Release(nativeVisual);
                if (sourceDevice != IntPtr.Zero) Marshal.Release(sourceDevice);
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (unknown != IntPtr.Zero) Marshal.Release(unknown);
            }
        }

        private void SetExcluded(bool excluded)
        {
            IntPtr pointer = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(pointer, excluded ? 1 : 0);
                var data = new CompositionData { Attribute = 13, Data = pointer, Size = 4 };
                bool core = SetWindowCompositionAttribute(_core, ref data);
                bool frame = SetWindowCompositionAttribute(_frame, ref data);
                File.AppendAllText(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "raw-probe.log"), "exclude-live-preview=" + excluded + "; applied=" + core + "/" + frame + "\n");
            }
            finally { Marshal.FreeHGlobal(pointer); }
        }

        private static Visual CreateContainer(IntPtr device, IntPtr nativeVisual)
        {
            IntPtr owner = IntPtr.Zero, projection = IntPtr.Zero;
            try
            {
                var create = Marshal.GetDelegateForFunctionPointer<CreateNativeVisual>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(device), 6 * IntPtr.Size));
                Check(create(device, out owner), "create-native-container");
                IntPtr table = Marshal.ReadIntPtr(owner);
                var add = Marshal.GetDelegateForFunctionPointer<AddNativeVisual>(Marshal.ReadIntPtr(table, 16 * IntPtr.Size));
                Check(add(owner, nativeVisual, 0, IntPtr.Zero), "add-native-child");
                Guid visualId = new Guid("117E202D-A859-4C89-873B-C2AA566788E3");
                Check(Marshal.QueryInterface(owner, ref visualId, out projection), "project-native-container");
                return (Visual)Marshal.GetObjectForIUnknown(projection);
            }
            finally
            {
                if (owner != IntPtr.Zero) Marshal.Release(owner);
                if (projection != IntPtr.Zero) Marshal.Release(projection);
            }
        }

        private static void Check(int result, string stage)
        {
            if (result < 0) throw new COMException(stage + ": 0x" + result.ToString("X8"), result);
        }

        private void Refresh()
        {
            var source = new Rect();
            var size = new Size { Width = GetSystemMetrics(0), Height = GetSystemMetrics(1) };
            source.Right = source.Left + size.Width;
            source.Bottom = source.Top + size.Height;
            IntPtr frame = GetAncestor(_core, 2);
            if (_exclude == null || _lastFrame != frame || _lastSource.Right != source.Right || _lastSource.Bottom != source.Bottom)
            {
                _exclude = new[] { frame, _destinationWindow };
                Check(UpdateShared(_thumbnail, IntPtr.Zero, 0, _exclude, (uint)_exclude.Length, ref source, ref size, 1), "configure-shared-desktop");
                _lastFrame = frame;
                _lastSource = source;
            }
            var origin = new Point();
            if (!ClientToScreen(_core, ref origin)) throw new InvalidOperationException("QA window coordinates unavailable");
            float scale = (float)DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
            Vector3 offset = new Vector3((source.Left - origin.X) / scale, (source.Top - origin.Y) / scale, 0);
            Vector2 bounds = new Vector2((float)_element.ActualWidth, (float)_element.ActualHeight);
            if (scale != _lastScale) { _position.Scale = new Vector3(1 / scale, 1 / scale, 1); _lastScale = scale; }
            if (offset != _lastOffset) { _position.Offset = offset; _lastOffset = offset; }
            if (bounds != _lastSize) { _container.Size = bounds; _surface.SourceSize = bounds; _lastSize = bounds; }
        }

        public void Dispose()
        {
            _timer?.Stop();
            ElementCompositionPreview.SetElementChildVisual(_element, null);
            Brush?.Dispose();
            _surface?.Dispose();
            try { _container?.Dispose(); } catch (UnauthorizedAccessException) { }
            // DWM owns the native visual's lifetime. Closing its WinRT projection
            // is prohibited even when the thumbnail registration belongs to us.
            // A shared multi-window visual ID must not be passed to the public
            // thumbnail APIs. DWM releases it with its composition visual/window.
            _thumbnail = IntPtr.Zero;
            if (_destinationWindow != IntPtr.Zero) { DestroyWindow(_destinationWindow); _destinationWindow = IntPtr.Zero; }
        }
    }
}
