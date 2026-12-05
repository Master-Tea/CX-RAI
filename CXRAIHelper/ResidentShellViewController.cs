using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CXRAIHelper
{
    // An immersive app view has its own Shell switcher registration. Hiding its
    // HWNDs and deleting their taskbar tabs does not change that registration.
    internal static class ResidentShellViewController
    {
        internal interface IShellView : IDisposable
        {
            string AppId { get; }
            IntPtr ThumbnailWindow { get; }
            int Visibility { get; }
            void SetCloaked(bool cloaked);
            int ShowInSwitchers { get; set; }
        }

        private sealed class SavedView
        {
            internal uint Owner;
            internal IntPtr Marker;
            internal int ShowInSwitchers;
            internal bool CloakApplied;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<IntPtr, SavedView> Saved = new Dictionary<IntPtr, SavedView>();
        private static readonly string MarkerName = "CXRAI.ResidentView." + Guid.NewGuid().ToString("N");
        private static int _serial;

        internal static IntPtr GetHostWindow(IntPtr core, uint owner, string appId)
        {
            try
            {
                if (!OwnedWindow(core, owner) || string.IsNullOrEmpty(appId)) return IntPtr.Zero;
                using (var view = OpenNativeView(core))
                {
                    if (view == null || view.AppId != appId) return IntPtr.Zero;
                    IntPtr host = view.ThumbnailWindow;
                    var name = new System.Text.StringBuilder(64);
                    GetClassName(host, name, name.Capacity);
                    // Windows can detach CoreWindow after restore; the exact Shell
                    // view still identifies its frame without searching by app group.
                    return IsWindow(host) && name.ToString() == "ApplicationFrameWindow" ? host : IntPtr.Zero;
                }
            }
            catch { return IntPtr.Zero; }
        }

        internal static bool SetVisible(IntPtr core, uint owner, IntPtr host, uint hostOwner, string appId, bool visible)
        {
            return SetVisible(core, owner, host, hostOwner, appId, visible, OpenNativeView);
        }

        // The factory isolates Shell COM availability; the native identity checks
        // and saved-state controller are shared with the executable regression.
        internal static bool SetVisible(IntPtr core, uint owner, IntPtr host, uint hostOwner,
            string appId, bool visible, Func<IntPtr, IShellView> openView)
        {
            lock (Gate)
            {
                try
                {
                    PruneDestroyedWindows();
                    if (string.IsNullOrEmpty(appId) || !OwnedWindow(core, owner) || !OwnedWindow(host, hostOwner)) return false;
                    SavedView saved;
                    bool tracked = Saved.TryGetValue(core, out saved) && saved.Owner == owner && GetProp(core, MarkerName) == saved.Marker;
                    if (visible && !tracked) return false;
                    using (IShellView view = openView(core))
                    {
                        // Never select by AUMID: a pet or conversation window can
                        // share it. Only this exact content/frame pair is allowed.
                        if (view == null || !string.Equals(view.AppId, appId, StringComparison.Ordinal) ||
                            (view.ThumbnailWindow != core && view.ThumbnailWindow != host)) return false;
                        if (!visible && !tracked)
                        {
                            saved = new SavedView { Owner = owner, Marker = new IntPtr(++_serial), ShowInSwitchers = view.ShowInSwitchers };
                            if (!SetProp(core, MarkerName, saved.Marker)) return false;
                            Saved[core] = saved;
                        }
                        if (!visible)
                        {
                            view.ShowInSwitchers = 0;
                            // SW_HIDE and ShowInSwitchers=0 alone leave immersive
                            // Shell visibility at 1, maintaining a phantom running
                            // taskbar view. Own only the default cloak we apply;
                            // never clear an existing/virtual-desktop cloak.
                            if (view.Visibility != 0)
                            {
                                saved.CloakApplied = true;
                                view.SetCloaked(true);
                            }
                            if (view.Visibility != 0) return false;
                        }
                        else
                        {
                            if (saved.CloakApplied) view.SetCloaked(false);
                            view.ShowInSwitchers = saved.ShowInSwitchers;
                        }
                        if (view.ShowInSwitchers != (visible ? saved.ShowInSwitchers : 0)) return false;
                        if (visible)
                        {
                            RemoveProp(core, MarkerName);
                            Saved.Remove(core);
                        }
                        return true;
                    }
                }
                catch
                {
                    // These Shell interfaces are optional and versioned by IID.
                    // Explorer restart / unavailable interface keeps the existing
                    // HWND and ITaskbarList cleanup operational for the next retry.
                    return false;
                }
            }
        }

        private static bool OwnedWindow(IntPtr window, uint owner)
        {
            uint actual;
            return window != IntPtr.Zero && owner != 0 && IsWindow(window) &&
                GetWindowThreadProcessId(window, out actual) != 0 && actual == owner;
        }

        private static void PruneDestroyedWindows()
        {
            var stale = new List<IntPtr>();
            foreach (var pair in Saved)
                if (!OwnedWindow(pair.Key, pair.Value.Owner) || GetProp(pair.Key, MarkerName) != pair.Value.Marker) stale.Add(pair.Key);
            foreach (IntPtr window in stale) Saved.Remove(window);
        }

        private static IShellView OpenNativeView(IntPtr window)
        {
            object shell = null, collection = null;
            IApplicationView view = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
                Guid service = typeof(IApplicationViewCollection).GUID;
                Guid contract = service;
                Marshal.ThrowExceptionForHR(((IServiceProvider)shell).QueryService(ref service, ref contract, out collection));
                Marshal.ThrowExceptionForHR(((IApplicationViewCollection)collection).GetViewForHwnd(window, out view));
                var result = new NativeView(view);
                view = null;
                return result;
            }
            finally
            {
                if (view != null) Marshal.ReleaseComObject(view);
                if (collection != null) Marshal.ReleaseComObject(collection);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        private sealed class NativeView : IShellView
        {
            private IApplicationView _view;
            internal NativeView(IApplicationView view) { _view = view; }
            public string AppId { get { string id; Marshal.ThrowExceptionForHR(_view.GetAppUserModelId(out id)); return id; } }
            public IntPtr ThumbnailWindow { get { IntPtr window; Marshal.ThrowExceptionForHR(_view.GetThumbnailWindow(out window)); return window; } }
            public int Visibility { get { int flag; Marshal.ThrowExceptionForHR(_view.GetVisibility(out flag)); return flag; } }
            public void SetCloaked(bool cloaked)
            {
                // AVCT_DEFAULT is separate from AVCT_VIRTUAL_DESKTOP (2).
                Marshal.ThrowExceptionForHR(_view.SetCloak(1, cloaked ? 1 : 0));
            }
            public int ShowInSwitchers
            {
                get { int flag; Marshal.ThrowExceptionForHR(_view.GetShowInSwitchers(out flag)); return flag; }
                set { Marshal.ThrowExceptionForHR(_view.SetShowInSwitchers(value)); }
            }
            public void Dispose() { if (_view != null) Marshal.ReleaseComObject(_view); _view = null; }
        }

        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int length);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint owner);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string name);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid contract, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationViewCollection
        {
            [PreserveSig] int GetViews(out IntPtr views);
            [PreserveSig] int GetViewsByZOrder(out IntPtr views);
            [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr views);
            [PreserveSig] int GetViewForHwnd(IntPtr window, out IApplicationView view);
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }

        // IInspectable contributes six base slots. Keep the complete vtable
        // prefix, including unused slots, before Get/SetShowInSwitchers.
        [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        private interface IApplicationView
        {
            [PreserveSig] int SetFocus();
            [PreserveSig] int SwitchTo();
            [PreserveSig] int TryInvokeBack(IntPtr callback);
            [PreserveSig] int GetThumbnailWindow(out IntPtr window);
            [PreserveSig] int GetMonitor(out IntPtr monitor);
            [PreserveSig] int GetVisibility(out int visibility);
            [PreserveSig] int SetCloak(int type, int flags);
            [PreserveSig] int GetPosition(ref Guid contract, out IntPtr position);
            [PreserveSig] int SetPosition(ref IntPtr position);
            [PreserveSig] int InsertAfterWindow(IntPtr window);
            [PreserveSig] int GetExtendedFramePosition(out Rect rect);
            [PreserveSig] int GetAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int SetAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int IsEqualByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out int equal);
            [PreserveSig] int GetViewState(out uint state);
            [PreserveSig] int SetViewState(uint state);
            [PreserveSig] int GetNeediness(out int neediness);
            [PreserveSig] int GetLastActivationTimestamp(out ulong timestamp);
            [PreserveSig] int SetLastActivationTimestamp(ulong timestamp);
            [PreserveSig] int GetVirtualDesktopId(out Guid desktop);
            [PreserveSig] int SetVirtualDesktopId(ref Guid desktop);
            [PreserveSig] int GetShowInSwitchers(out int shown);
            [PreserveSig] int SetShowInSwitchers(int shown);
        }
    }
}
