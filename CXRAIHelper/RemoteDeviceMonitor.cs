using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CXRemote;

namespace CXRAIHelper
{
    // Ordinary-user helper only. Never run the remote agent inside the elevated helper.
    internal static class RemoteDeviceMonitor
    {
        private static RemoteSnapshotStore store;
        private static CancellationTokenSource lifetime;
        private static volatile RemoteDeviceSnapshot current;
        public static bool KeepAlive
        {
            get
            {
                var identity = current;
                if (identity != null) return !store.IsBlocked(identity.Generation) && store.Exists;
                // Bound the close-vs-first-decrypt race. This grace is not an online/authorization claim.
                try
                {
                    var stamp = File.GetLastWriteTimeUtc(Path.Combine(store.DirectoryPath, RemoteSnapshotStore.FileName));
                    return store.Exists && !store.IsBlocked("") && stamp <= DateTime.UtcNow.AddSeconds(5) && DateTime.UtcNow - stamp < TimeSpan.FromSeconds(20);
                }
                catch { return false; }
            }
        }
        public static void Start(string directory, Action wake, Func<Task> refreshWake)
        {
            store = new RemoteSnapshotStore(directory);
            lifetime = new CancellationTokenSource();
            Task.Run(() => RunAsync(wake, refreshWake, lifetime.Token));
        }
        private static async Task RunAsync(Action wake, Func<Task> refreshWake, CancellationToken ct)
        {
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) })
            {
                var agent = new RemoteHeartbeatAgent(http, () => store.ReadAsync(), wake, refreshWake, () => DateTimeOffset.UtcNow);
                DateTimeOffset next = DateTimeOffset.MinValue;
                int failures = 0;
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        var snapshot = await store.ReadAsync();
                        if (snapshot == null)
                        {

                            if (current != null) await RevokeAsync(current);
                            current = null;
                        }
                        else
                        {
                            if (current == null || current.Generation != snapshot.Generation || current.CredentialRevision != snapshot.CredentialRevision)
                            { current = snapshot; next = DateTimeOffset.MinValue; }
                            if (DateTimeOffset.UtcNow >= next)
                            {
                                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                {
                                    deadline.CancelAfter(TimeSpan.FromSeconds(40));
                                    var result = await agent.TickAsync(snapshot, deadline.Token);
                                    if (store.IsBlocked(snapshot.Generation)) throw new OperationCanceledException();
                                    failures = 0;

                                    Publish(result.RequiresAttention || result.RefreshPending ? "yellow" : "green");
                                    next = DateTimeOffset.UtcNow.AddSeconds(10);
                                }
                            }
                        }
                    }
                    catch (RemoteRefreshPendingException)
                    {
                        Publish("yellow"); next = DateTimeOffset.UtcNow.AddSeconds(2);
                    }
                    catch (RemoteCredentialsChangedException)
                    {
                        Publish("yellow"); next = DateTimeOffset.MinValue;
                        // Re-read the UWP's atomically replaced snapshot; never block the new revision.
                    }
                    catch (Exception ex) when (RemoteFailurePolicy.RetrySameIdentity(ex, ct.IsCancellationRequested) && current != null && !store.IsBlocked(current.Generation))
                    {
                        Publish("red");
                        next = DateTimeOffset.UtcNow.AddSeconds(Math.Min(10, 2 * ++failures));
                        // Retry the SAME device key only. A definite 401/403/410 takes the fatal branch.
                    }
                    catch (Exception failure)
                    {

                        if (current != null)
                        {
                            bool rejected;
                            var rejection = failure as RemoteHttpException;
                            bool deviceRevoked = rejection != null && (rejection.StatusCode == 403 || rejection.StatusCode == 410);
                            try { rejected = await store.BlockRejectedIdentityAsync(current, !deviceRevoked); }
                            catch { Publish("red"); next = DateTimeOffset.UtcNow.AddSeconds(2); continue; }
                            if (!rejected)
                            { Publish("yellow"); next = DateTimeOffset.MinValue; continue; }
                            Publish("red");
                            await RevokeAsync(current);
                            current = null;
                        }
                    }
                    try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                }

            }
        }
        private static void Publish(string state)
        {
            try
            {
                // No account, token, root or task data in the diagnostic status file.
                string destination = Path.Combine(store.DirectoryPath, "remote-status.json");
                string temp = destination + ".tmp";
                string json = "{\"state\":\"" + state + "\",\"time\":\"" + DateTimeOffset.UtcNow.ToString("o") + "\"}";
                File.WriteAllText(temp, json);
                if (File.Exists(destination)) File.Replace(temp, destination, null); else File.Move(temp, destination);
            }
            catch { }
        }
        private static async Task RevokeAsync(RemoteDeviceSnapshot snapshot)
        {
            try
            {
                using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(2) })
                using (var request = RemoteHeartbeatAgent.CreateRequest(snapshot, HttpMethod.Delete, ""))
                using (var response = await http.SendAsync(request)) { }
            }
            catch { } // Server lease expires in 45 seconds if the network cannot deliver revocation.
        }
        public static async Task DisableAsync()
        {
            if (store == null) return;
            store.Block(); // synchronous before waiting for the network or terminating UWP

            lifetime?.Cancel();
            var snapshot = current ?? await store.ReadAsync(true);
            Publish("red");
            if (snapshot != null) await RevokeAsync(snapshot);
        }
    }
}
