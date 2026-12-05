using System;
using System.Collections.Generic;
namespace CXRemote
{
    public static class NativeConversationLink
    {
        public static int NextOffset(int offset, int count, bool hasMore)
        {
            if (!hasMore) return -1;
            if (offset < 0 || count <= 0 || count > 100 || offset > 100000 - count)
                throw new InvalidOperationException("云对话分页无效；无法核实账号权限。");
            return offset + count;
        }
        public static string Parse(Uri activation, string currentOrigin)
        {
            if (activation == null || activation.Scheme != "cxrai" ||
                (activation.Host != "open-conversation" && activation.Host != "conversation") || string.IsNullOrEmpty(currentOrigin) ||
                !string.IsNullOrEmpty(activation.UserInfo) || activation.Port != -1 || !string.IsNullOrEmpty(activation.Fragment) ||
                (activation.AbsolutePath != "" && activation.AbsolutePath != "/")) return null;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string pair in activation.Query.TrimStart('?').Split('&'))
            {
                int separator = pair.IndexOf('=');
                if (separator < 1) return null;
                string key = Uri.UnescapeDataString(pair.Substring(0, separator));
                if (fields.ContainsKey(key)) return null;
                fields[key] = Uri.UnescapeDataString(pair.Substring(separator + 1));
            }
            string origin, conversation;
            if (!fields.TryGetValue("origin", out origin) || !fields.TryGetValue("conversationId", out conversation)) return null;
            Uri server;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out server) || server.Scheme != "https" ||
                !string.IsNullOrEmpty(server.UserInfo) || server.AbsolutePath != "/" || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment) ||
                !string.Equals(origin.TrimEnd('/'), currentOrigin.TrimEnd('/'), StringComparison.Ordinal) ||
                !RemoteDeviceSnapshot.Id(conversation, 1, 128)) return null;
            // No token, root directory or actions are accepted from a protocol activation.
            foreach (string key in fields.Keys) if (key != "origin" && key != "conversationId") return null;
            return conversation;
        }
    }
}
