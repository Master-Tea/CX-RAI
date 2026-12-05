using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
namespace CX_RAI.Services
{
    public static class DiagnosticPolicy
    {
        public const string Schema = "rai.diagnostics.v1";
        private static readonly HashSet<string> Labels = new HashSet<string>(StringComparer.Ordinal) {
            "sessions", "user", "shares", "models", "model-availability", "skills", "local-agent", "admin", "app", "files", "auth", "research", "navigation", "http", "stream", "chat", "share", "skill", "tool_engine", "diagnostics",
            "started", "completed", "cancelled", "incomplete", "error", "exception", "other", "request", "headers", "summary", "event", "exported", "chat_latency", "received", "visible",
            "streaming", "selection", "drag_begin", "range_begin", "range_failed", "capture_failed", "scroll_failed", "copy_failed",
            "update", "background-failed", "prepared", "prepare-failed", "source-unavailable",
            "material", "custom-connected", "native-connected", "wallpaper-connected", "app-connected", "native-enable-started", "native-enable-completed", "native-backdrop-enable-failed", "composition-fallback", "live-backdrop-refresh-failed",
            "disconnected", "source-rebuild-needed", "menu_opened",
            "startup_preload", "settings_preload", "settings_cache", "scheduled", "settings_started", "settings_completed", "history_started", "history_pass_completed",
            "memory_yield", "memory_released", "memory_event_unavailable", "memory_release_unavailable", "deactivate", "settings", "history", "placeholder",
            "SettingsAboutPage", "SettingsAccountPage", "SettingsCustomApiPage", "SettingsDesktopPage", "SettingsDevicesPage", "SettingsGeneralPage", "SettingsMemoryPage",
            "SettingsNotificationsPage", "SettingsPersonalizationPage", "SettingsServerPage", "SettingsSkillPage", "SettingsStoragePage",
            "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "page_constructed", "page_opened", "page_closed", "open_clicked",
            "navigation_completed", "load_started", "load_more_started", "load_completed", "configuration_confirmed", "error_dialog_unavailable",
            "qr_create", "qr_poll", "qr_image", "qr_status", "qr_claim", "qr_confirm", "qr_consume", "qr_cancel", "qr_discard_revoke", "create", "revoke", "read", "read_failed", "unknown_page",
            "documents", "spreadsheets", "presentations", "rai-product", "rai-web-ui", "cx-rai-ui", "local-tools", "FileLibraryPage", "ChatPage", "SettingsPage",
            "tools_sent", "tools_skipped", "tools_rejected", "tool_loop_stopped", "tool_call", "context_compacted", "context_compress_fallback", "context_compressed",
            "tool_history_save_failed", "tool_history_load_failed", "tool_history_delete_failed",
            "raw", "type", "stream_ended", "tool_pending_client", "tool_posted", "tool_result", "custom_api_request",
            "content", "reasoning", "thinking", "done", "tool", "tool_status", "stream_warning", "model", "model_info", "title", "usage",
            "agent_plan", "agent_status", "agent_draft", "agent_draft_delta", "agent_metrics", "agent_quality", "agent_interjection", "local_agent_tool_call", "search_images"
        };
        public static string Label(string value) { return Labels.Contains(value ?? "") ? value : (value ?? "").EndsWith("Exception", StringComparison.Ordinal) ? "exception" : "other"; }
        public static string Id(string value) { Guid id; return Guid.TryParseExact(value, "D", out id) || Guid.TryParseExact(value, "N", out id) ? id.ToString("D") : null; }
        public static string ChatId(string value) { return Regex.IsMatch(value ?? "", @"^req_[0-9]{13}_[a-f0-9]{16}$") ? value : null; }
        public static bool RetryWithoutTools(bool sendTools, int statusCode, bool requestUsage)
        {
            // An optional diagnostics parameter must never cause a model POST to be replayed.
            return sendTools && !requestUsage && statusCode >= 400 && statusCode < 500 && statusCode != 429;
        }
        public static string FinishReason(string value)
        {
            switch (value)
            {
                case "stop": case "length": case "tool_calls": case "function_call": case "content_filter":
                case "end_turn": case "max_tokens": case "stop_sequence": case "tool_use": case "pause_turn":
                case "refusal": case "completed": case "incomplete": case "failed":
                case "STOP": case "MAX_TOKENS": case "SAFETY": case "RECITATION": case "OTHER": return value;
                default: return null;
            }
        }
        public static string Protocol(string value)
        {
            switch (value)
            {
                case "openai_chat": case "openai_responses": case "anthropic": case "gemini": case "rai_sse": case "json": case "sse": return value;
                default: return null;
            }
        }
        public static string Model(string value)
        {
            if (ResearchOptions.IsAllowed(value) || value == "deepseek-flash") return value;
            switch (value) { case "auto": case "fast": case "thinking": case "research": case "custom": case "gpt-6.1-sol": case "gpt-6.2-sol": case "gpt-6.2-astra": case "claude-sonnet-5": case "gemini-3.6-flash-low": case "kolors-free": case "gpt-image-2": case "gpt-image-2.5": case "gpt-image-2.5-flare": case "gpt-image-2.5-sunburst": return value; default: return "other"; }
        }
        public static string Endpoint(Uri request, string server)
        {
            if (!IsServerApi(request, server)) return "other";
            var origin = new Uri(server);
            var path = request.AbsolutePath.Substring(origin.AbsolutePath.TrimEnd('/').Length + 5).Split('/')[0];
            switch (path) { case "auth": case "chat": case "files": case "sessions": case "user": case "shares": case "models": case "model-availability": case "skills": case "local-agent": case "admin": return path; default: return "other"; }
        }
        public static bool IsServerApi(Uri request, string server)
        {
            Uri origin;
            return request != null && request.IsAbsoluteUri && Uri.TryCreate(server, UriKind.Absolute, out origin)
                && request.Scheme == origin.Scheme && request.Host == origin.Host && request.Port == origin.Port
                && request.AbsolutePath.StartsWith(origin.AbsolutePath.TrimEnd('/') + "/api/", StringComparison.Ordinal);
        }
    }
}
