using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CXRAIHelper
{
    // Only an actual result window opts into the main application's group.
    internal static class HelperTaskbarIdentity
    {
        internal static string BackgroundId(string packageFamilyName)
        {
            if (string.IsNullOrWhiteSpace(packageFamilyName)) throw new ArgumentException("Package identity required");
            return "CXRAI.Helper." + packageFamilyName;
        }

        internal static void Initialize(string packageFamilyName)
        {
            Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(BackgroundId(packageFamilyName)));
        }

        internal static bool SetResultWindow(IntPtr window, string packageFamilyName)
        {
            return SetWindowIdentity(window, packageFamilyName, packageFamilyName + "!App");
        }

        internal static bool SetBackgroundWindow(IntPtr window, string packageFamilyName)
        {
            if (string.IsNullOrWhiteSpace(packageFamilyName)) return false;
            return SetWindowIdentity(window, packageFamilyName, BackgroundId(packageFamilyName));
        }

        private static bool SetWindowIdentity(IntPtr window, string packageFamilyName, string appId)
        {
            uint owner;
            if (window == IntPtr.Zero || string.IsNullOrWhiteSpace(packageFamilyName) ||
                GetWindowThreadProcessId(window, out owner) == 0 || owner != (uint)Process.GetCurrentProcess().Id) return false;
            IPropertyStore store = null;
            var value = new PropVariant();
            try
            {
                Guid contract = typeof(IPropertyStore).GUID;
                Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref contract, out store));
                var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
                value.Type = 31; // VT_LPWSTR
                value.Text = Marshal.StringToCoTaskMemUni(appId);
                Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value));
                Marshal.ThrowExceptionForHR(store.Commit());
                return true;
            }
            catch { return false; }
            finally
            {
                if (value.Text != IntPtr.Zero) PropVariantClear(ref value);
                if (store != null) Marshal.ReleaseComObject(store);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { internal Guid Format; internal uint Id; }
        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant { internal ushort Type, Reserved1, Reserved2, Reserved3; internal IntPtr Text; internal int Padding; }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid contract, out IPropertyStore store);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint owner);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    }
}
