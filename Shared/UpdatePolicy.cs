using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace CXUpdate
{
    public static class UpdatePolicy
    {
        public const string PackageName = "CX-Work-CX-RAI-RICK";
        public const string PackageFamilyName = "CX-Work-CX-RAI-RICK_pphd42ybdpbr6";
        public const string Publisher = "CN=CX-RAI-MasterTea";
        public const string SignerThumbprint = "398AC054219A8089BB8F98E7E0C55AA6054C3866";
        public const long MaxPackageBytes = 512L * 1024 * 1024;
        public const string ManualDirectory = "ManualUpdates";
        public const string SetupFile = "CXRAISetup.exe";
        public const string ServerRoot = "https://rai.rick.sarl/updates/cx-rai/";
        private const string GitHubRoot = "https://github.com/Master-Tea/CX-RAI/releases/download/";
        private const string OneDriveTenant = "0p6g5-my.sharepoint.com";

        public static bool IsReleaseAsset(string url, string name, string tag, Version version, bool server)
        {
            if (version == null || ParseVersion(tag) != version || !tag.All(ch => ch >= '0' && ch <= '9' || ch == '.' || ch == 'v' || ch == 'V') ||
                string.IsNullOrEmpty(name) || name == "." || name == ".." ||
                name.Any(ch => !(char.IsLetterOrDigit(ch) || ch == ' ' || ch == '.' || ch == '_' || ch == '-'))) return false;
            return url == (server ? ServerRoot : GitHubRoot) + tag + "/" + Uri.EscapeDataString(name);
        }

        public static bool IsSetupAsset(string url, string tag, Version version, bool server)
        {
            if (version == null || ParseVersion(tag) != version) return false;
            string number = tag.TrimStart('v', 'V');
            if (number != version.ToString() && !(version.Revision == 0 && number == version.ToString(3))) return false;
            return new[] { "CX_RAI_", "CX.RAI_", "CX RAI_" }.Any(prefix =>
                IsReleaseAsset(url, prefix + number + "_Setup.exe", tag, version, server));
        }

        public static bool IsOfficialSetup(string url, Version version)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Segments.Length < 3) return false;
            string tag = uri.Segments[uri.Segments.Length - 2].TrimEnd('/');
            return IsSetupAsset(url, tag, version, uri.Host == "rai.rick.sarl");
        }

        public static bool IsOneDriveListing(Uri uri)
        {
            return IsHttps(uri) && (uri.Host == OneDriveTenant || uri.Host == "api.onedrive.com" || uri.Host == "graph.microsoft.com");
        }

        public static bool IsDownloadHost(Uri uri, bool server, bool oneDrive)
        {
            if (!IsHttps(uri)) return false;
            if (oneDrive) return IsOneDriveListing(uri) || uri.Host.EndsWith(".files.1drv.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".storage.live.com", StringComparison.OrdinalIgnoreCase);
            if (server) return uri.Host == "rai.rick.sarl" && uri.AbsolutePath.StartsWith("/updates/cx-rai/", StringComparison.Ordinal);
            return uri.Host == "github.com" || uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com";
        }

        private static bool IsHttps(Uri uri) => uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" &&
            uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment);

        public static Version ParseVersion(string value)
        {
            Version version;
            if (!Version.TryParse((value ?? string.Empty).Trim().TrimStart('v', 'V'), out version) || version.Build < 0)
                return null;
            return new Version(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision));
        }

        public static T Newest<T>(IEnumerable<T> candidates, Func<T, Version> version) where T : class
        {
            return candidates.Where(item => item != null && version(item) != null)
                .OrderByDescending(version).FirstOrDefault();
        }

        public static bool CanApply(bool enabled, bool ready, bool busy, bool otherWindows, bool remoteEnabled)
        {
            return enabled && ready && !busy && !otherWindows && !remoteEnabled;
        }
    }

    [DataContract]
    public sealed class UpdatePlan
    {
        [DataMember] public int Format { get; set; } = 1;
        [DataMember] public string Id { get; set; }
        [DataMember] public string Version { get; set; }
        [DataMember] public string FileName { get; set; }
        [DataMember] public long Length { get; set; }
        [DataMember] public string Sha256 { get; set; }
        [DataMember] public string PackageFamilyName { get; set; }
        [DataMember] public string Source { get; set; }
    }

    [DataContract]
    public sealed class UpdateTicket
    {
        [DataMember] public UpdatePlan Plan { get; set; }
        [DataMember] public string InstalledDirectory { get; set; }
        [DataMember] public string CurrentVersion { get; set; }
        [DataMember] public int HelperPid { get; set; }
        [DataMember] public long HelperStartedUtcTicks { get; set; }
        [DataMember] public string ArmedAtUtc { get; set; }
    }
}
