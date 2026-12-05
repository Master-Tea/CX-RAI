using System;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using System.Threading;

namespace CXRemote
{
    // JWT decoding is NOT signature verification or authorization. Only use continuity after a
    // successful, non-redirected refresh response from the pinned HTTPS origin; exp schedules UI.
    public static class RemoteCredentialPolicy
    {
        [DataContract]
        private sealed class Claims
        {
            [DataMember(Name = "type")] public string Type { get; set; }
            [DataMember(Name = "iss")] public string Issuer { get; set; }
            [DataMember(Name = "aud")] public string Audience { get; set; }
            [DataMember(Name = "sub")] public string Subject { get; set; }
            [DataMember(Name = "sid")] public string Session { get; set; }
            [DataMember(Name = "sv")] public long SessionVersion { get; set; }
            [DataMember(Name = "auth_time")] public long AuthTime { get; set; }
            [DataMember(Name = "iat")] public long IssuedAt { get; set; }
            [DataMember(Name = "exp")] public long ExpiresAt { get; set; }
        }
        private static Claims Decode(string token)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(token) || token.Length > 16384) return null;
                var parts = token.Split('.');
                if (parts.Length != 3) return null;
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
                return RemoteJson.Decode<Claims>(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            }
            catch { return null; }
        }
        public static bool SameSession(string before, string after)
        {
            var a = Decode(before); var b = Decode(after);
            return a != null && b != null && a.Type == "user_session" && b.Type == a.Type &&
                !string.IsNullOrEmpty(a.Subject) && b.Subject == a.Subject &&
                RemoteDeviceSnapshot.Id(a.Session, 16, 128) && b.Session == a.Session &&
                a.SessionVersion > 0 && b.SessionVersion == a.SessionVersion &&
                a.AuthTime > 0 && b.AuthTime == a.AuthTime &&
                !string.IsNullOrEmpty(a.Issuer) && b.Issuer == a.Issuer &&
                !string.IsNullOrEmpty(a.Audience) && b.Audience == a.Audience &&
                b.IssuedAt >= a.IssuedAt && b.ExpiresAt >= a.ExpiresAt && b.ExpiresAt > b.IssuedAt;
        }
        public static bool ContextMatches(string origin, string account, string token, string currentOrigin, string currentAccount, string currentToken)
        {
            return string.Equals(origin, currentOrigin, StringComparison.Ordinal) &&
                string.Equals(account, currentAccount, StringComparison.Ordinal) && token == currentToken;
        }
        public static DateTimeOffset? ExpiryHint(string token)
        {
            try { var c = Decode(token); return c == null || c.ExpiresAt <= 0 ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(c.ExpiresAt); }
            catch { return null; }
        }
        public static bool NeedsRefresh(string token, DateTimeOffset now)
        { var expiry = ExpiryHint(token); return expiry.HasValue && expiry.Value - now <= TimeSpan.FromMinutes(2); }
        // Unknown expiry still goes to the server; decoding never grants authorization.
        public static bool CanPoll(string token, DateTimeOffset now)
        { var expiry = ExpiryHint(token); return !expiry.HasValue || expiry.Value > now; }
        public static RemoteDeviceSnapshot Rotate(RemoteDeviceSnapshot snapshot, string token)
        {
            if (snapshot == null || !snapshot.IsValid() || !SameSession(snapshot.Token, token))
                throw new InvalidOperationException("Refresh cannot change the login session");
            var next = RemoteJson.Decode<RemoteDeviceSnapshot>(RemoteJson.Encode(snapshot));
            next.Token = token;
            next.CredentialRevision = checked(snapshot.CredentialRevision + 1);
            return next;
        }
        public static bool SameDevice(RemoteDeviceSnapshot a, RemoteDeviceSnapshot b)
        {
            return a != null && b != null && a.IsValid() && b.IsValid() &&
                a.Generation == b.Generation && a.InstallationId == b.InstallationId &&
                a.Origin == b.Origin && a.Account == b.Account && a.DeviceId == b.DeviceId &&
                a.EffectiveAuthorizationProtocol == b.EffectiveAuthorizationProtocol &&
                a.DeviceKey == b.DeviceKey && a.ClientKey == b.ClientKey && a.FolderToken == b.FolderToken;
        }
        public static bool IsControlledRotation(RemoteDeviceSnapshot before, RemoteDeviceSnapshot after)
        { return SameDevice(before, after) && after.CredentialRevision > before.CredentialRevision && SameSession(before.Token, after.Token); }
    }

    public static class RemoteRefreshFailureGuard
    {
        // The lifecycle gate includes the final check AND stop, so a late rejection cannot remove
        // a newly consented generation or a newer credential revision even on the same account.
        public static async Task<bool> StopIfCurrentAsync(RemoteDeviceSnapshot attempted, SemaphoreSlim lifecycle,
            Func<Task<RemoteDeviceSnapshot>> read, Func<bool> accountContextCurrent, Func<Task> stop)
        {
            await lifecycle.WaitAsync();
            try
            {
                var current = await read();
                if (!RemoteCredentialPolicy.SameDevice(attempted, current) || attempted.CredentialRevision != current.CredentialRevision ||
                    attempted.Token != current.Token || !accountContextCurrent()) return false;
                await stop(); return true;
            }
            finally { lifecycle.Release(); }
        }
    }

    public sealed class RemoteCredentialCommit
    {
        public bool Succeeded;
        public RemoteDeviceSnapshot Snapshot;
    }

    public static class RemoteCredentialHandoff
    {
        // Callers serialize UWP lifecycle first. The encrypted file is atomically replaced before
        // committing the native token; any opt-out/context race wins without clearing its marker.
        public static async Task<RemoteCredentialCommit> CommitAsync(RemoteDeviceSnapshot saved, string refreshedToken,
            Func<bool> contextCurrent, Func<string, bool> blocked, Func<RemoteDeviceSnapshot, Task> save,
            Action<string> block, Func<bool> commitToken)
        {
            var result = new RemoteCredentialCommit();
            if (!contextCurrent() || (saved != null && blocked(saved.Generation))) return result;
            var next = saved == null ? null : RemoteCredentialPolicy.Rotate(saved, refreshedToken);
            if (next != null) await save(next);
            if (!contextCurrent() || (saved != null && blocked(saved.Generation)) || !commitToken())
            {
                if (saved != null) block(saved.Generation);
                return result;
            }
            result.Snapshot = next; result.Succeeded = true;
            return result;
        }
    }

    public static class RemoteRefreshRequestPolicy
    {
        public const string ServiceName = "CXRemoteCredentialRefresh";
        public static bool Allows(string caller, string ownPackage, string operation, int fieldCount)
        { return !string.IsNullOrWhiteSpace(ownPackage) && caller == ownPackage && operation == "refresh" && fieldCount == 1; }
    }

    public sealed class RemoteRefreshWakePolicy
    {
        private readonly Func<DateTimeOffset> clock;
        private DateTimeOffset lastWake = DateTimeOffset.MinValue;
        public RemoteRefreshWakePolicy(Func<DateTimeOffset> now) { clock = now; }
        public bool Pending(string token) { return RemoteCredentialPolicy.NeedsRefresh(token, clock()); }
        public bool TakeWake(string token)
        {
            var now = clock();
            if (!Pending(token) || now - lastWake < TimeSpan.FromMinutes(1)) return false;
            lastWake = now; return true;
        }
    }
}
