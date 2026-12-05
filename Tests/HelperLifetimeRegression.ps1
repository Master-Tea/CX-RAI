param([string]$HelperPath = "$PSScriptRoot\..\CXRAIHelper\bin\Release\CXRAIHelper.exe")
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.CodeDom.Compiler;
using Microsoft.CSharp;
public static class HelperLifetimeRegression
{
    static int exits, lastResident, transitions;
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void ReplaceLease(string path, string json)
    {
        string staged = path + ".tmp";
        File.WriteAllText(staged, json);
        File.Replace(staged, path, null);
    }
    static void WaitForTransition(int count, string message)
    {
        var watch = Stopwatch.StartNew();
        while (Volatile.Read(ref transitions) < count && watch.ElapsedMilliseconds < 900) Thread.Sleep(10);
        Check(Volatile.Read(ref transitions) == count, message);
    }
    public static void Run(string assemblyPath)
    {
        // Exercise the actual EXE dispatch without an update ticket or an
        // installable package. Entering its normal resident path would hang or
        // return a different code instead of rejecting this runner path.
        using (var updater = Process.Start(new ProcessStartInfo(Path.GetFullPath(assemblyPath),
            "--apply-update \"" + Path.Combine(Path.GetTempPath(), "cxrai-invalid-ticket-" + Guid.NewGuid().ToString("N")) + "\"")
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }))
        {
            if (!updater.WaitForExit(5000)) { updater.Kill(); updater.WaitForExit(); throw new Exception("Invalid update runner entered the resident lifetime"); }
            Check(updater.ExitCode == 2, "Invalid update runner must reject its path before resident startup");
            Console.WriteLine("PASS: compiled update runner rejects an invalid path before tray/resident startup");
        }
        var assembly = Assembly.LoadFrom(Path.GetFullPath(assemblyPath));
        var engine = assembly.GetType("CXRAIHelper.CommandEngine", true);
        var monitor = assembly.GetType("CXRAIHelper.AppLifetimeMonitor", true);
        var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var readInt = engine.GetMethod("ReadJsonInt", flags);
        var readLong = engine.GetMethod("ReadJsonLong", flags);
        Check((int)readInt.Invoke(null, new object[] { "{\"pid\":34184}", "pid" }) == 34184, "Numeric owner PID was lost");
        Check((long)readLong.Invoke(null, new object[] { "{\"build\":639260959792748945}", "build" }) == 639260959792748945L, "Executable timestamp was truncated");
        // Isolated synthetic owner: never manipulate an installed app/user session.
        Process owner = null;
        string directory = Path.Combine(Path.GetTempPath(), "cxrai-lifetime-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string lease = Path.Combine(directory, "app-lifetime.json");
        var start = monitor.GetMethod("Start", flags, null, new Type[] { typeof(string), typeof(Action) }, null);
        var stop = monitor.GetMethod("Stop", flags);
        Action exit = () => Interlocked.Increment(ref exits);
        try
        {
            string ownerPath = Path.Combine(directory, "CX RAI.exe");
            using (var compiler = new CSharpCodeProvider())
            {
                var options = new CompilerParameters(new string[] { "System.dll" }, ownerPath);
                options.GenerateExecutable = true;
                var result = compiler.CompileAssemblyFromSource(options, "class Owner { static void Main() { System.Threading.Thread.Sleep(120000); } }");
                Check(!result.Errors.HasErrors, "Cannot build synthetic owner");
            }
            owner = Process.Start(new ProcessStartInfo(ownerPath) { UseShellExecute = false, CreateNoWindow = true });
            Thread.Sleep(300);
            string active = "{\"pid\":" + owner.Id + ",\"closed\":false,\"resident\":false,\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}";
            File.WriteAllText(lease, active);
            start.Invoke(null, new object[] { directory, exit });
            Console.WriteLine("Testing active owner across the 30-second startup grace...");
            Thread.Sleep(32000);
            Check(Volatile.Read(ref exits) == 0, "Helper exited while its app owner was alive");
            File.WriteAllText(lease, active.Replace("false", "true"));
            Thread.Sleep(1800);
            Check(Volatile.Read(ref exits) > 0, "Closed app lease did not terminate helper");
            stop.Invoke(null, null);
            Interlocked.Exchange(ref exits, 0);
            File.WriteAllText(lease, "{\"pid\":2147483647,\"closed\":false,\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}");
            start.Invoke(null, new object[] { directory, exit });
            Thread.Sleep(1800);
            Check(Volatile.Read(ref exits) > 0, "Missing owner did not terminate helper");
            stop.Invoke(null, null);
            Interlocked.Exchange(ref exits, 0);
            File.WriteAllText(lease, active.Replace("\"resident\":false", "\"resident\":true"));
            var startResident = monitor.GetMethod("Start", flags, null,
                new Type[] { typeof(string), typeof(Action), typeof(Action<bool, long, int>) }, null);
            Action<bool, long, int> transition = (resident, window, pid) =>
            {
                Check(pid == owner.Id, "Window transition changed owner identity");
                Interlocked.Exchange(ref lastResident, resident ? 1 : 0);
                Interlocked.Increment(ref transitions);
            };
            startResident.Invoke(null, new object[] { directory, exit, transition });
            Thread.Sleep(1800);
            Check(Volatile.Read(ref exits) == 0 && Volatile.Read(ref lastResident) == 1, "A fresh resident owner must remain serviced and request hiding");
            // Disable health polling: atomic UWP-style replacement must wake the actual watcher.
            ((Timer)monitor.GetField("_timer", flags).GetValue(null)).Change(Timeout.Infinite, Timeout.Infinite);
            ReplaceLease(lease, active);
            WaitForTransition(2, "Reopen waited for health polling instead of a lease notification");
            Check(Volatile.Read(ref exits) == 0 && Volatile.Read(ref lastResident) == 0, "Reopening must clear residency without terminating the worker");
            ReplaceLease(lease, active.Replace("\"resident\":false", "\"resident\":true"));
            WaitForTransition(3, "Close waited for health polling instead of a lease notification");
            Check(Volatile.Read(ref lastResident) == 1 && Volatile.Read(ref transitions) == 3, "A second close must hide again exactly once");
            ((Timer)monitor.GetField("_timer", flags).GetValue(null)).Change(0, 1000);
            Thread.Sleep(5700);
            Check(Volatile.Read(ref transitions) >= 4 && Volatile.Read(ref lastResident) == 1, "Resident shell cleanup must reconcile after the initial close retries, without a new lease transition");
            owner.Kill(); owner.WaitForExit();
            Thread.Sleep(1800);
            Check(Volatile.Read(ref exits) == 1, "Resident flag must not survive an abrupt owner crash (exit exactly once)");
            stop.Invoke(null, null);
            Interlocked.Exchange(ref exits, 0);
            string independent = active.Replace("\"resident\":false", "\"resident\":true");
            var startIndependent = monitor.GetMethod("Start", flags, null,
                new Type[] { typeof(string), typeof(Action), typeof(Action<bool, long, int>), typeof(Func<bool>) }, null);
            bool desktopKeep = true;
            Func<bool> authorizedDesktop = () => desktopKeep;
            File.WriteAllText(lease, independent);
            startIndependent.Invoke(null, new object[] { directory, exit, null, authorizedDesktop });
            Thread.Sleep(1300);
            Check(Volatile.Read(ref exits) == 0, "Independent resident helper must survive UWP process exit");
            monitor.GetField("_lastValidUtc", flags).SetValue(null, DateTime.UtcNow.AddMinutes(-2));
            File.WriteAllText(lease, "{}");
            Thread.Sleep(1300);
            Check(Volatile.Read(ref exits) == 0, "Lease write/read jitter must not terminate an independent resident helper");
            ReplaceLease(lease, "{\"pid\":" + owner.Id + ",\"closed\":true,\"time\":\"" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\"}");
            Thread.Sleep(1300);
            Check(Volatile.Read(ref exits) == 1, "Explicit app exit must override independent residency exactly once");
            stop.Invoke(null, null);
            Interlocked.Exchange(ref exits, 0);
            desktopKeep = false;
            File.WriteAllText(lease, independent);
            startIndependent.Invoke(null, new object[] { directory, exit, null, authorizedDesktop });
            Thread.Sleep(1300);
            Check(Volatile.Read(ref exits) == 1, "Keep-running opt-out must not retain a helper after its owner exits");
            Console.WriteLine("PASS: numeric PID/build, active owner, closed lease, absent owner, resident close/reopen/close, abrupt crash, one-shot exit");
            Console.WriteLine("PASS: independent helper survives UWP exit and lease jitter; explicit exit and keep-running opt-out still terminate it");
        }
        finally
        {
            stop.Invoke(null, null);
            if (owner != null) { if (!owner.HasExited) { owner.Kill(); owner.WaitForExit(); } owner.Dispose(); }
            File.Delete(lease);
            File.Delete(Path.Combine(directory, "CX RAI.exe"));
            Directory.Delete(directory);
        }
    }
}
'@
[HelperLifetimeRegression]::Run($HelperPath)
