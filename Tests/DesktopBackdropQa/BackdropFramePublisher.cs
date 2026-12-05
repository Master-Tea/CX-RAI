using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using BackdropBridge;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

internal sealed class BackdropFramePublisher : IDisposable
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureFactory
    {
        [PreserveSig] int CreateForWindow(IntPtr window, ref Guid iid, out IntPtr item);
        [PreserveSig] int CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr item);
    }
    [DllImport("combase.dll")] private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string value, uint length, out IntPtr result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint access, bool inherit, uint options);
    private readonly IntPtr _device, _context, _receiver;
    private readonly string _directory, _request;
    private readonly IDirect3DDevice _captureDevice;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly object _gate = new object();
    private IntPtr _texture, _mutex;
    private uint _width, _height;
    private int _generation, _frames;
    private bool _disposed;
    private static void Log(string value) { File.AppendAllText(System.Windows.Forms.Application.ExecutablePath + ".capture.log", DateTime.Now.ToString("HH:mm:ss.fff ") + value + Environment.NewLine); }

    internal BackdropFramePublisher(IntPtr device, IntPtr context, IntPtr window, int receiverPid, string request, string directory)
    {
        _device = device; _context = context; _directory = directory; _request = request;
        string receiverPath = Process.GetProcessById(receiverPid).MainModule.FileName;
        string workspace = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath), "../.."));
        string qaPrefix = Path.Combine(workspace, "artifacts", "native-backdrop-qa") + Path.DirectorySeparatorChar;
        if (!receiverPath.StartsWith(qaPrefix, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(receiverPath) != "NativeBackdropQa.exe") throw new InvalidOperationException("Unexpected GPU receiver process");
        _receiver = OpenProcess(0x40, false, receiverPid);
        if (_receiver == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        _captureDevice = Gpu.WrapDevice(device);
        var item = CreateItem(window);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        _pool.FrameArrived += FrameArrived;
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        _session.StartCapture();
        Log("capture-started " + item.Size.Width + "x" + item.Size.Height);
    }

    private static GraphicsCaptureItem CreateItem(IntPtr window)
    {
        IntPtr name, factory = IntPtr.Zero, item = IntPtr.Zero;
        const string type = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(type, (uint)type.Length, out name));
        try
        {
            var factoryId = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref factoryId, out factory));
            var itemId = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            Marshal.ThrowExceptionForHR(((ICaptureFactory)Marshal.GetObjectForIUnknown(factory)).CreateForWindow(window, ref itemId, out item));
            return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(item);
        }
        finally { WindowsDeleteString(name); if (factory != IntPtr.Zero) Marshal.Release(factory); if (item != IntPtr.Zero) Marshal.Release(item); }
    }

    private void FrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                using (var frame = sender.TryGetNextFrame())
                {
                    if (frame == null) return;
                    IntPtr source = IntPtr.Zero;
                    try
                    {
                        var iid = Gpu.TextureId;
                        Marshal.ThrowExceptionForHR(((Gpu.ISurfaceAccess)frame.Surface).GetInterface(ref iid, out source));
                        Gpu.TextureDescription description;
                        Gpu.Method<Gpu.GetDescription>(source, 10)(source, out description);
                        if (_texture == IntPtr.Zero) CreateSharedTexture(description);
                        if (description.Width != _width || description.Height != _height) return;
                        if (Gpu.Method<Gpu.AcquireTexture>(_mutex, 8)(_mutex, 0, 0) != 0) return;
                        try
                        {
                            Gpu.Method<Gpu.CopyTexture>(_context, 47)(_context, _texture, source);
                            Gpu.Method<Gpu.FlushDevice>(_context, 111)(_context);
                        }
                        finally { Marshal.ThrowExceptionForHR(Gpu.Method<Gpu.ReleaseTexture>(_mutex, 9)(_mutex, 0)); }
                        if (++_frames == 1 || _frames % 300 == 0) Log("frames=" + _frames);
                    }
                    finally { if (source != IntPtr.Zero) Marshal.Release(source); }
                }
            }
            catch (Exception error) { Log(error.ToString()); }
        }
    }

    private void CreateSharedTexture(Gpu.TextureDescription description)
    {
        description.MipLevels = description.ArraySize = description.SampleCount = 1;
        description.SampleQuality = description.Usage = description.CpuAccess = 0;
        description.BindFlags = 0x28; description.MiscFlags = 0x900;
        Marshal.ThrowExceptionForHR(Gpu.Method<Gpu.CreateTexture>(_device, 5)(_device, ref description, IntPtr.Zero, out _texture));
        _width = description.Width; _height = description.Height;
        _mutex = Gpu.Query(_texture, "9d8e1289-d7b3-465f-8126-250e349af85d");
        IntPtr resource = Gpu.Query(_texture, "30961379-4609-4a41-998e-54fe567ee0c1"), handle = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(Gpu.Method<Gpu.ShareTexture>(resource, 13)(resource, IntPtr.Zero, 0x80000001, IntPtr.Zero, out handle));
            IntPtr remote;
            if (!DuplicateHandle(new IntPtr(-1), handle, _receiver, out remote, 0, false, 2)) throw new System.ComponentModel.Win32Exception();
            string content = _request + "\n" + (++_generation) + "\n" + remote.ToInt64().ToString(CultureInfo.InvariantCulture) + "\n" + _width + "\n" + _height;
            File.WriteAllText(Path.Combine(_directory, "bridge-source.txt"), content);
            Log("shared-texture " + _width + "x" + _height);
        }
        finally { if (resource != IntPtr.Zero) Marshal.Release(resource); if (handle != IntPtr.Zero) Gpu.CloseHandle(handle); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pool.FrameArrived -= FrameArrived;
            _session.Dispose(); _pool.Dispose(); _captureDevice.Dispose();
            if (_mutex != IntPtr.Zero) Marshal.Release(_mutex);
            if (_texture != IntPtr.Zero) Marshal.Release(_texture);
            Gpu.CloseHandle(_receiver);
        }
    }
}
