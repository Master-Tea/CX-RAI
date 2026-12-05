using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace CXRemote
{
    public static class RemoteAuthorizationProtocol
    {
        public const string Local = "local-v1", Web = "web-v2";
        // DataContract deserialization does not run field initializers. Missing means LEGACY.
        public static string Effective(string value) { return value ?? Local; }
        public static bool Known(string value) { return value == Local || value == Web; }
        public static bool Matches(RemoteDeviceSnapshot snapshot, string advertised)
        { return snapshot != null && snapshot.IsValid() && snapshot.EffectiveAuthorizationProtocol == Effective(advertised); }
    }

    // Device opt-in only. Never persist session approvals, task payloads or directory grants.
    [DataContract]
    public sealed class RemoteDeviceSnapshot
    {
        [DataMember] public int Version = 1;
        [DataMember] public string Generation;
        [DataMember] public string InstallationId;
        [DataMember] public string Origin;
        [DataMember] public string Account;
        [DataMember] public string Token;
        [DataMember] public long CredentialRevision;
        [DataMember] public string DeviceId;
        [DataMember] public string DeviceKey;
        [DataMember] public string DeviceName;
        [DataMember] public string ClientKey;
        [DataMember] public string UserAgent;
        [DataMember] public string FolderToken;
        [DataMember(EmitDefaultValue = false)] public string AuthorizationProtocol;
        public string EffectiveAuthorizationProtocol { get { return RemoteAuthorizationProtocol.Effective(AuthorizationProtocol); } }

        public bool IsValid()
        {
            Uri uri;
            return RemoteAuthorizationProtocol.Known(EffectiveAuthorizationProtocol) && Version == 1 && CredentialRevision >= 0 && Id(Generation, 32, 32) && Id(InstallationId, 32, 128) &&
                Id(DeviceId, 1, 128) && !string.IsNullOrWhiteSpace(DeviceName) && DeviceName.Length <= 80 &&
                Uri.TryCreate(Origin, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/" &&
                string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
                !string.IsNullOrWhiteSpace(Account) && Secret(Token, 16384) && Secret(DeviceKey, 512) &&
                Secret(ClientKey, 512) && !string.IsNullOrEmpty(FolderToken);
        }
        public bool Matches(string origin, string account, string token)
        {
            return IsValid() && string.Equals(Origin, origin, StringComparison.Ordinal) &&
                string.Equals(Account, account, StringComparison.OrdinalIgnoreCase) && Token == token;
        }
        private static bool Secret(string value, int max)
        { return !string.IsNullOrWhiteSpace(value) && value.Length <= max && value.IndexOfAny(new[] { '\r', '\n' }) < 0; }
        public static bool Id(string value, int min, int max)
        { return value != null && value.Length >= min && value.Length <= max && Regex.IsMatch(value, @"^[a-zA-Z0-9_-]+$"); }
    }

    public static class RemoteTaskPolicy
    {
        public static bool IsSupported(string tool)
        {
            switch (tool)
            {
                case "list_files": case "read_file": case "write_file": case "transform_file":
                case "edit_file": case "create_artifact": case "sandbox_exec": case "copy_file":
                case "move_file": case "delete_file": case "insert_image": case "update_sheet": return true;
                default: return false;
            }
        }
    }

    public static class RemoteJson
    {
        public static string Encode<T>(T value)
        {
            using (var stream = new MemoryStream())
            { new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value); return Encoding.UTF8.GetString(stream.ToArray()); }
        }
        public static T Decode<T>(string json)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
    }

    // A local resolution fixes both the cloud conversation and the root. Web parameters cannot change either.
    public sealed class RemoteSessionBindings<T> where T : class
    {
        private sealed class Binding { public string Conversation, RootId; public T Root; }
        private readonly System.Collections.Generic.Dictionary<string, Binding> bindings = new System.Collections.Generic.Dictionary<string, Binding>();
        private readonly object gate = new object();
        public void Approve(string session, string conversation, T root, string rootId = null)
        {
            if (!RemoteDeviceSnapshot.Id(session, 1, 128) || string.IsNullOrWhiteSpace(conversation) || root == null)
                throw new InvalidOperationException("Invalid local approval");
            lock (gate)
            {
                Binding existing;
                if (bindings.TryGetValue(session, out existing))
                {
                    if (existing.Conversation != conversation || existing.RootId != rootId || (rootId == null && !ReferenceEquals(existing.Root, root)))
                        throw new InvalidOperationException("Cannot rebind a remote session");
                    return; // Keep the original StorageFolder, not a new Web-selected root.
                }
                bindings[session] = new Binding { Conversation = conversation, Root = root, RootId = rootId };
            }
        }
        public T Resolve(string session, string conversation)
        {
            lock (gate)
            {
                Binding value;
                return session != null && bindings.TryGetValue(session, out value) && value.Conversation == conversation ? value.Root : null;
            }
        }
        public bool Contains(string session) { lock (gate) return session != null && bindings.ContainsKey(session); }
        public string RootId(string session, string conversation)
        {
            lock (gate)
            {
                Binding value;
                return session != null && bindings.TryGetValue(session, out value) && value.Conversation == conversation ? value.RootId : null;
            }
        }
        public void Clear() { lock (gate) bindings.Clear(); }
    }
}
