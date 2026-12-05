using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;
using Windows.Storage.Streams;

namespace CX_RAI.Services
{
    public enum CrfSignatureStatus
    {
        Unsigned,
        Verified,
        Tampered,
        Unavailable
    }

    public enum CrfTamperedImportAction
    {
        Cancel,
        ImportAsThirdParty,
        ImportAsUntrusted
    }

    public sealed class CrfExportResult
    {
        public bool IsSigned { get; set; }
    }

    internal sealed class CrfSignatureVerificationResult
    {
        public CrfSignatureStatus Status { get; set; }
        public string KeyId { get; set; }
        public long Timestamp { get; set; }
    }

    internal sealed class CrfSignatureData
    {
        public string KeyId { get; set; }
        public string Signature { get; set; }
        public long Timestamp { get; set; }
    }

    public static class CrfSignatureService
    {
        internal const string SignaturePrefix = "<!-- crf-signature: ";
        internal const string VerifyPrefix = "<!-- crf-verify: ";
        private const string PublicKeyCachePrefix = "RAI_CrfPublicKey_";
        private const string BuiltInKeyId = "k1";
        // Replace with the deployed k1 SubjectPublicKeyInfo DER encoded as base64.
        private const string BuiltInK1PublicKeyDerBase64 = "";
        private static readonly HttpClient HttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly SemaphoreSlim PublicKeyRefreshLock = new SemaphoreSlim(1, 1);

        public static async Task RefreshPublicKeysAsync(string requiredKeyId = null)
        {
            await PublicKeyRefreshLock.WaitAsync();
            try
            {
                try
                {
                    string token = ServerConfig.GetToken();
                    PublicKeyHttpResult result = await SendPublicKeyRequestAsync(token);
                    if (result.StatusCode == 401 && !string.IsNullOrWhiteSpace(token) &&
                        await AuthService.Instance.TryRefreshAuthenticationAsync())
                    {
                        result = await SendPublicKeyRequestAsync(ServerConfig.GetToken());
                    }

                    if (!result.Success)
                        return;

                    var response = JsonConvert.DeserializeObject<CrfPublicKeyResponse>(result.Body);
                    if (response?.Success != true || response.Keys == null)
                        return;

                    foreach (CrfPublicKeyEntry key in response.Keys)
                    {
                        if (!IsValidKeyId(key?.KeyId) ||
                            (!string.IsNullOrWhiteSpace(requiredKeyId) && !string.Equals(key.KeyId, requiredKeyId, StringComparison.Ordinal)))
                            continue;

                        string der = GetDerBase64(key);
                        if (IsValidPublicKey(der))
                            ApplicationData.Current.LocalSettings.Values[GetPublicKeyCacheKey(key.KeyId)] = der;
                    }
                }
                catch
                {
                }
            }
            finally
            {
                PublicKeyRefreshLock.Release();
            }
        }

        private static async Task<PublicKeyHttpResult> SendPublicKeyRequestAsync(string token)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, ServerConfig.GetCrfPublicKeyUrl()))
                {
                    if (!string.IsNullOrWhiteSpace(token))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    ClientIdentity.AddHeaders(request);
                    using (HttpResponseMessage response = await HttpClient.SendAsync(request))
                    {
                        return new PublicKeyHttpResult
                        {
                            Success = response.IsSuccessStatusCode,
                            StatusCode = (int)response.StatusCode,
                            Body = await response.Content.ReadAsStringAsync()
                        };
                    }
                }
            }
            catch
            {
                return new PublicKeyHttpResult();
            }
        }

        internal static async Task<CrfSignatureData> TrySignAsync(string content, string contentHashOverride = null)
        {
            string token = ServerConfig.GetToken();
            if (string.IsNullOrWhiteSpace(token))
            {
                if (!await AuthService.Instance.TryRefreshAuthenticationAsync())
                    return null;
                token = ServerConfig.GetToken();
                if (string.IsNullOrWhiteSpace(token))
                    return null;
            }

            try
            {
                string contentHash = contentHashOverride ?? ComputeContentHash(content);
                CrfSignAttemptResult attempt = await SendSignRequestAsync(contentHash, token);
                if (attempt.Signature != null || !attempt.Unauthorized)
                    return attempt.Signature;

                if (!await AuthService.Instance.TryRefreshAuthenticationAsync())
                    return null;

                string refreshedToken = ServerConfig.GetToken();
                if (string.IsNullOrWhiteSpace(refreshedToken))
                    return null;
                return (await SendSignRequestAsync(contentHash, refreshedToken)).Signature;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<CrfSignAttemptResult> SendSignRequestAsync(string contentHash, string token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, ServerConfig.GetCrfSignUrl()))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                ClientIdentity.AddHeaders(request);
                request.Content = new StringContent(
                    JsonConvert.SerializeObject(new { contentHash }),
                    Encoding.UTF8,
                    "application/json");

                using (HttpResponseMessage response = await HttpClient.SendAsync(request))
                {
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        return new CrfSignAttemptResult { Unauthorized = true };
                    if (!response.IsSuccessStatusCode)
                        return new CrfSignAttemptResult();

                    string json = await response.Content.ReadAsStringAsync();
                    var result = JsonConvert.DeserializeObject<CrfSignResponse>(json);
                    if (result?.Success != true || !IsValidKeyId(result.KeyId) || result.Timestamp <= 0 ||
                        !TryDecodeBase64Url(result.Signature, out byte[] signatureBytes) || signatureBytes.Length != 64)
                        return new CrfSignAttemptResult();

                    return new CrfSignAttemptResult
                    {
                        Signature = new CrfSignatureData
                        {
                            KeyId = result.KeyId,
                            Signature = result.Signature,
                            Timestamp = result.Timestamp
                        }
                    };
                }
            }
        }

        internal static async Task<CrfSignatureVerificationResult> VerifyAsync(string content)
        {
            try
            {
                string normalized = Normalize(content);
                string[] allLines = normalized.Split('\n');
                string[] signatureLines = allLines
                    .Where(line => line.StartsWith(SignaturePrefix, StringComparison.Ordinal))
                    .ToArray();
                if (allLines.Any(line => line.TrimStart().StartsWith(SignaturePrefix, StringComparison.Ordinal) &&
                    !line.StartsWith(SignaturePrefix, StringComparison.Ordinal)))
                    return new CrfSignatureVerificationResult { Status = CrfSignatureStatus.Tampered };
                if (signatureLines.Length == 0)
                    return new CrfSignatureVerificationResult { Status = CrfSignatureStatus.Unsigned };
                if (signatureLines.Length != 1 || !TryParseSignatureLine(signatureLines[0], out CrfSignatureData signature))
                    return new CrfSignatureVerificationResult { Status = CrfSignatureStatus.Tampered };

                var verification = new CrfSignatureVerificationResult
                {
                    Status = CrfSignatureStatus.Unavailable,
                    KeyId = signature.KeyId,
                    Timestamp = signature.Timestamp
                };
                string publicKeyDer = await GetPublicKeyDerAsync(signature.KeyId);
                if (string.IsNullOrWhiteSpace(publicKeyDer))
                    return verification;

                if (!TryDecodeBase64Url(signature.Signature, out byte[] signatureBytes) || signatureBytes.Length != 64)
                {
                    verification.Status = CrfSignatureStatus.Tampered;
                    return verification;
                }

                try
                {
                    IBuffer publicKeyBuffer = CryptographicBuffer.DecodeFromBase64String(publicKeyDer);
                    var provider = AsymmetricKeyAlgorithmProvider.OpenAlgorithm(AsymmetricAlgorithmNames.EcdsaP256Sha256);
                    CryptographicKey publicKey = provider.ImportPublicKey(
                        publicKeyBuffer,
                        CryptographicPublicKeyBlobType.X509SubjectPublicKeyInfo);
                    string payload = ComputeContentHash(content) + "." + signature.Timestamp.ToString(CultureInfo.InvariantCulture);
                    IBuffer payloadBuffer = CryptographicBuffer.ConvertStringToBinary(payload, BinaryStringEncoding.Utf8);
                    IBuffer payloadHash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).HashData(payloadBuffer);
                    IBuffer signatureBuffer = CryptographicBuffer.DecodeFromBase64String(ToPaddedBase64(signature.Signature));
                    verification.Status = CryptographicEngine.VerifySignatureWithHashInput(publicKey, payloadHash, signatureBuffer)
                        ? CrfSignatureStatus.Verified
                        : CrfSignatureStatus.Tampered;
                }
                catch
                {
                    verification.Status = CrfSignatureStatus.Unavailable;
                }
                return verification;
            }
            catch
            {
                return new CrfSignatureVerificationResult { Status = CrfSignatureStatus.Unavailable };
            }
        }

        internal static string ComputeContentHash(string content)
        {
            string normalized = Normalize(content);
            string[] lines = normalized.Split('\n');
            string canonical = string.Join("\n", lines.Where(line =>
                !line.StartsWith(SignaturePrefix, StringComparison.Ordinal) &&
                !line.StartsWith(VerifyPrefix, StringComparison.Ordinal)));
            IBuffer contentBuffer = CryptographicBuffer.ConvertStringToBinary(canonical, BinaryStringEncoding.Utf8);
            IBuffer hash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256).HashData(contentBuffer);
            return CryptographicBuffer.EncodeToHexString(hash).ToLowerInvariant();
        }

        internal static string Normalize(string content)
        {
            return (content ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private static bool TryParseSignatureLine(string line, out CrfSignatureData signature)
        {
            signature = null;
            if (string.IsNullOrEmpty(line) || !line.EndsWith(" -->", StringComparison.Ordinal))
                return false;

            string value = line.Substring(SignaturePrefix.Length, line.Length - SignaturePrefix.Length - 4).Trim();
            string[] parts = value.Split('.');
            if (parts.Length != 4 || !string.Equals(parts[0], "v1", StringComparison.Ordinal) ||
                !IsValidKeyId(parts[1]) || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp) || timestamp <= 0 ||
                !TryDecodeBase64Url(parts[2], out byte[] signatureBytes) || signatureBytes.Length != 64)
                return false;

            signature = new CrfSignatureData
            {
                KeyId = parts[1],
                Signature = parts[2],
                Timestamp = timestamp
            };
            return true;
        }

        private static async Task<string> GetPublicKeyDerAsync(string keyId)
        {
            if (!IsValidKeyId(keyId))
                return null;

            string cacheKey = GetPublicKeyCacheKey(keyId);
            string cached = ApplicationData.Current.LocalSettings.Values[cacheKey] as string;
            if (IsValidPublicKey(cached))
                return cached;

            await RefreshPublicKeysAsync(keyId);
            cached = ApplicationData.Current.LocalSettings.Values[cacheKey] as string;
            if (IsValidPublicKey(cached))
                return cached;
            return string.Equals(keyId, BuiltInKeyId, StringComparison.Ordinal) && IsValidPublicKey(BuiltInK1PublicKeyDerBase64)
                ? BuiltInK1PublicKeyDerBase64
                : null;
        }

        private static string GetDerBase64(CrfPublicKeyEntry key)
        {
            if (!string.IsNullOrWhiteSpace(key.Der))
                return RemoveWhitespace(key.Der);
            if (!string.IsNullOrWhiteSpace(key.DerBase64))
                return RemoveWhitespace(key.DerBase64);
            if (string.IsNullOrWhiteSpace(key.Pem))
                return null;

            return RemoveWhitespace(key.Pem
                .Replace("-----BEGIN PUBLIC KEY-----", string.Empty)
                .Replace("-----END PUBLIC KEY-----", string.Empty));
        }

        private static string GetPublicKeyCacheKey(string keyId)
        {
            string server = ServerConfig.GetCrfSignatureServerUrl();
            string scope = new string(server.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());
            return PublicKeyCachePrefix + scope + "_" + keyId;
        }

        private static bool IsValidPublicKey(string der)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(der))
                    return false;
                byte[] bytes = Convert.FromBase64String(der);
                if (bytes.Length == 0 || bytes.Length > 2048)
                    return false;
                IBuffer buffer = CryptographicBuffer.DecodeFromBase64String(der);
                AsymmetricKeyAlgorithmProvider.OpenAlgorithm(AsymmetricAlgorithmNames.EcdsaP256Sha256)
                    .ImportPublicKey(buffer, CryptographicPublicKeyBlobType.X509SubjectPublicKeyInfo);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsValidKeyId(string keyId)
        {
            if (string.IsNullOrWhiteSpace(keyId) || keyId.Length > 64)
                return false;
            foreach (char value in keyId)
                if (!char.IsLetterOrDigit(value) && value != '-' && value != '_')
                    return false;
            return true;
        }

        private static bool TryDecodeBase64Url(string value, out byte[] bytes)
        {
            bytes = null;
            try
            {
                if (string.IsNullOrWhiteSpace(value) || value.IndexOf('=') >= 0)
                    return false;
                foreach (char character in value)
                    if (!char.IsLetterOrDigit(character) && character != '-' && character != '_')
                        return false;
                bytes = Convert.FromBase64String(ToPaddedBase64(value));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ToPaddedBase64(string value)
        {
            string base64 = (value ?? string.Empty).Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: return base64 + "==";
                case 3: return base64 + "=";
                default: return base64;
            }
        }

        private static string RemoveWhitespace(string value)
        {
            return new string((value ?? string.Empty).Where(character => !char.IsWhiteSpace(character)).ToArray());
        }

        private sealed class CrfSignResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("signature")]
            public string Signature { get; set; }

            [JsonProperty("ts")]
            public long Timestamp { get; set; }

            [JsonProperty("keyId")]
            public string KeyId { get; set; }
        }

        private sealed class CrfSignAttemptResult
        {
            public bool Unauthorized { get; set; }
            public CrfSignatureData Signature { get; set; }
        }

        private sealed class PublicKeyHttpResult
        {
            public bool Success { get; set; }
            public int StatusCode { get; set; }
            public string Body { get; set; }
        }

        private sealed class CrfPublicKeyResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("keys")]
            public List<CrfPublicKeyEntry> Keys { get; set; }
        }

        private sealed class CrfPublicKeyEntry
        {
            [JsonProperty("keyId")]
            public string KeyId { get; set; }

            [JsonProperty("pem")]
            public string Pem { get; set; }

            [JsonProperty("der")]
            public string Der { get; set; }

            [JsonProperty("derBase64")]
            public string DerBase64 { get; set; }
        }
    }
}
