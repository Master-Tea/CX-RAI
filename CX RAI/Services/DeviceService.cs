using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using Windows.System.Profile;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public sealed class DeviceService
    {
        private const string DeviceIdKey = "RAI_DeviceId";
        private static readonly Lazy<DeviceService> _instance = new Lazy<DeviceService>(() => new DeviceService());
        private readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public static DeviceService Instance => _instance.Value;

        private DeviceService()
        {
        }

        public LoginDevice GetCurrentDevice()
        {
            try
            {
                var device = new EasClientDeviceInformation();
                string deviceName = device.FriendlyName;
                if (string.IsNullOrWhiteSpace(deviceName))
                    deviceName = string.IsNullOrWhiteSpace(device.SystemProductName) ? UiText.T("Windows 设备") : device.SystemProductName;

                return new LoginDevice
                {
                    DeviceName = deviceName,
                    OsName = string.IsNullOrWhiteSpace(device.OperatingSystem) ? "Windows" : device.OperatingSystem,
                    OsVersion = BuildSystemVersion(AnalyticsInfo.VersionInfo.DeviceFamilyVersion),
                    BrowserName = "Edge HTML",
                    IsCurrent = true
                };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[Device] Unable to read device information: " + ex.Message);
                return new LoginDevice
                {
                    DeviceName = UiText.T("Windows 设备"),
                    OsName = "Windows",
                    OsVersion = UiText.T("未知"),
                    BrowserName = "Edge HTML",
                    IsCurrent = true
                };
            }
        }

        public string GetFingerprint() => GetOrCreateDeviceId();

        public async Task<(bool success, List<LoginDevice> active, List<LoginDevice> history, string message)> GetDevicesAsync()
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string token = ServerConfig.GetToken();
                    if (string.IsNullOrWhiteSpace(token) && !await AuthService.Instance.TryRefreshAuthenticationAsync())
                        return (false, null, null, UiText.T("登录已失效，请重新登录后重试。"));
                    token = ServerConfig.GetToken();
                    if (string.IsNullOrWhiteSpace(token))
                        return (false, null, null, UiText.T("登录已失效，请重新登录后重试。"));

                    using (var request = new HttpRequestMessage(HttpMethod.Get, ServerConfig.GetServerUrl() + "/api/user/devices"))
                    {
                        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                        ClientIdentity.AddHeaders(request);
                        using (HttpResponseMessage response = await _httpClient.SendAsync(request))
                        {
                            string responseBody = await response.Content.ReadAsStringAsync();
                            var result = DeserializeResponse(responseBody);
                            if (response.IsSuccessStatusCode && result?.Success == true)
                                return (true, result.Active ?? new List<LoginDevice>(), result.History ?? new List<LoginDevice>(), null);

                            if ((response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                                response.StatusCode == System.Net.HttpStatusCode.Forbidden) && attempt == 0 &&
                                await AuthService.Instance.TryRefreshAuthenticationAsync())
                                continue;

                            return (false, null, null, result?.Error ?? result?.Message ?? UiText.T("无法加载登录设备（HTTP ") + (int)response.StatusCode + "）。");
                        }
                    }
                }

                return (false, null, null, UiText.T("登录已失效，请重新登录后重试。"));
            }
            catch
            {
                return (false, null, null, UiText.T("无法连接服务器以加载登录设备。"));
            }
        }

        private static DeviceResponse DeserializeResponse(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return null;

            try
            {
                return JsonConvert.DeserializeObject<DeviceResponse>(responseBody);
            }
            catch
            {
                return null;
            }
        }

        private static string GetOrCreateDeviceId()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values[DeviceIdKey] is string deviceId && !string.IsNullOrWhiteSpace(deviceId))
                return deviceId;

            deviceId = Guid.NewGuid().ToString("N");
            settings.Values[DeviceIdKey] = deviceId;
            return deviceId;
        }

        private static string BuildSystemVersion(string deviceFamilyVersion)
        {
            if (!ulong.TryParse(deviceFamilyVersion, out ulong value))
                return UiText.T("未知");

            return ((value >> 48) & 0xFFFF) + "." + ((value >> 32) & 0xFFFF) + "." +
                ((value >> 16) & 0xFFFF) + "." + (value & 0xFFFF);
        }

        private class DeviceResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("active")]
            public List<LoginDevice> Active { get; set; }

            [JsonProperty("history")]
            public List<LoginDevice> History { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }

            [JsonProperty("error")]
            public string Error { get; set; }
        }
    }
}
