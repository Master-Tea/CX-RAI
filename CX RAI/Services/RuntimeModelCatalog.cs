using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    internal sealed class RuntimeModel
    {
        internal string Id, Name;
        internal bool Enabled = true, SupportsThinking = true, CanDisableThinking = true;
        internal bool AwaitingServer;
        internal string DisplayName => AwaitingServer ? Name + UiText.Get("（服务端未就绪）", " (server not ready)", "（伺服器尚未就緒）") : Name;
        internal string[] Profiles = new[] { "auto", "low", "medium", "high", "xhigh", "max" };
        internal int SoftLimit = 258000, HardLimit = 272000;
    }

    internal static class RuntimeModelCatalog
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12) };
        private static string _server;
        private static DateTime _updated;
        private static Task _refresh;
        private static List<RuntimeModel> _models = Builtins();
        internal static string SmartModel = "gpt-6-luna", SmartEffort = "auto", FastModel = "gpt-6-luna", FastEffort = "none";
        internal static string ThinkingModel = "gpt-6.2-sol", ThinkingEffort = "auto";
        private static List<RuntimeModel> Builtins() => new List<RuntimeModel> {
            new RuntimeModel { Id = "gpt-6.2-sol", Name = "GPT 6.2 Sol", CanDisableThinking = false },
            new RuntimeModel { Id = "gpt-6.2-astra", Name = "GPT 6.2 Astra", CanDisableThinking = false },
            new RuntimeModel { Id = "deepseek-v4.1-flash", Name = "DeepSeek V4.1 Flash", SoftLimit = 400000, HardLimit = 1000000, Profiles = new[] { "auto", "high", "max" } },
            new RuntimeModel { Id = "gpt-6-luna", Name = "GPT 6 Luna", CanDisableThinking = true, Profiles = new[] { "auto", "low", "medium", "high", "xhigh", "max" } }
        };
        internal static IReadOnlyList<RuntimeModel> Models => _models.Where(m => m.Enabled).ToList();
        internal static IEnumerable<RuntimeModel> MenuModels => _models.Where(m => m.Enabled || m.AwaitingServer);
        internal static RuntimeModel Find(string id) => _models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
        internal static RuntimeModel Resolve(string id)
        {
            string resolved = id == "auto" ? (ServerConfig.GetThinkingModeEnabled() ? SmartModel : FastModel) :
                id == "fast" ? FastModel : id == "thinking" ? ThinkingModel : id;
            return Find(resolved) ?? new RuntimeModel { Id = resolved, Name = resolved,
                SoftLimit = (resolved ?? "").StartsWith("deepseek", StringComparison.OrdinalIgnoreCase) ? 400000 : 258000,
                HardLimit = (resolved ?? "").StartsWith("deepseek", StringComparison.OrdinalIgnoreCase) ? 1000000 : 272000 };
        }
        internal static RuntimeModel ResolveForThinkingMode(string id, bool thinkingEnabled)
        {
            string resolved = id == "auto" ? (thinkingEnabled ? SmartModel : FastModel) : id;
            return Find(resolved) ?? new RuntimeModel { Id = resolved, Name = resolved };
        }
        internal static string NormalizeProfile(string modelId, string profile)
        {
            // Saved thinking tiers belong to the enabled-thinking route, even while
            // Auto temporarily uses the fast route with thinking switched off.
            var model = ResolveForThinkingMode(modelId, true);
            if (model.Profiles.Length == 0) return null;
            if (model.Profiles.Contains(profile, StringComparer.OrdinalIgnoreCase)) return profile;
            return model.Profiles.FirstOrDefault(p => string.Equals(p, "auto", StringComparison.OrdinalIgnoreCase)) ?? model.Profiles[0];
        }
        internal static Task RefreshAsync(bool force = false)
        {
            if (_server != ServerConfig.GetServerUrl()) ResetServer();
            if (_refresh != null && !_refresh.IsCompleted) return _refresh;
            if (!force && _server == ServerConfig.GetServerUrl() && DateTime.UtcNow - _updated < TimeSpan.FromMinutes(2)) return Task.CompletedTask;
            return _refresh = RefreshCoreAsync();
        }
        private static void ResetServer()
        {
            _models = Builtins(); _server = ServerConfig.GetServerUrl(); _updated = DateTime.MinValue;
            SmartModel = "gpt-6-luna"; SmartEffort = "auto"; FastModel = "gpt-6-luna"; FastEffort = "none"; ThinkingModel = "gpt-6.2-sol"; ThinkingEffort = "auto";
        }
        private static async Task RefreshCoreAsync()
        {
            string server = ServerConfig.GetServerUrl();
            try
            {
                using (var response = await Client.GetAsync(server + "/api/models/availability").ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var data = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (server != ServerConfig.GetServerUrl()) return;
                    Apply(data); _server = server; _updated = DateTime.UtcNow;
                }
            }
            catch { if (_server != ServerConfig.GetServerUrl()) ResetServer(); }
        }
        internal static void Apply(JObject data)
        {
            var models = new List<RuntimeModel>();
            var definitions = data["models"] as JArray;
            var builtins = Builtins();
            var pending = new HashSet<string>();
            if (definitions != null) foreach (JObject item in definitions.OfType<JObject>())
            {
                string id = item.Value<string>("id");
                if (string.IsNullOrWhiteSpace(id) || id.Length > 160) continue;
                if (id == "gpt-6.1-sol" || id == "gpt-6-astra")
                {
                    if (item.Value<bool?>("enabled") != false) pending.Add(id == "gpt-6.1-sol" ? "gpt-6.2-sol" : "gpt-6.2-astra");
                    continue;
                }
                var fallback = builtins.FirstOrDefault(m => m.Id == id) ?? new RuntimeModel();
                var profiles = (item["thinkingProfiles"] as JArray)?.Values<string>().Where(p => new[] { "auto", "minimal", "low", "medium", "high", "xhigh", "max", "ultra" }.Contains(p)).Distinct().ToArray();
                models.Add(new RuntimeModel { Id = id, Name = item.Value<string>("name") ?? id, Enabled = item.Value<bool?>("enabled") ?? true,
                    SupportsThinking = item.Value<bool?>("supportsThinking") ?? true, CanDisableThinking = item.Value<bool?>("canDisableThinking") ?? fallback.CanDisableThinking,
                    Profiles = item.Value<bool?>("supportsThinking") == false ? new string[0] : profiles ?? fallback.Profiles, SoftLimit = item.Value<int?>("compressionThreshold") ?? fallback.SoftLimit,
                    HardLimit = item.Value<int?>("contextWindow") ?? fallback.HardLimit });
            }
            if (definitions != null)
            {
                foreach (var replacement in builtins.Where(m => pending.Contains(m.Id) && !models.Any(listed => listed.Id == m.Id)))
                {
                    replacement.Enabled = false;
                    replacement.AwaitingServer = true;
                    models.Add(replacement);
                }
                _models = models;
            }
            var disabled = (data["disabledModels"] as JArray)?.Values<string>().ToList();
            if (disabled != null) foreach (var model in _models) if (disabled.Contains(model.Id)) model.Enabled = false;
            var defaults = data["smartDefaults"] as JObject;
            if (defaults != null)
            {
                SmartModel = defaults.Value<string>("model") ?? defaults.Value<string>("smart_default_model") ?? SmartModel;
                SmartEffort = defaults.Value<string>("reasoningProfile") ?? defaults.Value<string>("smart_reasoning_profile") ?? SmartEffort;
                FastModel = defaults.Value<string>("fastModel") ?? defaults.Value<string>("fast_default_model") ?? FastModel;
                FastEffort = defaults.Value<string>("fastReasoningProfile") ?? defaults.Value<string>("fast_reasoning_profile") ?? FastEffort;
            }
            var fast = data["fastDefaults"] as JObject;
            if (fast != null) { FastModel = fast.Value<string>("model") ?? FastModel; FastEffort = fast.Value<string>("reasoningProfile") ?? FastEffort; }
            var thinking = data["thinkingDefaults"] as JObject;
            if (thinking != null) { ThinkingModel = thinking.Value<string>("model") ?? ThinkingModel; ThinkingEffort = thinking.Value<string>("reasoningProfile") ?? ThinkingEffort; }
            var policies = data["contextPolicies"] as JObject;
            if (policies != null) foreach (var model in _models)
            {
                var policy = policies[model.Id] as JObject;
                if (policy == null) continue;
                model.SoftLimit = policy.Value<int?>("compressionThreshold") ?? policy.Value<int?>("softLimit") ?? model.SoftLimit;
                model.HardLimit = policy.Value<int?>("contextWindow") ?? policy.Value<int?>("hardLimit") ?? model.HardLimit;
            }
            foreach (var model in _models) if (model.SoftLimit <= 0 || model.HardLimit < model.SoftLimit)
            { model.SoftLimit = 258000; model.HardLimit = 272000; }
            if (Find(SmartModel)?.Enabled != true) SmartModel = _models.FirstOrDefault(m => m.Enabled)?.Id ?? "gpt-6-luna";
            if (Find(FastModel)?.Enabled != true) FastModel = _models.FirstOrDefault(m => m.Enabled && m.CanDisableThinking)?.Id ?? "gpt-6-luna";
            SmartEffort = NormalizeProfile(SmartModel, SmartEffort) ?? "low";
            if (Find(FastModel)?.CanDisableThinking != true) FastEffort = "none";
            if (Find(ThinkingModel)?.Enabled != true) ThinkingModel = SmartModel;
            ThinkingEffort = NormalizeProfile(ThinkingModel, ThinkingEffort) ?? "auto";
        }
    }
}
