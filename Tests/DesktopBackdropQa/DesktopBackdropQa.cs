using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BackdropBridge;

// Independent desktop probe: all desktop pixels stay in DWM/DirectComposition.
// This test has no capture, file-content access, networking or production hooks.
internal sealed class DesktopBackdropQa : Form
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { internal int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Clip { internal float Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct AttributeData { internal int Attribute; internal IntPtr Data; internal IntPtr Size; }
    [StructLayout(LayoutKind.Sequential)] private struct ColorMatrix
    {
        internal float M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34;
        internal float M41, M42, M43, M44, M51, M52, M53, M54;
    }
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, IntPtr context);
    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice3(IntPtr rendering, ref Guid iid, out IntPtr device);
    [DllImport("dwmapi.dll", EntryPoint = "#163")] private static extern int CreateShared(IntPtr destination, IntPtr device, out IntPtr visual, out IntPtr thumbnail);
    [DllImport("dwmapi.dll", EntryPoint = "#164")] private static extern int UpdateShared(IntPtr thumbnail, IntPtr include, uint includeCount, [In] IntPtr[] exclude, uint excludeCount, ref Rect source, ref NativeSize destination, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(IntPtr window, ref AttributeData data);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NoArgs(IntPtr owner);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateObject(IntPtr owner, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTarget(IntPtr owner, IntPtr window, int topmost, out IntPtr target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetObject(IntPtr owner, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddVisual(IntPtr owner, IntPtr visual, int above, IntPtr reference);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetFloat(IntPtr owner, float value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetInt(IntPtr owner, int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetClip(IntPtr owner, ref Clip value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetInput(IntPtr owner, uint index, IntPtr input, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetMatrix(IntPtr owner, ref ColorMatrix matrix);

    private static readonly string LogPath = Application.ExecutablePath + ".log";
    private readonly TrackBar _blur = new TrackBar { Minimum = 0, Maximum = 99, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly TrackBar _transparency = new TrackBar { Minimum = 0, Maximum = 100, Value = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly TrackBar _dimming = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly Label _status = new Label { AutoSize = false, Dock = DockStyle.Fill, Height = 65 };
    private readonly Timer _positionTimer = new Timer { Interval = 16 };
    private readonly Form _controlsWindow;
    private readonly bool _probe;
    private readonly string _bridgeDirectory, _bridgeRequest;
    private readonly int _receiverPid;
    private readonly IntPtr _receiverWindow, _receiverFrame;
    private BackdropFramePublisher _publisher;
    private IntPtr _d3d, _context, _dxgi, _desktopDevice, _effectDevice, _target, _root, _position, _raw, _blurEffect, _colorEffect, _thumbnail;
    private bool _ready;
    private Rect _source;
    private NativeSize _destination;
    private Rectangle _previousBounds;

    private DesktopBackdropQa(bool probe, string bridgeDirectory)
    {
        _probe = probe;
        Text = "CX RAI - Clear live backdrop test";
        Font = new Font("Microsoft YaHei UI", 10);
        ForeColor = Color.WhiteSmoke;
        BackColor = Color.FromArgb(28, 28, 28);
        ClientSize = new System.Drawing.Size(780, 600);
        MinimumSize = new System.Drawing.Size(660, 480);
        StartPosition = FormStartPosition.CenterScreen;
        var controls = new TableLayoutPanel { Dock = DockStyle.Top, Height = 280, Padding = new Padding(16), ColumnCount = 2, RowCount = 5, BackColor = BackColor };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var title = new Label { Text = "Raw live desktop / GPU Gaussian", AutoSize = true, Font = new Font(Font.FontFamily, 16), Margin = new Padding(0, 0, 0, 12) };
        controls.Controls.Add(title, 0, 0);
        controls.SetColumnSpan(title, 2);
        controls.Controls.Add(new Label { Text = "Blur (0 = clear)", AutoSize = true }, 0, 1);
        controls.Controls.Add(_blur, 1, 1);
        controls.Controls.Add(new Label { Text = "Transparency", AutoSize = true }, 0, 2);
        controls.Controls.Add(_transparency, 1, 2);
        controls.Controls.Add(new Label { Text = "Dimming", AutoSize = true }, 0, 3);
        controls.Controls.Add(_dimming, 1, 3);
        controls.Controls.Add(_status, 0, 4);
        controls.SetColumnSpan(_status, 2);
        // GDI controls need their own redirected surface. The preview window
        // deliberately has no redirection bitmap so DWM can compose its pixels.
        _controlsWindow = new Form { Text = "CX RAI - Live backdrop controls", FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, BackColor = BackColor,
            ForeColor = ForeColor, Font = Font, ClientSize = new System.Drawing.Size(780, 280) };
        _controlsWindow.Controls.Add(controls);
        _blur.ValueChanged += delegate { ApplyAppearance(); };
        _transparency.ValueChanged += delegate { ApplyAppearance(); };
        _dimming.ValueChanged += delegate { ApplyAppearance(); };
        _positionTimer.Tick += delegate { if (_bridgeDirectory != null || Bounds != _previousBounds) UpdatePosition(); };
        if (bridgeDirectory != null)
        {
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "CXRAI.NativeBackdrop.QA_9vr0qvqrx116p", "LocalState");
            if (!string.Equals(Path.GetFullPath(bridgeDirectory), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected QA bridge directory");
            string[] request = File.ReadAllLines(Path.Combine(bridgeDirectory, "bridge-target.txt"));
            Guid token;
            if (request.Length != 3 || !Guid.TryParse(request[0], out token)) throw new InvalidOperationException("Invalid bridge request");
            _bridgeDirectory = bridgeDirectory; _bridgeRequest = request[0];
            _receiverPid = int.Parse(request[1], System.Globalization.CultureInfo.InvariantCulture);
            _receiverWindow = new IntPtr(long.Parse(request[2], System.Globalization.CultureInfo.InvariantCulture));
            uint owner;
            GetWindowThreadProcessId(_receiverWindow, out owner);
            if (owner != _receiverPid) throw new InvalidOperationException("Receiver HWND does not belong to the QA process");
            _receiverFrame = GetAncestor(_receiverWindow, 2);
            Rect receiver;
            if (!GetClientRect(_receiverWindow, out receiver)) throw new InvalidOperationException("Receiver bounds unavailable");
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            ClientSize = new System.Drawing.Size(receiver.Right, receiver.Bottom);
            Location = new System.Drawing.Point(-16000, -16000);
        }
        Shown += delegate
        {
            try
            {
                if (_bridgeDirectory == null) { _controlsWindow.Show(this); PositionControls(); }
                InitialiseBackdrop();
                if (_ready && _bridgeDirectory != null) _publisher = new BackdropFramePublisher(_d3d, _context, Handle, _receiverPid, _bridgeRequest, _bridgeDirectory);
            }
            catch (Exception error) { Log(error.ToString()); _status.Text = error.Message; }
            if (_probe) { var close = new Timer { Interval = 1200 }; close.Tick += delegate { close.Stop(); Close(); }; close.Start(); }
        };
    }

    protected override CreateParams CreateParams
    {
        get { var value = base.CreateParams; value.ExStyle |= 0x00200000; return value; } // WS_EX_NOREDIRECTIONBITMAP
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override bool ShowWithoutActivation { get { return _bridgeDirectory != null; } }

    private static T Method<T>(IntPtr owner, int slot) where T : class
    {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(owner), slot * IntPtr.Size), typeof(T));
    }

    private static void Log(string text) { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff ") + text + Environment.NewLine); }
    private static void Check(int result, string stage)
    {
        Log(stage + "=0x" + result.ToString("X8"));
        if (result < 0) throw new COMException(stage + " failed (0x" + result.ToString("X8") + ")", result);
    }

    private void InitialiseBackdrop()
    {
        Check(Gpu.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _d3d, IntPtr.Zero, out _context), "d3d-device");
        var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Check(Marshal.QueryInterface(_d3d, ref dxgiId, out _dxgi), "dxgi-device");
        var desktopId = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
        Check(DCompositionCreateDevice3(_dxgi, ref desktopId, out _desktopDevice), "desktop-device");
        var effectId = new Guid("0987CB06-F916-48BF-8D35-CE7641781BD9");
        Check(Marshal.QueryInterface(_desktopDevice, ref effectId, out _effectDevice), "effect-device");
        Check(Method<CreateTarget>(_desktopDevice, 24)(_desktopDevice, Handle, 0, out _target), "window-target");
        Check(Method<CreateObject>(_desktopDevice, 6)(_desktopDevice, out _root), "root-visual");
        Check(Method<CreateObject>(_desktopDevice, 6)(_desktopDevice, out _position), "position-visual");
        Check(Method<AddVisual>(_root, 16)(_root, _position, 0, IntPtr.Zero), "add-position");
        Check(Method<SetObject>(_target, 3)(_target, _root), "set-root");
        IntPtr excluded = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(excluded, 1);
            var data = new AttributeData { Attribute = 13, Data = excluded, Size = new IntPtr(4) };
            Log("exclude-self=" + SetWindowCompositionAttribute(Handle, ref data));
        }
        finally { Marshal.FreeHGlobal(excluded); }
        Check(CreateShared(Handle, _desktopDevice, out _raw, out _thumbnail), "create-live-desktop");
        // This is a multi-window visual ID, not a public DWM thumbnail handle.
        // Passing it to thumbnail query/unregister APIs can crash modern DWM.
        Log("multi-window-id=" + _thumbnail);
        Check(Method<AddVisual>(_position, 16)(_position, _raw, 0, IntPtr.Zero), "add-raw-desktop");
        Check(Method<NoArgs>(_desktopDevice, 3)(_desktopDevice), "commit-source");
        _source = new Rect { Left = GetSystemMetrics(76), Top = GetSystemMetrics(77) };
        _destination = new NativeSize { Width = GetSystemMetrics(78), Height = GetSystemMetrics(79) };
        _source.Right = _source.Left + _destination.Width;
        _source.Bottom = _source.Top + _destination.Height;
        var excludedWindows = _bridgeDirectory == null ? new[] { Handle, _controlsWindow.Handle } : new[] { Handle, _receiverFrame };
        Check(UpdateShared(_thumbnail, IntPtr.Zero, 0, excludedWindows, (uint)excludedWindows.Length, ref _source, ref _destination, 1), "update-live-desktop");
        Check(Method<CreateObject>(_effectDevice, 24)(_effectDevice, out _blurEffect), "gaussian-effect");
        Check(Method<SetInt>(_blurEffect, 6)(_blurEffect, 1), "blur-border");
        Check(Method<CreateObject>(_effectDevice, 26)(_effectDevice, out _colorEffect), "color-effect");
        Check(Method<SetInput>(_colorEffect, 3)(_colorEffect, 0, _blurEffect, 0), "color-input");
        Check(Method<SetObject>(_root, 10)(_root, _colorEffect), "root-effect");
        _ready = true;
        ApplyAppearance();
        UpdatePosition();
        _positionTimer.Start();
        if (_ready) Log("READY");
    }

    private void UpdatePosition()
    {
        if (!_ready) return;
        try
        {
            var origin = new Point();
            if (!ClientToScreen(_bridgeDirectory == null ? Handle : _receiverWindow, ref origin)) return;
            if (_bridgeDirectory == null) PositionControls();
            else SetWindowPos(Handle, GetAncestor(_receiverWindow, 2), origin.X, origin.Y, ClientSize.Width, ClientSize.Height, 0x210);
            var clip = new Clip { Right = ClientSize.Width, Bottom = ClientSize.Height };
            Marshal.ThrowExceptionForHR(Method<SetClip>(_root, 14)(_root, ref clip));
            Marshal.ThrowExceptionForHR(Method<SetFloat>(_position, 4)(_position, _source.Left - origin.X));
            Marshal.ThrowExceptionForHR(Method<SetFloat>(_position, 6)(_position, _source.Top - origin.Y));
            Marshal.ThrowExceptionForHR(Method<NoArgs>(_desktopDevice, 3)(_desktopDevice));
            _previousBounds = Bounds;
        }
        catch (Exception error) { Log(error.ToString()); _ready = false; _status.Text = error.Message; }
    }

    private void PositionControls()
    {
        var origin = PointToScreen(System.Drawing.Point.Empty);
        _controlsWindow.SetBounds(origin.X, origin.Y, ClientSize.Width, 280);
    }

    private void ApplyAppearance()
    {
        if (!_ready) return;
        try
        {
            Check(Method<SetFloat>(_blurEffect, 5)(_blurEffect, _blur.Value), "set-blur");
            float transparency = _transparency.Value / 100f, shade = 1 - _dimming.Value / 100f;
            var matrix = new ColorMatrix { M11 = transparency * shade, M22 = transparency * shade, M33 = transparency * shade, M44 = 1,
                M51 = .12f * (1 - transparency) * shade, M52 = .12f * (1 - transparency) * shade, M53 = .12f * (1 - transparency) * shade };
            Check(Method<SetMatrix>(_colorEffect, 4)(_colorEffect, ref matrix), "set-color-matrix");
            Check(Method<NoArgs>(_desktopDevice, 3)(_desktopDevice), "commit-appearance");
            _status.Text = "Blur " + _blur.Value + " | Transparency " + _transparency.Value + "% | Dimming " + _dimming.Value + "%\nClear view: 0 / 100% / 0%. Drag all three sliders continuously.";
        }
        catch (Exception error) { Log(error.ToString()); _status.Text = error.Message; }
    }

    protected override void Dispose(bool disposing)
    {
        _ready = false;
        _publisher?.Dispose();
        if (disposing) { _positionTimer.Dispose(); _controlsWindow.Dispose(); }
        _thumbnail = IntPtr.Zero;
        foreach (var pointer in new[] { _target, _root, _position, _raw, _blurEffect, _colorEffect, _effectDevice, _desktopDevice, _dxgi, _context, _d3d })
            if (pointer != IntPtr.Zero) Marshal.Release(pointer);
        _target = _root = _position = _raw = _blurEffect = _colorEffect = _effectDevice = _desktopDevice = _dxgi = _context = _d3d = IntPtr.Zero;
        base.Dispose(disposing);
    }

    [STAThread] private static void Main(string[] args)
    {
        File.WriteAllText(LogPath, "Desktop live backdrop probe " + Environment.OSVersion + Environment.NewLine);
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        if (Array.IndexOf(args, "--policy") >= 0)
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "CXRAI.NativeBackdrop.QA_9vr0qvqrx116p", "LocalState");
            string last = null;
            var policyTimer = new Timer { Interval = 30 };
            policyTimer.Tick += delegate
            {
                try
                {
                    string path = Path.Combine(directory, "raw-policy.txt");
                    if (!File.Exists(path)) return;
                    string text = File.ReadAllText(path);
                    if (text == last) return;
                    string[] fields = text.Split('\n');
                    var window = new IntPtr(long.Parse(fields[0]));
                    uint pid; GetWindowThreadProcessId(window, out pid);
                    string owner = System.Diagnostics.Process.GetProcessById((int)pid).MainModule.FileName;
                    if (!owner.StartsWith(Path.GetFullPath(Path.Combine(Application.StartupPath, "../native-backdrop-qa/")), StringComparison.OrdinalIgnoreCase)) return;
                    IntPtr flag = Marshal.AllocHGlobal(4);
                    try
                    {
                        Marshal.WriteInt32(flag, 1);
                        var data = new AttributeData { Attribute = 13, Data = flag, Size = new IntPtr(4) };
                        bool result = SetWindowCompositionAttribute(window, ref data);
                        Log("raw-window-policy=" + result);
                        if (result) { File.WriteAllText(Path.Combine(directory, "raw-policy-ready.txt"), fields[1]); last = text; }
                    }
                    finally { Marshal.FreeHGlobal(flag); }
                }
                catch (Exception error) { Log("policy-error=" + error.Message); }
            };
            policyTimer.Start();
            Application.Run();
            return;
        }
        int bridge = Array.IndexOf(args, "--bridge");
        Application.Run(new DesktopBackdropQa(Array.IndexOf(args, "--probe") >= 0, bridge >= 0 && bridge + 1 < args.Length ? args[bridge + 1] : null));
    }
}
