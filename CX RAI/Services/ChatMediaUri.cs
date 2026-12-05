using System;
using System.Text.RegularExpressions;

namespace CX_RAI.Services
{
    internal static class ChatMediaUri
    {
        private static readonly Regex ArtifactPath = new Regex(@"^/api/file-jobs/[a-f0-9]{48}/artifacts/[a-f0-9]{32}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static Uri Web(string server, string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Contains("\\") || !Uri.TryCreate(server, UriKind.Absolute, out Uri origin) ||
                !Uri.TryCreate(origin, value.Trim(), out Uri uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
                (uri.Scheme != "http" && uri.Scheme != "https")) return null;
            return uri;
        }

        internal static bool SameServer(string server, Uri uri) => uri != null && uri.Scheme == "https" &&
            Uri.TryCreate(server, UriKind.Absolute, out Uri origin) &&
            Uri.Compare(origin, uri, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

        internal static bool IsPrivateImage(string server, Uri uri)
        {
            if (!SameServer(server, uri)) return false;
            string path = uri.AbsolutePath;
            string prefix = path.StartsWith("/api/uploads/", StringComparison.Ordinal) ? "/api/uploads/" : "/generated-images/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            string name = Uri.UnescapeDataString(path.Substring(prefix.Length));
            return name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(new[] { '/', '\\', '\0' }) < 0;
        }

        internal static string Download(string server, string value)
        {
            Uri uri = Web(server, value);
            return IsPrivateImage(server, uri) || IsArtifact(server, uri) ? uri.AbsoluteUri : null;
        }

        internal static bool IsArtifact(string server, Uri uri) => SameServer(server, uri) && ArtifactPath.IsMatch(uri.AbsolutePath);

        internal static Uri Image(string server, string value)
        {
            Uri uri = Web(server, value);
            if (uri != null && SameServer(server, uri) && uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal) && !IsPrivateImage(server, uri)) return null;
            return uri;
        }
    }
}
