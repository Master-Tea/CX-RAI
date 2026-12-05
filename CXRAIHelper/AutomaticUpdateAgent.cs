using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CXUpdate;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace CXRAIHelper
{
    internal static class AutomaticUpdateAgent
    {
        private static readonly object Gate = new object();
        private static Process _runner;

        internal static T Read<T>(string path)
        {
            using (var stream = File.OpenRead(path))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        internal static void Write<T>(string path, T value)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = File.Create(temporary)) new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        private static string UpdateDirectory(string bridge) { return Path.Combine(Path.GetDirectoryName(bridge), "AutomaticUpdates"); }

        private static bool Enabled(string bridge)
        {
            // No lease is not consent: a retired or never-started client must not install an update.
            string lease = CommandEngine.ReadFileWithRetry(Path.Combine(bridge, "app-lifetime.json"), 2);
            return CommandEngine.ReadJsonBool(lease, "automaticUpdates");
        }

        internal static string VerifyPending(string bridge)
        {
            try
            {
                if (!Enabled(bridge)) return "Automatic updates are disabled";
                string directory = UpdateDirectory(bridge);
                var plan = Read<UpdatePlan>(Path.Combine(directory, "pending.json"));
                var current = Package.Current.Id;
                if (plan.PackageFamilyName != current.FamilyName) return "Package family mismatch";
                var version = new Version(current.Version.Major, current.Version.Minor, current.Version.Build, current.Version.Revision);
                UpdatePackageVerifier.Verify(UpdatePackageVerifier.GetPackagePath(directory, plan), plan, version);
                Write(Path.Combine(directory, "verified.json"), plan);
                return null;
            }
            catch (Exception error) { WriteStatus(bridge, "verification-failed", error.HResult); return "The downloaded package could not be verified"; }
        }

        internal static bool TryStart(string bridge, bool explicitExit, bool windowClose = false, string expectedPlanId = null)
        {
            lock (Gate)
            {
                if (_runner != null)
                {
                    if (!_runner.HasExited) return false;
                    _runner.Dispose();
                    _runner = null;
                }
                if (!Enabled(bridge)) return false;
                try
                {
                    string directory = UpdateDirectory(bridge);
                    var plan = Read<UpdatePlan>(Path.Combine(directory, "verified.json"));
                    var pending = Read<UpdatePlan>(Path.Combine(directory, "pending.json"));
                    if (plan.Id != pending.Id || plan.Sha256 != pending.Sha256) return false;
                    string lease = CommandEngine.ReadFileWithRetry(Path.Combine(bridge, "app-lifetime.json"), 2);
                    if (CommandEngine.ReadJsonField(lease, "updatePlan") != plan.Id) return false;
                    if (windowClose && (string.IsNullOrEmpty(expectedPlanId) || plan.Id != expectedPlanId)) return false;
                    var current = Package.Current;
                    if (plan.PackageFamilyName != current.Id.FamilyName) return false;
                    if (!explicitExit)
                    {
                        bool closing = CommandEngine.ReadJsonBool(lease, "closed") || CommandEngine.ReadJsonBool(lease, "resident");
                        if ((!closing && !windowClose) || CommandEngine.ReadJsonBool(lease, "updateBusy") || RemoteDeviceMonitor.KeepAlive) return false;
                    }
                    var version = current.Id.Version;
                    var currentVersion = new Version(version.Major, version.Minor, version.Build, version.Revision);
                    if (UpdatePolicy.ParseVersion(plan.Version) <= currentVersion) return false;
                    string package = UpdatePackageVerifier.GetPackagePath(directory, plan);
                    var file = new FileInfo(package);
                    if (!file.Exists || file.Length != plan.Length) return false;
                    string runner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CXRAI", "UpdateRunner", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(runner);
                    string exe = Path.Combine(runner, "CXRAIHelper.exe");
                    File.Copy(Process.GetCurrentProcess().MainModule.FileName, exe);
                    File.Copy(package, Path.Combine(runner, plan.FileName));
                    using (var helper = Process.GetCurrentProcess())
                        Write(Path.Combine(runner, "ticket.json"), new UpdateTicket
                        {
                            Plan = plan,
                            InstalledDirectory = current.InstalledLocation.Path,
                            CurrentVersion = currentVersion.ToString(),
                            HelperPid = helper.Id,
                            HelperStartedUtcTicks = helper.StartTime.ToUniversalTime().Ticks,
                            ArmedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
                        });
                    _runner = Process.Start(new ProcessStartInfo(exe, "--apply-update \"" + Path.Combine(runner, "ticket.json") + "\"")
                    {
                        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                    });
                    if (_runner == null) return false;
                    WriteStatus(bridge, "waiting-for-exit", 0);
                    return true;
                }
                catch (Exception error) { WriteStatus(bridge, "prepare-failed", error.HResult); return false; }
            }
        }

        internal static int Apply(string ticketPath)
        {
            string runner = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            string bridge = null;
            string copiedPackage = null;
            try
            {
                string expectedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CXRAI", "UpdateRunner") + Path.DirectorySeparatorChar;
                if (!runner.StartsWith(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFullPath(ticketPath), Path.Combine(runner, "ticket.json"), StringComparison.OrdinalIgnoreCase)) return 2;
                var ticket = Read<UpdateTicket>(ticketPath);
                DateTime armed;
                if (ticket.Plan == null || ticket.Plan.PackageFamilyName != UpdatePolicy.PackageFamilyName ||
                    !DateTime.TryParse(ticket.ArmedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out armed) ||
                    DateTime.UtcNow - armed.ToUniversalTime() > TimeSpan.FromMinutes(15) || armed.ToUniversalTime() > DateTime.UtcNow.AddSeconds(5)) return 2;
                bridge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", ticket.Plan.PackageFamilyName, "LocalCache", "CommandBridge");
                var target = UpdatePolicy.ParseVersion(ticket.Plan.Version);
                using (var mutex = new Mutex(false, "Local\\CXRAI_AutomaticUpdate_" + ticket.Plan.PackageFamilyName))
                {
                    bool owned;
                    try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) return 0;
                    try
                    {
                        string packagePath = UpdatePackageVerifier.GetPackagePath(runner, ticket.Plan);
                        copiedPackage = packagePath;
                        UpdatePackageVerifier.Verify(packagePath, ticket.Plan, UpdatePolicy.ParseVersion(ticket.CurrentVersion));
                        DateTime deadline = DateTime.UtcNow.AddMinutes(2);
                        while (DateTime.UtcNow < deadline)
                        {
                            if (!Enabled(bridge)) { WriteStatus(bridge, "cancelled", 0); return 0; }
                            if (!IsStillArmed(bridge, ticket.Plan)) { WriteStatus(bridge, "cancelled", 0); return 0; }
                            if (!PackageProcessesRunning(ticket.InstalledDirectory)) break;
                            Thread.Sleep(250);
                        }
                        if (PackageProcessesRunning(ticket.InstalledDirectory)) { WriteStatus(bridge, "deferred-app-running", 0); return 1; }
                        var manager = new PackageManager();
                        var installed = manager.FindPackagesForUser(string.Empty).FirstOrDefault(item => item.Id.FamilyName == ticket.Plan.PackageFamilyName);
                        if (installed == null) throw new InvalidDataException("Installed package missing");
                        if (!string.Equals(installed.InstalledLocation.Path.TrimEnd(Path.DirectorySeparatorChar),
                            ticket.InstalledDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Installed directory changed while preparing the update");
                        var id = installed.Id.Version;
                        var installedVersion = new Version(id.Major, id.Minor, id.Build, id.Revision);
                        if (installedVersion >= target) { WriteStatus(bridge, "already-current", 0); return 0; }
                        if (!Enabled(bridge) || !IsStillArmed(bridge, ticket.Plan)) return 0;
                        // No force-shutdown flag: a newly reopened view makes deployment defer/fail safely.
                        var result = manager.AddPackageAsync(new Uri(packagePath), null, DeploymentOptions.None).AsTask().GetAwaiter().GetResult();
                        if (result.ExtendedErrorCode != null && result.ExtendedErrorCode.HResult < 0) throw result.ExtendedErrorCode;
                        installed = manager.FindPackagesForUser(string.Empty).FirstOrDefault(item => item.Id.FamilyName == ticket.Plan.PackageFamilyName);
                        if (installed == null || installed.Id.Version.Build != target.Build || installed.Id.Version.Major != target.Major ||
                            installed.Id.Version.Minor != target.Minor || installed.Id.Version.Revision != target.Revision)
                            throw new InvalidOperationException("Updated registration did not match the target version");
                        WriteStatus(bridge, "installed", 0);
                        // Exit-triggered updates stay closed. Interactive EXE installs choose launch separately.
                        return 0;
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (Exception error) { if (bridge != null) WriteStatus(bridge, "install-failed", error.HResult); return 1; }
            finally
            {
                // Keep the verified original for retry, not a second large bundle per attempt.
                if (copiedPackage != null)
                {
                    try { File.Delete(copiedPackage); File.Delete(Path.Combine(runner, "ticket.json")); } catch { }
                }
            }
        }

        private static bool PackageProcessesRunning(string installedDirectory)
        {
            string root = Path.GetFullPath(installedDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string name in new[] { "CX RAI", "CXRAIHelper", "CXRAIHelperAdmin" })
                foreach (var process in Process.GetProcessesByName(name))
                    using (process)
                    {
                        if (process.Id == Process.GetCurrentProcess().Id) continue;
                        try
                        {
                            if (!process.HasExited && Path.GetFullPath(process.MainModule.FileName).StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { return true; }
                    }
            return false;
        }

        private static bool IsStillArmed(string bridge, UpdatePlan plan)
        {
            try
            {
                var verified = Read<UpdatePlan>(Path.Combine(UpdateDirectory(bridge), "verified.json"));
                string lease = CommandEngine.ReadFileWithRetry(Path.Combine(bridge, "app-lifetime.json"), 2);
                return verified.Id == plan.Id && verified.Sha256 == plan.Sha256 &&
                    CommandEngine.ReadJsonField(lease, "updatePlan") == plan.Id;
            }
            catch { return false; }
        }

        private static void WriteStatus(string bridge, string state, int code)
        {
            try
            {
                string directory = UpdateDirectory(bridge);
                Directory.CreateDirectory(directory);
                string json = "{\"state\":\"" + state + "\",\"code\":" + code.ToString(CultureInfo.InvariantCulture) + ",\"time\":\"" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}";
                File.WriteAllText(Path.Combine(directory, "status.json"), json, Encoding.UTF8);
            }
            catch { }
        }
    }
}
