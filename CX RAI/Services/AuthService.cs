using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Web.Http.Filters;
using CX_RAI.Models;
using WindowsHttpClient = Windows.Web.Http.HttpClient;
using WindowsHttpMethod = Windows.Web.Http.HttpMethod;
using WindowsHttpRequestMessage = Windows.Web.Http.HttpRequestMessage;
using WindowsHttpStringContent = Windows.Web.Http.HttpStringContent;

namespace CX_RAI.Services
{
    public class LoginResponse
    {
        [JsonProperty("token")]
        public string Token { get; set; }

        [JsonProperty("user")]
        public LoginUser User { get; set; }

        [JsonProperty("requiresTwoFactor")]
        public bool RequiresTwoFactor { get; set; }

        [JsonProperty("twoFactorToken")]
        public string TwoFactorToken { get; set; }

        [JsonProperty("refreshToken")]
        public string RefreshToken { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("error")]
        public string Error { get; set; }
    }

    public class LoginResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string Token { get; set; }
        public string Username { get; set; }
        public bool RequiresTwoFactor { get; set; }
        public string TwoFactorToken { get; set; }
        public string RefreshSessionWarning { get; set; }
    }

    public class AutoLoginResult
    {
        public bool Success { get; set; }
        public bool CredentialInvalid { get; set; }
        public string Message { get; set; }
    }

    public class LoginUser
    {
        [JsonProperty("username")]
        public string Username { get; set; }

        [JsonProperty("avatar_url")]
        public string AvatarUrl { get; set; }
    }

    public class ApiResponse
    {
        [JsonProperty("message")]
        public string Message { get; set; }

        [JsonProperty("error")]
        public string Error { get; set; }
    }

        public class AvatarUploadResponse
        {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("avatar_url")]
        public string AvatarUrl { get; set; }

            [JsonProperty("error")]
            public string Error { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }
    }

    public class AuthService
    {
        private static readonly Lazy<AuthService> _instance = new Lazy<AuthService>(() => new AuthService());
        public static AuthService Instance => _instance.Value;

        private readonly HttpClient _httpClient;
        // QR transport must not accept cookies into the shared login session before the UI accepts it.
        private readonly HttpClient _qrHttpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(30) };
        private readonly HttpBaseProtocolFilter _webSessionFilter;
        private readonly WindowsHttpClient _webSessionHttpClient;
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);

        private sealed class LoginHttpResponse
        {
            public bool Success { get; set; }
            public int StatusCode { get; set; }
            public string ResponseBody { get; set; }
            public string RefreshSession { get; set; }
        }

        public class ProfileUpdateResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("token")]
            public string Token { get; set; }

            [JsonProperty("user")]
            public LoginUser User { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }

            [JsonProperty("error")]
            public string Error { get; set; }
        }

        private static bool UsesMobilePersistentAuthentication => ServerConfig.UsesMobilePersistentAuthentication();
        private static bool UsesNativeTokenAuthentication => ServerConfig.UsesNativeTokenAuthentication();

        private AuthService()
        {
            // Mobile refresh cookies are manually persisted in Credential Locker.
            // Do not mix them with an implicit cookie jar or follow refresh redirects.
            _httpClient = UsesMobilePersistentAuthentication
                ? new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
                : new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            _httpClient.Timeout = TimeSpan.FromSeconds(30);
            if (UsesMobilePersistentAuthentication)
            {
                Debug.WriteLine("[Auth] Windows Mobile uses the compatible HTTP login path with manually persisted refresh cookies.");
            }
            else
            {
                _webSessionFilter = new HttpBaseProtocolFilter
                {
                    CookieUsageBehavior = HttpCookieUsageBehavior.Default,
                    AllowAutoRedirect = false
                };
                _webSessionHttpClient = new WindowsHttpClient(_webSessionFilter);
                _webSessionHttpClient.DefaultRequestHeaders.Append("Accept", "application/json");
            }
        }

        public async Task<LoginResult> LoginAsync(string email, string password)
        {
            try
            {
                string serverUrl = ServerConfig.GetServerUrl();
                string url = $"{serverUrl}/api/auth/login";

                var requestBody = new
                {
                    email,
                    password,
                    fingerprint = DeviceService.Instance.GetFingerprint(),
                    deviceName = DeviceService.Instance.GetCurrentDevice().DeviceName
                };
                string json = JsonConvert.SerializeObject(requestBody);
                var response = await SendLoginJsonAsync(url, json);
                Debug.WriteLine($"[Auth] Login response: status={response.StatusCode}, success={response.Success}");

                if (response.Success)
                {
                    var result = DeserializeResponse<LoginResponse>(response.ResponseBody);
                    if (result == null)
                        return new LoginResult { Message = UiText.T("服务器返回了无法识别的登录响应。") };
                    if (result?.RequiresTwoFactor == true && !string.IsNullOrWhiteSpace(result.TwoFactorToken))
                    {
                        return new LoginResult
                        {
                            Message = UiText.T("需要双因素验证码"),
                            RequiresTwoFactor = true,
                            TwoFactorToken = result.TwoFactorToken
                        };
                    }

                    Debug.WriteLine($"[Auth] Login completed without two-factor challenge: hasToken={!string.IsNullOrWhiteSpace(result?.Token)}");

                    string token = result?.Token;
                    string username = result?.User?.Username ?? email;

                    if (string.IsNullOrEmpty(token))
                    {
                        return new LoginResult
                        {
                            Message = result?.Error ?? result?.Message ?? UiText.T("服务器未返回有效令牌")
                        };
                    }

                    string refreshSessionWarning = await SaveLoginResultAsync(email, token, username, result?.User?.AvatarUrl, result?.RefreshToken, response.RefreshSession);
                    return new LoginResult
                    {
                        Success = true,
                        Message = UiText.T("登录成功"),
                        Token = token,
                        Username = username,
                        RefreshSessionWarning = refreshSessionWarning
                    };
                }

                return new LoginResult { Message = GetResponseMessage(response.ResponseBody, UiText.T("登录失败")) };
            }
            catch (Exception ex)
            {
                return new LoginResult { Message = UiText.Format("连接失败: {0}", ex.Message) };
            }
        }

        public async Task<LoginResult> VerifyTwoFactorAsync(string email, string twoFactorToken, string code)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(twoFactorToken) || string.IsNullOrWhiteSpace(code))
                    return new LoginResult { Message = UiText.T("请输入双因素验证码") };

                string serverUrl = ServerConfig.GetServerUrl();
                string url = $"{serverUrl}/api/auth/login/2fa";
                string json = JsonConvert.SerializeObject(new
                {
                    twoFactorToken,
                    code = code.Trim(),
                    fingerprint = DeviceService.Instance.GetFingerprint(),
                    deviceName = DeviceService.Instance.GetCurrentDevice().DeviceName
                });
                var response = await SendLoginJsonAsync(url, json);
                Debug.WriteLine($"[Auth] Two-factor response: status={response.StatusCode}, success={response.Success}");
                if (!response.Success)
                    return new LoginResult { Message = GetResponseMessage(response.ResponseBody, UiText.T("双因素验证失败")) };

                var result = DeserializeResponse<LoginResponse>(response.ResponseBody);
                if (result == null)
                    return new LoginResult { Message = UiText.T("服务器返回了无法识别的双因素验证响应。") };
                string token = result?.Token;
                Debug.WriteLine($"[Auth] Two-factor verification completed: hasToken={!string.IsNullOrWhiteSpace(token)}");
                if (string.IsNullOrWhiteSpace(token))
                {
                    return new LoginResult
                    {
                        Message = result?.Error ?? result?.Message ?? UiText.T("服务器未返回有效令牌")
                    };
                }

                string username = result?.User?.Username ?? email;
                string refreshSessionWarning = await SaveLoginResultAsync(email, token, username, result?.User?.AvatarUrl, result?.RefreshToken, response.RefreshSession);
                return new LoginResult
                {
                    Success = true,
                    Message = UiText.T("登录成功"),
                    Token = token,
                    Username = username,
                    RefreshSessionWarning = refreshSessionWarning
                };
            }
            catch (Exception ex)
            {
                return new LoginResult { Message = UiText.Format("连接失败: {0}", ex.Message) };
            }
        }

        public async Task<(bool success, string message)> RegisterAsync(string email, string password, string username)
        {
            try
            {
                string serverUrl = ServerConfig.GetServerUrl();
                string url = $"{serverUrl}/api/auth/register";

                var requestBody = new { email, password, username };
                string json = JsonConvert.SerializeObject(requestBody);
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        if (response.IsSuccessStatusCode)
                        {
                            return (true, UiText.T("注册成功，请登录"));
                        }

                        var error = JsonConvert.DeserializeObject<ApiResponse>(responseBody);
                        string message = error?.Error ?? error?.Message ?? UiText.T("注册失败");
                        return (false, message);
                    }
                }
            }
            catch (Exception ex)
            {
                return (false, UiText.Format("连接失败: {0}", ex.Message));
            }
        }

        public async Task<bool> VerifyTokenAsync()
        {
            return (await VerifyTokenWithDiagnosticAsync()).Success;
        }

        public async Task RequireCustomApiAccountAsync(System.Threading.CancellationToken cancellationToken)
        {
            string scope = ServerConfig.GetCacheScope();
            if (!ServerConfig.IsLoggedIn())
                throw new InvalidOperationException(UiText.T("请先登录 RAI 账号后使用自定义 API。"));
            using (var response = await ApiRequestHelper.SendWithAuthRetryAsync(_httpClient, () => {
                var request = new HttpRequestMessage(HttpMethod.Get, ServerConfig.GetServerUrl() + "/api/auth/verify");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerConfig.GetToken());
                ClientIdentity.AddHeaders(request);
                return request;
            }, HttpCompletionOption.ResponseContentRead, cancellationToken, () => ServerConfig.ClearAccessToken()).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode || !ServerConfig.IsLoggedIn() || ServerConfig.GetCacheScope() != scope)
                    throw new InvalidOperationException(UiText.T("无法验证 RAI 登录状态，请登录后重试自定义 API。"));
            }
        }

        public async Task<AutoLoginResult> VerifyTokenWithDiagnosticAsync()
        {
            try
            {
                string token = ServerConfig.GetToken();
                if (string.IsNullOrEmpty(token)) return new AutoLoginResult();

                string serverUrl = ServerConfig.GetServerUrl();
                string url = $"{serverUrl}/api/auth/verify";

                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                ClientIdentity.AddHeaders(request);

                HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request);
                if (!response.IsSuccessStatusCode)
                {
                    bool credentialInvalid = response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden;
                    return new AutoLoginResult
                    {
                        CredentialInvalid = credentialInvalid,
                        Message = credentialInvalid ? UiText.T("登录会话已失效，请重新登录。") : UiText.T("暂时无法验证登录会话。")
                    };
                }

                string responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonConvert.DeserializeObject<LoginResponse>(responseBody);
                if (result?.User != null)
                {
                        ServerConfig.SetUsername(result.User.Username ?? ServerConfig.GetUsername());
                        ServerConfig.SetAvatarUrl(result.User.AvatarUrl);
                    }
                return new AutoLoginResult { Success = true };
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
                return new AutoLoginResult { Message = UiText.T("暂时无法验证登录会话。") };
            }
        }

        public async Task<bool> TryAutoLoginAsync()
        {
            return (await TryAutoLoginWithDiagnosticAsync()).Success;
        }

        public async Task<bool> TryRefreshAuthenticationAsync()
        {
            return (await TryRefreshAuthenticationWithDiagnosticAsync()).Success;
        }

        /// <summary>Transient refresh failures must not be mistaken for a revoked login.</summary>
        public async Task<AutoLoginResult> TryRefreshAuthenticationWithDiagnosticAsync()
        {
            if (UsesMobilePersistentAuthentication)
            {
                var result = await RefreshMobileAuthenticationAsync();
                return new AutoLoginResult { Success = result.success, CredentialInvalid = result.credentialInvalid, Message = result.message };
            }
            if (ServerConfig.GetWebRefreshSessionEnabled())
            {
                var result = await RefreshWebSessionAsync();
                return new AutoLoginResult { Success = result.success, CredentialInvalid = result.credentialInvalid, Message = result.message };
            }
            return new AutoLoginResult { CredentialInvalid = true, Message = UiText.T("请重新登录。") };
        }

        public async Task<bool> RefreshAuthenticationIfNeededAsync()
        {
            if (!UsesMobilePersistentAuthentication)
                return false;

            string token = ServerConfig.GetToken();
            if (!IsAccessTokenExpiringSoon(token))
                return !string.IsNullOrWhiteSpace(token);

            return (await RefreshMobileAuthenticationAsync()).success;
        }

        public async Task<AutoLoginResult> TryAutoLoginWithDiagnosticAsync()
        {
            if (!ServerConfig.GetAutoLoginEnabled())
                return new AutoLoginResult();

            if (UsesMobilePersistentAuthentication)
            {
                var refreshResult = await RefreshMobileAuthenticationAsync();
                if (refreshResult.success)
                    return new AutoLoginResult { Success = true };

                if (refreshResult.credentialInvalid)
                {
                    ServerConfig.ClearAccessToken();
                    ServerConfig.ClearRefreshToken();
                    ServerConfig.ClearMobileRefreshSession();
                    return new AutoLoginResult
                    {
                        CredentialInvalid = true,
                        Message = UiText.T("登录会话已失效，请手动登录后完成双因素验证。")
                    };
                }

                if (!string.IsNullOrWhiteSpace(refreshResult.message))
                    return new AutoLoginResult { Message = refreshResult.message };
                return new AutoLoginResult();
            }

            if (ServerConfig.GetWebRefreshSessionEnabled())
            {
                var refreshResult = await RefreshWebSessionAsync();
                if (refreshResult.success)
                    return new AutoLoginResult { Success = true };

                if (refreshResult.credentialInvalid)
                {
                    ServerConfig.ClearAccessToken();
                    ClearWebRefreshSessionCookies();
                    ServerConfig.SetWebRefreshSessionEnabled(false);
                    return new AutoLoginResult
                    {
                        CredentialInvalid = true,
                        Message = UiText.T("登录会话已失效，请手动登录后完成双因素验证。")
                    };
                }

                return new AutoLoginResult { Message = refreshResult.message ?? UiText.T("无法刷新登录会话。") };
            }

            // Password login may require a second-factor challenge, which cannot be completed while restoring a session.
            return new AutoLoginResult();
        }

        private static async Task<bool> AcceptRefreshedTokenAsync(string origin, string account, string before, string after)
        {
            if (!CXRemote.RemoteCredentialPolicy.ContextMatches(origin, account, before, ServerConfig.GetServerUrl(), ServerConfig.GetEmail(), ServerConfig.GetToken())) return false;
            Uri pinned;
            if (Uri.TryCreate(origin, UriKind.Absolute, out pinned) && pinned.Scheme == "https" &&
                CXRemote.RemoteCredentialPolicy.SameSession(before, after))
                return await CxRemoteControlService.Instance.UpdateRefreshedTokenAsync(origin, account, before, after);
            // Legacy/missing claims or a different sid is a new identity, never a continuity exception.
            ServerConfig.SetToken(after);
            return true;
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshWebSessionAsync()
        {
            string tokenBeforeWait = ServerConfig.GetToken();
            string originBeforeWait = ServerConfig.GetServerUrl(), accountBeforeWait = ServerConfig.GetEmail();
            await _refreshLock.WaitAsync();
            try
            {
                using (await DesktopRuntimePublisher.LockRefreshAsync())
                {
                    string currentToken = ServerConfig.GetToken();
                    if (!string.IsNullOrWhiteSpace(currentToken) && !string.Equals(currentToken, tokenBeforeWait, StringComparison.Ordinal))
                        return (originBeforeWait == ServerConfig.GetServerUrl() && accountBeforeWait == ServerConfig.GetEmail() && CXRemote.RemoteCredentialPolicy.SameSession(tokenBeforeWait, currentToken), false, null);

                    string helperToken = await DesktopRuntimePublisher.ReadRefreshedTokenAsync(originBeforeWait, accountBeforeWait, currentToken);
                    if (helperToken != null && helperToken != currentToken &&
                        await AcceptRefreshedTokenAsync(originBeforeWait, accountBeforeWait, currentToken, helperToken) &&
                        !CXRemote.RemoteCredentialPolicy.NeedsRefresh(helperToken, DateTimeOffset.UtcNow))
                    {
                        await DesktopRuntimePublisher.PublishAsync(refreshLockHeld: true);
                        return (true, false, null);
                    }
                    var result = await RefreshWebSessionCoreAsync();
                    if (result.success) await DesktopRuntimePublisher.PublishAsync(refreshLockHeld: true);
                    return result;
                }
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshWebSessionCoreAsync()
        {
            string expectedOrigin = ServerConfig.GetServerUrl();
            string expectedAccount = ServerConfig.GetEmail();
            string expectedToken = ServerConfig.GetToken();
            if (UsesMobilePersistentAuthentication || _webSessionHttpClient == null)
                return (false, false, UiText.T("此设备不支持自动续期，请在令牌过期后重新登录。"));

            Uri refreshUri = new Uri($"{expectedOrigin}/api/auth/refresh");
            int cookieCount = GetWebRefreshSessionCookieCount(refreshUri);
            DiagnosticLog.Write("auth", "started", count: cookieCount);

            try
            {
                var request = new WindowsHttpRequestMessage(WindowsHttpMethod.Post, refreshUri);
                request.Headers.Append("X-RAI-Refresh", "1");
                request.Headers.Append("Origin", expectedOrigin);
                request.Headers.Append("Cache-Control", "no-store");
                ClientIdentity.AddHeaders(request);
                request.Content = new WindowsHttpStringContent(
                    JsonConvert.SerializeObject(new
                    {
                        fingerprint = DeviceService.Instance.GetFingerprint(),
                        deviceName = DeviceService.Instance.GetCurrentDevice().DeviceName
                    }),
                    Windows.Storage.Streams.UnicodeEncoding.Utf8,
                    "application/json");
                using (var response = await DiagnosticTransport.SendAsync(_webSessionHttpClient, request))
                {
                    string responseBody = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode)
                    {
                        int statusCode = (int)response.StatusCode;
                        string serverMessage = GetSafeServerMessage(responseBody);
                        DiagnosticLog.Write("auth", "error", status: statusCode);
                        return (false, statusCode == 401 || statusCode == 403,
                            UiText.Format("无法刷新登录会话（HTTP {0}）", statusCode) + (string.IsNullOrWhiteSpace(serverMessage) ? "。" : $"：{serverMessage}"));
                    }

                    var result = JsonConvert.DeserializeObject<LoginResponse>(responseBody);
                    if (result?.Success != true || string.IsNullOrWhiteSpace(result.Token))
                    {
                        Debug.WriteLine($"[Auth] Refresh response is incomplete: status={(int)response.StatusCode}, applicableCookies={cookieCount}, success={result?.Success}, hasToken={!string.IsNullOrWhiteSpace(result?.Token)}");
                        return (false, false, UiText.T("刷新接口返回了不完整的登录信息。"));
                    }

                    if (!await AcceptRefreshedTokenAsync(expectedOrigin, expectedAccount, expectedToken, result.Token))
                        return (false, false, UiText.T("登录上下文已变化，已忽略旧续期响应。"));
                    if (result.User != null)
                    {
                        ServerConfig.SetUsername(result.User.Username ?? ServerConfig.GetUsername());
                        ServerConfig.SetAvatarUrl(result.User.AvatarUrl);
                    }
                    Debug.WriteLine($"[Auth] Refresh succeeded: status={(int)response.StatusCode}, applicableCookies={cookieCount}");
                    return (true, false, null);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
                return (false, false, UiText.T("刷新登录会话时发生网络或服务异常，请检查网络后重试。"));
            }
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshMobileSessionAsync()
        {
            string expectedOrigin = ServerConfig.GetServerUrl();
            string expectedAccount = ServerConfig.GetEmail();
            string expectedToken = ServerConfig.GetToken();
            string refreshSession = ServerConfig.GetMobileRefreshSession();
            if (string.IsNullOrWhiteSpace(refreshSession))
            {
                Debug.WriteLine("[Auth] Mobile refresh skipped: no persisted refresh session.");
                return (false, true, UiText.T("未找到可续期的登录会话，请重新登录。"));
            }

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, expectedOrigin + "/api/auth/refresh"))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.TryAddWithoutValidation("X-RAI-Refresh", "1");
                    request.Headers.TryAddWithoutValidation("Origin", expectedOrigin);
                    request.Headers.TryAddWithoutValidation("Cache-Control", "no-store");
                    request.Headers.TryAddWithoutValidation("Cookie", refreshSession);
                    string qrScope = GetMobileQrRefreshScope(refreshSession);
                    if (qrScope != null)
                        request.Headers.TryAddWithoutValidation("X-RAI-QR-Session", qrScope);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Content = new StringContent(JsonConvert.SerializeObject(new
                    {
                        fingerprint = DeviceService.Instance.GetFingerprint(),
                        deviceName = DeviceService.Instance.GetCurrentDevice().DeviceName
                    }), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        int statusCode = (int)response.StatusCode;
                        if (!response.IsSuccessStatusCode)
                        {
                            string message = GetSafeServerMessage(responseBody);
                            DiagnosticLog.Write("auth", "error", status: statusCode);
                            // Only a refresh 401 confirms revocation. A proxy/security 403,
                            // throttling or network outage must keep the persisted credential.
                            return (false, statusCode == 401,
                                statusCode == 401 ? UiText.T("登录会话已失效，请重新登录。") : UiText.T("暂时无法恢复登录会话，请检查网络后重试。"));
                        }

                        var result = JsonConvert.DeserializeObject<LoginResponse>(responseBody);
                        if (result?.Success != true || string.IsNullOrWhiteSpace(result.Token))
                            return (false, false, UiText.T("刷新接口返回了不完整的登录信息。"));

                        if (!await AcceptRefreshedTokenAsync(expectedOrigin, expectedAccount, expectedToken, result.Token))
                        return (false, false, UiText.T("登录上下文已变化，已忽略旧续期响应。"));
                        if (result.User != null)
                        {
                            ServerConfig.SetUsername(result.User.Username ?? ServerConfig.GetUsername());
                            ServerConfig.SetAvatarUrl(result.User.AvatarUrl);
                        }

                        string updatedRefreshSession = MergeMobileRefreshSession(refreshSession, response, out bool receivedRefreshCookie);
                        if (receivedRefreshCookie)
                        {
                            if (string.IsNullOrWhiteSpace(updatedRefreshSession))
                            {
                                ServerConfig.ClearMobileRefreshSession();
                                Debug.WriteLine("[Auth] Mobile refresh cookie update: cleared.");
                            }
                            else
                            {
                                bool saved = ServerConfig.SetMobileRefreshSession(updatedRefreshSession);
                                Debug.WriteLine("[Auth] Mobile refresh cookie update: saved=" + saved + ", cookieCount=" + CountCookies(updatedRefreshSession));
                            }
                        }

                        Debug.WriteLine($"[Auth] Mobile refresh succeeded: status={statusCode}, cookieRotated={receivedRefreshCookie}");
                        return (true, false, null);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
                return (false, false, UiText.T("无法恢复登录会话，请检查网络后重试。"));
            }
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshMobileAuthenticationAsync()
        {
            string tokenBeforeWait = ServerConfig.GetToken();
            string originBeforeWait = ServerConfig.GetServerUrl(), accountBeforeWait = ServerConfig.GetEmail();
            await _refreshLock.WaitAsync();
            try
            {
                string currentToken = ServerConfig.GetToken();
                if (!string.IsNullOrWhiteSpace(currentToken) && !string.Equals(currentToken, tokenBeforeWait, StringComparison.Ordinal))
                    return (originBeforeWait == ServerConfig.GetServerUrl() && accountBeforeWait == ServerConfig.GetEmail() && CXRemote.RemoteCredentialPolicy.SameSession(tokenBeforeWait, currentToken), false, null);

                return await RefreshMobileAuthenticationCoreAsync();
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshMobileAuthenticationCoreAsync()
        {
            // The deployed service refreshes every Windows Mobile session through the
            // revocable cookie endpoint. The legacy native endpoint is no longer available.
            return await RefreshMobileSessionAsync();
        }

        private async Task<(bool success, bool credentialInvalid, string message)> RefreshAccessTokenAsync()
        {
            string expectedOrigin = ServerConfig.GetServerUrl();
            string expectedAccount = ServerConfig.GetEmail();
            string expectedToken = ServerConfig.GetToken();
            string refreshToken = ServerConfig.GetRefreshToken();
            if (string.IsNullOrWhiteSpace(refreshToken))
                return (false, false, null);

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, expectedOrigin + "/api/auth/native/refresh"))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.TryAddWithoutValidation("X-RAI-Client", "uwp");
                    request.Content = new StringContent(JsonConvert.SerializeObject(new { refreshToken }), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        int statusCode = (int)response.StatusCode;
                        if (!response.IsSuccessStatusCode)
                            return (false, statusCode == 401 || statusCode == 403, UiText.T("无法刷新登录令牌（HTTP ") + statusCode + "）。");

                        var result = JsonConvert.DeserializeObject<LoginResponse>(responseBody);
                        if (string.IsNullOrWhiteSpace(result?.Token))
                            return (false, false, UiText.T("刷新接口返回了不完整的登录信息。"));

                        if (!await AcceptRefreshedTokenAsync(expectedOrigin, expectedAccount, expectedToken, result.Token))
                        return (false, false, UiText.T("登录上下文已变化，已忽略旧续期响应。"));
                        if (!string.IsNullOrWhiteSpace(result.RefreshToken))
                            ServerConfig.SetRefreshToken(result.RefreshToken);
                        if (result.User != null)
                        {
                            ServerConfig.SetUsername(result.User.Username ?? ServerConfig.GetUsername());
                            ServerConfig.SetAvatarUrl(result.User.AvatarUrl);
                        }

                        Debug.WriteLine("[Auth] Native token refresh succeeded: status=" + statusCode);
                        return (true, false, null);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
                return (false, false, UiText.T("无法刷新登录令牌，请检查网络后重试。"));
            }
        }

        public async Task LogoutAsync()
        {
            int generation = ServerConfig.AuthGeneration;
            await CxRemoteControlService.Instance.DisableAsync();
            if (generation != ServerConfig.AuthGeneration) return;
            try
            {
                int statusCode = UsesMobilePersistentAuthentication
                    ? await SendMobileSessionLogoutAsync()
                    : await SendWebSessionLogoutAsync();
                if (statusCode == 401 && generation == ServerConfig.AuthGeneration)
                {
                    bool refreshed = UsesMobilePersistentAuthentication
                        ? (await RefreshMobileAuthenticationAsync()).success
                        : (await RefreshWebSessionAsync()).success;
                    if (generation != ServerConfig.AuthGeneration) return;
                    if (refreshed && UsesMobilePersistentAuthentication)
                        await SendMobileSessionLogoutAsync();
                    else if (refreshed)
                        await SendWebSessionLogoutAsync();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
            }

            if (generation != ServerConfig.AuthGeneration) return;
            ClearWebRefreshSessionCookies();
            ChatService.Instance.CancelCurrentStream();
            ChatService.Instance.ClearSessionsCache();
            ServerConfig.ClearSavedCredentials();
            // 登出后清除划词翻译会话记忆（防止下一账号复用旧会话）
            ServerConfig.SetTranslationSessionId(null);
        }

        public async Task<(bool success, string message)> LogoutAllDevicesAsync()
        {
            int generation = ServerConfig.AuthGeneration;
            await CxRemoteControlService.Instance.DisableAsync();
            string token = ServerConfig.GetToken();
            if (generation != ServerConfig.AuthGeneration || string.IsNullOrWhiteSpace(token))
                return (false, UiText.T("登录已失效，请重新登录后重试。"));

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, ServerConfig.GetServerUrl() + "/api/auth/logout-all"))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        if (!response.IsSuccessStatusCode)
                            return (false, GetResponseMessage(responseBody, UiText.T("登出所有设备失败")));
                    }
                }

                if (generation != ServerConfig.AuthGeneration) return (false, UiText.T("登录已失效，请重新登录后重试。"));
                ClearWebRefreshSessionCookies();
                ChatService.Instance.CancelCurrentStream();
                ChatService.Instance.ClearSessionsCache();
                ServerConfig.ClearSavedCredentials();
                return (true, UiText.T("所有设备已退出登录。"));
            }
            catch (Exception ex)
            {
                return (false, UiText.T("登出所有设备失败: ") + ex.Message);
            }
        }

        public void ClearWebRefreshSessionCookies()
        {
            if (_webSessionFilter == null)
                return;

            try
            {
                var serverUri = new Uri(ServerConfig.GetServerUrl());
                var cookies = _webSessionFilter.CookieManager.GetCookies(serverUri);
                foreach (var cookie in cookies)
                    _webSessionFilter.CookieManager.DeleteCookie(cookie);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
            }
        }

        public async Task<(bool success, string message, string avatarUrl)> UploadAvatarAsync(StorageFile file)
        {
            if (file == null)
                return (false, UiText.T("请选择头像图片"), null);

            try
            {
                string extension = Path.GetExtension(file.Name)?.ToLowerInvariant();
                string contentType = GetAvatarContentType(extension);
                if (contentType == null)
                    return (false, UiText.T("请选择 JPG、PNG、GIF 或 WebP 图片"), null);

                var properties = await file.GetBasicPropertiesAsync();
                if (properties.Size == 0 || properties.Size > 5 * 1024 * 1024)
                    return (false, UiText.T("头像图片大小必须在 5 MB 以内"), null);

                string token = ServerConfig.GetToken();
                if (string.IsNullOrWhiteSpace(token))
                    return (false, UiText.T("登录已失效，请重新登录后再上传头像"), null);

                IBuffer buffer = await FileIO.ReadBufferAsync(file);
                byte[] avatarBytes = new byte[buffer.Length];
                using (var reader = DataReader.FromBuffer(buffer))
                    reader.ReadBytes(avatarBytes);

                var fileContent = new ByteArrayContent(avatarBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);

                using (var form = new MultipartFormDataContent())
                using (var request = new HttpRequestMessage(HttpMethod.Post, $"{ServerConfig.GetServerUrl()}/api/user/avatar"))
                {
                    form.Add(fileContent, "avatar", file.Name);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    ClientIdentity.AddHeaders(request);
                    request.Content = form;

                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        var result = JsonConvert.DeserializeObject<AvatarUploadResponse>(responseBody);
                        if (!response.IsSuccessStatusCode || result == null || !result.Success || string.IsNullOrEmpty(result.AvatarUrl))
                        {
                            string message = result?.Error ?? result?.Message;
                            return (false, string.IsNullOrWhiteSpace(message) ? UiText.T("头像上传失败（HTTP ") + (int)response.StatusCode + "）" : message, null);
                        }

                        ServerConfig.SetAvatarUrl(result.AvatarUrl);
                        return (true, UiText.T("头像已更新"), result.AvatarUrl);
                    }
                }
            }
            catch (Exception ex)
            {
                return (false, UiText.Format("头像上传失败: {0}", ex.Message), null);
            }
        }

        public async Task<(bool success, string username, string message)> UpdateUsernameAsync(string username)
        {
            int generation = ServerConfig.AuthGeneration;
            username = (username ?? string.Empty).Trim();
            if (username.Length > 80)
                return (false, null, UiText.T("用户名不能超过 80 个字符。"));

            string token = ServerConfig.GetToken();
            if (string.IsNullOrWhiteSpace(token))
                return (false, null, UiText.T("登录已失效，请重新登录后再修改用户名。"));

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Put, ServerConfig.GetServerUrl() + "/api/user/profile"))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Content = new StringContent(JsonConvert.SerializeObject(new
                    {
                        email = ServerConfig.GetEmail(),
                        username
                    }), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        string responseBody = await response.Content.ReadAsStringAsync();
                        var result = JsonConvert.DeserializeObject<ProfileUpdateResponse>(responseBody);
                        if (generation != ServerConfig.AuthGeneration) return (false, null, UiText.T("登录已失效，请重新登录后再修改用户名。"));
                        if (!response.IsSuccessStatusCode || result?.Success != true)
                            return (false, null, result?.Error ?? result?.Message ?? UiText.T("更新用户资料失败（HTTP ") + (int)response.StatusCode + "）。");

                        if (!string.IsNullOrWhiteSpace(result.Token))
                            ServerConfig.SetToken(result.Token);

                        string updatedUsername = result.User?.Username ?? username;
                        ServerConfig.SetUsername(updatedUsername);
                        if (!string.IsNullOrWhiteSpace(result.User?.AvatarUrl))
                            ServerConfig.SetAvatarUrl(result.User.AvatarUrl);
                        return (true, updatedUsername, result.Message ?? UiText.T("用户名已更新。"));
                    }
                }
            }
            catch (Exception ex)
            {
                return (false, null, UiText.T("用户名更新失败: ") + ex.Message);
            }
        }

        private static string GetAvatarContentType(string extension)
        {
            switch (extension)
            {
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".png": return "image/png";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                default: return null;
            }
        }

        // Scan confirmation uses the same isolated transport as QR login. Never let
        // the generic auth retry wrapper replay a consent decision under a new account.
        public async Task<JObject> QrApprovalRequestAsync(string action, JObject payload,
            QrApprovalAttempt attempt, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (action != "claim" && action != "confirm") throw new ArgumentException("Unsupported QR approval action");
            if (attempt == null || !attempt.CanApprove(ServerConfig.GetServerUrl(), ServerConfig.GetToken()))
                throw new OperationCanceledException();
            string server = attempt.ServerUrl.TrimEnd('/');
            using (var request = new HttpRequestMessage(HttpMethod.Post, server + "/api/auth/qr/" + action))
            {
                ClientIdentity.AddHeaders(request);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", attempt.Token);
                request.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await DiagnosticTransport.SendAsync(_qrHttpClient, request, cancellationToken))
                {
                    DiagnosticLog.Write("auth", "qr_" + action, 0, (int)response.StatusCode);
                    if (!attempt.CanApprove(ServerConfig.GetServerUrl(), ServerConfig.GetToken()) || cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException();
                    if (action == "claim" && response.StatusCode == System.Net.HttpStatusCode.Gone)
                        throw new QrScanExpiredException();
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.T("扫码授权请求未完成"));
                    var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                    if (!attempt.CanApprove(ServerConfig.GetServerUrl(), ServerConfig.GetToken()) || cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException();
                    return data;
                }
            }
        }
        public async Task<JObject> QrRequestAsync(string action, JObject payload, QrLoginAttempt attempt)
        {
            if (attempt == null) throw new ArgumentNullException(nameof(attempt));
            if (action != "create" && action != "poll" && action != "image" && action != "consume" && action != "cancel")
                throw new ArgumentException("Unsupported QR action");
            if (action != "cancel" && !attempt.CanAccept(ServerConfig.GetServerUrl(), ServerConfig.GetToken()))
                throw new OperationCanceledException();
            string server = attempt.ServerUrl.TrimEnd('/');
            using (var request = new HttpRequestMessage(HttpMethod.Post, server + "/api/auth/qr/" + action))
            {
                ClientIdentity.AddHeaders(request);
                request.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await DiagnosticTransport.SendAsync(_qrHttpClient, request))
                {
                    DiagnosticLog.Write("auth", "qr_" + action, 0, (int)response.StatusCode);
                    var data = JObject.Parse(await response.Content.ReadAsStringAsync());
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException(UiText.T("扫码登录请求未完成"));
                    if (action != "consume") return data;
                    var login = data.ToObject<LoginResponse>();
                    if (!attempt.CanAccept(ServerConfig.GetServerUrl(), ServerConfig.GetToken()))
                    {
                        await RevokeUnacceptedQrSessionAsync(server, login?.Token);
                        throw new OperationCanceledException();
                    }
                    if (string.IsNullOrWhiteSpace(login?.Token) || login.User == null)
                    {
                        await RevokeUnacceptedQrSessionAsync(server, login?.Token);
                        throw new InvalidOperationException(UiText.T("登录响应不完整"));
                    }
                    // No await between the acceptance check and saving local state: a late response
                    // from a closed dialog or an earlier account must never overwrite a newer login.
                    if (!UsesMobilePersistentAuthentication && ServerConfig.GetRememberPassword())
                        AcceptQrRefreshCookies(response, server);
                    await SaveLoginResultAsync(data["user"]?.Value<string>("email"), login.Token,
                        login.User.Username, login.User.AvatarUrl, login.RefreshToken,
                        GetRefreshSessionFromResponse(response));
                    return data;
                }
            }
        }

        private void AcceptQrRefreshCookies(HttpResponseMessage response, string server)
        {
            if (_webSessionFilter == null) return;
            System.Collections.Generic.IEnumerable<string> headers;
            if (!response.Headers.TryGetValues("Set-Cookie", out headers)) return;
            var jar = new System.Net.CookieContainer();
            var responseUri = new Uri(server + "/api/auth/qr/consume");
            foreach (string header in headers) jar.SetCookies(responseUri, header);
            foreach (System.Net.Cookie cookie in jar.GetCookies(new Uri(server + "/api/auth/refresh")))
            {
                if (cookie.Expired || !cookie.Secure) continue;
                var accepted = new Windows.Web.Http.HttpCookie(cookie.Name, responseUri.Host, cookie.Path)
                {
                    Value = cookie.Value, Secure = true, HttpOnly = true
                };
                if (cookie.Expires != DateTime.MinValue)
                    accepted.Expires = new DateTimeOffset(cookie.Expires.ToUniversalTime());
                _webSessionFilter.CookieManager.SetCookie(accepted);
            }
        }

        private async Task RevokeUnacceptedQrSessionAsync(string server, string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, server + "/api/auth/logout"))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using (var response = await DiagnosticTransport.SendAsync(_qrHttpClient, request))
                        DiagnosticLog.Write("auth", "qr_discard_revoke", 0, (int)response.StatusCode);
                }
            }
            catch (Exception ex) { DiagnosticLog.Write("auth", ex.GetType().Name); }
        }

        private Task<string> SaveLoginResultAsync(string email, string token, string username, string avatarUrl, string refreshToken = null, string mobileRefreshSession = null)
        {
            // 登录（可能切换了账号）：清除上一账号遗留的划词翻译会话记忆，
            // 避免复用其他账号的会话导致 403"无权访问对话"
            ServerConfig.SetTranslationSessionId(null);
            ServerConfig.SetEmail(email);
            ServerConfig.SetUsername(username);
            ServerConfig.SetAvatarUrl(avatarUrl);
            ServerConfig.SetToken(token);
            if (!ServerConfig.GetRememberPassword())
            {
                if (!UsesMobilePersistentAuthentication)
                {
                    ClearWebRefreshSessionCookies();
                    ServerConfig.SetWebRefreshSessionEnabled(false);
                    Debug.WriteLine("[Auth] Web refresh session is disabled because password remembering is off.");
                    return Task.FromResult<string>(null);
                }

                // Windows Phone cannot keep an access token alive for the server's token lifetime.
                // Keep only the revocable refresh credential; never persist the user's password.
                Debug.WriteLine("[Auth] Mobile refresh session remains enabled without saving the password.");
            }

            if (UsesMobilePersistentAuthentication)
            {
                if (!string.IsNullOrWhiteSpace(mobileRefreshSession))
                {
                    bool saved = ServerConfig.SetMobileRefreshSession(mobileRefreshSession);
                    Debug.WriteLine("[Auth] Mobile login refresh cookie saved=" + saved + ", cookieCount=" + CountCookies(mobileRefreshSession));
                }

                if (string.IsNullOrWhiteSpace(mobileRefreshSession))
                    return Task.FromResult(UiText.T("登录成功，但服务器未返回可续期的登录凭据，请在令牌过期后重新登录。"));
                return Task.FromResult<string>(null);
            }

            Uri refreshUri = new Uri(ServerConfig.GetServerUrl() + "/api/auth/refresh");
            bool hasRefreshSession = GetWebRefreshSessionCookieCount(refreshUri) > 0;
            ServerConfig.SetWebRefreshSessionEnabled(hasRefreshSession);
            Debug.WriteLine("[Auth] Login completed: refresh session cookie present=" + hasRefreshSession);
            return Task.FromResult<string>(null);
        }

        private int GetWebRefreshSessionCookieCount(Uri refreshUri)
        {
            if (_webSessionFilter == null)
                return 0;

            try
            {
                return (int)_webSessionFilter.CookieManager.GetCookies(refreshUri).Count;
            }
            catch
            {
                return 0;
            }
        }

        private static string GetSafeServerMessage(string responseBody)
        {
            var response = DeserializeResponse<ApiResponse>(responseBody);
            string message = response?.Error ?? response?.Message;
            return string.IsNullOrWhiteSpace(message) ? null : TruncateResponseMessage(message);
        }

        private static T DeserializeResponse<T>(string responseBody) where T : class
        {
            try
            {
                return JsonConvert.DeserializeObject<T>(responseBody);
            }
            catch (JsonException ex)
            {
                DiagnosticLog.Write("auth", "error", status: ex.HResult);
                return null;
            }
        }

        private static string GetResponseMessage(string responseBody, string fallbackMessage)
        {
            string serverMessage = GetSafeServerMessage(responseBody);
            if (!string.IsNullOrWhiteSpace(serverMessage))
                return serverMessage;

            return string.IsNullOrWhiteSpace(responseBody) ? fallbackMessage : TruncateResponseMessage(responseBody);
        }

        private static string TruncateResponseMessage(string message)
        {
            string normalizedMessage = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return normalizedMessage.Length <= 200 ? normalizedMessage : normalizedMessage.Substring(0, 200);
        }

        private async Task<Windows.Web.Http.HttpResponseMessage> SendWebSessionJsonAsync(string url, string json)
        {
            var request = new WindowsHttpRequestMessage(WindowsHttpMethod.Post, new Uri(url));
            ClientIdentity.AddHeaders(request);
            request.Content = new WindowsHttpStringContent(json, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
            return await DiagnosticTransport.SendAsync(_webSessionHttpClient, request);
        }

        private async Task<LoginHttpResponse> SendLoginJsonAsync(string url, string json)
        {
            if (UsesMobilePersistentAuthentication)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    ClientIdentity.AddHeaders(request);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    {
                        return new LoginHttpResponse
                        {
                            Success = response.IsSuccessStatusCode,
                            StatusCode = (int)response.StatusCode,
                            ResponseBody = await response.Content.ReadAsStringAsync(),
                            RefreshSession = GetRefreshSessionFromResponse(response)
                        };
                    }
                }
            }

            using (var response = await SendWebSessionJsonAsync(url, json))
                return new LoginHttpResponse
                {
                    Success = response.IsSuccessStatusCode,
                    StatusCode = (int)response.StatusCode,
                    ResponseBody = await response.Content.ReadAsStringAsync()
                };
        }

        private static string GetMobileQrRefreshScope(string cookieHeader)
        {
            const string prefix = "rai_qr_refresh_";
            string selected = null;
            foreach (string name in ParseCookieHeader(cookieHeader).Keys)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string scope = name.Substring(prefix.Length);
                if (!System.Text.RegularExpressions.Regex.IsMatch(scope, "^[A-Za-z0-9_-]{32}$")) continue;
                // Do not guess a session if multiple QR credentials somehow remain.
                if (selected != null) return "invalid";
                selected = scope;
            }
            return selected;
        }

        private static string GetRefreshSessionFromResponse(HttpResponseMessage response)
        {
            return MergeMobileRefreshSession(null, response, out bool _);
        }

        private static string MergeMobileRefreshSession(string existingSession, HttpResponseMessage response, out bool receivedCookie)
        {
            var cookies = ParseCookieHeader(existingSession);
            receivedCookie = false;
            if (!response.Headers.TryGetValues("Set-Cookie", out var setCookieHeaders))
                return SerializeCookies(cookies);

            foreach (string setCookie in setCookieHeaders)
            {
                int separatorIndex = setCookie.IndexOf(';');
                string cookie = (separatorIndex < 0 ? setCookie : setCookie.Substring(0, separatorIndex)).Trim();
                int equalsIndex = cookie.IndexOf('=');
                if (string.IsNullOrWhiteSpace(cookie) || equalsIndex <= 0)
                    continue;

                string name = cookie.Substring(0, equalsIndex).Trim();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                receivedCookie = true;
                if (IsExpiredCookie(setCookie))
                    cookies.Remove(name);
                else
                    cookies[name] = cookie;
            }

            return SerializeCookies(cookies);
        }

        private static System.Collections.Generic.Dictionary<string, string> ParseCookieHeader(string cookieHeader)
        {
            var cookies = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string segment in (cookieHeader ?? string.Empty).Split(';'))
            {
                string cookie = segment.Trim();
                int equalsIndex = cookie.IndexOf('=');
                if (equalsIndex <= 0)
                    continue;

                string name = cookie.Substring(0, equalsIndex).Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    cookies[name] = cookie;
            }
            return cookies;
        }

        private static string SerializeCookies(System.Collections.Generic.Dictionary<string, string> cookies)
        {
            if (cookies == null || cookies.Count == 0)
                return null;

            return string.Join("; ", cookies.Values);
        }

        private static bool IsExpiredCookie(string setCookie)
        {
            return setCookie.IndexOf("max-age=0", StringComparison.OrdinalIgnoreCase) >= 0 ||
                setCookie.IndexOf("max-age=-", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int CountCookies(string cookieHeader)
        {
            return ParseCookieHeader(cookieHeader).Count;
        }

        private static bool IsAccessTokenExpiringSoon(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return true;

            try
            {
                string[] segments = token.Split('.');
                if (segments.Length != 3)
                    return false;

                string payload = segments[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                var tokenData = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
                long? expiresAt = tokenData.Value<long?>("exp");
                return expiresAt.HasValue && expiresAt.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300;
            }
            catch
            {
                // Opaque tokens cannot be scheduled safely; request-level 401 recovery remains active.
                return false;
            }
        }

        private async Task<int> SendWebSessionLogoutAsync()
        {
            using (var request = new WindowsHttpRequestMessage(WindowsHttpMethod.Post, new Uri($"{ServerConfig.GetServerUrl()}/api/auth/logout")))
            {
                request.Headers.Append("Cache-Control", "no-store");
                ClientIdentity.AddHeaders(request);
                string token = ServerConfig.GetToken();
                if (!string.IsNullOrWhiteSpace(token))
                    request.Headers.Append("Authorization", "Bearer " + token);

                using (var response = await DiagnosticTransport.SendAsync(_webSessionHttpClient, request))
                    return (int)response.StatusCode;
            }
        }

        private async Task<int> SendMobileSessionLogoutAsync()
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, ServerConfig.GetServerUrl() + "/api/auth/logout"))
            {
                ClientIdentity.AddHeaders(request);
                request.Headers.TryAddWithoutValidation("Cache-Control", "no-store");
                string token = ServerConfig.GetToken();
                if (!string.IsNullOrWhiteSpace(token))
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);

                string refreshSession = ServerConfig.GetMobileRefreshSession();
                if (!string.IsNullOrWhiteSpace(refreshSession))
                    request.Headers.TryAddWithoutValidation("Cookie", refreshSession);

                using (HttpResponseMessage response = await DiagnosticTransport.SendAsync(_httpClient, request))
                    return (int)response.StatusCode;
            }
        }
    }
}
