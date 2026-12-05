$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$config = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Models/ServerConfig.cs')
$page = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/LoginPage.xaml.cs')
function Extract-Method([string]$name, [string]$next) {
    $start = $config.IndexOf('        public static ' + $name)
    $end = $config.IndexOf('        public static ' + $next, $start)
    if ($start -lt 0 -or $end -le $start) { throw "Method missing: $name" }
    return $config.Substring($start, $end - $start)
}
$methods = (Extract-Method 'bool GetRememberPassword()' 'string GetSavedEmail()') + (Extract-Method 'void ClearSavedCredentials()' 'string GetCacheScope()')
$harness = @"
using System;
using System.Collections.Generic;
namespace CX_RAI.Services {
    public static class DesktopRuntimePublisher {
        public static int Revocations;
        public static void Revoke() { Revocations++; }
    }
    public sealed class CxRemoteControlService {
        public static readonly CxRemoteControlService Instance = new CxRemoteControlService();
        public static int Invalidations;
        public void InvalidateIdentity() { Invalidations++; }
    }
}
public class FakeValues : Dictionary<string,object> {
    public new object this[string key] { get { object value; return TryGetValue(key,out value) ? value : null; } set { base[key] = value; } }
}
public class Settings { public FakeValues Values = new FakeValues(); }
public class ApplicationData {
    public static ApplicationData Current = new ApplicationData();
    public Settings LocalSettings = new Settings();
}
public static class RememberPolicyHarness {
    private const string RememberPasswordKey = "remember", WebRefreshSessionKey = "refresh", AutoLoginEnabledKey = "auto", EmailKey = "email";
    public static string _sessionToken;
    private static string GetEmail() { return "fixture@example.invalid"; }
    private static void RemoveTokenCredential(string email) {}
    private static void RemoveRefreshTokenCredential(string email) {}
    private static void RemovePasswordCredential(string email) {}
    private static void RemoveMobileRefreshSessionCredential(string email) {}
    private static void RemoveLegacyPlaintextCredentials() {}
$methods
}
"@
Add-Type -TypeDefinition $harness -WarningAction SilentlyContinue
if (-not [RememberPolicyHarness]::GetRememberPassword()) { throw 'First launch must default to remember' }
[RememberPolicyHarness]::SetRememberPassword($false)
[RememberPolicyHarness]::ClearSavedCredentials()
if ([RememberPolicyHarness]::GetRememberPassword()) { throw 'Clear/logout/account switch erased explicit opt-out' }
[RememberPolicyHarness]::SetRememberPassword($true)
[RememberPolicyHarness]::ClearSavedCredentials()
if (-not [RememberPolicyHarness]::GetRememberPassword()) { throw 'Saved true preference lost' }
if ([CX_RAI.Services.CxRemoteControlService]::Invalidations -ne 2) { throw 'Credential clearing did not invalidate remote opt-in' }
if ([CX_RAI.Services.DesktopRuntimePublisher]::Revocations -ne 2) { throw 'Credential clearing did not revoke independent desktop API access' }
$loginStart = $page.IndexOf('private async void LoginButton_Click(')
$login = $page.Substring($loginStart, $page.IndexOf('LoginResult result =', $loginStart) - $loginStart)
if (-not $login.Contains('ServerConfig.SetRememberPassword(rememberPassword);') -or
    $login.IndexOf('ServerConfig.SetRememberPassword(rememberPassword);') -lt $login.LastIndexOf('ServerConfig.ClearSavedCredentials();')) { throw 'Unchecked choice must be saved after clearing credentials, before login' }
if (-not $page.Contains('RememberPasswordCheckBox.IsChecked = ServerConfig.GetRememberPassword();')) { throw 'Native checkbox not initialized from persisted policy' }
$savePassword = Extract-Method 'void SetSavedPassword(string password)' 'bool HasSavedCredentials()'
if (-not $savePassword.Contains('!GetRememberPassword()') -or -not $savePassword.Contains('CredentialVault.Add(new PasswordCredential(') -or $savePassword.Contains('settings.Values')) { throw 'Password must remain opt-in to Credential Locker, never plaintext settings' }
'PASS: default remember enabled, explicit opt-out survives clearing, native login persists both choices, password remains in Credential Locker.'
