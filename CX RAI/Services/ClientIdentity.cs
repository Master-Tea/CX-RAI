using System;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.ApplicationModel;
using Windows.System;
using Windows.System.Profile;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public static class ClientIdentity
    {
        private const string ClientKeyHeaderName = "X-RAI-Client-Key";
        private const string SoftwareClientKey = "rai_app_v1_vdh8RZxKo0P8G2L0_r2orJYz7-I7oGovNFJ5xPmAN2iF0GEyTYEnn2pNzTBE";

        public static void AddHeaders(HttpRequestMessage request)
        {
            request.Headers.TryAddWithoutValidation(ClientKeyHeaderName, SoftwareClientKey);

            request.Headers.TryAddWithoutValidation("User-Agent", GetUserAgent());
            request.Headers.TryAddWithoutValidation("X-RAI-Device-Name", DeviceService.Instance.GetCurrentDevice().DeviceName);
            request.Headers.TryAddWithoutValidation("X-RAI-Device-Fingerprint", DeviceService.Instance.GetFingerprint());
        }

        public static void AddHeaders(Windows.Web.Http.HttpRequestMessage request)
        {
            request.Headers.Append(ClientKeyHeaderName, SoftwareClientKey);

            request.Headers.Append("User-Agent", GetUserAgent());
            request.Headers.Append("X-RAI-Device-Name", DeviceService.Instance.GetCurrentDevice().DeviceName);
            request.Headers.Append("X-RAI-Device-Fingerprint", DeviceService.Instance.GetFingerprint());
        }

        public static async Task<(bool success, string message)> VerifyCapabilitiesAsync()
        {
            try
            {
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                using (var request = new HttpRequestMessage(HttpMethod.Get, ServerConfig.GetServerUrl() + "/api/client/capabilities"))
                {
                    AddHeaders(request);
                    using (HttpResponseMessage response = await client.SendAsync(request))
                    {
                        string body = await response.Content.ReadAsStringAsync();
                        var result = JsonConvert.DeserializeObject<CapabilityResponse>(body);
                        if (response.IsSuccessStatusCode && result?.Success == true)
                            return (true, null);

                        return (false, result?.Error ?? result?.Message ?? UiText.T("软件客户端身份验证失败（HTTP ") + (int)response.StatusCode + "）。");
                    }
                }
            }
            catch
            {
                return (false, UiText.T("无法连接服务器以验证软件客户端身份。"));
            }
        }

        private static string GetUserAgent()
        {
            var version = Package.Current.Id.Version;
            string systemVersion = GetWindowsInternalVersion();
            string arch = GetArchitectureSuffix();
            return "Mozilla/5.0 (Windows NT 10.0" + arch + "; WindowsBuild/" + systemVersion + ") AppleWebKit/537.36 (KHTML, like Gecko) " +
                "Chrome/42.0.2311.135 Safari/537.36 Edge/18." + version.Build +
                " CX-RAI/" + version.Major + "." + version.Minor + "." + version.Build;
        }

        private static string GetArchitectureSuffix()
        {
            switch (Package.Current.Id.Architecture)
            {
                case ProcessorArchitecture.X86:
                    return "; Win32; x86";
                case ProcessorArchitecture.Arm:
                    return "; ARM";
                case ProcessorArchitecture.Arm64:
                    return "; ARM64";
                default:
                    return "; Win64; x64";
            }
        }

        private static string GetWindowsInternalVersion()
        {
            if (!ulong.TryParse(AnalyticsInfo.VersionInfo.DeviceFamilyVersion, out ulong value))
                return "10.0";

            return ((value >> 48) & 0xFFFF) + "." + ((value >> 32) & 0xFFFF) + "." +
                ((value >> 16) & 0xFFFF) + "." + (value & 0xFFFF);
        }

        private class CapabilityResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }

            [JsonProperty("error")]
            public string Error { get; set; }
        }
    }
}
