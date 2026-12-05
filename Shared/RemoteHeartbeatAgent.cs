using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CXRemote
{
    public sealed class RemoteHttpException : InvalidOperationException
    {
        public int StatusCode { get; private set; }
        public RemoteHttpException(int status) : base("Remote HTTP status: " + status) { StatusCode = status; }
    }
    public sealed class RemoteCredentialsChangedException : OperationCanceledException { }
    public sealed class RemoteRefreshPendingException : OperationCanceledException { }

    public static class RemoteFailurePolicy
    {
        public static bool RetrySameIdentity(Exception error, bool cancelled)
        {
            var status = error as RemoteHttpException;
            return !cancelled && (error is HttpRequestException || error is OperationCanceledException ||
                (status != null && (status.StatusCode == 408 || status.StatusCode == 429 || status.StatusCode == 500 ||
                status.StatusCode == 502 || status.StatusCode == 503 || status.StatusCode == 504)));
        }
    }

    [DataContract]
    public sealed class RemoteHeartbeatReply
    {
        [DataMember(Name = "success")] public bool Success;
        [DataMember(Name = "requiresAttention")] public bool RequiresAttention;
        [DataMember(Name = "pendingApprovals")] public int PendingApprovals;
        [DataMember(Name = "pendingTasks")] public int PendingTasks;
        public bool RefreshPending;
        // Deliberately no task parameters, poll, approve, start or execution API here.
    }

    public sealed class RemoteHeartbeatAgent
    {
        private readonly HttpClient http;
        private readonly Func<Task<RemoteDeviceSnapshot>> read;
        private readonly Action wake;
        private DateTimeOffset lastWake = DateTimeOffset.MinValue;
        private readonly Func<Task> refreshWake;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private Task refreshAttempt;
        private string refreshCredential;
        private DateTimeOffset? refreshGraceStarted;
        private readonly Func<DateTimeOffset> clock;
        private readonly RemoteRefreshWakePolicy refreshPolicy;
        public RemoteHeartbeatAgent(HttpClient client, Func<Task<RemoteDeviceSnapshot>> readCurrent, Action wakeUwp)
            : this(client, readCurrent, wakeUwp, () => Task.CompletedTask, () => DateTimeOffset.UtcNow) { }
        public RemoteHeartbeatAgent(HttpClient client, Func<Task<RemoteDeviceSnapshot>> readCurrent, Action wakeUwp, Func<Task> wakeRefresh, Func<DateTimeOffset> now,
            Func<TimeSpan, CancellationToken, Task> wait = null)
        { http = client; read = readCurrent; wake = wakeUwp; refreshWake = wakeRefresh; clock = now; refreshPolicy = new RemoteRefreshWakePolicy(now); delay = wait ?? new Func<TimeSpan, CancellationToken, Task>(Task.Delay); }
        public async Task<RemoteHeartbeatReply> TickAsync(RemoteDeviceSnapshot snapshot, CancellationToken ct)
        {
            if (snapshot == null || !snapshot.IsValid()) throw new InvalidOperationException("Invalid remote identity");
            await EnsureCurrentAsync(snapshot);
            // Expiry is a UI scheduling hint, never authorization. Only the UWP owns refresh cookies.
            string credential = snapshot.Generation + ":" + snapshot.CredentialRevision;
            if (refreshCredential != credential) { refreshCredential = credential; refreshAttempt = null; refreshGraceStarted = null; }
            if (refreshPolicy.TakeWake(snapshot.Token)) refreshAttempt = RequestRefreshAsync();
            var expiry = RemoteCredentialPolicy.ExpiryHint(snapshot.Token);
            // Sleeping past exp must not race the cold background refresh with an immediate old-token 401.
            if (expiry.HasValue && expiry.Value <= clock()) await WaitForRefreshAsync(snapshot, ct);
            using (var request = CreateRequest(snapshot, HttpMethod.Post, "/heartbeat"))
            {
                request.Content = new StringContent("{\"runtime\":\"helper\"}", Encoding.UTF8, "application/json");
                HttpResponseMessage received;
                try { received = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
                catch { await EnsureCurrentAsync(snapshot); throw; }
                using (var response = received)
                {
                    // Device revocation is token-independent. Do not postpone 403/410 for a renewal.
                    if ((int)response.StatusCode == 403 || (int)response.StatusCode == 410) throw new RemoteHttpException((int)response.StatusCode);
                    await EnsureCurrentAsync(snapshot);
                    if ((int)response.StatusCode == 401 && refreshAttempt != null && refreshPolicy.Pending(snapshot.Token))
                        await WaitForRefreshAsync(snapshot, ct);
                    if (!response.IsSuccessStatusCode) throw new RemoteHttpException((int)response.StatusCode);
                    if (response.Content.Headers.ContentLength > 65536) throw new InvalidOperationException("Remote heartbeat too large");
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (var output = new MemoryStream())
                    {
                        var buffer = new byte[4096]; int size;
                        while ((size = await input.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                        {
                            if (output.Length + size > 65536) throw new InvalidOperationException("Remote heartbeat too large");
                            output.Write(buffer, 0, size);
                        }
                        var result = RemoteJson.Decode<RemoteHeartbeatReply>(Encoding.UTF8.GetString(output.ToArray()));
                        if (result == null || !result.Success) throw new InvalidOperationException("Remote heartbeat rejected");
                        await EnsureCurrentAsync(snapshot);
                        ct.ThrowIfCancellationRequested();
                        result.RefreshPending = refreshPolicy.Pending(snapshot.Token);
                        if (result.RequiresAttention && clock() - lastWake >= TimeSpan.FromSeconds(30))
                        { lastWake = clock(); wake(); }
                        return result;
                    }
                }
            }
        }
        private async Task RequestRefreshAsync()
        {
            try { await refreshWake(); } catch { } // Failure is pending/red, never a successful renewal.
        }
        private async Task WaitForRefreshAsync(RemoteDeviceSnapshot snapshot, CancellationToken ct)
        {
            if (!refreshGraceStarted.HasValue) refreshGraceStarted = clock();
            var remaining = TimeSpan.FromSeconds(30) - (clock() - refreshGraceStarted.Value);
            if (remaining <= TimeSpan.Zero) return; // bounded grace ends; the server remains authoritative
            if (refreshAttempt != null && !refreshAttempt.IsCompleted)
                await Task.WhenAny(refreshAttempt, delay(remaining < TimeSpan.FromSeconds(20) ? remaining : TimeSpan.FromSeconds(20), ct));
            ct.ThrowIfCancellationRequested();
            await EnsureCurrentAsync(snapshot);
            if (clock() - refreshGraceStarted.Value < TimeSpan.FromSeconds(30)) throw new RemoteRefreshPendingException();
        }
        private async Task EnsureCurrentAsync(RemoteDeviceSnapshot snapshot)
        {
            var current = await read();
            if (RemoteCredentialPolicy.IsControlledRotation(snapshot, current)) throw new RemoteCredentialsChangedException();
            if (current == null || current.Generation != snapshot.Generation) throw new OperationCanceledException("Remote opt-in changed");
            if (!RemoteCredentialPolicy.SameDevice(snapshot, current) || current.CredentialRevision != snapshot.CredentialRevision || current.Token != snapshot.Token)
                throw new InvalidOperationException("Uncontrolled remote credential change");
        }
        public static HttpRequestMessage CreateRequest(RemoteDeviceSnapshot snapshot, HttpMethod method, string suffix)
        {
            if (!snapshot.IsValid()) throw new InvalidOperationException("Invalid remote identity");
            var request = new HttpRequestMessage(method, snapshot.Origin + "/api/cx-remote/devices/" + Uri.EscapeDataString(snapshot.DeviceId) + suffix);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", snapshot.Token);
            request.Headers.TryAddWithoutValidation("X-RAI-Client-Key", snapshot.ClientKey);
            request.Headers.TryAddWithoutValidation("X-CX-Device-Key", snapshot.DeviceKey);
            request.Headers.TryAddWithoutValidation("User-Agent", snapshot.UserAgent);
            return request;
        }
    }
}
