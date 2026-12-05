using Windows.Storage;
using Windows.Security.Credentials;
using Windows.System.Profile;
using System;
using CX_RAI.Services;

namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        private static int _authGeneration;
        internal static int AuthGeneration => System.Threading.Volatile.Read(ref _authGeneration);
        public const string DefaultServerUrl = "https://rai.rick.sarl";
        public const string DefaultCrfSignUrl = "https://rai.rick.sarl/api/crf/sign";
        public const string DefaultCrfPublicKeyUrl = "https://rai.rick.sarl/api/crf/public-key";
        public const string DefaultCrfVerifyUrl = "https://rai.rick.sarl/verify";
        private const string ServerUrlKey = "RAI_ServerUrl";
        private const string LegacyTokenKey = "RAI_JwtToken";
        private const string LegacySavedEmailKey = "RAI_SavedEmail";
        private const string LegacySavedPasswordKey = "RAI_SavedPassword";
        private const string UsernameKey = "RAI_Username";
        private const string EmailKey = "RAI_Email";
        private const string AvatarUrlKey = "RAI_AvatarUrl";
        private const string RememberPasswordKey = "RAI_RememberPassword";
        private const string AutoLoginEnabledKey = "RAI_AutoLoginEnabled";
        private const string ReplyWindowsNotificationEnabledKey = "RAI_ReplyWindowsNotificationEnabled";
        private const string ReplyUnreadBadgeEnabledKey = "RAI_ReplyUnreadBadgeEnabled";
        private const string ImageDownloadNotificationEnabledKey = "RAI_ImageDownloadNotificationEnabled";
        private const string ToolPermissionNotificationEnabledKey = "RAI_ToolPermissionNotificationEnabled";
        private const string ToolFileNotificationEnabledKey = "RAI_ToolFileNotificationEnabled";
        private const string HelperErrorNotificationEnabledKey = "RAI_HelperErrorNotificationEnabled";
        private const string DeveloperRequestDiagnosticsEnabledKey = "RAI_DeveloperRequestDiagnosticsEnabled";
        private const string DeveloperRequestUsageEnabledKey = "RAI_DeveloperRequestUsageEnabled";
        private const string DefaultModelKey = "RAI_DefaultModel";
        private const string ThinkingModeEnabledKey = "RAI_ThinkingModeEnabled";
        private const string ReasoningProfileKey = "RAI_ReasoningProfile";
        private const string ChatFontSizeKey = "RAI_ChatFontSize";
        private const string ChatHistoryLimitKey = "RAI_ChatHistoryLimit";
        private const string EnterToSendEnabledKey = "RAI_EnterToSendEnabled";
        private const string FolderConversationHeightModeKey = "RAI_FolderConversationHeightMode";
        private const string FoldersExpandedKey = "RAI_FoldersExpanded";
        private const string UncategorizedConversationHeightModeKey = "RAI_UncategorizedConversationHeightMode";
        private const string PinnedConversationHeightModeKey = "RAI_PinnedConversationHeightMode";
        private const string UncategorizedConversationHeightPreviousKey = "RAI_UncategorizedConversationHeightPrevious";
        private const string PinnedConversationHeightPreviousKey = "RAI_PinnedConversationHeightPrevious";
        private const string SidebarMenuFontSizeModeKey = "RAI_SidebarMenuFontSizeMode";
        private const string FolderNamingModeKey = "RAI_FolderNamingMode";
        private const string CompatibilityModeEnabledKey = "RAI_Markdown14393CompatibilityModeEnabled";
        private const string Windows11VisualEffectsEnabledKey = "RAI_Windows11VisualEffectsEnabled";
        private const string UiStylePreferenceKey = "RAI_UiStylePreference";
        private static readonly object UiStylePreferenceLock = new object();
        private const string Windows11MicaEffectEnabledKey = "RAI_Windows11MicaEffectEnabled";
        private const string MaterialEffectModeKey = "RAI_MaterialEffectMode";
        private const string MaterialBlurAmountKey = "RAI_MaterialBlurAmount";
        private const string MaterialTransparencyKey = "RAI_MaterialTransparency";
        private const string MaterialDimmingKey = "RAI_MaterialDimming";
        private const string MaterialKindKey = "RAI_MaterialKind";
        private const string MaterialAppearanceMigrationKey = "RAI_MaterialAppearanceMigrationV1";
        private static readonly object MaterialAppearanceLock = new object();
        private const string Windows11MicaOpacityModeKey = "RAI_Windows11MicaOpacityMode";
        private const string SidebarAcrylicEnabledKey = "RAI_SidebarAcrylicEnabled";
        private const string SidebarAcrylicTransparencyKey = "RAI_SidebarAcrylicTransparency";
        private const string BackgroundShowInSidebarKey = "RAI_BackgroundShowInSidebar";
        private const string BackgroundShowInTitleBarKey = "RAI_BackgroundShowInTitleBar";
        private const string MobileStatusBarColorKey = "RAI_MobileStatusBarColor";
        private const string AppThemeModeKey = "RAI_AppThemeMode";
        private const string InternetSearchEnabledKey = "RAI_InternetSearchEnabled";
        private const string PetSizeKey = "RAI_PetSize";
        private const string PetAlwaysOnTopKey = "RAI_PetAlwaysOnTop";
        private const string PetClickActionKey = "RAI_PetClickAction";
        private const string PetEnabledKey = "RAI_PetEnabled";
        private const string PetChatterFrequencyKey = "RAI_PetChatterFrequency";
        private const string PetBubbleCornerKey = "RAI_PetBubbleCorner";
        private const string PetAnimEnabledKey = "RAI_PetAnimEnabled";
        private const string PetAppearanceKey = "RAI_PetAppearance";
        private const string CustomApiLocalChatSavingEnabledKey = "RAI_CustomApiLocalChatSavingEnabled";
        private const string AutoContextCompressionEnabledKey = "RAI_AutoContextCompressionEnabled";
        private const string CrfAutoImportEnabledKey = "RAI_CrfAutoImportEnabled";
        private const string CrfTemporarySignatureServerEnabledKey = "RAI_CrfTemporarySignatureServerEnabled";
        private const string CrfTemporarySignatureServerUrlKey = "RAI_CrfTemporarySignatureServerUrl";
        private const string CrfFormalSignatureServerMigrationKey = "RAI_CrfFormalSignatureServerMigrationV1";
        private const string StartupDestinationKey = "RAI_StartupDestination";
        private const string LastOpenedCloudSessionIdKey = "RAI_LastOpenedCloudSessionId";
        private const string LastOpenedCloudSessionScopeKey = "RAI_LastOpenedCloudSessionScope";
        private const string TokenCredentialsResource = "CX_RAI_Token";
        private const string RefreshTokenCredentialsResource = "CX_RAI_RefreshToken";
        private const string PasswordCredentialsResource = "CX_RAI_Password";
        private const string MobileRefreshSessionCredentialsResource = "CX_RAI_MobileRefreshSession";
        private const string WebRefreshSessionKey = "RAI_WebRefreshSession";
        private static string _sessionToken;
        private static bool _legacyCredentialsRemoved;

        private static PasswordVault CredentialVault => new PasswordVault();

        public static bool GetDeveloperRequestDiagnosticsEnabled() =>
            ApplicationData.Current.LocalSettings.Values[DeveloperRequestDiagnosticsEnabledKey] as bool? ?? false;

        public static void SetDeveloperRequestDiagnosticsEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values[DeveloperRequestDiagnosticsEnabledKey] = enabled;
            DeveloperRequestDiagnostics.SetEnabled(enabled);
        }

        public static bool GetDeveloperRequestUsageEnabled() =>
            ApplicationData.Current.LocalSettings.Values[DeveloperRequestUsageEnabledKey] as bool? ?? false;

        public static void SetDeveloperRequestUsageEnabled(bool enabled) =>
            ApplicationData.Current.LocalSettings.Values[DeveloperRequestUsageEnabledKey] = enabled;

        public static string GetServerUrl()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(ServerUrlKey))
                return settings.Values[ServerUrlKey]?.ToString() ?? DefaultServerUrl;
            return DefaultServerUrl;
        }

        public static void SetServerUrl(string url)
        {
            if (!TryNormalizeServerUrl(url, out string normalizedUrl))
                throw new ArgumentException("服务器地址必须是有效的 HTTPS 地址。", nameof(url));

            var settings = ApplicationData.Current.LocalSettings;
            if (GetServerUrl() != normalizedUrl)
            {
                System.Threading.Interlocked.Increment(ref _authGeneration);
                CX_RAI.Services.CxRemoteControlService.Instance.InvalidateIdentity();
                CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            }
            settings.Values[ServerUrlKey] = normalizedUrl;
        }

        public static bool TryNormalizeServerUrl(string url, out string normalizedUrl)
        {
            normalizedUrl = string.Empty;
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                (uri.AbsolutePath != "/" && !string.IsNullOrEmpty(uri.AbsolutePath)))
            {
                return false;
            }

            normalizedUrl = "https://" + uri.Host;
            if (uri.Port != 443)
                normalizedUrl += ":" + uri.Port;
            return true;
        }

        public static bool GetCrfTemporarySignatureServerEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (!(settings.Values[CrfFormalSignatureServerMigrationKey] as bool? ?? false))
            {
                settings.Values[CrfTemporarySignatureServerEnabledKey] = false;
                settings.Values[CrfFormalSignatureServerMigrationKey] = true;
            }
            return settings.Values[CrfTemporarySignatureServerEnabledKey] as bool? ?? false;
        }

        public static void SetCrfTemporarySignatureServerEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[CrfTemporarySignatureServerEnabledKey] = enabled;
            settings.Values[CrfFormalSignatureServerMigrationKey] = true;
        }

        public static string GetDefaultCrfTemporarySignatureServerUrl()
        {
            return DefaultServerUrl + ":3005";
        }

        /// <summary>划词翻译的保存型临时对话会话 ID（所有翻译结果累积到同一对话）。</summary>
        public static string GetTranslationSessionId()
        {
            return ApplicationData.Current.LocalSettings.Values["RAI_TranslationSessionId"] as string;
        }

        public static void SetTranslationSessionId(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
                ApplicationData.Current.LocalSettings.Values.Remove("RAI_TranslationSessionId");
            else
                ApplicationData.Current.LocalSettings.Values["RAI_TranslationSessionId"] = sessionId;
        }

        /// <summary>划词解释开关（UWP 侧记忆，应用重启后自动恢复并下发给辅助进程）。</summary>
        public static bool GetSelectionExplainEnabled()
        {
            // 默认 true：划词的预期是「解释 + 翻译」都可用。原默认 false 会在
            // LocalSettings 为空（新装或重置）时把 helper 的状态覆盖回关闭，
            // 出现「划词小窗只有解释、没有翻译按钮」这类现象。
            return (ApplicationData.Current.LocalSettings.Values["RAI_SelectionExplain"] as bool?) ?? true;
        }

        public static void SetSelectionExplainEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values["RAI_SelectionExplain"] = enabled;
            CX_RAI.Services.DesktopRuntimePublisher.Changed();
        }

        // Closing the main window keeps selection translation and the tray available by default.
        public static bool GetKeepRunningAfterMainWindowClose()
        {
            return (ApplicationData.Current.LocalSettings.Values["RAI_KeepRunningAfterMainWindowClose"] as bool?) ?? true;
        }

        public static void SetKeepRunningAfterMainWindowClose(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values["RAI_KeepRunningAfterMainWindowClose"] = enabled;
            CX_RAI.Services.DesktopRuntimePublisher.Changed();
        }

        public static bool GetAutomaticUpdatesEnabled()
        {
            return (ApplicationData.Current.LocalSettings.Values["RAI_AutomaticUpdatesEnabled"] as bool?) ?? true;
        }

        public static void SetAutomaticUpdatesEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values["RAI_AutomaticUpdatesEnabled"] = enabled;
        }

        /// <summary>划词翻译开关（UWP 侧记忆，应用重启后自动恢复并下发给辅助进程）。</summary>
        public static bool GetSelectionTranslateEnabled()
        {
            // 默认 true，理由同 GetSelectionExplainEnabled。
            return (ApplicationData.Current.LocalSettings.Values["RAI_SelectionTranslate"] as bool?) ?? true;
        }

        public static void SetSelectionTranslateEnabled(bool enabled)
        {
            ApplicationData.Current.LocalSettings.Values["RAI_SelectionTranslate"] = enabled;
            CX_RAI.Services.DesktopRuntimePublisher.Changed();
        }

        /// <summary>
        /// 划词翻译对话是否使用 temporary_saved（保存型临时对话）类型。
        /// 部分服务端限制该类型对话的流式访问（403"无权访问对话"），
        /// 触发后自动切换为普通会话类型并持久化。
        /// </summary>
        public static bool GetTranslationUseTemporaryKind()
        {
            return (ApplicationData.Current.LocalSettings.Values["RAI_TranslationUseTemporaryKind"] as bool?) ?? true;
        }

        public static void SetTranslationUseTemporaryKind(bool use)
        {
            ApplicationData.Current.LocalSettings.Values["RAI_TranslationUseTemporaryKind"] = use;
        }

        public static string GetCrfTemporarySignatureServerUrl()
        {
            string savedUrl = ApplicationData.Current.LocalSettings.Values[CrfTemporarySignatureServerUrlKey] as string;
            return TryNormalizeCrfSignatureServerUrl(savedUrl, out string normalizedUrl)
                ? normalizedUrl
                : GetDefaultCrfTemporarySignatureServerUrl();
        }

        public static void SetCrfTemporarySignatureServerUrl(string url)
        {
            if (!TryNormalizeCrfSignatureServerUrl(url, out string normalizedUrl))
                throw new ArgumentException("临时签名服务器地址必须是有效的 HTTP 或 HTTPS 根地址。", nameof(url));

            ApplicationData.Current.LocalSettings.Values[CrfTemporarySignatureServerUrlKey] = normalizedUrl;
        }

        public static string GetCrfSignatureServerUrl()
        {
            return GetCrfTemporarySignatureServerEnabled() ? GetCrfTemporarySignatureServerUrl() : DefaultServerUrl;
        }

        public static string GetCrfSignUrl()
        {
            return GetCrfTemporarySignatureServerEnabled()
                ? GetCrfTemporarySignatureServerUrl().TrimEnd('/') + "/api/crf/sign"
                : DefaultCrfSignUrl;
        }

        public static string GetCrfPublicKeyUrl()
        {
            return GetCrfTemporarySignatureServerEnabled()
                ? GetCrfTemporarySignatureServerUrl().TrimEnd('/') + "/api/crf/public-key"
                : DefaultCrfPublicKeyUrl;
        }

        public static bool TryNormalizeCrfSignatureServerUrl(string url, out string normalizedUrl)
        {
            normalizedUrl = string.Empty;
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) ||
                (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment) ||
                (uri.AbsolutePath != "/" && !string.IsNullOrEmpty(uri.AbsolutePath)))
            {
                return false;
            }

            normalizedUrl = uri.Scheme.ToLowerInvariant() + "://" + uri.Host;
            if (!uri.IsDefaultPort)
                normalizedUrl += ":" + uri.Port;
            return true;
        }

        public static string GetCrfVerifyUrl()
        {
            return DefaultCrfVerifyUrl;
        }

        public static string GetToken()
        {
            RemoveLegacyPlaintextCredentials();
            if (!string.IsNullOrEmpty(_sessionToken))
                return _sessionToken;

            if (!GetRememberPassword())
            {
                // Windows Phone retains only a revocable refresh session. Its access token
                // intentionally disappears at process restart and must not clear account context.
                if (!UsesMobilePersistentAuthentication())
                    ClearLoginData();
                return string.Empty;
            }

            var credential = GetCredential();
            if (credential != null)
            {
                credential.RetrievePassword();
                return credential.Password ?? string.Empty;
            }
            return string.Empty;
        }

        public static void SetToken(string token)
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(token))
                return;

            if (GetToken() != token)
            {
                System.Threading.Interlocked.Increment(ref _authGeneration);
                CX_RAI.Services.CxRemoteControlService.Instance.InvalidateIdentity();
            }
            CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            _sessionToken = token;
            RemoveTokenCredential(email);
            if (GetRememberPassword())
                CredentialVault.Add(new PasswordCredential(TokenCredentialsResource, email, token));
            CX_RAI.Services.DesktopRuntimePublisher.CredentialsChanged();
        }

        // Only AuthService's pinned-origin refresh path calls this after session continuity checks.
        internal static bool UpdateRefreshedToken(string expectedOrigin, string expectedAccount, string expectedToken, string refreshedToken)
        {
            if (!CXRemote.RemoteCredentialPolicy.ContextMatches(expectedOrigin, expectedAccount, expectedToken, GetServerUrl(), GetEmail(), GetToken()) ||
                !CXRemote.RemoteCredentialPolicy.SameSession(expectedToken, refreshedToken)) return false;
            CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            _sessionToken = refreshedToken;
            RemoveTokenCredential(expectedAccount);
            if (GetRememberPassword())
                CredentialVault.Add(new PasswordCredential(TokenCredentialsResource, expectedAccount, refreshedToken));
            CX_RAI.Services.DesktopRuntimePublisher.CredentialsChanged();
            return true;
        }

        public static void ClearAccessToken()
        {
            System.Threading.Interlocked.Increment(ref _authGeneration);
            CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            CX_RAI.Services.CxRemoteControlService.Instance.InvalidateIdentity();
            RemoveTokenCredential(GetEmail());
            _sessionToken = null;
        }

        public static string GetRefreshToken()
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email))
                return string.Empty;

            try
            {
                var credential = CredentialVault.Retrieve(RefreshTokenCredentialsResource, email);
                credential.RetrievePassword();
                return credential.Password ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        public static void SetRefreshToken(string refreshToken)
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email) || string.IsNullOrWhiteSpace(refreshToken))
                return;

            RemoveRefreshTokenCredential(email);
            CredentialVault.Add(new PasswordCredential(RefreshTokenCredentialsResource, email, refreshToken));
        }

        public static void ClearRefreshToken()
        {
            RemoveRefreshTokenCredential(GetEmail());
        }

        public static string GetMobileRefreshSession()
        {
            string email = GetEmail();
            // The mobile refresh session is a revocable device credential, not the user's password.
            // It must survive process restarts even when password remembering is disabled.
            if (string.IsNullOrEmpty(email))
                return string.Empty;

            try
            {
                var credential = CredentialVault.Retrieve(MobileRefreshSessionCredentialsResource, email);
                credential.RetrievePassword();
                return credential.Password ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        public static bool SetMobileRefreshSession(string session)
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email) || string.IsNullOrWhiteSpace(session))
                return false;

            try
            {
                RemoveMobileRefreshSessionCredential(email);
                CredentialVault.Add(new PasswordCredential(MobileRefreshSessionCredentialsResource, email, session));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void ClearMobileRefreshSession()
        {
            RemoveMobileRefreshSessionCredential(GetEmail());
        }

        public static bool GetWebRefreshSessionEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[WebRefreshSessionKey] as bool?) ?? false;
        }

        public static void SetWebRefreshSessionEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (enabled)
                settings.Values[WebRefreshSessionKey] = true;
            else
                settings.Values.Remove(WebRefreshSessionKey);
        }

        public static string GetUsername()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(UsernameKey))
                return settings.Values[UsernameKey]?.ToString() ?? string.Empty;
            return string.Empty;
        }

        public static void SetUsername(string username)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[UsernameKey] = username;
        }

        public static string GetAvatarUrl()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(AvatarUrlKey))
                return settings.Values[AvatarUrlKey]?.ToString() ?? string.Empty;
            return string.Empty;
        }

        public static void SetAvatarUrl(string avatarUrl)
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (string.IsNullOrWhiteSpace(avatarUrl))
                settings.Values.Remove(AvatarUrlKey);
            else
                settings.Values[AvatarUrlKey] = avatarUrl;
        }

        public static string GetEmail()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(EmailKey))
                return settings.Values[EmailKey]?.ToString() ?? string.Empty;
            return string.Empty;
        }

        public static void SetEmail(string email)
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (!string.Equals(GetEmail(), email, StringComparison.OrdinalIgnoreCase))
            {
                System.Threading.Interlocked.Increment(ref _authGeneration);
                CX_RAI.Services.CxRemoteControlService.Instance.InvalidateIdentity();
                CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            }
            settings.Values[EmailKey] = email;
        }

        public static bool GetRememberPassword()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[RememberPasswordKey] as bool?) ?? true;
        }

        public static void SetRememberPassword(bool remember)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[RememberPasswordKey] = remember;
        }

        public static string GetSavedEmail()
        {
            return GetRememberPassword() ? GetEmail() : string.Empty;
        }

        public static void SetSavedEmail(string email)
        {
            SetEmail(email);
        }

        public static string GetSavedPassword()
        {
            string email = GetEmail();
            if (!GetRememberPassword() || string.IsNullOrEmpty(email))
                return string.Empty;

            try
            {
                var credential = CredentialVault.Retrieve(PasswordCredentialsResource, email);
                credential.RetrievePassword();
                return credential.Password ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        public static void SetSavedPassword(string password)
        {
            string email = GetEmail();
            if (!GetRememberPassword() || string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
                return;

            RemovePasswordCredential(email);
            CredentialVault.Add(new PasswordCredential(PasswordCredentialsResource, email, password));
        }

        public static bool HasSavedCredentials()
        {
            if (string.IsNullOrEmpty(GetEmail()))
                return false;

            if (UsesMobilePersistentAuthentication() && !string.IsNullOrEmpty(GetMobileRefreshSession()))
                return true;

            return GetRememberPassword() &&
                (GetWebRefreshSessionEnabled() ||
                 (UsesNativeTokenAuthentication() && !string.IsNullOrEmpty(GetRefreshToken())) ||
                 !string.IsNullOrEmpty(GetSavedPassword()));
        }

        public static bool IsLoggedIn()
        {
            return !string.IsNullOrEmpty(GetToken());
        }

        public static void ClearLoginData()
        {
            var settings = ApplicationData.Current.LocalSettings;
            ClearAccessToken();
            RemoveLegacyPlaintextCredentials();
            settings.Values.Remove(UsernameKey);
            settings.Values.Remove(AvatarUrlKey);
        }

        public static void ClearSavedCredentials()
        {
            System.Threading.Interlocked.Increment(ref _authGeneration);
            CX_RAI.Services.DesktopRuntimePublisher.Revoke();
            CX_RAI.Services.CxRemoteControlService.Instance.InvalidateIdentity();
            var settings = ApplicationData.Current.LocalSettings;
            string email = GetEmail();
            RemoveTokenCredential(email);
            RemoveRefreshTokenCredential(email);
            RemovePasswordCredential(email);
            RemoveMobileRefreshSessionCredential(email);
            _sessionToken = null;
            RemoveLegacyPlaintextCredentials();
            settings.Values.Remove(WebRefreshSessionKey);
            // Clearing credentials must not erase an explicit remember-password opt-out.
            settings.Values.Remove(AutoLoginEnabledKey);
            settings.Values.Remove(EmailKey);
        }

        public static string GetCacheScope()
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email))
                return string.Empty;

            return GetServerUrl().ToLowerInvariant() + "|" + email.Trim().ToLowerInvariant();
        }

        public static bool GetAutoLoginEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[AutoLoginEnabledKey] as bool?) ?? true;
        }

        public static void SetAutoLoginEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[AutoLoginEnabledKey] = enabled;
        }

        public static bool GetReplyWindowsNotificationEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ReplyWindowsNotificationEnabledKey] as bool?) ?? true;
        }

        public static void SetReplyWindowsNotificationEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ReplyWindowsNotificationEnabledKey] = enabled;
        }

        public static bool GetReplyUnreadBadgeEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ReplyUnreadBadgeEnabledKey] as bool?) ?? true;
        }

        public static void SetReplyUnreadBadgeEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ReplyUnreadBadgeEnabledKey] = enabled;
        }

        public static bool GetImageDownloadNotificationEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ImageDownloadNotificationEnabledKey] as bool?) ?? true;
        }

        public static void SetImageDownloadNotificationEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ImageDownloadNotificationEnabledKey] = enabled;
        }

        public static bool GetToolPermissionNotificationEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ToolPermissionNotificationEnabledKey] as bool?) ?? true;
        }

        public static void SetToolPermissionNotificationEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ToolPermissionNotificationEnabledKey] = enabled;
        }

        public static bool GetToolFileNotificationEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ToolFileNotificationEnabledKey] as bool?) ?? true;
        }

        public static void SetToolFileNotificationEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ToolFileNotificationEnabledKey] = enabled;
        }

        public static bool GetHelperErrorNotificationEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[HelperErrorNotificationEnabledKey] as bool?) ?? false;
        }

        public static void SetHelperErrorNotificationEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[HelperErrorNotificationEnabledKey] = enabled;
        }

        public static string GetDefaultModel()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(DefaultModelKey))
            {
                string model = NormalizeModelId(settings.Values[DefaultModelKey]?.ToString());
                if (CustomApiConfig.IsCustomModelId(model) && !CustomApiConfig.HasValidConfiguration(model))
                    model = "auto";
                settings.Values[DefaultModelKey] = model;
                return model;
            }
            return "auto";
        }

        public static void SetDefaultModel(string model)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[DefaultModelKey] = NormalizeModelId(model);
        }
        internal static bool HasDefaultModelPreference() => ApplicationData.Current.LocalSettings.Values.ContainsKey(DefaultModelKey);
        internal static bool HasReasoningProfilePreference() => ApplicationData.Current.LocalSettings.Values.ContainsKey(ReasoningProfileKey);

        public static bool GetThinkingModeEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[ThinkingModeEnabledKey] as bool?) ?? false;
        }

        public static void SetThinkingModeEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ThinkingModeEnabledKey] = enabled;
        }

        public static string GetReasoningProfile()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string profile = settings.Values.ContainsKey(ReasoningProfileKey)
                ? settings.Values[ReasoningProfileKey]?.ToString()
                : RuntimeModelCatalog.SmartEffort;
            return NormalizeReasoningProfile(profile);
        }

        public static void SetReasoningProfile(string profile)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ReasoningProfileKey] = NormalizeReasoningProfile(profile);
        }

        private static string NormalizeReasoningProfile(string profile)
        {
            switch ((profile ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "auto":
                case "adaptive": return "auto";
                case "low": return "low";
                case "minimal": return "minimal";
                case "xhigh": return "xhigh";
                case "ultra": return "ultra";
                case "medium": return "medium";
                case "high": return "high";
                case "mixed":
                case "max": return "max";
                default: return "auto";
            }
        }

        public static string NormalizeModelId(string model)
        {
            if (RuntimeModelCatalog.Find(model) != null) return model;
            switch ((model ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "gpt-5.6":
                case "gpt-5.6-sol":
                case "gpt-6":
                case "gpt-6-sol":
                case "gpt-6.1-sol":
                case "gpt-6.2-sol":
                    return "gpt-6.2-sol";
                case "gpt-5.6-terra":
                    return "deepseek-v4.1-flash";
                case "deepseek-pro":
                case "deepseek-flash":
                case "deepseek-v4-flash":
                case "deepseek-v4.1-flash":
                    return "deepseek-v4.1-flash";
                case "gpt-6-astra":
                case "gpt-6.2-astra": return "gpt-6.2-astra";
                case "gemini-3.6":
                case "gemini-3.6-flash-low":
                case "gemini-3-flash":
                case "claude-sonnet-5":
                case "nemotron-3-ultra":
                case "kimi-k2.6":
                case "gemma":
                case "qwen3.6-35b-a3b":
                case "chatgpt-gpt-oss-120b":
                case "kolors-free":
                case "gpt-image-2":
                case "gpt-image-2.5":
                case "gpt-image-2.5-flare":
                case "gpt-image-2.5-sunburst":
                case "gpt-image-2.6":
                case "gpt-image-2.6-flare":
                case "gpt-image-2.6-sunburst":
                    return "auto";
                case "deepseek-v4":
                    return "deepseek-v4.1-flash";
                case "image2":
                    return "auto";
                case "fast":
                case "thinking":
                    return "auto";
                default:
                    return string.IsNullOrWhiteSpace(model) ? "auto" : model.Trim();
            }
        }

        public static double GetChatFontSize()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(ChatFontSizeKey))
            {
                try
                {
                    return NormalizeChatFontSize(Convert.ToDouble(settings.Values[ChatFontSizeKey]));
                }
                catch (Exception)
                {
                }
            }

            return 14;
        }

        public static void SetChatFontSize(double fontSize)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ChatFontSizeKey] = NormalizeChatFontSize(fontSize);
        }

        public static int GetChatHistoryLimit()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(ChatHistoryLimitKey))
            {
                try
                {
                    return NormalizeChatHistoryLimit(Convert.ToInt32(settings.Values[ChatHistoryLimitKey]));
                }
                catch (Exception)
                {
                }
            }

            return 60;
        }

        public static void SetChatHistoryLimit(int limit)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[ChatHistoryLimitKey] = NormalizeChatHistoryLimit(limit);
        }

        public static bool GetEnterToSendEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[EnterToSendEnabledKey] as bool?) ?? true;
        }

        public static void SetEnterToSendEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[EnterToSendEnabledKey] = enabled;
        }

        public static string GetStartupDestination()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string destination = settings.Values[StartupDestinationKey] as string;
            return destination == "last" || destination == "home" ? destination : "new";
        }

        public static void SetStartupDestination(string destination)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[StartupDestinationKey] = destination == "last" || destination == "home"
                ? destination
                : "new";
        }

        public static void SetLastOpenedCloudSessionId(string sessionId)
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(GetCacheScope()))
            {
                ClearLastOpenedCloudSessionId();
                return;
            }

            settings.Values[LastOpenedCloudSessionIdKey] = sessionId;
            settings.Values[LastOpenedCloudSessionScopeKey] = GetCacheScope();
        }

        public static string GetLastOpenedCloudSessionId()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string sessionId = settings.Values[LastOpenedCloudSessionIdKey] as string;
            string scope = settings.Values[LastOpenedCloudSessionScopeKey] as string;
            if (string.IsNullOrWhiteSpace(sessionId) || !string.Equals(scope, GetCacheScope(), StringComparison.Ordinal))
            {
                ClearLastOpenedCloudSessionId();
                return string.Empty;
            }

            return sessionId;
        }

        public static void ClearLastOpenedCloudSessionId()
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values.Remove(LastOpenedCloudSessionIdKey);
            settings.Values.Remove(LastOpenedCloudSessionScopeKey);
        }

        public static string GetFolderConversationHeightMode()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values.ContainsKey(FolderConversationHeightModeKey)
                ? settings.Values[FolderConversationHeightModeKey]?.ToString()
                : null;
            return mode == "full" || mode == "50" || mode == "30" || mode == "10" ? mode : "50";
        }

        public static void SetFolderConversationHeightMode(string mode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[FolderConversationHeightModeKey] = mode == "full" || mode == "50" || mode == "30" || mode == "10"
                ? mode
                : "50";
        }

        public static bool GetFoldersExpanded()
        {
            return (ApplicationData.Current.LocalSettings.Values[FoldersExpandedKey] as bool?) ?? true;
        }

        public static void SetFoldersExpanded(bool expanded)
        {
            ApplicationData.Current.LocalSettings.Values[FoldersExpandedKey] = expanded;
        }

        public static string GetUncategorizedConversationHeightMode()
        {
            return GetConversationHeightMode(UncategorizedConversationHeightModeKey, "50");
        }

        public static void SetUncategorizedConversationHeightMode(string mode)
        {
            SetConversationHeightMode(UncategorizedConversationHeightModeKey, mode, "50", UncategorizedConversationHeightPreviousKey);
        }

        public static string GetPinnedConversationHeightMode()
        {
            return GetConversationHeightMode(PinnedConversationHeightModeKey, "full");
        }

        public static void SetPinnedConversationHeightMode(string mode)
        {
            SetConversationHeightMode(PinnedConversationHeightModeKey, mode, "full", PinnedConversationHeightPreviousKey);
        }

        public static string GetUncategorizedConversationHeightPreviousMode()
        {
            return GetConversationHeightPreviousMode(UncategorizedConversationHeightPreviousKey, "50");
        }

        public static string GetPinnedConversationHeightPreviousMode()
        {
            return GetConversationHeightPreviousMode(PinnedConversationHeightPreviousKey, "full");
        }

        public static string GetSidebarMenuFontSizeMode()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values.ContainsKey(SidebarMenuFontSizeModeKey)
                ? settings.Values[SidebarMenuFontSizeModeKey]?.ToString()
                : null;
            return mode == "small" || mode == "large" ? mode : "medium";
        }

        public static void SetSidebarMenuFontSizeMode(string mode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[SidebarMenuFontSizeModeKey] = mode == "small" || mode == "large" ? mode : "medium";
        }

        public static string GetFolderNamingMode()
        {
            if (Is14393CompatibilityModeForced())
                return "inline";

            var settings = ApplicationData.Current.LocalSettings;
            return settings.Values[FolderNamingModeKey] as string == "inline" ? "inline" : "dialog";
        }

        public static void SetFolderNamingMode(string mode)
        {
            if (Is14393CompatibilityModeForced())
                return;

            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[FolderNamingModeKey] = mode == "inline" ? "inline" : "dialog";
        }

        public static bool Is14393CompatibilityModeForced()
        {
            return GetWindowsBuildNumber() == 14393;
        }

        public static bool UsesMobilePersistentAuthentication()
        {
            return DeviceCompatibilityService.IsWindowsMobile;
        }

        public static bool UsesNativeTokenAuthentication()
        {
            return UsesMobilePersistentAuthentication() && GetWindowsBuildNumber() >= 15063;
        }

        public static bool Get14393CompatibilityModeEnabled()
        {
            if (Is14393CompatibilityModeForced())
                return true;

            var settings = ApplicationData.Current.LocalSettings;
            return settings.Values[CompatibilityModeEnabledKey] as bool? ?? false;
        }

        public static void Set14393CompatibilityModeEnabled(bool enabled)
        {
            if (Is14393CompatibilityModeForced())
                return;

            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[CompatibilityModeEnabledKey] = enabled;
        }

        public static bool GetWindows11MicaEffectEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[Windows11MicaEffectEnabledKey] as bool?) ?? true;
        }

        public static bool GetPointerLightEnabled() =>
            (ApplicationData.Current.LocalSettings.Values["RAI_PointerLightEnabled"] as bool?) ?? true;

        public static void SetPointerLightEnabled(bool enabled) =>
            ApplicationData.Current.LocalSettings.Values["RAI_PointerLightEnabled"] = enabled;

        public static string GetMaterialEffectMode()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values[MaterialEffectModeKey] as string;
            return mode == "system" || mode == "off" ? mode : "on";
        }

        public static void SetMaterialEffectMode(string mode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[MaterialEffectModeKey] = mode == "on" || mode == "off" ? mode : "system";
        }

        public static bool IsValidMaterialKind(string kind) =>
            kind == "acrylic" || kind == "mica" || kind == "native" || kind == "gaussian" || kind == "off";

        public static bool HasExplicitMaterialKind() => IsValidMaterialKind(ApplicationData.Current.LocalSettings.Values[MaterialKindKey] as string);

        public static string GetMaterialKind()
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            string selected = values[MaterialKindKey] as string;
            if (IsValidMaterialKind(selected)) return selected;
            string mode = values[MaterialEffectModeKey] as string;
            if (mode == "off") return "off";
            // The old getter defaulted to on; only stored preferences count as Mobile opt-in.
            if (DeviceCompatibilityService.IsWindowsMobile && mode != "on" && mode != "system" &&
                !HasLegacyMaterialAppearance()) return "off";
            if (!UiStyleService.IsMdl2 && values[Windows11MicaEffectEnabledKey] is bool micaEnabled && !micaEnabled)
                return "off";
            return UiStyleService.IsMdl2 ? "acrylic" : GetLegacyMaterialKind();
        }

        public static void SetMaterialKind(string kind)
        {
            if (!IsValidMaterialKind(kind)) throw new ArgumentException("Unknown material kind.", nameof(kind));
            EnsureMaterialAppearanceMigration();
            var values = ApplicationData.Current.LocalSettings.Values;
            values[MaterialKindKey] = kind;
            values[MaterialEffectModeKey] = kind == "off" ? "off" : "on";
        }

        public static bool HasCustomMaterialAppearance() => HasCustomMaterialAppearance(GetMaterialKind());

        public static bool HasCustomMaterialAppearance(string kind)
        {
            EnsureMaterialAppearanceMigration();
            var values = ApplicationData.Current.LocalSettings.Values;
            return values.ContainsKey(MaterialParameterKey(kind, "Blur")) ||
                values.ContainsKey(MaterialParameterKey(kind, "Transparency")) ||
                values.ContainsKey(MaterialParameterKey(kind, "Dimming"));
        }

        public static double GetMaterialBlurAmount() => GetMaterialBlurAmount(GetMaterialKind());

        public static double GetMaterialBlurAmount(string kind)
        {
            EnsureMaterialAppearanceMigration();
            return ReadMaterialNumber(MaterialParameterKey(kind, "Blur"), GetDefaultMaterialBlur(kind), 100);
        }

        public static double GetMaterialTransparency(double fallback = .32) => GetMaterialTransparency(GetMaterialKind(), fallback);

        public static double GetMaterialTransparency(string kind, double fallback = .32)
        {
            EnsureMaterialAppearanceMigration();
            return ReadMaterialNumber(MaterialParameterKey(kind, "Transparency"), fallback, 1);
        }

        public static double GetMaterialDimming() => GetMaterialDimming(GetMaterialKind());

        public static double GetMaterialDimming(string kind)
        {
            EnsureMaterialAppearanceMigration();
            return ReadMaterialNumber(MaterialParameterKey(kind, "Dimming"), 0, 1);
        }

        public static void SetMaterialAppearance(double blur, double transparency, double dimming)
            => SetMaterialAppearance(GetMaterialKind(), blur, transparency, dimming);

        public static void SetMaterialAppearance(string kind, double blur, double transparency, double dimming)
        {
            if (!IsValidMaterialKind(kind)) throw new ArgumentException("Unknown material kind.", nameof(kind));
            EnsureMaterialAppearanceMigration();
            var values = ApplicationData.Current.LocalSettings.Values;
            values[MaterialParameterKey(kind, "Blur")] = ClampMaterialNumber(blur, GetDefaultMaterialBlur(kind), 100);
            values[MaterialParameterKey(kind, "Transparency")] = ClampMaterialNumber(transparency, .32, 1);
            values[MaterialParameterKey(kind, "Dimming")] = ClampMaterialNumber(dimming, 0, 1);
        }

        public static void ResetMaterialAppearance() => ResetMaterialAppearance(GetMaterialKind());

        public static void ResetMaterialAppearance(string kind)
        {
            EnsureMaterialAppearanceMigration();
            var values = ApplicationData.Current.LocalSettings.Values;
            values.Remove(MaterialParameterKey(kind, "Blur"));
            values.Remove(MaterialParameterKey(kind, "Transparency"));
            values.Remove(MaterialParameterKey(kind, "Dimming"));
        }

        public static bool HasExplicitMaterialKind(bool sidebar) => sidebar
            ? IsValidMaterialKind(ApplicationData.Current.LocalSettings.Values["RAI_SidebarMaterialKind"] as string) : HasExplicitMaterialKind();

        public static string GetMaterialKind(bool sidebar) => sidebar && HasExplicitMaterialKind(true)
            ? (string)ApplicationData.Current.LocalSettings.Values["RAI_SidebarMaterialKind"] : GetMaterialKind();

        public static void SetMaterialKind(string kind, bool sidebar)
        {
            if (!sidebar) { SetMaterialKind(kind); return; }
            if (!IsValidMaterialKind(kind)) throw new ArgumentException("Unknown material kind.", nameof(kind));
            ApplicationData.Current.LocalSettings.Values["RAI_SidebarMaterialKind"] = kind;
        }

        public static double GetMaterialBlurAmount(string kind, bool sidebar) => sidebar
            ? ReadMaterialNumber("RAI_SidebarMaterial_" + kind + "_Blur", GetMaterialBlurAmount(kind), 100) : GetMaterialBlurAmount(kind);
        public static double GetMaterialTransparency(string kind, double fallback, bool sidebar) => sidebar
            ? ReadMaterialNumber("RAI_SidebarMaterial_" + kind + "_Transparency", GetMaterialTransparency(kind, fallback), 1) : GetMaterialTransparency(kind, fallback);
        public static double GetMaterialDimming(string kind, bool sidebar) => sidebar
            ? ReadMaterialNumber("RAI_SidebarMaterial_" + kind + "_Dimming", GetMaterialDimming(kind), 1) : GetMaterialDimming(kind);

        public static void SetMaterialAppearance(string kind, double blur, double transparency, double dimming, bool sidebar)
        {
            if (!sidebar) { SetMaterialAppearance(kind, blur, transparency, dimming); return; }
            if (!IsValidMaterialKind(kind)) throw new ArgumentException("Unknown material kind.", nameof(kind));
            var values = ApplicationData.Current.LocalSettings.Values;
            values["RAI_SidebarMaterial_" + kind + "_Blur"] = ClampMaterialNumber(blur, GetDefaultMaterialBlur(kind), 100);
            values["RAI_SidebarMaterial_" + kind + "_Transparency"] = ClampMaterialNumber(transparency, .32, 1);
            values["RAI_SidebarMaterial_" + kind + "_Dimming"] = ClampMaterialNumber(dimming, 0, 1);
        }

        public static void ResetMaterialAppearance(string kind, bool sidebar)
        {
            if (!sidebar) { ResetMaterialAppearance(kind); return; }
            SetMaterialAppearance(kind, GetDefaultMaterialBlur(kind), .32, 0, true);
        }

        private static string MaterialParameterKey(string kind, string parameter) => "RAI_Material_" + kind + "_" + parameter;

        private static double GetDefaultMaterialBlur(string kind) => kind == "mica" || kind == "gaussian" ? 24 : kind == "off" ? 0 : 30;

        private static bool HasLegacyMaterialAppearance()
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            return values.ContainsKey(MaterialBlurAmountKey) || values.ContainsKey(MaterialTransparencyKey) || values.ContainsKey(MaterialDimmingKey);
        }

        private static string GetLegacyMaterialKind()
        {
            double blur = ReadMaterialNumber(MaterialBlurAmountKey, 30, 100);
            return blur >= 100 ? "mica" : blur >= 30 ? "native" : "gaussian";
        }

        private static void EnsureMaterialAppearanceMigration()
        {
            lock (MaterialAppearanceLock)
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                if (values[MaterialAppearanceMigrationKey] is bool migrated && migrated) return;
                string kind = GetLegacyMaterialKind();
                // Keep legacy keys so changing UI style or restoring an old backup loses no preference.
                if (values.ContainsKey(MaterialBlurAmountKey) && !values.ContainsKey(MaterialParameterKey(kind, "Blur")))
                {
                    double oldBlur = ReadMaterialNumber(MaterialBlurAmountKey, 30, 100);
                    values[MaterialParameterKey(kind, "Blur")] = oldBlur >= 100 ? 24 : oldBlur;
                }
                if (values.ContainsKey(MaterialTransparencyKey) && !values.ContainsKey(MaterialParameterKey(kind, "Transparency")))
                    values[MaterialParameterKey(kind, "Transparency")] = ReadMaterialNumber(MaterialTransparencyKey, .32, 1);
                if (values.ContainsKey(MaterialDimmingKey) && !values.ContainsKey(MaterialParameterKey(kind, "Dimming")))
                    values[MaterialParameterKey(kind, "Dimming")] = ReadMaterialNumber(MaterialDimmingKey, 0, 1);
                values[MaterialAppearanceMigrationKey] = true;
            }
        }

        private static double ReadMaterialNumber(string key, double fallback, double maximum)
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            return values.ContainsKey(key) && values[key] is double value ? ClampMaterialNumber(value, fallback, maximum) : fallback;
        }

        private static double ClampMaterialNumber(double value, double fallback, double maximum)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? fallback : Math.Max(0, Math.Min(maximum, value));
        }

        public static string GetUiStylePreference()
        {
            lock (UiStylePreferenceLock)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                string stored = settings[UiStylePreferenceKey] as string;
                string preference = UiStylePolicy.MigratePreference(stored, DeviceCompatibilityService.IsWindows11,
                    settings[Windows11VisualEffectsEnabledKey] as bool?);
                if (!string.Equals(stored, preference, StringComparison.Ordinal))
                    settings[UiStylePreferenceKey] = preference;
                return preference;
            }
        }

        public static void SetUiStylePreference(string preference)
        {
            lock (UiStylePreferenceLock)
            {
                ApplicationData.Current.LocalSettings.Values[UiStylePreferenceKey] =
                    UiStylePolicy.NormalizePreference(preference, DeviceCompatibilityService.IsWindows11);
            }
        }

        public static bool GetWindows11VisualEffectsEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[Windows11VisualEffectsEnabledKey] as bool?) ?? true;
        }

        public static void SetWindows11VisualEffectsEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[Windows11VisualEffectsEnabledKey] = enabled;
        }

        public static void SetWindows11MicaEffectEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[Windows11MicaEffectEnabledKey] = enabled;
        }

        public static string GetWindows11MicaOpacityMode()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values[Windows11MicaOpacityModeKey] as string;
            return mode == "low" || mode == "high" ? mode : "medium";
        }

        public static void SetWindows11MicaOpacityMode(string mode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[Windows11MicaOpacityModeKey] = mode == "low" || mode == "high" ? mode : "medium";
        }

        /// <summary>侧边栏透明效果（Windows 10 build 17763+ 桌面端；Windows 11 由云母效果管理）。</summary>
        public static bool GetSidebarAcrylicEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[SidebarAcrylicEnabledKey] as bool?) ?? true;
        }

        public static void SetSidebarAcrylicEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[SidebarAcrylicEnabledKey] = enabled;
        }

        /// <summary>侧边栏亚克力透明度，范围 0..1；默认值对应原有材质。</summary>
        public static double GetSidebarAcrylicTransparency()
        {
            try
            {
                if (ApplicationData.Current.LocalSettings.Values[SidebarAcrylicTransparencyKey] is double value)
                    return ClampSidebarAcrylicTransparency(value);
            }
            catch
            {
            }

            return 0.28;
        }

        public static void SetSidebarAcrylicTransparency(double transparency)
        {
            ApplicationData.Current.LocalSettings.Values[SidebarAcrylicTransparencyKey] =
                ClampSidebarAcrylicTransparency(transparency);
        }

        private static double ClampSidebarAcrylicTransparency(double transparency)
        {
            if (double.IsNaN(transparency))
                return 0.28;
            if (transparency < 0)
                return 0;
            return transparency > 1 ? 1 : transparency;
        }

        /// <summary>图片背景是否在侧边栏显示（关闭时侧边栏保持常规材质）。</summary>
        public static bool GetBackgroundShowInSidebar()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[BackgroundShowInSidebarKey] as bool?) ?? true;
        }

        public static void SetBackgroundShowInSidebar(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[BackgroundShowInSidebarKey] = enabled;
        }

        /// <summary>图片背景是否在标题栏（顶栏）显示。</summary>
        public static bool GetBackgroundShowInTitleBar()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[BackgroundShowInTitleBarKey] as bool?) ?? true;
        }

        public static void SetBackgroundShowInTitleBar(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[BackgroundShowInTitleBarKey] = enabled;
        }

        public static string GetMobileStatusBarColor()
        {
            try
            {
                string value = ApplicationData.Current.LocalSettings.Values[MobileStatusBarColorKey] as string;
                return AccentColorService.TryParseColor(value, out Windows.UI.Color color)
                    ? AccentColorService.ToHex(color)
                    : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool SetMobileStatusBarColor(string value)
        {
            if (!AccentColorService.TryParseColor(value, out Windows.UI.Color color))
                return false;

            try
            {
                ApplicationData.Current.LocalSettings.Values[MobileStatusBarColorKey] = AccentColorService.ToHex(color);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ResetMobileStatusBarColor()
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values.Remove(MobileStatusBarColorKey);
            }
            catch
            {
            }
        }

        /// <summary>应用内显示模式：system（默认，跟随系统）/ light / dark。</summary>
        public static string GetAppThemeMode()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values[AppThemeModeKey] as string;
            return mode == "light" || mode == "dark" ? mode : "system";
        }

        public static void SetAppThemeMode(string mode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[AppThemeModeKey] = mode == "light" || mode == "dark" ? mode : "system";
        }

        // ── 桌面宠物 ──

        public static bool GetPetEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[PetEnabledKey] as bool?) ?? true;
        }

        public static void SetPetEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetEnabledKey] = enabled;
            CX_RAI.Services.DesktopRuntimePublisher.Changed();
        }

        public static int GetPetSize()
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (settings.Values.ContainsKey(PetSizeKey))
            {
                try
                {
                    int size = Convert.ToInt32(settings.Values[PetSizeKey]);
                    if (size == 128 || size == 192 || size == 256)
                        return size;
                }
                catch (Exception)
                {
                }
            }
            return 192;
        }

        public static void SetPetSize(int size)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetSizeKey] = size == 128 || size == 192 || size == 256 ? size : 192;
        }

        public static bool GetPetAlwaysOnTop()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[PetAlwaysOnTopKey] as bool?) ?? true;
        }

        public static void SetPetAlwaysOnTop(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetAlwaysOnTopKey] = enabled;
        }

        private static bool IsValidPetClickAction(string action)
        {
            return action == "main" || action == "new" || action == "temporary_saved" ||
                action == "temporary" || action == "new_window" || action == "pet_only";
        }

        public static string GetPetClickAction()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string action = settings.Values[PetClickActionKey] as string;
            return IsValidPetClickAction(action) ? action : "main";
        }

        public static void SetPetClickAction(string action)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetClickActionKey] = IsValidPetClickAction(action) ? action : "main";
        }

        private static bool IsValidPetChatterFrequency(string frequency)
        {
            return frequency == "off" || frequency == "local" || frequency == "ai" || frequency == "both";
        }

        /// <summary>桌宠闲话频率：off=关 / local=本地语录 / ai=AI 闲话 / both=AI+本地。</summary>
        public static string GetPetChatterFrequency()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string frequency = settings.Values[PetChatterFrequencyKey] as string;
            return IsValidPetChatterFrequency(frequency) ? frequency : "local";
        }

        public static void SetPetChatterFrequency(string frequency)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetChatterFrequencyKey] = IsValidPetChatterFrequency(frequency) ? frequency : "local";
            CX_RAI.Services.DesktopRuntimePublisher.Changed();
        }

        /// <summary>气泡样式：rounded=圆角 / square=方角。未设置时按系统版本取默认（Win11 圆角、Win10 方角）。</summary>
        public static string GetPetBubbleCorner()
        {
            var settings = ApplicationData.Current.LocalSettings;
            string corner = settings.Values[PetBubbleCornerKey] as string;
            if (corner == "rounded" || corner == "square")
                return corner;
            return GetWindowsBuildNumber() >= 22000 ? "rounded" : "square";
        }

        public static void SetPetBubbleCorner(string corner)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetBubbleCornerKey] = corner == "rounded" || corner == "square" ? corner : "rounded";
        }

        /// <summary>宠物 1 秒动态效果开关（基础帧与 -1 动画帧来回切换），默认开启。</summary>
        public static string GetPetAppearance() =>
            CXPet.TeaAppearance.FromSaved(ApplicationData.Current.LocalSettings.Values[PetAppearanceKey] as string);

        public static void SetPetAppearance(string appearance) =>
            ApplicationData.Current.LocalSettings.Values[PetAppearanceKey] = CXPet.TeaAppearance.FromSaved(appearance);

        public static bool GetPetAnimEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[PetAnimEnabledKey] as bool?) ?? true;
        }

        public static void SetPetAnimEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[PetAnimEnabledKey] = enabled;
        }

        private static int GetWindowsBuildNumber()
        {
            return DeviceCompatibilityService.WindowsBuildNumber;
        }

        public static bool GetInternetSearchEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[InternetSearchEnabledKey] as bool?) ?? true;
        }

        public static void SetInternetSearchEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[InternetSearchEnabledKey] = enabled;
        }

        public static bool GetCustomApiLocalChatSavingEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[CustomApiLocalChatSavingEnabledKey] as bool?) ?? true;
        }

        public static void SetCustomApiLocalChatSavingEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[CustomApiLocalChatSavingEnabledKey] = enabled;
        }

        /// <summary>第三方 API 长对话是否在发送前自动压缩上下文（默认开启）。</summary>
        public static bool GetAutoContextCompressionEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[AutoContextCompressionEnabledKey] as bool?) ?? true;
        }

        public static string GetCommandApprovalMode()
        {
            string mode = ApplicationData.Current.LocalSettings.Values["RAI_CommandApprovalMode"] as string;
            return mode == "manual" || mode == "full" ? mode : "auto";
        }

        public static void SetCommandApprovalMode(string mode)
        {
            if (mode != "manual" && mode != "auto" && mode != "full") throw new ArgumentException(nameof(mode));
            ApplicationData.Current.LocalSettings.Values["RAI_CommandApprovalMode"] = mode;
        }

        public static void SetAutoContextCompressionEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[AutoContextCompressionEnabledKey] = enabled;
        }

        public static bool GetCrfAutoImportEnabled()
        {
            var settings = ApplicationData.Current.LocalSettings;
            return (settings.Values[CrfAutoImportEnabledKey] as bool?) ?? true;
        }

        public static void SetCrfAutoImportEnabled(bool enabled)
        {
            var settings = ApplicationData.Current.LocalSettings;
            settings.Values[CrfAutoImportEnabledKey] = enabled;
        }

        private static double NormalizeChatFontSize(double fontSize)
        {
            return fontSize == 12 || fontSize == 14 || fontSize == 16 || fontSize == 18
                ? fontSize
                : 14;
        }

        private static string GetConversationHeightMode(string key, string defaultMode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values.ContainsKey(key) ? settings.Values[key]?.ToString() : null;
            return mode == "full" || mode == "50" || mode == "30" || mode == "10" || mode == "collapsed" ? mode : defaultMode;
        }

        private static void SetConversationHeightMode(string key, string mode, string defaultMode, string previousKey = null)
        {
            var settings = ApplicationData.Current.LocalSettings;
            if (!string.IsNullOrEmpty(previousKey) && mode != "collapsed" &&
                (mode == "full" || mode == "50" || mode == "30" || mode == "10"))
            {
                settings.Values[previousKey] = mode;
            }
            settings.Values[key] = mode == "full" || mode == "50" || mode == "30" || mode == "10" || mode == "collapsed" ? mode : defaultMode;
        }

        private static string GetConversationHeightPreviousMode(string previousKey, string defaultMode)
        {
            var settings = ApplicationData.Current.LocalSettings;
            string mode = settings.Values.ContainsKey(previousKey) ? settings.Values[previousKey]?.ToString() : null;
            return mode == "full" || mode == "50" || mode == "30" || mode == "10" ? mode : defaultMode;
        }

        private static int NormalizeChatHistoryLimit(int limit)
        {
            return limit == 0 || limit == 30 || limit == 60 || limit == 100 || limit == 200
                ? limit
                : 60;
        }

        private static PasswordCredential GetCredential()
        {
            string email = GetEmail();
            if (string.IsNullOrEmpty(email))
                return null;

            try
            {
                return CredentialVault.Retrieve(TokenCredentialsResource, email);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void RemoveTokenCredential(string email)
        {
            if (string.IsNullOrEmpty(email))
                return;

            try
            {
                var credential = CredentialVault.Retrieve(TokenCredentialsResource, email);
                CredentialVault.Remove(credential);
            }
            catch (Exception)
            {
                // The credential may already have been removed.
            }
        }

        private static void RemoveRefreshTokenCredential(string email)
        {
            if (string.IsNullOrEmpty(email))
                return;

            try
            {
                var credential = CredentialVault.Retrieve(RefreshTokenCredentialsResource, email);
                CredentialVault.Remove(credential);
            }
            catch (Exception)
            {
                // The credential may already have been removed.
            }
        }

        private static void RemovePasswordCredential(string email)
        {
            if (string.IsNullOrEmpty(email))
                return;

            try
            {
                var credential = CredentialVault.Retrieve(PasswordCredentialsResource, email);
                CredentialVault.Remove(credential);
            }
            catch (Exception)
            {
                // The credential may already have been removed.
            }
        }

        private static void RemoveMobileRefreshSessionCredential(string email)
        {
            if (string.IsNullOrEmpty(email))
                return;

            try
            {
                var credential = CredentialVault.Retrieve(MobileRefreshSessionCredentialsResource, email);
                CredentialVault.Remove(credential);
            }
            catch (Exception)
            {
                // The credential may already have been removed.
            }
        }

        private static void RemoveLegacyPlaintextCredentials()
        {
            if (_legacyCredentialsRemoved)
                return;

            var settings = ApplicationData.Current.LocalSettings;
            settings.Values.Remove(LegacyTokenKey);
            settings.Values.Remove(LegacySavedEmailKey);
            settings.Values.Remove(LegacySavedPasswordKey);
            _legacyCredentialsRemoved = true;
        }
    }
}
