using System;
using System.Collections.Generic;

enum Visibility { Visible, Collapsed }
class RoutedEventArgs : EventArgs { }
class CommandBar { public Visibility Visibility = Visibility.Collapsed; public object XamlOwner; public object Parent = null; }
class CommandChildren : List<CommandBar>
{
    public new void Add(CommandBar commands) { if (commands.XamlOwner != null) throw new Exception("Commands already belong to a XAML collection."); base.Add(commands); commands.XamlOwner = this; }
    public new bool Remove(CommandBar commands) { bool removed = base.Remove(commands); if (removed) commands.XamlOwner = null; return removed; }
}
class Grid { public readonly CommandChildren Children = new CommandChildren(); }
class Frame { public object Content; }
class Window { public static Window Current = new Window(); public object Content; }
static class UiStyleService { public static bool IsMdl2 = true; }
static class DeviceCompatibilityService { public static bool UseDesktopWinUi; }
class MainPage
{
    public CommandBar Mounted;
    public bool RejectMount;
    public int MountChanges, ClearCalls, BackCalls;
    public bool SetMobilePageCommands(CommandBar commands)
    {
        if (commands.XamlOwner != null) throw new Exception("The XAML collection still owns commands even when Parent is null.");
        if (RejectMount) return false;
        if (!ReferenceEquals(Mounted, commands)) MountChanges++;
        Mounted = commands;
        commands.Visibility = Visibility.Visible;
        return true;
    }
    public void ClearMobilePageCommands(CommandBar commands)
    {
        ClearCalls++;
        if (!ReferenceEquals(Mounted, commands)) return;
        Mounted = null;
    }
    public bool TryNavigateMobilePageBack(CommandBar commands)
    {
        if (!ReferenceEquals(Mounted, commands)) return false;
        BackCalls++;
        return true;
    }
}
class FilePageProbe
{
    public bool Active = true;
    public CommandBar Mdl2FileCommands = new CommandBar();
    public Grid FileLibraryRoot = new Grid();
    private MainPage _mobileCommandsOwner;
    public FilePageProbe() { FileLibraryRoot.Children.Add(Mdl2FileCommands); }
    /*PRODUCTION_MOBILE_COMMAND_METHODS*/
    public void Open() { AttachMobilePageCommands(); }
    public void Close() { DetachMobilePageCommands(); }
    public void Load() { FileLibraryPage_Loaded(null, null); }
    public void Unload() { FileLibraryPage_Unloaded(null, null); }
    public void Back() { Mdl2FileBackButton_Click(null, null); }
}
class FileLibraryMobileCommandsHarness
{
    static int checks;
    static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    static int Main()
    {
        try
        {
            var shell = new MainPage();
            Window.Current.Content = new Frame { Content = shell };
            var desktop = new FilePageProbe();
            DeviceCompatibilityService.UseDesktopWinUi = true;
            desktop.Open(); desktop.Load(); desktop.Back();
            Check(shell.Mounted == null && shell.BackCalls == 0, "Desktop search-row commands must not mount a mobile bar.");
            Check(desktop.FileLibraryRoot.Children.Contains(desktop.Mdl2FileCommands), "Desktop isolation must leave its collapsed XAML child attached.");
            DeviceCompatibilityService.UseDesktopWinUi = false;
            var page = new FilePageProbe();
            var originalCommands = page.Mdl2FileCommands;
            Check(page.Mdl2FileCommands.Parent == null && page.Mdl2FileCommands.XamlOwner != null, "Preloaded XAML ownership must be modeled separately from Parent.");
            UiStyleService.IsMdl2 = false;
            page.Open(); Check(shell.Mounted == null, "Current desktop profile cannot claim mobile host.");
            Check(page.FileLibraryRoot.Children.Contains(originalCommands), "The Current profile must not detach its unused mobile bar.");
            UiStyleService.IsMdl2 = true;
            page.Active = false; page.Open(); Check(shell.Mounted == null, "Inactive page cannot claim mobile host.");
            page.Active = true;
            Window.Current.Content = null;
            page.Open(); Check(shell.Mounted == null, "Construction before shell activation must be harmless.");
            Check(page.FileLibraryRoot.Children.Contains(originalCommands), "Absent shell must not detach the page's original command instance.");
            Window.Current.Content = new Frame { Content = shell };
            shell.RejectMount = true;
            page.Load(); page.Back();
            Check(shell.Mounted == null && shell.BackCalls == 0, "Rejected mount must not record a command owner.");
            Check(page.FileLibraryRoot.Children.Count == 0 && ReferenceEquals(page.Mdl2FileCommands, originalCommands), "Mount must explicitly detach XAML ownership and retain the same command bar for retries.");
            shell.RejectMount = false;
            page.Load();
            Check(ReferenceEquals(shell.Mounted, page.Mdl2FileCommands), "Loaded must retry a missing/rejected navigation-time mount.");
            Check(page.Mdl2FileCommands.Visibility == Visibility.Visible, "Shell-mounted commands must become reachable.");
            page.Open(); page.Load();
            Check(shell.MountChanges == 1, "Repeated navigation/Loaded callbacks must retain the same single bar.");
            Check(page.FileLibraryRoot.Children.Count == 0 && ReferenceEquals(shell.Mounted, originalCommands), "Repeated mounting must not reinsert, clone or replace commands.");
            page.Back(); Check(shell.BackCalls == 1, "File back delegates to the current shell route, not a cleared local history.");
            var newer = new FilePageProbe();
            newer.Open(); Check(ReferenceEquals(shell.Mounted, newer.Mdl2FileCommands), "A new page owns the shared bar.");
            page.Close();
            Check(ReferenceEquals(shell.Mounted, newer.Mdl2FileCommands), "Late old-page navigation must not clear a newer bar.");
            Check(page.Mdl2FileCommands.Visibility == Visibility.Collapsed, "Leaving page must not leave its detached source bar visible.");
            int clearCalls = shell.ClearCalls;
            page.Unload(); page.Back();
            Check(shell.ClearCalls == clearCalls && shell.BackCalls == 1, "Duplicate unload/back after release must not retain the old shell.");
            newer.Unload(); Check(shell.Mounted == null, "Unloaded must release active commands even when navigation is interrupted.");
            Check(newer.Mdl2FileCommands.Visibility == Visibility.Collapsed, "Unmounted commands return to a collapsed state.");
            newer.Load(); Check(ReferenceEquals(shell.Mounted, newer.Mdl2FileCommands), "A still-active page may remount after XAML reload.");
            newer.Close(); newer.Active = false; newer.Load();
            Check(shell.Mounted == null, "A navigated-away page must not remount from a late Loaded callback.");
            Console.WriteLine("PASS: " + checks + " actual file-command lifecycle assertions; explicit XAML ownership removal with null Parent, retained instance, desktop isolation, Loaded retry, one bar, owner fences, return route and release.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
