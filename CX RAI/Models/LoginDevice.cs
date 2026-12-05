using Newtonsoft.Json;

namespace CX_RAI.Models
{
    public class LoginDevice
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("deviceName")]
        public string DeviceName { get; set; }

        [JsonProperty("location")]
        public string Location { get; set; }

        [JsonProperty("browserName")]
        public string BrowserName { get; set; }

        [JsonProperty("browserVersion")]
        public string BrowserVersion { get; set; }

        [JsonProperty("osName")]
        public string OsName { get; set; }

        [JsonProperty("osVersion")]
        public string OsVersion { get; set; }

        [JsonProperty("authMethod")]
        public string AuthMethod { get; set; }

        [JsonProperty("createdAt")]
        public long CreatedAt { get; set; }

        [JsonProperty("lastUsedAt")]
        public long LastUsedAt { get; set; }

        [JsonProperty("expiresAt")]
        public long ExpiresAt { get; set; }

        [JsonProperty("revokedAt")]
        public long? RevokedAt { get; set; }

        [JsonProperty("revokeReason")]
        public string RevokeReason { get; set; }

        [JsonProperty("isActive")]
        public bool IsActive { get; set; }

        [JsonProperty("isCurrent")]
        public bool IsCurrent { get; set; }
    }
}
