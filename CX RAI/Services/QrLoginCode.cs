using System;
using System.Text.RegularExpressions;

namespace CX_RAI.Services
{
    // Parse only a QR created by the currently configured HTTPS server. No QR
    // content may select another API origin or become an authentication token.
    public sealed class QrLoginCode
    {
        private static readonly Regex SecretPair = new Regex(
            @"^#([A-Za-z0-9_-]{43})\.([A-Za-z0-9_-]{43})\z", RegexOptions.CultureInvariant);

        public string Id { get; private set; }
        public string ScanToken { get; private set; }

        private QrLoginCode(string id, string scanToken)
        {
            Id = id;
            ScanToken = scanToken;
        }

        public static bool TryParse(string text, string server, out QrLoginCode code)
        {
            code = null;
            Uri qr, trusted;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 512 ||
                System.Linq.Enumerable.Any(text, c => c <= 0x20 || c == 0x7f) ||
                !Uri.TryCreate(text, UriKind.Absolute, out qr) ||
                !Uri.TryCreate(server, UriKind.Absolute, out trusted) ||
                qr.Scheme != "https" || trusted.Scheme != "https" ||
                !string.IsNullOrEmpty(qr.UserInfo) || !string.IsNullOrEmpty(qr.Query) ||
                !string.Equals(qr.Host, trusted.Host, StringComparison.OrdinalIgnoreCase) ||
                qr.Port != trusted.Port ||
                !string.Equals(qr.AbsolutePath, trusted.AbsolutePath.TrimEnd('/') + "/qr-login.html", StringComparison.Ordinal))
                return false;
            Match match = SecretPair.Match(qr.Fragment);
            if (!match.Success) return false;
            code = new QrLoginCode(match.Groups[1].Value, match.Groups[2].Value);
            return true;
        }
    }
}