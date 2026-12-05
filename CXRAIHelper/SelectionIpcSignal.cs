using System;
using System.IO;
using System.Threading;

namespace CXRAIHelper
{
    // File notifications wake both sides of selection IPC. Callers still check files
    // before waiting and periodically afterwards, so coalesced/lost events are harmless.
    internal sealed class SelectionIpcSignal : IDisposable
    {
        private readonly AutoResetEvent _ready = new AutoResetEvent(false);
        private readonly FileSystemWatcher _watcher;
        internal SelectionIpcSignal(string directory, string filter)
        {
            _watcher = new FileSystemWatcher(directory, filter) {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            _watcher.Created += OnChange;
            _watcher.Changed += OnChange;
            _watcher.Renamed += OnChange;
            _watcher.Error += (s, e) => Signal();
            _watcher.EnableRaisingEvents = true;
        }
        private void OnChange(object sender, FileSystemEventArgs args) { Signal(); }
        private void Signal() { try { _ready.Set(); } catch (ObjectDisposedException) { } }
        internal bool Wait(int milliseconds) { return _ready.WaitOne(milliseconds); }
        public void Dispose() { _watcher.Dispose(); _ready.Dispose(); }
    }
}
