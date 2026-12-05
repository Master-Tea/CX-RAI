using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Foundation.Collections;
using Windows.Storage;
using Windows.System.Profile;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// cxrai_setting 工具：对话式设置管理。
    /// - 服务端提供设置项注册表（GET /api/cxrai/settings-registry），UWP 拉取并缓存；
    /// - 执行时按注册表过滤当前端（桌面/移动）支持的设置项；
    /// - bool/string/number 走通用 LocalSettings 持久化（registry 新增项无需重打包即支持）；
    /// - action（clear_cache 等）与 list（custom_api 等）走本地实现；
    /// - 结果统一 {success:true,...} 或 {success:false,error:"错误码"}。
    /// </summary>
    internal static class SettingsToolService
    {
        // ── 缓存与配置 ────────────────────────────────────────────────────────

        private const string RegistryCacheKey = "RAI_SettingTool_Registry";
        private const string RegistryVersionKey = "RAI_SettingTool_RegistryVersion";
        private const string RegistryLastFetchKey = "RAI_SettingTool_RegistryLastFetch";
        private const string SettingValuePrefix = "RAI_SettingTool_Val_";
        private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);

        private static readonly Lazy<HttpClient> _httpClient = new Lazy<HttpClient>(() =>
            new HttpClient { Timeout = TimeSpan.FromSeconds(15) });

        private static readonly SemaphoreSlim RegistryLock = new SemaphoreSlim(1, 1);
        private static Dictionary<string, JObject> _registry = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
        private static long _registryVersion;
        private static DateTimeOffset _lastFetchUtc;

        private static bool IsMobileDevice => DeviceCompatibilityService.IsWindowsMobile;

        private static bool IsDesktopDevice => DeviceCompatibilityService.UseDesktopWinUi;

        // ── 注册表：拉取 / 缓存 / 过滤 ─────────────────────────────────────────

        /// <summary>确保注册表已加载（无缓存时尝试拉取，失败静默用空注册表）。</summary>
        public static async Task EnsureRegistryLoadedAsync()
        {
            if (_registry.Count > 0)
            {
                if (DateTimeOffset.UtcNow - _lastFetchUtc > RefreshInterval)
                    _ = Task.Run(() => RefreshRegistryAsync());
                return;
            }
            LoadRegistryFromCache();
            if (_registry.Count == 0)
                await RefreshRegistryAsync();
        }

        /// <summary>从服务端拉取注册表并缓存；失败用旧缓存；版本变化即刷新。</summary>
        public static async Task RefreshRegistryAsync()
        {
            try
            {
                string serverUrl = ServerConfig.GetServerUrl();
                if (string.IsNullOrWhiteSpace(serverUrl))
                    return;
                string url = serverUrl.TrimEnd('/') + "/api/cxrai/settings-registry";
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    string token = ServerConfig.GetToken();
                    if (!string.IsNullOrEmpty(token))
                        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    ClientIdentity.AddHeaders(request);

                    using (HttpResponseMessage response = await _httpClient.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            return;
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        JObject payload = JObject.Parse(body);
                        long version = payload.Value<long?>("version") ?? 0;
                        JObject items = payload["items"] as JObject;
                        if (items == null)
                            return;

                        await RegistryLock.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            _registry = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                            foreach (var pair in items)
                            {
                                if (pair.Value is JObject item)
                                    _registry[pair.Key] = item;
                            }
                            _registryVersion = version;
                            _lastFetchUtc = DateTimeOffset.UtcNow;
                            PersistRegistryCache();
                        }
                        finally
                        {
                            RegistryLock.Release();
                        }
                    }
                }
            }
            catch
            {
                // 拉取失败：静默使用缓存（无缓存则空注册表，工具如实报错）
            }
        }

        private static void LoadRegistryFromCache()
        {
            try
            {
                IPropertySet settings = ApplicationData.Current.LocalSettings.Values;
                string cached = settings[RegistryCacheKey] as string;
                object versionObj = settings[RegistryVersionKey];
                object lastFetchObj = settings[RegistryLastFetchKey];
                if (string.IsNullOrWhiteSpace(cached))
                    return;
                JObject payload = JObject.Parse(cached);
                JObject items = payload["items"] as JObject;
                if (items == null)
                    return;
                var registry = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in items)
                {
                    if (pair.Value is JObject item)
                        registry[pair.Key] = item;
                }
                _registry = registry;
                _registryVersion = versionObj is long l ? l : (versionObj != null ? Convert.ToInt64(versionObj) : 0);
                if (lastFetchObj is DateTimeOffset dt)
                    _lastFetchUtc = dt;
            }
            catch
            {
            }
        }

        private static void PersistRegistryCache()
        {
            try
            {
                IPropertySet settings = ApplicationData.Current.LocalSettings.Values;
                var payload = new JObject { ["version"] = _registryVersion, ["items"] = new JObject() };
                foreach (var pair in _registry)
                    payload["items"][pair.Key] = pair.Value;
                settings[RegistryCacheKey] = payload.ToString(Formatting.None);
                settings[RegistryVersionKey] = _registryVersion;
                settings[RegistryLastFetchKey] = _lastFetchUtc;
            }
            catch
            {
            }
        }

        private static bool IsItemSupportedOnCurrentPlatform(JObject item)
        {
            try
            {
                bool desktop = item.Value<bool?>("desktop") ?? false;
                bool mobile = item.Value<bool?>("mobile") ?? false;
                return IsMobileDevice ? mobile : desktop;
            }
            catch
            {
                return true;
            }
        }

        private static JObject FindRegistryItem(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            if (_registry.TryGetValue(name, out JObject item))
                return item;
            // 模糊匹配：包含关系
            return _registry.FirstOrDefault(p => p.Key.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).Value;
        }

        private static string GetItemType(JObject item) => item?.Value<string>("type") ?? "bool";

        private static string GetItemDesc(JObject item) => item?.Value<string>("desc") ?? string.Empty;

        private static bool IsUiStyleName(string name) =>
            string.Equals(name, "ui_style", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "界面风格", StringComparison.Ordinal);

        // ── 本地设置目录（实现层）：通知子项 / auto_start / custom_api / clear_cache ──

        private static readonly string[] NotificationSubItems =
        {
            "reply_notification", "image_notification", "tool_permission_notification", "tool_file_notification"
        };

        private static string NotificationSubDesc(string name)
        {
            switch (name)
            {
                case "reply_notification": return "回复通知";
                case "image_notification": return "图片下载完成通知";
                case "tool_permission_notification": return "工具授权请求通知";
                case "tool_file_notification": return "文件生成/修改完成通知";
                default: return name;
            }
        }

        private static bool IsNotificationGroupName(string name) =>
            string.Equals(name, "notifications", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "通知", StringComparison.Ordinal)
            || string.Equals(name, "notification", StringComparison.OrdinalIgnoreCase);

        private static bool GetNotificationSubValue(string name)
        {
            switch (name)
            {
                case "reply_notification": return ServerConfig.GetReplyWindowsNotificationEnabled();
                case "image_notification": return ServerConfig.GetImageDownloadNotificationEnabled();
                case "tool_permission_notification": return ServerConfig.GetToolPermissionNotificationEnabled();
                case "tool_file_notification": return ServerConfig.GetToolFileNotificationEnabled();
                default: return true;
            }
        }

        private static void SetNotificationSubValue(string name, bool value)
        {
            switch (name)
            {
                case "reply_notification": ServerConfig.SetReplyWindowsNotificationEnabled(value); break;
                case "image_notification": ServerConfig.SetImageDownloadNotificationEnabled(value); break;
                case "tool_permission_notification": ServerConfig.SetToolPermissionNotificationEnabled(value); break;
                case "tool_file_notification": ServerConfig.SetToolFileNotificationEnabled(value); break;
            }
        }

        private static async Task<string> ReadAutoStartAsync()
        {
            try
            {
                if (!CommandBridgeService.IsSupported)
                    return "false";
                CommandBridgeService.AutoStartResult result = await CommandBridgeService.Instance.GetAutoStartEnabledAsync(CancellationToken.None).ConfigureAwait(false);
                return result.Success ? (result.Enabled ? "true" : "false") : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        // ── 工具入口 ──────────────────────────────────────────────────────────

        public static async Task<string> ExecuteAsync(JObject args, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureRegistryLoadedAsync();

            string action = Value(args, "action");
            string name = Value(args, "name");
            JToken valueToken = args?["value"];

            if (string.IsNullOrWhiteSpace(action))
                return Json(new { success = false, error = "INVALID_ARGS", message = "action 不能为空（list / get / set）" });

            switch (action.ToLowerInvariant())
            {
                case "list":
                    return await ListAsync(name);
                case "get":
                    return await GetAsync(name);
                case "set":
                    return await SetAsync(name, valueToken);
                case "resolve":
                    return await ResolveAsync(name);
                default:
                    return Json(new { success = false, error = "INVALID_ARGS", message = "action 仅支持 list / get / set / resolve" });
            }
        }

        // ── resolve：意图映射（模型零负担，把自然语言意图映射到具体设置项并执行）──

        private static async Task<string> ResolveAsync(string description)
        {
            string intent = (description ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(intent))
                return Json(new { success = false, error = "INVALID_ARGS", message = "resolve 需要 name（意图描述）" });

            string lower = intent.ToLowerInvariant();

            if (ContainsAny(lower, "界面风格", "MDL2", "ui_style", "interface style"))
                return await GetAsync("ui_style");

            // 缓存类：识别具体类别并直接执行
            string cacheCategory = null;
            if (ContainsAny(lower, "图片缓存", "图片", "生成图片", "image"))
                cacheCategory = "images";
            else if (ContainsAny(lower, "会话消息", "历史消息", "消息缓存", "聊天记录", "message"))
                cacheCategory = "messages";
            else if (ContainsAny(lower, "第三方", "本地对话", "custom"))
                cacheCategory = "custom";
            else if (ContainsAny(lower, "全部缓存", "所有缓存", "all"))
                cacheCategory = "all";
            else if (ContainsAny(lower, "缓存", "cache", "清除"))
                cacheCategory = "images"; // 通用「清缓存」默认图片缓存（安全类别）
            if (cacheCategory != null)
                return await ExecuteActionAsync("clear_cache", new JValue(cacheCategory));

            // 通知类：识别开/关方向
            if (ContainsAny(lower, "通知", "notification"))
            {
                bool? on = ExtractOnOff(intent);
                if (on.HasValue)
                    return await SetAsync("notifications", new JValue(on.Value));
                return await ListAsync("notifications");
            }

            // 开机自启
            if (ContainsAny(lower, "自启", "自启动", "开机", "自动启动", "auto_start"))
            {
                bool? on = ExtractOnOff(intent);
                if (on.HasValue)
                    return await SetAsync("auto_start", new JValue(on.Value));
                return await GetAsync("auto_start");
            }

            // 自定义 API 列表
            if (ContainsAny(lower, "自定义api", "自定义 api", "api列表", "api 列表", "custom_api"))
                return await GetListValueAsync("custom_api");

            // 未匹配：返回可用清单，模型据此用 set 指定
            var available = new JArray();
            foreach (var pair in _registry)
            {
                if (IsItemSupportedOnCurrentPlatform(pair.Value))
                    available.Add(pair.Key);
            }
            if (IsItemSupportedOnCurrentPlatform(FindRegistryItem("notifications")))
                available.Add("notifications");
            if (!available.Contains("clear_cache"))
                available.Add("clear_cache");
            if (!available.Contains("custom_api"))
                available.Add("custom_api");
            if (!available.Contains("auto_start"))
                available.Add("auto_start");
            if (!available.Contains("ui_style"))
                available.Add("ui_style");
            return Json(new
            {
                success = false,
                error = "SETTING_RESOLVE_UNKNOWN",
                available,
                message = "无法识别意图「" + intent + "」。可用设置项：" + string.Join("、", available) + "，请用 set 指定。",
                output = "无法识别意图「" + intent + "」。可用设置项：" + string.Join("、", available) + "，请用 set 指定。"
            });
        }

        private static bool ContainsAny(string text, params string[] keywords)
        {
            foreach (string keyword in keywords)
            {
                if (text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>从意图描述提取开/关方向：关/关闭/禁用/off/no → false；开/开启/启用/on/yes → true；无法判定 → null。</summary>
        private static bool? ExtractOnOff(string intent)
        {
            string lower = intent.ToLowerInvariant();
            if (ContainsAny(lower, "关", "关闭", "禁用", "off", "no"))
                return false;
            if (ContainsAny(lower, "开", "开启", "启用", "打开", "on", "yes"))
                return true;
            return null;
        }

        // ── list：列出当前端可用设置项（通知组展开 + 反问用户）────────────────

        private static async Task<string> ListAsync(string name)
        {
            bool notificationsGroup = IsNotificationGroupName(name);
            var entries = new List<Tuple<string, string, string, string>>(); // name, type, desc, value

            if (string.IsNullOrWhiteSpace(name) || IsUiStyleName(name))
                entries.Add(Tuple.Create("ui_style", "string", "界面风格（system/mdl2/current；重启后生效）", UiStyleService.GetPreference()));

            if (notificationsGroup || string.IsNullOrWhiteSpace(name))
            {
                // 通知组：展开为 4 个子项（决策：列出并反问用户关闭第几个/全部）
                JObject groupItem = FindRegistryItem("notifications");
                if (groupItem == null || IsItemSupportedOnCurrentPlatform(groupItem))
                {
                    foreach (string sub in NotificationSubItems)
                    {
                        entries.Add(Tuple.Create(sub, "bool", NotificationSubDesc(sub), GetNotificationSubValue(sub) ? "开" : "关"));
                    }
                }
            }

            foreach (var pair in _registry)
            {
                if (IsUiStyleName(pair.Key)) continue;
                JObject item = pair.Value;
                if (!IsItemSupportedOnCurrentPlatform(item))
                    continue;
                if (!string.IsNullOrWhiteSpace(name)
                    && pair.Key.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0
                    && !IsNotificationGroupName(name))
                    continue;
                // 通知组已在上面展开，跳过组本身
                if (IsNotificationGroupName(pair.Key))
                    continue;
                entries.Add(Tuple.Create(pair.Key, GetItemType(item), GetItemDesc(item), await DescribeValueAsync(pair.Key)));
            }

            if (entries.Count == 0)
                return Json(new { success = true, action = "list", items = new JArray(), message = "当前端没有可用的设置项。" });

            var itemArray = new JArray();
            for (int i = 0; i < entries.Count; i++)
            {
                itemArray.Add(new JObject
                {
                    ["index"] = i + 1,
                    ["name"] = entries[i].Item1,
                    ["type"] = entries[i].Item2,
                    ["desc"] = entries[i].Item3,
                    ["value"] = entries[i].Item4
                });
            }

            string message;
            if (notificationsGroup || entries.Count > 1)
            {
                var lines = new System.Text.StringBuilder();
                lines.Append("目前找到 " + entries.Count + " 个和" + (string.IsNullOrWhiteSpace(name) ? "设置" : "通知") + "相关的设置项：");
                for (int i = 0; i < entries.Count; i++)
                    lines.Append("\n" + (i + 1) + ". " + entries[i].Item3 + "（当前：" + entries[i].Item4 + "）");
                lines.Append("\n需要我帮你处理第几个？还是需要全部处理？");
                message = lines.ToString();
            }
            else
            {
                message = "找到设置项：" + entries[0].Item3 + "（当前：" + entries[0].Item4 + "）。";
            }

            return Json(new { success = true, action = "list", items = itemArray, message, output = message });
        }

        // ── get：读取某设置项当前值 ───────────────────────────────────────────

        private static async Task<string> GetAsync(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, error = "INVALID_ARGS", message = "name 不能为空" });

            if (IsUiStyleName(name))
                return Json(new { success = true, action = "get", name = "ui_style", type = "string",
                    value = UiStyleService.GetPreference(), effective = UiStyleService.IsMdl2 ? "mdl2" : "current",
                    requires_restart = UiStyleService.PreferenceRequiresRestart,
                    options = DeviceCompatibilityService.IsWindows11 ? new[] { "system", "mdl2", "current" } : new[] { "system", "mdl2" },
                    output = "界面风格偏好：" + UiStyleService.GetPreference() + "；当前生效：" +
                        (UiStyleService.IsMdl2 ? "Windows 10 MDL2" : "Windows 11") +
                        (UiStyleService.PreferenceRequiresRestart ? "；完全退出（包括托盘）再打开后生效" : "") });

            if (IsNotificationGroupName(name))
                return Json(new { success = true, action = "get", name, type = "bool", value = AllNotificationsOn(), output = AllNotificationsOn() ? "全部通知已开启" : "部分通知已关闭" });

            if (NotificationSubItems.Contains(name, StringComparer.OrdinalIgnoreCase))
                return Json(new { success = true, action = "get", name, type = "bool", value = GetNotificationSubValue(name), output = NotificationSubDesc(name) + "：" + (GetNotificationSubValue(name) ? "开" : "关") });

            if (string.Equals(name, "auto_start", StringComparison.OrdinalIgnoreCase))
            {
                string autoStart = await ReadAutoStartAsync().ConfigureAwait(false);
                return Json(new { success = true, action = "get", name, type = "bool", value = autoStart, output = "开机自启：" + (autoStart == "true" ? "开" : (autoStart == "false" ? "关" : "未知")) });
            }
            if (string.Equals(name, "clear_cache", StringComparison.OrdinalIgnoreCase))
                return Json(new { success = true, action = "get", name, type = "action", value = "可执行操作", output = "clear_cache 为操作：用 set 触发，会先询问要清理哪一类缓存" });
            if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase))
                return await GetListValueAsync(name);

            JObject item = FindRegistryItem(name);
            if (item == null)
                return Json(new { success = false, error = "SETTING_NOT_FOUND", message = "未找到设置项：" + name });
            if (!IsItemSupportedOnCurrentPlatform(item))
                return Json(new { success = false, error = "SETTING_NOT_SUPPORTED", message = GetItemDesc(item) + "仅" + (IsMobileDevice ? "移动" : "桌面") + "版支持" });

            switch (GetItemType(item))
            {
                case "action":
                    return Json(new { success = true, action = "get", name, type = "action", value = "可执行操作", output = "该设置项为操作类型（" + GetItemDesc(item) + "），请用 set 触发。" });
                case "list":
                {
                    string listValue = await GetListValueAsync(name);
                    return Json(new { success = true, action = "get", name, type = "list", value = listValue, output = listValue });
                }
                default:
                {
                    string current = ReadGenericValue(name);
                    return Json(new { success = true, action = "get", name, type = GetItemType(item), value = current, output = GetItemDesc(item) + "：" + current });
                }
            }
        }

        private static bool AllNotificationsOn() =>
            GetReplyWindowsNotificationEnabled() && GetImageDownloadNotificationEnabled()
            && GetToolPermissionNotificationEnabled() && GetToolFileNotificationEnabled();

        private static bool GetReplyWindowsNotificationEnabled() => ServerConfig.GetReplyWindowsNotificationEnabled();
        private static bool GetImageDownloadNotificationEnabled() => ServerConfig.GetImageDownloadNotificationEnabled();
        private static bool GetToolPermissionNotificationEnabled() => ServerConfig.GetToolPermissionNotificationEnabled();
        private static bool GetToolFileNotificationEnabled() => ServerConfig.GetToolFileNotificationEnabled();

        // ── set：修改设置项（返回 old/new 供撤销）──────────────────────────────

        private static async Task<string> SetAsync(string name, JToken valueToken)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, error = "INVALID_ARGS", message = "name 不能为空" });

            if (IsUiStyleName(name))
            {
                string target = valueToken?.Type == JTokenType.String ? valueToken.Value<string>() : null;
                if (!UiStylePolicy.IsValidPreference(target))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "ui_style 需要 system / mdl2 / current" });
                if (target == "current" && !DeviceCompatibilityService.IsWindows11)
                    return Json(new { success = false, error = "SETTING_NOT_SUPPORTED", message = "当前 Windows 11 界面仅支持 Windows 11 电脑" });
                string old = UiStyleService.GetPreference();
                UiStyleService.SetPreference(target);
                string message = "已保存界面风格：" + target + (UiStyleService.PreferenceRequiresRestart
                    ? "。完全退出 CX RAI（包括托盘）后重新打开生效。" : "。当前使用的界面风格无需更改。");
                return Json(new { success = true, name = "ui_style", action = "set", value = target, old_value = old,
                    new_value = target, undoable = true, requires_restart = UiStyleService.PreferenceRequiresRestart, output = message });
            }

            // 通知组 / 通知子项
            if (IsNotificationGroupName(name))
            {
                if (!(valueToken is JValue scalar))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "通知开关需要布尔值（true/false）" });
                bool target = ParseBool(scalar);
                bool oldAll = AllNotificationsOn();
                foreach (string sub in NotificationSubItems)
                    SetNotificationSubValue(sub, target);
                string allMsg = "已" + (target ? "开启" : "关闭") + " CX RAI 全部通知";
                return Json(new { success = true, name, action = "set", value = target, old_value = oldAll, new_value = target, undoable = true, msg = allMsg, output = allMsg });
            }
            if (NotificationSubItems.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                if (!(valueToken is JValue scalar))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "需要布尔值（true/false）" });
                bool target = ParseBool(scalar);
                bool old = GetNotificationSubValue(name);
                SetNotificationSubValue(name, target);
                string subMsg = "已" + (target ? "开启" : "关闭") + NotificationSubDesc(name);
                return Json(new { success = true, name, action = "set", value = target, old_value = old, new_value = target, undoable = true, msg = subMsg, output = subMsg });
            }

            // auto_start：桌面端经 full-trust 辅助进程写注册表 Run 键（本地实现优先）
            if (string.Equals(name, "auto_start", StringComparison.OrdinalIgnoreCase))
            {
                if (!(valueToken is JValue scalar) || !TryParseBool(scalar, out bool target))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "auto_start 需要 true/false" });
                if (!CommandBridgeService.IsSupported)
                    return Json(new { success = false, error = "SETTING_NOT_SUPPORTED", message = "开机自启仅桌面版支持" });
                string oldText = await ReadAutoStartAsync().ConfigureAwait(false);
                CommandBridgeService.AutoStartResult result = await CommandBridgeService.Instance.SetAutoStartEnabledAsync(target, CancellationToken.None).ConfigureAwait(false);
                if (!result.Success)
                    return Json(new { success = false, error = "SET_FAILED", message = result.Error ?? "设置开机自启失败" });
                string autoMsg = "已" + (target ? "开启" : "关闭") + "开机自启";
                return Json(new { success = true, name, action = "set", value = target, old_value = oldText, new_value = target.ToString().ToLowerInvariant(), undoable = true, msg = autoMsg, output = autoMsg });
            }
            // clear_cache / custom_api：本地实现优先（registry 未注册时也能用）
            if (string.Equals(name, "clear_cache", StringComparison.OrdinalIgnoreCase))
                return await ExecuteActionAsync(name, valueToken);
            if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase))
                return await SetListValueAsync(name, valueToken);

            JObject item = FindRegistryItem(name);
            if (item == null)
                return Json(new { success = false, error = "SETTING_NOT_FOUND", message = "未找到设置项：" + name });
            if (!IsItemSupportedOnCurrentPlatform(item))
                return Json(new { success = false, error = "SETTING_NOT_SUPPORTED", message = GetItemDesc(item) + "仅" + (IsMobileDevice ? "移动" : "桌面") + "版支持" });

            switch (GetItemType(item))
            {
                case "action":
                    return await ExecuteActionAsync(name, valueToken);
                case "list":
                    return await SetListValueAsync(name, valueToken);
                case "bool":
                {
                    if (!(valueToken is JValue scalar) || !TryParseBool(scalar, out bool target))
                        return Json(new { success = false, error = "INVALID_ARGS", message = "布尔设置项需要 true/false" });
                    string oldText = ReadGenericValue(name);
                    WriteGenericValue(name, target);
                    string boolMsg = "已设置 " + name + " = " + target;
                    return Json(new { success = true, name, action = "set", value = target, old_value = oldText, new_value = target, undoable = true, msg = boolMsg, output = boolMsg });
                }
                case "string":
                case "number":
                {
                    string target = valueToken?.Value<string>() ?? string.Empty;
                    string oldText = ReadGenericValue(name);
                    WriteGenericValue(name, target);
                    string strMsg = "已设置 " + name + " = " + target;
                    return Json(new { success = true, name, action = "set", value = target, old_value = oldText, new_value = target, undoable = true, msg = strMsg, output = strMsg });
                }
                default:
                    return Json(new { success = false, error = "SETTING_NOT_IMPLEMENTED", message = "暂不支持该类型设置项的修改：" + name });
            }
        }

        private static bool TryParseBool(JValue scalar, out bool value)
        {
            value = false;
            if (scalar == null)
                return false;
            if (scalar.Type == JTokenType.Boolean)
            {
                value = (bool)scalar.Value;
                return true;
            }
            string text = scalar.Value<string>()?.Trim() ?? string.Empty;
            if (text.Length == 0)
                return false;
            if (IsTrueText(text))
            {
                value = true;
                return true;
            }
            if (IsFalseText(text))
            {
                value = false;
                return true;
            }
            return false;
        }

        private static bool IsTrueText(string text) =>
            string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1"
            || string.Equals(text, "on", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "开", StringComparison.Ordinal)
            || string.Equals(text, "开启", StringComparison.Ordinal)
            || string.Equals(text, "启用", StringComparison.Ordinal)
            || string.Equals(text, "是", StringComparison.Ordinal);

        private static bool IsFalseText(string text) =>
            string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) || text == "0"
            || string.Equals(text, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "no", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "关", StringComparison.Ordinal)
            || string.Equals(text, "关闭", StringComparison.Ordinal)
            || string.Equals(text, "禁用", StringComparison.Ordinal)
            || string.Equals(text, "否", StringComparison.Ordinal);

        private static bool ParseBool(JValue scalar)
        {
            if (TryParseBool(scalar, out bool value))
                return value;
            return false;
        }

        // ── action：本地动作（clear_cache 等，先反问清理哪一类）───────────────

        private static async Task<string> ExecuteActionAsync(string name, JToken valueToken)
        {
            if (string.Equals(name, "clear_cache", StringComparison.OrdinalIgnoreCase))
            {
                string category = valueToken?.Value<string>()?.Trim().ToLowerInvariant() ?? string.Empty;
                if (category.Length == 0)
                {
                    // 返回结构化 ask：客户端渲染选项按钮（不再输出 JSON 代码块）
                    var ask = new JObject
                    {
                        ["question"] = "需要清理哪一类缓存？",
                        ["options"] = new JArray(
                            new JObject { ["label"] = "仅清理图片缓存", ["value"] = "images" },
                            new JObject { ["label"] = "清理历史会话消息缓存", ["value"] = "messages" },
                            new JObject { ["label"] = "清理第三方模型本地对话", ["value"] = "custom" },
                            new JObject { ["label"] = "全部清理", ["value"] = "all" },
                            new JObject { ["label"] = "取消", ["value"] = "cancel" }
                        )
                    };
                    return Json(new { success = true, action = "list", name, type = "action", ask = ask, message = "需要清理哪一类缓存？请在下方选择。", output = "需要清理哪一类缓存？请在下方选择。", pending = true });
                }

                var cleared = new System.Text.StringBuilder();
                var evidences = new System.Collections.Generic.List<JObject>();
                if (category == "1" || category == "images" || category == "image" || category == "all")
                {
                    long imageBytes = await MeasureFolderSizeAsync("GeneratedImages").ConfigureAwait(false);
                    int count = await ChatService.Instance.ClearGeneratedImageCacheAsync().ConfigureAwait(false);
                    double mb = Math.Round(imageBytes / 1024.0 / 1024.0, 1);
                    cleared.Append("图片缓存已清理（" + count + " 项" + (imageBytes > 0 ? "，" + mb + "MB" : "") + "）；");
                    evidences.Add(new JObject { ["type"] = "images", ["count"] = count, ["cleared_mb"] = mb });
                }
                if (category == "2" || category == "messages" || category == "message" || category == "all")
                {
                    int count = await ChatService.Instance.ClearSessionMessagesCacheAsync().ConfigureAwait(false);
                    cleared.Append("历史会话消息缓存已清理（" + count + " 项）；");
                    evidences.Add(new JObject { ["type"] = "messages", ["count"] = count });
                }
                if (category == "3" || category == "custom" || category == "custom_local" || category == "local" || category == "all")
                {
                    int count = await CustomLocalChatService.Instance.ClearAsync().ConfigureAwait(false);
                    cleared.Append("第三方模型本地对话已清理（" + count + " 项）；");
                    evidences.Add(new JObject { ["type"] = "custom", ["count"] = count });
                }
                if (cleared.Length == 0)
                    return Json(new { success = false, error = "INVALID_ARGS", message = "无法识别的清理类别：" + category + "，可选 1/2/3/4 或 images/messages/custom/all" });
                string msg = cleared.ToString().TrimEnd('；') + "。";
                double totalMb = evidences.Sum(e => e.Value<double?>("cleared_mb") ?? 0);
                int totalCount = evidences.Sum(e => e.Value<int?>("count") ?? 0);
                return Json(new { success = true, name, action = "action", cleared_mb = totalMb, count = totalCount, msg = msg, output = msg });
            }

            return Json(new { success = false, error = "SETTING_NOT_IMPLEMENTED", message = "暂不支持该操作：" + name });
        }

        // ── list：custom_api 增删 ─────────────────────────────────────────────

        private static async Task<long> MeasureFolderSizeAsync(string folderName)
        {
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalCacheFolder.GetFolderAsync(folderName).AsTask().ConfigureAwait(false);
                long total = 0;
                foreach (StorageFile file in await folder.GetFilesAsync().AsTask().ConfigureAwait(false))
                {
                    try
                    {
                        total += (long)(await file.GetBasicPropertiesAsync().AsTask().ConfigureAwait(false)).Size;
                    }
                    catch
                    {
                    }
                }
                return total;
            }
            catch
            {
                return 0;
            }
        }

        private static Task<string> GetListValueAsync(string name)
        {
            if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase))
            {
                var list = new JArray();
                foreach (CustomApiConfig config in CustomApiConfig.GetAll())
                {
                    list.Add(new JObject
                    {
                        ["id"] = config.Id,
                        ["display_name"] = config.DisplayName,
                        ["model_name"] = config.ModelName,
                        ["api_url"] = config.ApiUrl
                    });
                }
                string output = "自定义 API 列表（共 " + list.Count + " 个）：\n" + string.Join("\n", list.Select(x => "- " + x.Value<string>("display_name") + "（" + x.Value<string>("model_name") + "）"));
                return Task.FromResult(Json(new { success = true, name, type = "list", value = list, output = output }));
            }
            return Task.FromResult(Json(new { success = false, error = "SETTING_NOT_IMPLEMENTED", message = "暂不支持该列表：" + name }));
        }

        private static async Task<string> SetListValueAsync(string name, JToken valueToken)
        {
            if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase))
            {
                if (!(valueToken is JObject op) || string.IsNullOrWhiteSpace(op.Value<string>("action")))
                    return Json(new { success = false, error = "INVALID_ARGS", message = "custom_api 需要 {\"action\":\"add|remove\",...}" });
                string opAction = op.Value<string>("action").ToLowerInvariant();
                if (opAction == "add")
                {
                    string displayName = op.Value<string>("displayName") ?? op.Value<string>("display_name");
                    string modelName = op.Value<string>("modelName") ?? op.Value<string>("model_name");
                    string apiUrl = op.Value<string>("apiUrl") ?? op.Value<string>("api_url");
                    string apiKey = op.Value<string>("apiKey") ?? op.Value<string>("api_key");
                    if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(apiUrl))
                        return Json(new { success = false, error = "INVALID_ARGS", message = "新增自定义 API 需要 displayName 与 apiUrl" });
                    string savedId, error;
                    if (!CustomApiConfig.TrySave(string.Empty, displayName, modelName, apiUrl, apiKey, out savedId, out error))
                        return Json(new { success = false, error = "SAVE_FAILED", message = error });
                    int addCount = CustomApiConfig.GetAll().Count;
                    string addMsg = "已新增自定义 API：" + displayName + "（当前共 " + addCount + " 个）";
                    return Json(new { success = true, name, action = "set", count = addCount, msg = addMsg, output = addMsg, undoable = true, old_value = "added:" + savedId, new_value = "added:" + savedId });
                }
                if (opAction == "remove")
                {
                    string id = op.Value<string>("id") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(id))
                        return Json(new { success = false, error = "INVALID_ARGS", message = "移除自定义 API 需要 id" });
                    CustomApiConfig.Remove(id);
                    int removeCount = CustomApiConfig.GetAll().Count;
                    string removeMsg = "已移除自定义 API（id: " + id + "，当前共 " + removeCount + " 个）";
                    return Json(new { success = true, name, action = "set", count = removeCount, msg = removeMsg, output = removeMsg, undoable = false });
                }
                return Json(new { success = false, error = "INVALID_ARGS", message = "action 仅支持 add / remove" });
            }
            return Json(new { success = false, error = "SETTING_NOT_IMPLEMENTED", message = "暂不支持该列表：" + name });
        }

        // ── 通用持久化（bool/string/number）───────────────────────────────────

        private static string ReadGenericValue(string name)
        {
            try
            {
                object value = ApplicationData.Current.LocalSettings.Values[SettingValuePrefix + name];
                if (value is bool b) return b ? "true" : "false";
                if (value is string s) return s;
                return value != null ? value.ToString() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void WriteGenericValue(string name, object value)
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values[SettingValuePrefix + name] = value;
            }
            catch
            {
            }
        }

        private static Task<string> DescribeValueAsync(string name)
        {
            if (NotificationSubItems.Contains(name, StringComparer.OrdinalIgnoreCase))
                return Task.FromResult(GetNotificationSubValue(name) ? "开" : "关");
            if (string.Equals(name, "auto_start", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult("见 get");
            string generic = ReadGenericValue(name);
            if (string.IsNullOrWhiteSpace(generic))
                return Task.FromResult("—");
            return Task.FromResult(generic);
        }

        // ── 权限判定：仅对联网同步 / 删除后果的 set / action 弹权限栏 ─────────

        /// <summary>cxrai_setting 是否需要在权限确认栏二次确认。
        /// 本地无害动作（clear_cache 等）信任本地模式不反复弹；仅「联网同步」的 list（custom_api）需要确认。</summary>
        public static bool IsSensitiveAction(string action, string name)
        {
            if (IsUiStyleName(name)) return false;
            if (string.Equals(action, "set", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase))
                    return true;
                JObject item = FindRegistryItem(name);
                string type = GetItemType(item);
                // 联网同步（list 类型）需要确认；bool/string/number 与 action 本地修改不打扰
                if (string.Equals(type, "list", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>撤销一次设置修改（恢复旧值）。</summary>
        public static async Task<string> UndoAsync(string name, string oldValue, CancellationToken cancellationToken)
        {
            try
            {
                if (IsUiStyleName(name))
                {
                    UiStyleService.SetPreference(oldValue);
                    return Json(new { success = true, name = "ui_style", action = "undo",
                        requires_restart = UiStyleService.PreferenceRequiresRestart,
                        output = "已恢复界面风格偏好：" + UiStyleService.GetPreference() + "。界面风格在重新启动后应用。" });
                }
                // custom_api：新增 → 按 id 移除
                if (string.Equals(name, "custom_api", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(oldValue) && oldValue.StartsWith("added:", StringComparison.OrdinalIgnoreCase))
                {
                    string id = oldValue.Substring(6);
                    if (!string.IsNullOrWhiteSpace(id))
                        CustomApiConfig.Remove(id);
                    return Json(new { success = true, name, action = "undo", output = "已撤销，移除新增的自定义 API" });
                }
                // auto_start：恢复自启动状态
                if (string.Equals(name, "auto_start", StringComparison.OrdinalIgnoreCase))
                {
                    bool target = string.Equals(oldValue, "true", StringComparison.OrdinalIgnoreCase);
                    if (CommandBridgeService.IsSupported)
                    {
                        CommandBridgeService.AutoStartResult result = await CommandBridgeService.Instance.SetAutoStartEnabledAsync(target, CancellationToken.None).ConfigureAwait(false);
                        if (!result.Success)
                            return Json(new { success = false, error = "UNDO_FAILED", message = result.Error ?? "恢复开机自启失败" });
                    }
                    return Json(new { success = true, name, action = "undo", output = "已撤销，恢复开机自启：" + (target ? "开" : "关") });
                }
                if (IsNotificationGroupName(name))
                {
                    bool target = string.Equals(oldValue, "true", StringComparison.OrdinalIgnoreCase);
                    foreach (string sub in NotificationSubItems)
                        SetNotificationSubValue(sub, target);
                    return Json(new { success = true, name, action = "undo", output = "已撤销，恢复通知设置为：" + (target ? "开" : "关") });
                }
                if (NotificationSubItems.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    bool target = string.Equals(oldValue, "true", StringComparison.OrdinalIgnoreCase);
                    SetNotificationSubValue(name, target);
                    return Json(new { success = true, name, action = "undo", output = "已撤销，恢复 " + NotificationSubDesc(name) + "：" + (target ? "开" : "关") });
                }
                JObject item = FindRegistryItem(name);
                string type = GetItemType(item);
                if (type == "bool")
                {
                    bool target = string.Equals(oldValue, "true", StringComparison.OrdinalIgnoreCase);
                    WriteGenericValue(name, target);
                    return Json(new { success = true, name, action = "undo", output = "已撤销，恢复 " + name + " = " + target });
                }
                WriteGenericValue(name, oldValue ?? string.Empty);
                return Json(new { success = true, name, action = "undo", output = "已撤销，恢复 " + name + " = " + oldValue });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = "UNDO_FAILED", message = ex.Message });
            }
        }

        // ── 工具 ──────────────────────────────────────────────────────────────

        private static string Value(JObject args, string key) => args?[key]?.Value<string>() ?? string.Empty;

        private static string Json(object value) => Newtonsoft.Json.JsonConvert.SerializeObject(value);
    }
}
