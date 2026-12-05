using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CX_RAI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.System.UserProfile;
using Windows.System.Profile;
using Windows.UI.Xaml;

namespace CX_RAI.Services
{
    // Authenticated server telemetry is separate from the user-exported local diagnostics.
    public static class UserActivityLog
    {
        private static readonly object Gate = new object();
        private static readonly List<JObject> Queue = new List<JObject>();
        private static readonly string Run = Guid.NewGuid().ToString("D");
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        private static string owner, origin;
        private static string queuePath;
        private static long sequence, dropped;
        private static bool scheduled;
        private static JObject environment = new JObject();
        public static readonly System.Threading.AsyncLocal<DiagnosticTrace> CurrentTrace = new System.Threading.AsyncLocal<DiagnosticTrace>();
        private static readonly Regex SafeLabel = new Regex("^[A-Za-z0-9_.:/-]{1,160}$", RegexOptions.CultureInvariant);
        private static readonly JsonMergeSettings ReplaceArrays = new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace };
        public static string Label(string value) => value != null && SafeLabel.IsMatch(value) ? value : null;

        public static void RefreshEnvironment(FrameworkElement root = null)
        {
            try
            {
                var version = Package.Current.Id.Version;
                bool dark = AppThemeService.IsDarkThemeActive();
                if (root != null && Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Windows.UI.Xaml.FrameworkElement", "ActualTheme")) dark = root.ActualTheme == ElementTheme.Dark;
                var value = new JObject {
                    ["timezone"] = TimeZoneInfo.Local.Id, ["utcOffsetMinutes"] = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes,
                    ["locale"] = GlobalizationPreferences.Languages.FirstOrDefault(), ["region"] = GlobalizationPreferences.HomeGeographicRegion,
                    ["uiLanguage"] = UiText.CurrentLanguage, ["themePreference"] = ServerConfig.GetAppThemeMode(),
                    ["theme"] = dark ? "dark" : "light",
                    ["systemTheme"] = Application.Current.RequestedTheme == ApplicationTheme.Dark ? "dark" : "light",
                    ["deviceFamily"] = AnalyticsInfo.VersionInfo.DeviceFamily, ["osVersion"] = AnalyticsInfo.VersionInfo.DeviceFamilyVersion,
                    ["architecture"] = Package.Current.Id.Architecture.ToString(), ["uiStyle"] = UiStyleService.IsMdl2 ? "mdl2" : "current",
                    ["appVersion"] = version.Major + "." + version.Minor + "." + version.Build + "." + version.Revision,
                    ["selectedModel"] = ServerConfig.GetDefaultModel(), ["reasoningProfile"] = ServerConfig.GetReasoningProfile(),
                    ["viewportWidth"] = root?.ActualWidth, ["viewportHeight"] = root?.ActualHeight
                };
                var display = Windows.Graphics.Display.DisplayInformation.GetForCurrentView();
                value["scale"] = display.LogicalDpi / 96.0;
                var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                value["connectionType"] = profile == null ? "offline" : profile.IsWlanConnectionProfile ? "wifi" : profile.IsWwanConnectionProfile ? "cellular" : "ethernet_or_other";
                var background = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
                value["systemTheme"] = background.R + background.G + background.B < 384 ? "dark" : "light";
                lock (Gate) environment = value;
            }
            catch { /* Optional device metadata must not interrupt an action. */ }
        }

        public static void ConfigureRequest(HttpRequestMessage request, string sessionId = null, JObject context = null)
        {
            var combined = CurrentTrace.Value?.ActivityContext == null ? new JObject() : (JObject)CurrentTrace.Value.ActivityContext.DeepClone();
            if (context != null) combined.Merge(context, ReplaceArrays);
            context = combined;
            request.Properties["rai.activity-session"] = sessionId;
            if (context != null) request.Properties["rai.activity-context"] = context;
            if (!DiagnosticPolicy.IsServerApi(request.RequestUri, ServerConfig.GetServerUrl())) return;
            JObject snapshot;
            lock (Gate) snapshot = (JObject)environment.DeepClone();
            if (context != null) snapshot.Merge(context, ReplaceArrays);
            request.Headers.Remove("X-RAI-Client-Context");
            request.Headers.TryAddWithoutValidation("X-RAI-Client-Context", Convert.ToBase64String(Encoding.UTF8.GetBytes(snapshot.ToString(Formatting.None))));
        }

        public static void Record(string kind, string action, string sessionId = null, string page = null, string control = null,
            string stage = null, string code = null, Exception error = null, DiagnosticTrace trace = null, JObject context = null,
            IDictionary<string, long> metrics = null)
        {
            try
            {
                string server = ServerConfig.GetServerUrl(), account = ServerConfig.GetCacheScope();
                trace = trace ?? CurrentTrace.Value;
                if (trace?.ActivityAccountScope != null && trace.ActivityAccountScope != account) return;
                if (string.IsNullOrWhiteSpace(ServerConfig.GetToken()) || !Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme != "https") return;
                lock (Gate)
                {
                    if (owner != account || origin != server) {
                        PersistLocked(); Queue.Clear(); owner = account; origin = server; dropped = 0;
                        try {
                            var folder = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "UserActivity");
                            System.IO.Directory.CreateDirectory(folder);
                            using (var hash = System.Security.Cryptography.SHA256.Create()) queuePath = System.IO.Path.Combine(folder,
                                BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(server + "|" + account))).Replace("-", "") + ".json");
                            if (System.IO.File.Exists(queuePath) && new System.IO.FileInfo(queuePath).Length <= 2 * 1024 * 1024)
                                Queue.AddRange(JArray.Parse(System.IO.File.ReadAllText(queuePath)).OfType<JObject>().Take(500));
                        } catch { queuePath = null; }
                    }
                    var snapshot = (JObject)environment.DeepClone();
                    if (trace?.ActivityContext != null) snapshot.Merge(trace.ActivityContext, ReplaceArrays);
                    if (context != null) snapshot.Merge(context, ReplaceArrays);
                    var record = new JObject { ["id"] = Guid.NewGuid().ToString("D"), ["runId"] = Run, ["seq"] = ++sequence,
                        ["timeMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["kind"] = kind, ["action"] = Label(action) ?? "other",
                        ["sessionId"] = sessionId ?? trace?.SessionId, ["page"] = Label(page), ["control"] = Label(control), ["stage"] = Label(stage),
                        ["code"] = Label(code), ["errorType"] = Label(error?.GetType().FullName), ["context"] = snapshot,
                        ["clientRequestId"] = trace?.ClientRequestId, ["serverRequestId"] = trace?.ServerRequestId, ["chatRequestId"] = trace?.ChatRequestId };
                    if (snapshot["tokenUsage"] is JObject usage) { record["tokenUsage"] = usage; snapshot.Remove("tokenUsage"); }
                    var numbers = metrics == null ? new JObject() : JObject.FromObject(metrics);
                    if (error != null) numbers["hresult"] = error.HResult;
                    if (error != null) try { record["errorFrames"] = new JArray((new System.Diagnostics.StackTrace(error, false).GetFrames() ?? new System.Diagnostics.StackFrame[0])
                        .Take(16).Select(frame => Label(frame.GetMethod()?.DeclaringType?.FullName + "." + frame.GetMethod()?.Name)).Where(name => name != null)); } catch { }
                    numbers["dropped"] = dropped; record["metrics"] = numbers;
                    if (Queue.Count >= 500) { Queue.RemoveAt(0); dropped++; }
                    Queue.Add(record);
                    // Preserve the preceding clicks before an unhandled exception can terminate the process.
                    if (kind == "error") PersistLocked();
                    Schedule(2000);
                }
            }
            catch { /* Telemetry never changes product behavior. */ }
        }
        public static void Diagnostic(string category, string action, DiagnosticTrace trace, long status, long duration, IDictionary<string, long> metrics)
        {
            if (category != "http" && category != "stream") return;
            var values = metrics == null ? new Dictionary<string, long>() : new Dictionary<string, long>(metrics);
            values["status"] = status; values["durationMs"] = duration;
            if (trace?.HeaderMs != null) values["headerMs"] = trace.HeaderMs.Value;
            if (trace?.Attempt != null) values["attempt"] = trace.Attempt.Value;
            Record(action == "error" || action == "incomplete" ? "error" : category, action, trace: trace, metrics: values,
                context: new JObject { ["reportedModel"] = Label(trace?.ReportedModel), ["finishReason"] = Label(trace?.FinishReason), ["protocol"] = Label(trace?.Protocol) }, stage: category);
        }
        private static void Schedule(int delay)
        {
            if (scheduled) return;
            scheduled = true;
            _ = Task.Run(async () => { await Task.Delay(delay); await FlushAsync(); });
        }
        private static void PersistLocked()
        {
            if (queuePath == null) return;
            try {
                var temporary = queuePath + ".tmp";
                System.IO.File.WriteAllText(temporary, new JArray(Queue).ToString(Formatting.None));
                if (System.IO.File.Exists(queuePath)) System.IO.File.Delete(queuePath);
                System.IO.File.Move(temporary, queuePath);
            } catch { /* A full/unavailable cache cannot interfere with error handling. */ }
        }
        public static void SavePending() { lock (Gate) PersistLocked(); }
        public static async Task FlushAsync()
        {
            JArray batch; string server, account, token;
            lock (Gate)
            {
                server = origin; account = owner; token = ServerConfig.GetToken();
                if (Queue.Count == 0 || server != ServerConfig.GetServerUrl() || account != ServerConfig.GetCacheScope() || string.IsNullOrEmpty(token)) { PersistLocked(); scheduled = false; Queue.Clear(); return; }
                PersistLocked();
                batch = new JArray(Queue.Take(50).Select(item => item.DeepClone()));
            }
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, server.TrimEnd('/') + "/api/user/activity"))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Content = new StringContent(new JObject { ["source"] = "native", ["events"] = batch }.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    // Direct transport: uploading logs cannot recursively generate more logs or refresh credentials.
                    using (var response = await Client.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.BadRequest || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                            lock (Gate) if (origin == server && owner == account)
                            {
                                var ids = new HashSet<string>(batch.Select(item => (string)item["id"]));
                                Queue.RemoveAll(item => ids.Contains((string)item["id"]));
                                PersistLocked();
                                if (!response.IsSuccessStatusCode) dropped += batch.Count;
                            }
                    }
                }
            }
            catch { /* Retry the same IDs; server ingestion is idempotent. */ }
            finally { lock (Gate) { scheduled = false; if (Queue.Count > 0) Schedule(10000); } }
        }
    }
}
