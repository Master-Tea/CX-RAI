using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Storage;

namespace MicaNativeHarness.Harness
{
    // QA-only finite work lease. It requests OS permission; it never activates a window.
    internal sealed class NativeExecutionLease : IDisposable
    {
        public static NativeExecutionLease Current;
        private readonly object _sync = new object();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private ExtendedExecutionSession _session;
        private string _status = "not-requested";
        private string _failure;
        private bool _allowed, _revoked, _disposed;
        private int _backgroundEvents, _hiddenEvents, _suspendingEvents, _resumingEvents;
        public CancellationToken Token { get { return _stop.Token; } }
        public bool Valid { get { lock (_sync) return _allowed && !_revoked && _failure == null; } }
        public string Failure { get { lock (_sync) return _failure; } }

        public async Task<bool> RequestAsync()
        {
            Current = this;
            SetStatus("requesting", null);
            try
            {
                _session = new ExtendedExecutionSession {
                    Reason = ExtendedExecutionReason.Unspecified,
                    Description = "Complete finite native UWP material stress and persist QA evidence"
                };
                _session.Revoked += OnRevoked;
                ExtendedExecutionResult result = await _session.RequestExtensionAsync();
                lock (_sync)
                {
                    _allowed = result == ExtendedExecutionResult.Allowed;
                    if (!_allowed) _failure = "extended-execution-denied";
                    _status = _revoked ? "revoked" : _allowed ? "allowed" : "denied";
                }
                Persist();
                if (!Valid) ReleaseSession();
                return Valid;
            }
            catch (Exception error)
            {
                SetStatus("request-failed", "extended-execution-unavailable:" + error.GetType().Name + ":" + error.Message);
                ReleaseSession();
                return false;
            }
        }
        private void OnRevoked(object sender, ExtendedExecutionRevokedEventArgs args)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _revoked = true; _status = "revoked";
                _failure = "extended-execution-revoked:" + args.Reason;
                _stop.Cancel();
            }
            Persist();
            // The owner releases the session after cancellation/cleanup, before the run ends.
        }
        public void Lifecycle(string state)
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (state == "EnteredBackground") _backgroundEvents++;
                else if (state == "Window.Visible=False") _hiddenEvents++;
                else if (state == "Resuming") _resumingEvents++;
                else if (state.StartsWith("Suspending", StringComparison.Ordinal))
                {
                    _suspendingEvents++; _status = "os-suspending";
                    _failure = "os-suspending-paused;not-ui-deadlock";
                    _stop.Cancel();
                }
            }
            Persist();
        }
        private void SetStatus(string status, string failure)
        {
            lock (_sync) { _status = status; if (failure != null) _failure = failure; }
            Persist();
        }
        public string Json()
        {
            lock (_sync)
            {
                return "{\"reason\":\"Unspecified\",\"status\":" + MaterialMetrics.JsonString(_status) +
                    ",\"allowed\":" + (_allowed ? "true" : "false") + ",\"revoked\":" + (_revoked ? "true" : "false") +
                    ",\"valid\":" + (Valid ? "true" : "false") + ",\"failure\":" + MaterialMetrics.JsonString(_failure) +
                    ",\"background_events\":" + _backgroundEvents + ",\"hidden_events\":" + _hiddenEvents +
                    ",\"suspending_events\":" + _suspendingEvents + ",\"resuming_events\":" + _resumingEvents +
                    ",\"sweep\":" + StressRunLoop.CurrentSweep + ",\"phase\":" + MaterialMetrics.JsonString(StressRunLoop.CurrentPhase) + "}";
            }
        }
        private void Persist()
        {
            string json = Json();
            HarnessLocalLog.Stage("EXTENDED_EXECUTION " + json);
            try
            {
                string folder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "mica-native-harness");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "execution-status.json"), json);
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Execution status save failed: " + error); }
        }
        private void ReleaseSession()
        {
            var session = _session; _session = null;
            if (session != null) { session.Revoked -= OnRevoked; session.Dispose(); }
        }
        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; _status = "released"; }
            ReleaseSession(); Persist();
            if (ReferenceEquals(Current, this)) Current = null;
            _stop.Dispose();
        }
    }
}
