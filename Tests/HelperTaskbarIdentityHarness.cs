using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class HelperTaskbarIdentityHarness
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const string Family = "CXRAI.Taskbar.Identity.QA_123456789abcd";
    private static int checks;
    private static void Check(bool value, string description)
    {
        checks++;
        if (!value) throw new Exception(description);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var identity = assembly.GetType("CXRAIHelper.HelperTaskbarIdentity", true);
            identity.GetMethod("Initialize", Static).Invoke(null, new object[] { Family });
            IntPtr processId;
            Marshal.ThrowExceptionForHR(GetCurrentProcessExplicitAppUserModelID(out processId));
            try { Check(Marshal.PtrToStringUni(processId) == "CXRAI.Helper." + Family, "Background process must have its own identity"); }
            finally { Marshal.FreeCoTaskMem(processId); }
            var set = identity.GetMethod("SetResultWindow", Static);
            Check(!(bool)set.Invoke(null, new object[] { IntPtr.Zero, Family }), "Reject a missing HWND");
            Check(!(bool)set.Invoke(null, new object[] { new IntPtr(-1), Family }), "Reject a destroyed or invalid HWND");
            Check(!(bool)set.Invoke(null, new object[] { GetDesktopWindow(), Family }), "Reject another process's HWND");
            using (var tool = new Form { ShowInTaskbar = false })
            {
                Check(string.IsNullOrEmpty(ReadWindowId(tool.Handle)), "Background message/tool windows must not explicitly join the main group");
                Check(!(bool)set.Invoke(null, new object[] { tool.Handle, "" }), "Reject a missing package identity");
            }

            // Instantiate the actual production form. This verifies its native
            // OnHandleCreated hook, including WinForms handle recreation, not a
            // substitute test form. No hooks, tray, network, or app are started.
            var program = assembly.GetType("CXRAIHelper.Program", true);
            program.GetField("_bridgeDirectory", Static).SetValue(null,
                Path.Combine(Path.GetTempPath(), "Packages", Family, "LocalCache", "CommandBridge"));
            foreach (var backgroundType in new[] { "CXRAIHelper.DesktopPet+PetForm", "CXRAIHelper.PetBubbleForm" })
            {
                using (var pet = (Form)Activator.CreateInstance(assembly.GetType(backgroundType, true), true))
                {
                    Check(ReadWindowId(pet.Handle) == "CXRAI.Helper." + Family, "Packaged pet HWND must explicitly leave the package application group");
                    typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(pet, null);
                    Check(ReadWindowId(pet.Handle) == "CXRAI.Helper." + Family, "Recreated pet HWND lost its background identity");
                }
            }
            var resultType = assembly.GetType("CXRAIHelper.SelectionResultForm", true);
            using (var result = (Form)Activator.CreateInstance(resultType, true))
            {
                Check(result.ShowInTaskbar, "Actual result windows retain their taskbar buttons");
                Check(ReadWindowId(result.Handle) == Family + "!App", "Actual result HWND must opt into the main application group");
                typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(result, null);
                Check(ReadWindowId(result.Handle) == Family + "!App", "Recreated result HWND must reapply the per-window identity");
            }
            Console.WriteLine("PASS: " + checks + " native production Helper process/window identity assertions; no installed app or tray changed");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static string ReadWindowId(IntPtr window)
    {
        Store store;
        Guid contract = typeof(Store).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(window, ref contract, out store));
        var value = new Variant();
        try
        {
            var key = new Key { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out value));
            return value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null;
        }
        finally { PropVariantClear(ref value); Marshal.ReleaseComObject(store); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Key { internal Guid Format; internal uint Id; }
    [StructLayout(LayoutKind.Sequential)] private struct Variant { internal ushort Type, Reserved1, Reserved2, Reserved3; internal IntPtr Text; internal int Padding; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Store
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out Key key);
        [PreserveSig] int GetValue(ref Key key, out Variant value);
        [PreserveSig] int SetValue(ref Key key, ref Variant value);
        [PreserveSig] int Commit();
    }
    [DllImport("shell32.dll")] private static extern int GetCurrentProcessExplicitAppUserModelID(out IntPtr appId);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid contract, out Store store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
}
