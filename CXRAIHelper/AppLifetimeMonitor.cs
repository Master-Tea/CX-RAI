using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace CXRAIHelper
{
    internal static class AppLifetimeMonitor
    {
        private static Timer _timer;
        private static FileSystemWatcher _watcher;
        private static int _generation, _exitSignalled;
        private static DateTime _startedUtc, _lastValidUtc;
        private static bool _attached, _resident;
        private static long _window;
        private static DateTime _lastRemoteWakeUtc;
        private static DateTime _lastResidentCheckUtc;

        // Kept as a two-argument entry point for diagnostics/tests.
        public static void Start(string bridgeDirectory, Action exit)
        {
            Start(bridgeDirectory, exit, null);
        }

        public static void Start(string bridgeDirectory, Action exit, Action<bool, long, int> setResident)
        { Start(bridgeDirectory, exit, setResident, null); }

        public static void Start(string bridgeDirectory, Action exit, Action<bool, long, int> setResident, Func<bool> keepRemote)
        { Start(bridgeDirectory, exit, setResident, keepRemote, null); }

        public static void Start(string bridgeDirectory, Action exit, Action<bool, long, int> setResident, Func<bool> keepRemote, Action wakeForRemote)
        {
            Action ownerEnded = exit;
            Stop();
            int generation = Volatile.Read(ref _generation);
            _startedUtc = _lastValidUtc = DateTime.UtcNow;
            _attached = _resident = false;
            _window = 0;
            _lastRemoteWakeUtc = DateTime.MinValue;
            _lastResidentCheckUtc = DateTime.MinValue;
            _exitSignalled = 0;
            Action checkLease = () =>
            {
                try
                {
                    DateTime now = DateTime.UtcNow;
                    string json = CommandEngine.ReadFileWithRetry(Path.Combine(bridgeDirectory, "app-lifetime.json"), 2);
                    int pid = CommandEngine.ReadJsonInt(json, "pid");
                    DateTime published;
                    bool validTime = DateTime.TryParse(CommandEngine.ReadJsonField(json, "time"), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out published);
                    if (pid <= 0 || !validTime)
                    {
                        if (now - _lastValidUtc > TimeSpan.FromSeconds(_attached ? 60 : 30)) SignalExit(ownerEnded, generation, keepRemote);
                        return;
                    }
                    bool closed = CommandEngine.ReadJsonBool(json, "closed");
                    bool resident = CommandEngine.ReadJsonBool(json, "resident");
                    // Autostart may initially see the previous run's closed lease.
                    if (closed && !_attached && published.ToUniversalTime() < _startedUtc && now - _startedUtc < TimeSpan.FromSeconds(10)) return;
                    if (closed) { SignalExit(ownerEnded, generation, null); return; }
                    try
                    {
                        using (Process owner = Process.GetProcessById(pid))
                        {
                            if (owner.HasExited || owner.ProcessName != "CX RAI" ||
                                LeaseMustExit(closed, resident, published.ToUniversalTime(), now, owner.StartTime.ToUniversalTime()))
                            { SignalExit(ownerEnded, generation, keepRemote); return; }
                        }
                    }
                    catch (ArgumentException) { SignalExit(ownerEnded, generation, keepRemote); return; }
                    catch (InvalidOperationException) { SignalExit(ownerEnded, generation, keepRemote); return; }
                    _attached = true;
                    _lastValidUtc = now;
                    long window = CommandEngine.ReadJsonLong(json, "window");
                    // Explorer can recreate the hosted frame/tab after the short close
                    // animation retries, or after Explorer restarts. Reconcile while
                    // resident as well as on the initial lease transition.
                    if (resident != _resident || window != _window || resident && now - _lastResidentCheckUtc >= TimeSpan.FromSeconds(5))
                    {
                        _resident = resident;
                        _window = window;
                        _lastResidentCheckUtc = now;
                        if (generation == Volatile.Read(ref _generation)) setResident?.Invoke(resident, window, pid);
                    }
                    // UWP may claim a task while hidden before the helper's next heartbeat.
                    // A fresh local attention flag still wakes the UI; it grants no execution permission.
                    if (!closed && now - published.ToUniversalTime() < TimeSpan.FromSeconds(15) &&
                        CommandEngine.ReadJsonBool(json, "remoteAttention") && keepRemote != null && keepRemote() &&
                        wakeForRemote != null && now - _lastRemoteWakeUtc > TimeSpan.FromSeconds(30))
                    { _lastRemoteWakeUtc = now; wakeForRemote(); }
                }
                catch
                {
                    // A permanently unreadable lease cannot retain an orphan tray indefinitely.
                    if (DateTime.UtcNow - _lastValidUtc > TimeSpan.FromSeconds(60)) SignalExit(ownerEnded, generation, keepRemote);
                }
            };
            int checking = 0, pending = 0;
            Action requestCheck = () =>
            {
                if (generation != Volatile.Read(ref _generation)) return;
                Interlocked.Exchange(ref pending, 1);
                if (Interlocked.CompareExchange(ref checking, 1, 0) != 0) return;
                do
                {
                    Volatile.Write(ref pending, 0);
                    try { if (generation == Volatile.Read(ref _generation)) checkLease(); }
                    finally { Volatile.Write(ref checking, 0); }
                }
                while (generation == Volatile.Read(ref _generation) && Volatile.Read(ref pending) != 0 &&
                    Interlocked.CompareExchange(ref checking, 1, 0) == 0);
            };
            // Closing/reopening must not wait for the next one-second health poll.
            // The UWP publisher atomically renames a temporary file over this lease.
            try
            {
                _watcher = new FileSystemWatcher(bridgeDirectory, "app-lifetime.json")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                _watcher.Created += (sender, args) => requestCheck();
                _watcher.Changed += (sender, args) => requestCheck();
                _watcher.Renamed += (sender, args) => requestCheck();
                _watcher.Error += (sender, args) => requestCheck();
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                _watcher?.Dispose();
                _watcher = null;
            }
            _timer = new Timer(_ => requestCheck(), null, 0, 1000);
        }

        internal static bool LeaseMustExit(bool closed, bool resident, DateTime publishedUtc, DateTime nowUtc, DateTime ownerStartedUtc)
        {
            if (closed || ownerStartedUtc > publishedUtc || publishedUtc > nowUtc.AddSeconds(5)) return true;
            // PID liveness alone does not prove a suspended UWP can translate selections.
            return resident && nowUtc - publishedUtc > TimeSpan.FromSeconds(60);
        }

        private static void SignalExit(Action exit, int generation, Func<bool> keepRemote)
        {
            if (keepRemote != null && keepRemote()) return;
            if (generation == Volatile.Read(ref _generation) && Interlocked.Exchange(ref _exitSignalled, 1) == 0) exit();
        }

        public static void Stop()
        {
            Interlocked.Increment(ref _generation);
            _timer?.Dispose();
            _timer = null;
            _watcher?.Dispose();
            _watcher = null;
        }
    }
}
