using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CXRemote
{
    public sealed class RemoteAuthorizationException : InvalidOperationException
    {
        public RemoteAuthorizationException(string code) : base(code) { }
    }

    [DataContract]
    public sealed class RemoteTaskAuthorization
    {
        [DataMember(Name = "protocol")] public string Protocol;
        [DataMember(Name = "source")] public string Source;
        [DataMember(Name = "mode")] public string Mode;
        [DataMember(Name = "rootId")] public string RootId;
        [DataMember(Name = "decisionId")] public string DecisionId;
        public bool IsValid()
        {
            return Protocol == RemoteAuthorizationProtocol.Web && Source == "web" &&
                (Mode == "once" || Mode == "persistent") && RemoteRootPolicy.ValidId(RootId) &&
                RemoteDeviceSnapshot.Id(DecisionId, 1, 128);
        }
        public bool SameAs(RemoteTaskAuthorization other)
        {
            return IsValid() && other != null && other.IsValid() && Protocol == other.Protocol && Source == other.Source &&
                Mode == other.Mode && RootId == other.RootId && DecisionId == other.DecisionId;
        }
    }
    [DataContract]
    public sealed class RemoteStartRequest
    {
        [DataMember(Name = "authorizationProtocol")] public string AuthorizationProtocol;
        [DataMember(Name = "rootId")] public string RootId;
        [DataMember(Name = "decisionId")] public string DecisionId;
    }
    public sealed class RemoteStartReply
    {
        public bool Success;
        public RemoteTaskAuthorization Authorization;
    }

    public static class RemoteRootPolicy
    {
        public static bool ValidId(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }
        // Input is ONLY a locally obtained StorageFolder.Path. Preserve case for case-sensitive directories.
        public static string CreateId(RemoteDeviceSnapshot snapshot, string localPath, RemoteDirectoryIdentity identity)
        {
            if (snapshot == null || !snapshot.IsValid() || identity == null || !identity.IsValid() || string.IsNullOrWhiteSpace(localPath) ||
                !Path.IsPathRooted(localPath) || (localPath.Length >= 2 && localPath[1] == ':' && (localPath.Length < 3 || (localPath[2] != '\\' && localPath[2] != '/'))))
                throw new RemoteAuthorizationException("cx_remote_local_root_invalid");
            string input = localPath.Replace('/', '\\');
            if (!(input.Length >= 3 && char.IsLetter(input[0]) && input[1] == ':' && input[2] == '\\') && !input.StartsWith(@"\\"))
                throw new RemoteAuthorizationException("cx_remote_local_root_invalid");
            string canonical = Path.GetFullPath(localPath).Replace('/', '\\');
            // Reject drive-relative/root-relative and device namespace paths; UWP folder paths are fully qualified.
            if (!(canonical.Length >= 3 && canonical[1] == ':' && canonical[2] == '\\') && !canonical.StartsWith(@"\\"))
                throw new RemoteAuthorizationException("cx_remote_local_root_invalid");
            if (localPath.StartsWith(@"\\?\") || localPath.StartsWith(@"\\.\") || (localPath.StartsWith(@"\") && !localPath.StartsWith(@"\\")))
                throw new RemoteAuthorizationException("cx_remote_local_root_invalid");
            canonical = canonical.TrimEnd('\\');
            using (var buffer = new MemoryStream())
            {
                using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
                {
                    writer.Write("CX-RAI/web-v2/root/1");
                    writer.Write(snapshot.Account.Trim().ToLowerInvariant());
                    writer.Write(new Uri(snapshot.Origin).AbsoluteUri.TrimEnd('/'));
                    writer.Write(canonical);
                    writer.Write(identity.FinalPath); writer.Write(identity.VolumeId); writer.Write(identity.FileId); writer.Write(identity.Created);
                }
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(buffer.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }
        public static T SelectLocal<T>(bool hasBinding, T bound, T fallback) where T : class
        {
            if (hasBinding && bound == null) throw new RemoteAuthorizationException("cx_remote_local_scope_unavailable");
            return bound ?? fallback ?? throw new RemoteAuthorizationException("cx_remote_local_root_unavailable");
        }
        public static async Task<T> ResolveTaskAsync<T>(RemoteSessionBindings<T> bindings, string session, string conversation,
            bool web, string expectedRoot, Func<Task<T>> resolveLocal, Func<T, Task<string>> rootId, Func<bool> current, CancellationToken ct) where T : class
        {
            if (!RemoteDeviceSnapshot.Id(session, 1, 128) || string.IsNullOrWhiteSpace(conversation))
                throw new RemoteAuthorizationException("cx_remote_conversation_missing");
            var root = bindings.Resolve(session, conversation);
            if (root == null)
            {
                if (!web || bindings.Contains(session)) throw new RemoteAuthorizationException("cx_remote_local_approval_missing");
                if (!ValidId(expectedRoot)) throw new RemoteAuthorizationException("cx_remote_authorization_invalid");
                root = await resolveLocal(); // Same conversation, account-scoped local lookup. Never a Web path.
                CheckCurrent(current, ct);
                if (await rootId(root) != expectedRoot) throw new RemoteAuthorizationException("cx_remote_root_changed");
                CheckCurrent(current, ct);
                bindings.Approve(session, conversation, root, expectedRoot);
            }
            if (web && (await rootId(root) != expectedRoot || bindings.RootId(session, conversation) != expectedRoot))
                throw new RemoteAuthorizationException("cx_remote_root_changed");
            CheckCurrent(current, ct);
            return root;
        }
        internal static void CheckCurrent(Func<bool> current, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!current()) throw new OperationCanceledException("Remote consent is no longer current", ct); }
    }

    // This gate is shared by the production UWP path and executable tests. No grant is cached here.
    // Server start is still the single-use authority across restarts; local ledger blocks duplicate dispatch within this process.
    public sealed class RemoteExecutionGate
    {
        private readonly Dictionary<string, DateTimeOffset> attempted = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> utcNow;
        public RemoteExecutionGate(Func<DateTimeOffset> clock = null) { utcNow = clock ?? (() => DateTimeOffset.UtcNow); }
        private readonly object gate = new object();
        public void Clear() { lock (gate) attempted.Clear(); }
        public static bool Validate(RemoteDeviceSnapshot consent, RemoteTaskAuthorization proof, string actualRoot)
        {
            if (consent == null || !consent.IsValid()) throw new RemoteAuthorizationException("cx_remote_optin_missing");
            bool web = consent.EffectiveAuthorizationProtocol == RemoteAuthorizationProtocol.Web;
            if (web ? proof == null || !proof.IsValid() || proof.RootId != actualRoot : proof != null)
                throw new RemoteAuthorizationException("cx_remote_authorization_invalid");
            return web;
        }
        public async Task<T> RunAsync<T>(RemoteDeviceSnapshot consent, string taskId, RemoteTaskAuthorization authorization, string actualRoot,
            Func<bool> current, Func<Task<bool>> localConfirm, Func<Task<bool>> rootCurrent, Func<RemoteStartRequest, Task<RemoteStartReply>> start,
            Func<Task<T>> execute, CancellationToken ct)
        {
            // Freeze the fetched authorization, so an in-flight caller cannot mutate the expected start reply.
            var proof = authorization == null ? null : RemoteJson.Decode<RemoteTaskAuthorization>(RemoteJson.Encode(authorization));
            bool web = Validate(consent, proof, actualRoot);
            if (!RemoteDeviceSnapshot.Id(taskId, 1, 128)) throw new RemoteAuthorizationException("cx_remote_task_invalid");
            RemoteRootPolicy.CheckCurrent(current, ct);
            lock (gate)
            {
                // UWP rejects expired tasks (max five minutes). Retain dedupe twice that window without
                // accumulating a permanent in-memory grant or exhausting long-running unattended sessions.
                var expired = new List<string>();
                foreach (var item in attempted) if (utcNow() - item.Value > TimeSpan.FromMinutes(10)) expired.Add(item.Key);
                foreach (var key in expired) attempted.Remove(key);
                string taskKey = consent.Generation + ":" + taskId;
                string decisionKey = web ? consent.Generation + ":decision:" + proof.DecisionId : null;
                if (attempted.Count >= 4096 || attempted.ContainsKey(taskKey) || (decisionKey != null && attempted.ContainsKey(decisionKey)))
                    throw new RemoteAuthorizationException("cx_remote_task_already_attempted");
                attempted.Add(taskKey, utcNow());
                if (decisionKey != null) attempted.Add(decisionKey, utcNow());
            }
            if (!web && !await localConfirm()) throw new RemoteAuthorizationException("user_rejected_remote_action");
            RemoteRootPolicy.CheckCurrent(current, ct);
            if (web && !await rootCurrent()) throw new RemoteAuthorizationException("cx_remote_root_changed");
            RemoteRootPolicy.CheckCurrent(current, ct);
            var reply = await start(web ? new RemoteStartRequest { AuthorizationProtocol = RemoteAuthorizationProtocol.Web, RootId = proof.RootId, DecisionId = proof.DecisionId } : null);
            RemoteRootPolicy.CheckCurrent(current, ct);
            if (reply == null || !reply.Success || (web ? !proof.SameAs(reply.Authorization) : reply.Authorization != null))
                throw new RemoteAuthorizationException("cx_remote_start_authorization_mismatch");
            RemoteRootPolicy.CheckCurrent(current, ct);
            if (web && !await rootCurrent()) throw new RemoteAuthorizationException("cx_remote_root_changed");
            RemoteRootPolicy.CheckCurrent(current, ct);
            return await execute(); // Cancellation token is also passed into the actual tools by the caller.
        }
    }
}
