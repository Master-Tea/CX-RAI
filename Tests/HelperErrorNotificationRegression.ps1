$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$config = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Models/ServerConfig.cs')
if (-not $config.Contains('"RAI_HelperErrorNotificationEnabled"') -or
    -not $config.Contains('(settings.Values[HelperErrorNotificationEnabledKey] as bool?) ?? false') -or
    -not $config.Contains('SetHelperErrorNotificationEnabled(bool enabled)'))
{ throw 'Helper error notification must be a local opt-in setting, default off' }

$page = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsNotificationsPage.xaml')
$code = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Views/SettingsNotificationsPage.xaml.cs')
if (-not $page.Contains('x:Name="HelperErrorNotificationCheckBox"') -or
    -not $code.Contains('ServerConfig.GetHelperErrorNotificationEnabled()') -or
    -not $code.Contains('ServerConfig.SetHelperErrorNotificationEnabled') -or
    -not $code.Contains('CommandBridgeService.SetAppLifetimeAsync(false)'))
{ throw 'Notifications settings must load and save the helper error checkbox' }

$notification = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/ReplyNotificationService.cs')
if (-not $notification.Contains('public static void NotifyHelperError()') -or
    -not $notification.Contains('GetHelperErrorNotificationEnabled()') -or
    -not $notification.Contains('TimeSpan.FromSeconds(30)'))
{ throw 'Helper error toast must be opt-in and rate-limited' }

$bridge = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/CommandBridgeService.cs')
if (-not $bridge.Contains('private static CommandResult HelperFailure(') -or
    -not $bridge.Contains('ReplyNotificationService.NotifyHelperError()') -or
    -not $bridge.Contains('!parsed.ElevationRequired') -or
    -not $bridge.Contains('["helperErrorNotifications"] = ServerConfig.GetHelperErrorNotificationEnabled()') -or
    -not $bridge.Contains('IsExpectedUacCancellation(parsed.Error)'))
{ throw 'Only final helper/bridge failures should notify; expected UAC retry must not notify' }
$helper = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CXRAIHelper/Program.cs')
if (-not $helper.Contains('icon != null && IsHelperErrorNotificationEnabled()') -or
    -not $helper.Contains('CommandEngine.ReadJsonBool(json, "helperErrorNotifications")'))
{ throw 'The helper tray balloon must obey the UWP notification preference (default off when the lease field is absent)' }

$search = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SettingsSearchService.cs')
$backup = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/SettingsBackupService.cs')
if (-not $search.Contains('"notifications", typeof(SettingsNotificationsPage), "helper"'))
{ throw 'Helper error notification must be searchable' }
if (-not $backup.Contains('RAI_HelperErrorNotificationEnabled'))
{ throw 'Helper error notification must be included in settings backup comments' }

'PASS: helper error notification defaults off, is configurable/searchable/backed up, rate-limits toasts, and skips expected UAC retry failures'
