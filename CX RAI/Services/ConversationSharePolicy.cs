using System;
namespace CX_RAI.Services
{
    public static class ConversationSharePolicy
    {
        // Persisted server values, not display labels. Legacy records may omit the kind.
        public static bool IsShareableKind(string kind)
        {
            return string.IsNullOrEmpty(kind) || string.Equals(kind, "chat", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "flow", StringComparison.OrdinalIgnoreCase);
        }
    }
}
