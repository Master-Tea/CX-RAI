using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using CXRAIHelper;

internal static class ResidentShellViewHarness
{
    private const string AppId = "CXRAI.ResidentShell.QA";
    private static int assertions;
    private static readonly uint Owner = (uint)Process.GetCurrentProcess().Id;
    private sealed class View : ResidentShellViewController.IShellView
    {
        internal string Id = ResidentShellViewHarness.AppId;
        internal IntPtr Thumbnail;
        internal int Flag = 1, Writes, Disposals;
        internal int VisibleFlag = 1, CloakWrites;
        internal bool FailSet, FailCloak;
        public string AppId { get { return Id; } }
        public IntPtr ThumbnailWindow { get { return Thumbnail; } }
        public int Visibility { get { return VisibleFlag; } }
        public void SetCloaked(bool cloaked) { if (FailCloak) throw new COMException("Cloak failed"); VisibleFlag = cloaked ? 0 : 1; CloakWrites++; }
        public int ShowInSwitchers { get { return Flag; } set { if (FailSet) throw new COMException("Explorer restarted"); Flag = value; Writes++; } }
        public void Dispose() { Disposals++; }
    }
    private sealed class Window : Form
    {
        internal Window() { StartPosition = FormStartPosition.Manual; Location = new Point(-30000, -30000); Size = new Size(320, 180); Text = AppId; }
        protected override bool ShowWithoutActivation { get { return true; } }
    }
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    private static bool Set(IntPtr core, IntPtr host, View view, bool visible)
    { return ResidentShellViewController.SetVisible(core, Owner, host, Owner, AppId, visible, _ => view); }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            SetCurrentProcessExplicitAppUserModelID(AppId);
            Application.EnableVisualStyles();
            using (var core = new Window())
            using (var host = new Window())
            using (var sibling = new Window())
            {
                IntPtr c = core.Handle, h = host.Handle, other = sibling.Handle;
                var view = new View { Thumbnail = h };
                Check(Set(c, h, view, false) && view.Flag == 0, "Hidden HWNDs must also leave immersive Shell switchers");
                Check(view.Visibility == 0 && view.CloakWrites == 1, "The immersive Shell view must become invisible, not just leave Alt-Tab");
                Check(Set(c, h, view, false) && view.Flag == 0, "Repeated reconciliation must remain hidden");
                Check(view.Visibility == 0 && view.CloakWrites == 1, "Repeated reconciliation must not replace the saved cloak ownership");
                Check(Set(c, h, view, true) && view.Flag == 1, "Reopen must restore the original switcher flag, not the already-hidden flag");
                Check(view.Visibility == 1, "Reopen must release the default Shell cloak applied by resident close");
                int writes = view.Writes;
                Check(!Set(c, h, view, true) && view.Writes == writes, "A second restore must not change an untracked view");
                Check(view.Disposals == 3, "Every opened Shell view must release its COM wrapper");
                view.VisibleFlag = 0;
                int cloakWrites = view.CloakWrites;
                Check(Set(c, h, view, false) && Set(c, h, view, true) && view.Visibility == 0 && view.CloakWrites == cloakWrites,
                    "A view already hidden by Windows/virtual desktop must retain that cloak");
                view.VisibleFlag = 1;
                view.Flag = 0;
                Check(Set(c, h, view, false) && Set(c, h, view, true) && view.Flag == 0, "A view originally excluded from switchers must stay excluded");
                view.Flag = 1;
                view.Id = "Different.App!App";
                writes = view.Writes;
                Check(!Set(c, h, view, false) && view.Writes == writes, "An unrelated app's Shell view must be rejected");
                view.Id = AppId; view.Thumbnail = other;
                Check(!Set(c, h, view, false) && view.Writes == writes, "A sibling with the same AUMID must not be hidden");
                view.Thumbnail = h;
                Check(!ResidentShellViewController.SetVisible(c, Owner + 1, h, Owner, AppId, false, _ => view), "A reused content PID must be rejected");
                Check(!ResidentShellViewController.SetVisible(c, Owner, h, Owner + 1, AppId, false, _ => view), "A reused host PID must be rejected");
                Check(!ResidentShellViewController.SetVisible(c, Owner, h, Owner, "", false, _ => view), "An unknown package identity cannot change Shell state");
                Check(!ResidentShellViewController.SetVisible(c, Owner, h, Owner, AppId, false, _ => { throw new COMException("Interface unavailable"); }), "Missing Shell contract must fall back without throwing");
                view.FailSet = true;
                Check(!Set(c, h, view, false) && view.Flag == 1, "A Shell write failure must preserve a retryable original flag");
                view.FailSet = false;
                Check(Set(c, h, view, false) && view.Flag == 0, "The controller must recover after Explorer becomes available");
                view.FailCloak = true;
                Check(!Set(c, h, view, true) && view.Visibility == 0, "Failed Shell uncloak must preserve saved state for retry");
                view.FailCloak = false;
                view.FailSet = true;
                Check(!Set(c, h, view, true) && view.Flag == 0, "A failed Shell restore must retain its original state for retry");
                view.FailSet = false;
                var restartedView = new View { Thumbnail = h, Flag = 0 };
                Check(Set(c, h, restartedView, true) && restartedView.Flag == 1, "Explorer restart must retain the pre-close restore value");
                view = new View { Thumbnail = c };
                Check(Set(c, c, view, false) && Set(c, c, view, true) && view.Flag == 1, "Detached content windows must hide and restore their exact Shell view");
                Check(Set(c, h, new View { Thumbnail = h }, false), "Prepare window-identity reuse test");
                var marker = (string)typeof(ResidentShellViewController).GetField("MarkerName", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                RemoveProp(c, marker);
                view = new View { Thumbnail = h };
                Check(!Set(c, h, view, true) && view.Writes == 0, "A same-PID recycled HWND cannot inherit saved switcher state");
                Check(Set(c, h, view, false), "A fresh identity can establish its own close state");
                core.Dispose();
                Check(!Set(c, h, view, true), "A destroyed content window cannot restore a Shell view");
            }
            if (args.Length == 6 && args[0] == "--native") RunNativeShell(
                new IntPtr(long.Parse(args[1])), uint.Parse(args[2]), new IntPtr(long.Parse(args[3])), uint.Parse(args[4]), args[5]);
            else if (args.Length != 0) throw new Exception("Native mode requires the exact isolated UWP fixture identity and handles");
            Console.WriteLine("PASS: " + assertions + " production Shell-view identity/restore/retry assertions" + (args.Length > 0 ? "; real Shell registration verified" : ""));
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static ResidentShellViewController.IShellView OpenNative(IntPtr window)
    {
        return (ResidentShellViewController.IShellView)typeof(ResidentShellViewController)
            .GetMethod("OpenNativeView", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { window });
    }

    private static void RunNativeShell(IntPtr core, uint owner, IntPtr host, uint hostOwner, string appId)
    {
        if (!appId.StartsWith("CXRAI.NativeResident.QA_", StringComparison.Ordinal) || !appId.EndsWith("!App", StringComparison.Ordinal))
            throw new Exception("Native mode only accepts the independent UWP QA package");
        using (var original = OpenNative(core)) Check(original.AppId == appId && original.ThumbnailWindow == host && original.ShowInSwitchers == 1,
            "The isolated native UWP fixture must start with a registered Shell view");
        for (int round = 0; round < 3; round++)
        {
            try
            {
                Check(ResidentShellViewController.SetVisible(core, owner, host, hostOwner, appId, false), "Native UWP Shell close failed");
                using (var view = OpenNative(core)) {
                    Check(view.ShowInSwitchers == 0, "Native UWP switcher exclusion did not take effect");
                    Check(view.Visibility == 0, "Native UWP Shell visibility must be zero during resident close");
                }
            }
            finally { Check(ResidentShellViewController.SetVisible(core, owner, host, hostOwner, appId, true), "Native UWP Shell restore failed"); }
            using (var view = OpenNative(core)) {
                Check(view.ShowInSwitchers == 1, "Native UWP Shell restore did not restore registration");
                Check(view.Visibility == 1, "Native UWP Shell reopen must release its resident cloak");
            }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string name);
}
