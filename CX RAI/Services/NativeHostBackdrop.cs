using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;

namespace CX_RAI.Services
{
    internal static class NativeHostBackdrop
    {
        [ComImport, Guid("45D64A29-A63E-4CB6-B498-5781D298CB4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICoreWindowInterop { [PreserveSig] int GetWindowHandle(out IntPtr handle); }
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        private static readonly ConditionalWeakTable<Window, State> States = new ConditionalWeakTable<Window, State>();

        internal static Task<bool> EnsureEnabledAsync(bool refresh = false)
        {
            // Older Windows and Mobile retain their existing compositor path.
            if (!DeviceCompatibilityService.IsWindows11 || !CommandBridgeService.IsSupported) return Task.FromResult(true);
            var window = Window.Current;
            if (window == null) return Task.FromResult(false);
            var state = States.GetValue(window, ignored => new State());
            if (!state.Subscribed)
            {
                state.Subscribed = true;
                window.Activated += Window_Activated;
                window.Closed += Window_Closed;
            }
            if (state.Closed) return Task.FromResult(false);
            IntPtr core;
            Marshal.ThrowExceptionForHR(((ICoreWindowInterop)(object)window.CoreWindow).GetWindowHandle(out core));
            IntPtr frame = GetAncestor(core, 2);
            bool system = MaterialEffectService.IsSystemTransparencyEnabled;
            if (state.Pending != null && state.Frame == frame && state.System == system &&
                (!state.Pending.IsCompleted || !refresh && state.Pending.Status == TaskStatus.RanToCompletion && state.Pending.Result)) return state.Pending;
            state.Frame = frame;
            state.System = system;
            return state.Pending = EnableAsync(core);
        }

        private static async Task<bool> EnableAsync(IntPtr core)
        {
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    DiagnosticLog.Write("material", "native-enable-started");
                    var result = await CommandBridgeService.Instance.EnableNativeBackdropAsync(core.ToInt64().ToString(CultureInfo.InvariantCulture), timeout.Token);
                    DiagnosticLog.Write("material", result.Success ? "native-enable-completed" : "native-backdrop-enable-failed", 0, result.Success ? 0 : -1);
                    return result.Success;
                }
            }
            catch (Exception error)
            {
                DiagnosticLog.Write("material", "native-backdrop-enable-failed", 0, error.HResult);
                return false;
            }
        }

        private static async void Window_Activated(object sender, Windows.UI.Core.WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == Windows.UI.Core.CoreWindowActivationState.Deactivated) return;
            try { await EnsureEnabledAsync(); }
            catch (Exception error) { DiagnosticLog.Write("material", "native-backdrop-enable-failed", 0, error.HResult); }
        }

        private static void Window_Closed(object sender, Windows.UI.Core.CoreWindowEventArgs args)
        {
            var window = sender as Window;
            if (window == null) return;
            State state;
            if (States.TryGetValue(window, out state)) state.Closed = true;
            window.Activated -= Window_Activated;
            window.Closed -= Window_Closed;
            States.Remove(window);
        }

        private sealed class State
        {
            internal bool Subscribed, Closed, System;
            internal IntPtr Frame;
            internal Task<bool> Pending;
        }
    }
}
