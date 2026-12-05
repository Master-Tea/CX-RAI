using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Services
{
    // The offline QA host is enabled by the separately compiled production Helper
    // controller. Production uses NativeHostBackdrop and CommandBridgeService.
    internal static class NativeHostBackdrop
    {
        internal static Task<bool> EnsureEnabledAsync(bool refresh = false) { return Task.FromResult(true); }
    }
    public static class DeviceCompatibilityService { public static bool IsWindows11 => true; }
    public static class MaterialEffectService
    {
        public static bool IsHighContrastActive() { return new AccessibilitySettings().HighContrast; }
    }
    public static class DiagnosticLog
    {
        public static void Write(string area, string name, long value = 0, long error = 0,
            System.Collections.Generic.Dictionary<string, long> metrics = null)
        {
            File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "errors.log"), name + ": " + error + "\n");
        }
    }
}
namespace NativeBackdropQa
{
    internal static class HostWindowProbe
    {
        [ComImport, Guid("397DAFE4-B6C2-5BB9-951D-F5707DE8B7BC"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        private interface IBackdropTarget
        {
            [PreserveSig] int GetBackdrop(out IntPtr brush);
            [PreserveSig] int SetBackdrop(IntPtr brush);
        }
        internal static string SetSystemBackdrop(Windows.UI.Composition.CompositionBrush brush)
        {
            IntPtr unknown = IntPtr.Zero, pointer = IntPtr.Zero;
            try
            {
                unknown = Marshal.GetIUnknownForObject(brush);
                Guid brushId = new Guid("AB0D7608-30C0-40E9-B568-B60A6BD1FB46");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref brushId, out pointer));
                return "system-target=" + ((IBackdropTarget)(object)Window.Current).SetBackdrop(pointer);
            }
            catch (Exception error) { return "system-target-error=" + error.Message + "; " + error.HResult; }
            finally { if (pointer != IntPtr.Zero) Marshal.Release(pointer); if (unknown != IntPtr.Zero) Marshal.Release(unknown); }
        }
        [ComImport, Guid("45D64A29-A63E-4CB6-B498-5781D298CB4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICoreWindowInterop { [PreserveSig] int GetWindowHandle(out IntPtr handle); }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionData data);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        internal static void WriteBridgeRequest(string request)
        {
            IntPtr handle;
            Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)Window.Current.CoreWindow).GetWindowHandle(out handle));
            File.WriteAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "bridge-target.txt"), request + "\n" + GetCurrentProcessId() + "\n" + handle.ToInt64());
        }
        [StructLayout(LayoutKind.Sequential)] private struct AccentPolicy { public int State, Flags, Color, Animation; }
        [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }
        internal static string Enable(int state = 3)
        {
            IntPtr memory = IntPtr.Zero;
            try
            {
                IntPtr handle;
                Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)Window.Current.CoreWindow).GetWindowHandle(out handle));
                int enabled = 1;
                IntPtr frame = GetAncestor(handle, 2);
                int result = DwmSetWindowAttribute(frame, 17, ref enabled, sizeof(int));
                var policy = new AccentPolicy { State = state };
                memory = Marshal.AllocHGlobal(Marshal.SizeOf<AccentPolicy>());
                Marshal.StructureToPtr(policy, memory, false);
                var data = new CompositionData { Attribute = 19, Data = memory, Size = Marshal.SizeOf<AccentPolicy>() };
                bool coreResult = SetWindowCompositionAttribute(handle, ref data);
                bool frameResult = SetWindowCompositionAttribute(frame, ref data);
                return "Mode=" + state + "; core=" + handle + "; frame=" + frame + "; DWM=" + result + "; accent=" + coreResult + "/" + frameResult + "; error=" + Marshal.GetLastWin32Error();
            }
            catch (Exception error) { return error.GetType().Name + ":" + error.HResult; }
            finally { if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory); }
        }
        internal static string Describe()
        {
            IntPtr handle;
            Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)Window.Current.CoreWindow).GetWindowHandle(out handle));
            return "core=" + handle + "; frame=" + GetAncestor(handle, 2) + "; effects=" + new UISettings().AdvancedEffectsEnabled;
        }
    }
    public sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            Log("constructed 0.1.35");
            UnhandledException += (sender, e) => Log("unhandled " + e.Exception);
            Suspending += (sender, e) => Log("suspending");
            CoreApplication.Exiting += (sender, e) => { _shared?.Dispose(); _raw?.Dispose(); Log("exiting"); };
        }
        private static void Log(string text)
        {
            try { File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "lifecycle.log"), DateTimeOffset.Now.ToString("o") + " " + text + "\n"); }
            catch { }
        }
        private readonly Border _source = new Border { IsHitTestVisible = false };
        private readonly Border _effect = new Border { IsHitTestVisible = false };
        private Frame _frameRoot;
        private readonly TextBlock _status = new TextBlock { Foreground = new SolidColorBrush(Colors.White), TextWrapping = TextWrapping.Wrap };
        private string _mode = "system";
        private double _level = 60;
        private double _transparency = 1, _dimming;
        private string _activeMode;
        private bool _activeWallpaper;
        private int _activeKind = -1;
        private RawDesktopSource _raw;
        private ForcedBackdropBrush _liveBrush;
        private Slider _blurSlider;
        private SharedBackdropSource _shared;
        private DispatcherTimer _commands;
        private Windows.UI.Composition.CompositionBrush _systemBrush;
        private readonly string _bridgeRequest = Guid.NewGuid().ToString("N");

        private static Brush CreateNativeSource()
        {
            var source = new AcrylicBrush
            {
                BackgroundSource = AcrylicBackgroundSource.HostBackdrop,
                TintColor = Colors.Black, TintOpacity = .01,
                FallbackColor = Color.FromArgb(255, 32, 32, 32)
            };
            if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Media.AcrylicBrush", "TintLuminosityOpacity"))
                source.TintLuminosityOpacity = 0;
            return source;
        }

        private void ApplyCase()
        {
            try
            {
                bool wallpaper = _level >= 100;
                int kind = _level >= 100 ? 2 : _level >= 30 ? 1 : 0;
                if (_activeMode != _mode || _activeWallpaper != wallpaper || _activeKind != kind)
                {
                    _activeMode = null;
                    _raw?.Dispose();
                    _raw = null;
                    _shared?.SetVisible(false);
                    _source.Width = _mode == "primed" ? 1 : double.NaN;
                    _source.Height = _mode == "primed" ? 1 : double.NaN;
                    _source.HorizontalAlignment = _mode == "primed" ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
                    _source.VerticalAlignment = _mode == "primed" ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
                    _source.Background = _mode == "layered" || _mode == "primed" ? CreateNativeSource() : null;
                    if (_mode == "raw" && !wallpaper) _raw = new RawDesktopSource(_source);
                    if (_mode == "bridge" && !wallpaper)
                    {
                        if (_shared == null) _shared = new SharedBackdropSource(_source, _bridgeRequest);
                        _shared.SetVisible(true);
                    }
                    _liveBrush = _mode == "legacy" ? null : new ForcedBackdropBrush(Colors.Black, 1 - _transparency,
                        wallpaper || _mode != "layered" && _mode != "raw" && _mode != "bridge", _level, _dimming, _raw?.Brush);
                    _effect.Background = _mode == "legacy" ? CreateNativeSource() : _liveBrush;
                    if (_mode == "system")
                    {
                        _effect.Background = null;
                        _systemBrush = Window.Current.Compositor.CreateHostBackdropBrush();
                        Log(HostWindowProbe.SetSystemBackdrop(_systemBrush));
                    }
                    if (_mode == "frame")
                    {
                        _frameRoot.Background = _effect.Background;
                        _effect.Background = null;
                    }
                    else _frameRoot.Background = new SolidColorBrush(Colors.Transparent);
                    _activeMode = _mode;
                    _activeWallpaper = wallpaper;
                    _activeKind = kind;
                    Log("case=" + _mode + "; level=" + _level + "; effects-supported=" + Windows.UI.Composition.CompositionCapabilities.GetForCurrentView().AreEffectsSupported() + "; " + HostWindowProbe.Describe());
                }
                else _liveBrush?.UpdateAppearance(1 - _transparency, _level, _dimming);
                string name = _mode == "product" ? (kind == 0 ? "CX RAI · 自定义高斯 / DWM 实时合成" : kind == 1 ? "CX RAI · 原生 HostBackdrop" : "CX RAI · 壁纸云母") : _mode == "bridge" ? "UWP · 桌面辅助进程 GPU 背景桥接" : _mode == "raw" ? "新方案 · 未模糊 DWM 实时源" : _mode == "layered" ? "A · 原生实时背景 + 高斯" : _mode == "primed" ? "B · 激活实时背景 + 高斯" : _mode == "legacy" ? "旧版原生 Acrylic" : "原来的直接采样";
                _status.Text = name + "\n模糊 " + _level.ToString("0.0") + " / 100 · 透明度 " + (_transparency * 100).ToString("0") + "% · 压暗度 " + (_dimming * 100).ToString("0") + "%\n" + (wallpaper ? "100：壁纸背景" : "0–99：实时背景；三个滑杆直接更新 GPU 属性") + "\n完全清晰透视：模糊 0、透明度 100%、压暗度 0%。";
            }
            catch (Exception error)
            {
                _status.Text = "当前实验路径不可用：" + error.Message + "\n可用其他按钮继续对照。";
                Log("raw-source-error=" + error);
            }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            Log("launched 0.1.35 content=" + (Window.Current.Content != null));
            if (Window.Current.Content != null)
            {
                Window.Current.Activate();
                await ApplicationViewSwitcher.TryShowAsStandaloneAsync(ApplicationView.GetForCurrentView().Id);
                return;
            }
            ApplicationView.PreferredLaunchViewSize = new Size(820, 650);
            ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.PreferredLaunchViewSize;
            ApplicationView.GetForCurrentView().Title = "CX RAI 系统背景目标验证 0.1.35";
            ApplicationView.GetForCurrentView().SetPreferredMinSize(new Size(620, 360));
            var root = new Grid();
            root.Children.Add(_source);
            root.Children.Add(_effect);
            var controls = new StackPanel { Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Top };
            controls.Children.Add(new TextBlock { Text = "实时模糊 · 新方案对照", Foreground = new SolidColorBrush(Colors.White), FontSize = 24 });
            controls.Children.Add(new TextBlock { Text = "把视频放在窗口后，先检查模糊 0，再连续拖动三个滑杆。", Foreground = new SolidColorBrush(Colors.White), Margin = new Thickness(0, 8, 0, 0) });
            var levels = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            foreach (int level in new[] { 0, 15, 29, 30, 60, 99, 100 })
            {
                int selected = level;
                var button = new Button { Content = level.ToString(), Margin = new Thickness(0, 0, 8, 0), MinWidth = 68 };
                button.Click += (sender, e) => { _level = selected; _blurSlider.Value = selected; ApplyCase(); };
                levels.Children.Add(button);
            }
            controls.Children.Add(levels);
            var blur = new Slider { Header = "模糊程度", Minimum = 0, Maximum = 100, StepFrequency = .1, Value = _level };
            _blurSlider = blur;
            var transparency = new Slider { Header = "透明度", Minimum = 0, Maximum = 100, StepFrequency = .1, Value = 100 };
            var dimming = new Slider { Header = "压暗度", Minimum = 0, Maximum = 100, StepFrequency = .1, Value = 0 };
            blur.ValueChanged += (sender, e) => { _level = e.NewValue; ApplyCase(); };
            transparency.ValueChanged += (sender, e) => { _transparency = e.NewValue / 100; ApplyCase(); };
            dimming.ValueChanged += (sender, e) => { _dimming = e.NewValue / 100; ApplyCase(); };
            controls.Children.Add(blur);
            controls.Children.Add(transparency);
            controls.Children.Add(dimming);
            var cases = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var item in new[] { new[] { "product", "正式三段方案" }, new[] { "system", "背景目标绑定" }, new[] { "legacy", "旧版原生对照" } })
            {
                string mode = item[0];
                var button = new Button { Content = item[1], Margin = new Thickness(0, 0, 8, 0) };
                button.Click += (sender, e) => { _mode = mode; ApplyCase(); };
                cases.Children.Add(button);
            }
            controls.Children.Add(cases);
            controls.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(210, 25, 25, 25)), Padding = new Thickness(12), Margin = new Thickness(0, 16, 0, 0), Child = _status });
            root.Children.Add(controls);
            _frameRoot = new Frame { Content = root, Background = new SolidColorBrush(Colors.Transparent) };
            Log("root-built");
            Window.Current.Content = root;
            Log("content-set");
            Window.Current.Activate();
            Log("activated");
            HostWindowProbe.WriteBridgeRequest(_bridgeRequest);
            await Task.Delay(1500);
            if (args.Arguments == "--probe") _mode = "raw";
            ApplyCase();
            if (args.Arguments == "--probe")
            {
                await Task.Delay(1000);
                _raw?.Dispose();
                Exit();
                return;
            }

            string lastCommand = null;
            _commands = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _commands.Tick += (sender, e) =>
            {
                string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "case.txt");
                if (!File.Exists(path)) return;
                string command = File.ReadAllText(path).Trim();
                if (command == lastCommand) return;
                lastCommand = command;
                string[] fields = command.Split(':');
                int level;
                if (fields.Length != 2 || !new[] { "system", "frame", "product", "bridge", "raw", "layered", "primed", "legacy", "direct" }.Contains(fields[0]) || !int.TryParse(fields[1], out level) || level < 0 || level > 100) return;
                _mode = fields[0];
                _level = level;
                _blurSlider.Value = level;
                ApplyCase();
            };
            _commands.Start();
        }
    }
}
