using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    public static class PromptCachePolicy
    {
        public static bool IsOfficial(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.Host == "api.openai.com";
        }

        public static JObject Fields(string url, string sessionId)
        {
            if (!IsOfficial(url) || string.IsNullOrWhiteSpace(sessionId)) return null;
            using (var hash = SHA256.Create())
                return new JObject { ["prompt_cache_key"] = "cxrai-v1-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(sessionId))).Replace("-", string.Empty).ToLowerInvariant() };
        }
    }
}
