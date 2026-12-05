using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CX_RAI.Services
{
    public static class SessionResponsePolicy
    {
        public static string GetCreatedSessionId(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 128 * 1024) return null;
            try
            {
                using (var text = new StringReader(json))
                using (var reader = new JsonTextReader(text) { MaxDepth = 16 })
                {
                    var value = JToken.Load(reader) as JObject;
                    if (reader.Read() || value == null || IsFailure(value)) return null;
                    string id = ReadId(value["sessionId"]) ?? ReadId(value["session_id"]);
                    var session = value["session"] as JObject;
                    if (id == null && session != null && !IsFailure(session)) id = ReadId(session["id"]);
                    var data = value["data"] as JObject;
                    if (id == null && data != null && !IsFailure(data))
                        id = ReadId(data["sessionId"]) ?? ReadId(data["session_id"]) ?? ReadId(data["id"]);
                    // A bare id is accepted only with an explicit successful envelope.
                    if (id == null && value["success"]?.Type == JTokenType.Boolean && (bool)value["success"])
                        id = ReadId(value["id"]);
                    return id;
                }
            }
            catch (JsonException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static bool IsFailure(JObject value)
        {
            return value["success"]?.Type == JTokenType.Boolean && !(bool)value["success"] ||
                value["error"] != null && value["error"].Type != JTokenType.Null &&
                !string.IsNullOrWhiteSpace(value["error"].ToString());
        }

        private static string ReadId(JToken token)
        {
            if (token?.Type != JTokenType.String) return null;
            string value = (string)token;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value != value.Trim()) return null;
            foreach (char character in value)
                if (!(character >= 'a' && character <= 'z') && !(character >= 'A' && character <= 'Z') &&
                    !(character >= '0' && character <= '9') && character != '-' && character != '_' && character != '.') return null;
            return value;
        }

        public static string CreateFailureMessage(int statusCode, bool invalidResponse)
        {
            if (invalidResponse) return "服务器未返回有效的对话编号，请稍后重试。";
            switch (statusCode)
            {
                case 401: return "登录状态已失效，请重新登录后重试。";
                case 403: return "服务器拒绝创建对话，请检查账号权限或服务设置。";
                case 429: return "请求过于频繁，请稍后再试。";
                case 400: case 422: return "服务器不接受当前对话信息，请稍后重试。";
                case 0: return "暂时无法连接服务器，请检查网络连接后重试。";
                default: return "服务器暂时无法创建对话（HTTP " + statusCode + "），请稍后重试。";
            }
        }
    }
}
