using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CXRAIHelper
{
    internal static class NativeBackdropController
    {
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionData data);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder name);
        [StructLayout(LayoutKind.Sequential)] private struct AccentPolicy { public int State, Flags, Color, Animation; }
        [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public IntPtr Data; public UIntPtr Size; }

        // The bridge supplies its own package family. The request only identifies a
        // CoreWindow; it cannot select a foreign frame or arbitrary accent policy.
        internal static string Enable(string handle, string packageFamily)
        {
            long value;
            if (string.IsNullOrEmpty(packageFamily) || !long.TryParse(handle, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value <= 0 || value > uint.MaxValue)
                return "Invalid backdrop window";
            IntPtr core = IntPtr.Size == 8 ? new IntPtr(value) : new IntPtr(unchecked((int)value));
            if (!IsWindow(core) || ClassName(core) != "Windows.UI.Core.CoreWindow") return "Invalid backdrop CoreWindow";
            uint owner;
            GetWindowThreadProcessId(core, out owner);
            IntPtr process = OpenProcess(0x1000, false, owner);
            if (process == IntPtr.Zero) return "Backdrop process unavailable";
            try
            {
                uint length = 0;
                if (GetPackageFamilyName(process, ref length, null) != 122 || length == 0 || length > 1024)
                    return "Backdrop package unavailable";
                var family = new StringBuilder((int)length);
                if (GetPackageFamilyName(process, ref length, family) != 0 || !string.Equals(family.ToString(), packageFamily, StringComparison.OrdinalIgnoreCase))
                    return "Backdrop package mismatch";
                IntPtr frame = GetAncestor(core, 2);
                if (frame == IntPtr.Zero || frame == core || ClassName(frame) != "ApplicationFrameWindow")
                    return "Backdrop frame unavailable";
                uint currentOwner;
                GetWindowThreadProcessId(core, out currentOwner);
                if (currentOwner != owner || GetAncestor(core, 2) != frame) return "Backdrop window changed";

                int enabled = 1;
                int result = DwmSetWindowAttribute(frame, 17, ref enabled, sizeof(int));
                if (result < 0) return "Backdrop attribute failed: " + result.ToString(CultureInfo.InvariantCulture);
                var policy = new AccentPolicy { State = 4 }; // ACCENT_ENABLE_ACRYLICBLURBEHIND
                int size = Marshal.SizeOf(typeof(AccentPolicy));
                IntPtr memory = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(policy, memory, false);
                    var data = new CompositionData { Attribute = 19, Data = memory, Size = new UIntPtr((uint)size) };
                    return SetWindowCompositionAttribute(frame, ref data) ? null : "Backdrop accent failed: " + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
            catch (Exception error) { return "Backdrop unavailable: " + error.HResult.ToString(CultureInfo.InvariantCulture); }
            finally { CloseHandle(process); }
        }

        private static string ClassName(IntPtr window)
        {
            var name = new StringBuilder(256);
            return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : string.Empty;
        }
    }
}
