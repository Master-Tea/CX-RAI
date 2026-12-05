using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Windows.Security.Credentials;
using Windows.Storage;

namespace CX_RAI.Models
{
    public sealed class CustomApiConfig
    {
        public const string ModelIdPrefix = "custom:";
        private const string LegacyModelId = "custom:api";
        private const string ApiListKey = "RAI_CustomApiList";
        private const string LegacyModelNameKey = "RAI_CustomApiModelName";
        private const string LegacyApiUrlKey = "RAI_CustomApiUrl";
        private const string ApiKeyResourcePrefix = "CX_RAI_CustomApiKey_";
        private const string LegacyApiKeyResource = "CX_RAI_CustomApiKey";
        private const string ApiKeyUserName = "default";

        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string ModelName { get; set; }
        public string ApiUrl { get; set; }
        public bool RequestUsage { get; set; } = true;

        [JsonIgnore]
        public string ApiKey { get; set; }

        [JsonIgnore]
        public string ModelId => ModelIdPrefix + Id;

        [JsonIgnore]
        public bool IsConfigured => !string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(DisplayName) && !string.IsNullOrWhiteSpace(ModelName) &&
            !string.IsNullOrWhiteSpace(ApiUrl) && !string.IsNullOrWhiteSpace(ApiKey);

        public static List<CustomApiConfig> GetAll()
        {
            if (!ServerConfig.IsLoggedIn()) return new List<CustomApiConfig>();
            var settings = ApplicationData.Current.RoamingSettings;
            string serializedConfigs = settings.Values[ApiListKey] as string;
            var configs = string.IsNullOrWhiteSpace(serializedConfigs)
                ? GetLegacyConfig(settings)
                : DeserializeConfigs(serializedConfigs);

            foreach (var config in configs)
                config.ApiKey = GetApiKey(config.Id);
            return configs;
        }

        public static CustomApiConfig GetByModelId(string modelId)
        {
            foreach (var config in GetAll())
                if (string.Equals(config.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
                    return config;
            return null;
        }

        public static bool IsCustomModelId(string modelId)
        {
            return !string.IsNullOrWhiteSpace(modelId) && (modelId.StartsWith(ModelIdPrefix, StringComparison.OrdinalIgnoreCase)
                || modelId.StartsWith("byok:", StringComparison.OrdinalIgnoreCase));
        }

        public static bool HasValidConfiguration(string modelId)
        {
            return GetByModelId(modelId)?.IsConfigured == true;
        }

        public static bool TrySave(string id, string displayName, string modelName, string apiUrl, string apiKey, out string savedId, out string error, bool? requestUsage = null)
        {
            savedId = string.Empty;
            error = string.Empty;
            if (!ServerConfig.IsLoggedIn())
            {
                error = "请先登录 RAI 账号后使用自定义 API。";
                return false;
            }
            displayName = (displayName ?? string.Empty).Trim();
            modelName = (modelName ?? string.Empty).Trim();
            apiKey = (apiKey ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(displayName))
            {
                error = "请输入显示名称。";
                return false;
            }
            if (string.IsNullOrWhiteSpace(modelName))
            {
                error = "请输入 API 模型 ID。";
                return false;
            }

            if (!TryNormalizeApiUrl(apiUrl, out string normalizedApiUrl))
            {
                error = "请输入有效的 HTTPS API URL。可填写服务根地址、/v1 地址或完整 chat/completions 地址。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                error = "请输入 API Key。";
                return false;
            }

            var configs = GetAll();
            var config = configs.Find(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (config == null)
            {
                config = new CustomApiConfig { Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id };
                configs.Add(config);
            }

            config.DisplayName = displayName;
            config.ModelName = modelName;
            config.ApiUrl = normalizedApiUrl;
            config.ApiKey = apiKey;
            if (requestUsage.HasValue) config.RequestUsage = requestUsage.Value;
            SaveConfigs(configs);
            SetApiKey(config.Id, apiKey);
            savedId = config.Id;
            return true;
        }

        public static void Remove(string id)
        {
            var configs = GetAll();
            configs.RemoveAll(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            SaveConfigs(configs);
            RemoveApiKey(id);
        }

        public static void ReplaceAll(List<CustomApiConfig> configs)
        {
            var currentConfigs = GetAll();
            foreach (var config in currentConfigs)
                RemoveApiKey(config.Id);

            SaveConfigs(configs ?? new List<CustomApiConfig>());
            foreach (var config in configs ?? new List<CustomApiConfig>())
                if (!string.IsNullOrWhiteSpace(config.ApiKey))
                    SetApiKey(config.Id, config.ApiKey);
        }

        public static bool TryNormalizeApiUrl(string apiUrl, out string normalizedApiUrl)
        {
            normalizedApiUrl = string.Empty;
            if (!Uri.TryCreate(apiUrl?.Trim(), UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(uri.UserInfo))
            {
                return false;
            }

            var builder = new UriBuilder(uri);
            string path = (builder.Path ?? string.Empty).TrimEnd('/');
            if (!path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                    path += "/chat/completions";
                else
                    path += "/v1/chat/completions";
            }
            builder.Path = path;
            normalizedApiUrl = builder.Uri.AbsoluteUri;
            return true;
        }

        private static List<CustomApiConfig> DeserializeConfigs(string serializedConfigs)
        {
            try
            {
                var configs = JsonConvert.DeserializeObject<List<CustomApiConfig>>(serializedConfigs) ?? new List<CustomApiConfig>();
                foreach (var config in configs)
                    if (string.IsNullOrWhiteSpace(config?.DisplayName))
                        config.DisplayName = config?.ModelName;
                configs.RemoveAll(item => string.IsNullOrWhiteSpace(item?.Id) || string.IsNullOrWhiteSpace(item.DisplayName) || string.IsNullOrWhiteSpace(item.ModelName) || string.IsNullOrWhiteSpace(item.ApiUrl));
                return configs;
            }
            catch (JsonException)
            {
                return new List<CustomApiConfig>();
            }
        }

        private static List<CustomApiConfig> GetLegacyConfig(ApplicationDataContainer settings)
        {
            string modelName = settings.Values[LegacyModelNameKey] as string ?? string.Empty;
            string apiUrl = settings.Values[LegacyApiUrlKey] as string ?? string.Empty;
            if (string.IsNullOrWhiteSpace(modelName) || string.IsNullOrWhiteSpace(apiUrl))
                return new List<CustomApiConfig>();

            return new List<CustomApiConfig>
            {
                new CustomApiConfig { Id = "api", DisplayName = modelName, ModelName = modelName, ApiUrl = apiUrl }
            };
        }

        private static void SaveConfigs(List<CustomApiConfig> configs)
        {
            var settings = ApplicationData.Current.RoamingSettings;
            settings.Values[ApiListKey] = JsonConvert.SerializeObject(configs ?? new List<CustomApiConfig>());
            settings.Values.Remove(LegacyModelNameKey);
            settings.Values.Remove(LegacyApiUrlKey);
        }

        private static string GetApiKey(string id)
        {
            string apiKey = GetCredentialPassword(ApiKeyResourcePrefix + id);
            return !string.IsNullOrWhiteSpace(apiKey) || !string.Equals(ModelIdPrefix + id, LegacyModelId, StringComparison.OrdinalIgnoreCase)
                ? apiKey
                : GetCredentialPassword(LegacyApiKeyResource);
        }

        private static void SetApiKey(string id, string apiKey)
        {
            RemoveApiKey(id);
            new PasswordVault().Add(new PasswordCredential(ApiKeyResourcePrefix + id, ApiKeyUserName, apiKey));
            if (string.Equals(ModelIdPrefix + id, LegacyModelId, StringComparison.OrdinalIgnoreCase))
                RemoveCredential(LegacyApiKeyResource);
        }

        private static void RemoveApiKey(string id)
        {
            RemoveCredential(ApiKeyResourcePrefix + id);
            if (string.Equals(ModelIdPrefix + id, LegacyModelId, StringComparison.OrdinalIgnoreCase))
                RemoveCredential(LegacyApiKeyResource);
        }

        private static string GetCredentialPassword(string resource)
        {
            try
            {
                var credential = new PasswordVault().Retrieve(resource, ApiKeyUserName);
                credential.RetrievePassword();
                return credential.Password ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static void RemoveCredential(string resource)
        {
            try
            {
                var vault = new PasswordVault();
                vault.Remove(vault.Retrieve(resource, ApiKeyUserName));
            }
            catch (Exception)
            {
                // The credential may not have been stored on this device yet.
            }
        }
    }
}
