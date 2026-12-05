[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [ValidateSet('both', 'mdl2', 'current')][string]$UiStyle = 'both',
    [string]$QaVersion = '0.0.5.0',
    [switch]$RunCommandBarProbeOnLoad,
    [switch]$RunCompactSidebarProbeOnLoad,
    [switch]$RunDecisionProbeOnLoad,
    [switch]$CaptureCompactSidebarFrames,
    [switch]$AuthenticatedStartupProbe,
    [switch]$RunStartupProbeOnLoad,
    [switch]$MobileProfile,
    [switch]$RunMobileSwipeProbeOnLoad,
    [switch]$RunMobileTitleProbeOnLoad,
    [switch]$RunSkillSelectionProbeOnLoad,
    [string]$QaIdentitySuffix = '',
    [switch]$Build,
    [string]$MSBuildPath
)
$ErrorActionPreference = 'Stop'
if ($RunStartupProbeOnLoad) { $AuthenticatedStartupProbe = [switch]$true }
if ($CaptureCompactSidebarFrames) {
    if (!$RunCompactSidebarProbeOnLoad -or $MobileProfile -or $AuthenticatedStartupProbe) {
        throw 'Sidebar frame capture requires the offline desktop compact-sidebar probe.'
    }
    if (!$QaIdentitySuffix) { $QaIdentitySuffix = '.SidebarCapture' }
}
$taskRoot = Split-Path $PSScriptRoot -Parent
$taskSourceRoot = Join-Path $taskRoot 'CX RAI'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $taskRoot 'artifacts/mdl2-full-page-native-20261101' }
$taskOutput = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($taskOutput)
$taskEncoding = [Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$taskSourceProject = [xml][IO.File]::ReadAllText((Join-Path $taskSourceRoot 'CX RAI.csproj'))
$taskNs = [Xml.XmlNamespaceManager]::new($taskSourceProject.NameTable)
$taskNs.AddNamespace('m', 'http://schemas.microsoft.com/developer/msbuild/2003')
$taskStyles = if ($UiStyle -eq 'both') { @('mdl2', 'current') } else { @($UiStyle) }
$taskPlans = @()
function EscapeXml([string]$Value) { [Security.SecurityElement]::Escape($Value) }
function WriteQaSource([string]$Name, [string]$Text) {
    $taskTarget = Join-Path $taskStyleOutput $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($taskTarget))
    [IO.File]::WriteAllText($taskTarget, $Text, $taskEncoding)
}
foreach ($taskStyle in $taskStyles) {
    $taskStyleOutput = Join-Path $taskOutput $taskStyle
    [void][IO.Directory]::CreateDirectory($taskStyleOutput)
    Copy-Item -LiteralPath (Join-Path $taskSourceRoot 'Assets') -Destination $taskStyleOutput -Recurse -Force
    $taskIdentity = if ($taskStyle -eq 'mdl2') { 'CXRAI.FullPages.Mdl2.QA1830' } else { 'CXRAI.FullPages.Current.QA1830' }
    if ($MobileProfile) { $taskIdentity += '.Mobile' }
    if ($QaIdentitySuffix -and $QaIdentitySuffix -notmatch '^\.[A-Za-z][A-Za-z0-9.]*$') { throw 'Invalid QA identity suffix' }
    $taskIdentity += $QaIdentitySuffix
    $taskPhoneProductId = if ($taskStyle -eq 'mdl2') { '190b0088-83a8-4414-9c26-e8e3ff76890b' } else { '20443f15-94ad-44cd-a062-e081abf90f62' }
    $taskDisplayName = 'CX RAI Full Pages ' + $taskStyle.ToUpperInvariant() + ' Offline QA' + $QaIdentitySuffix
    $taskMainSourcePath = Join-Path $taskSourceRoot 'Views/MainPage.xaml.cs'
    $taskMainSource = [IO.File]::ReadAllText($taskMainSourcePath)
    $taskLoginGuard = 'if (!ServerConfig.IsLoggedIn())'
    if (-not $taskMainSource.Contains($taskLoginGuard)) { throw 'MainPage constructor login guard moved; review offline isolation before generating QA' }
    if (!$AuthenticatedStartupProbe) { $taskMainSource = $taskMainSource.Replace($taskLoginGuard, 'if (FullPageQaSafety.Offline || !ServerConfig.IsLoggedIn())') }
    $taskLoadedGuard = [regex]::Match($taskMainSource, 'private void MainPage_Loaded\(object sender, RoutedEventArgs e\)\s*\{').Value
    if (-not $taskLoadedGuard) { throw 'MainPage Loaded entry moved; review offline isolation before generating QA' }
    if (!$AuthenticatedStartupProbe) { $taskMainSource = $taskMainSource.Replace($taskLoadedGuard, $taskLoadedGuard + "`r`n            if (FullPageQaSafety.Offline) return;") }
    WriteQaSource 'QaSources/Views/MainPage.xaml.cs' $taskMainSource
    if ($MobileProfile) {
        $taskDeviceSource = [IO.File]::ReadAllText((Join-Path $taskSourceRoot 'Services/DeviceCompatibilityService.cs'))
        $taskDeviceSource = $taskDeviceSource.Replace('AnalyticsInfo.VersionInfo.DeviceFamily ?? string.Empty', '"Windows.Mobile"')
        WriteQaSource 'QaSources/Services/DeviceCompatibilityService.cs' $taskDeviceSource
    }
    WriteQaSource 'App.xaml' ([IO.File]::ReadAllText((Join-Path $taskSourceRoot 'App.xaml')))
    WriteQaSource 'App.xaml.cs' (@'
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.ViewManagement;
using CX_RAI.Services;
using CX_RAI.Models;
namespace CX_RAI
{
    internal static class FullPageQaSafety { internal static bool Offline { get { return true; } } }
    sealed partial class App : Application
    {
        internal System.Threading.Tasks.Task FinishExternalQuickAskAsync(bool cancelled) => System.Threading.Tasks.Task.CompletedTask;
        public static bool IsWindowVisible => true;
        public static bool IsClosedToTray => false;
        internal static Windows.UI.Core.CoreDispatcher MainWindowDispatcher => Window.Current?.Dispatcher;
        private Exception startupFailure;
        private bool qaLaunched;
        [ThreadStatic]
        private static bool appearanceResourcesReady;
        public App()
        {
            UnhandledException += (sender, args) =>
            {
                Log("qa-errors.txt", "UnhandledException: " + args.Exception);
                Stage("unhandled-exception");
                args.Handled = true;
            };
            Stage("constructor-enter");
            try
            {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (!values.ContainsKey("RAI_UiStylePreference")) values["RAI_UiStylePreference"] = "__STYLE__";
            if (!values.ContainsKey("RAI_AppThemeMode")) values["RAI_AppThemeMode"] = "light";
            values["RAI_UiLanguage"] = "zh-CN";
            values["RAI_ServerUrl"] = "https://127.0.0.1:1";
            values["RAI_AutomaticUpdatesEnabled"] = false;
            values["RAI_PetEnabled"] = false;
            if (__AUTHENTICATED_STARTUP__)
            {
                ServerConfig.SetRememberPassword(false);
                ServerConfig.SetEmail("native-qa@example.invalid");
                ServerConfig.SetToken("isolated-native-startup-fixture");
            }
            Stage("local-settings-ready");
            UiText.Initialize();
            Stage("UiText-initialized");
            UiStyleService.Initialize();
            Stage("UiStyle-initialized: " + (UiStyleService.IsMdl2 ? "mdl2" : "current"));
            Stage("App-XAML-initialize-begin");
            InitializeComponent();
            Stage("App-XAML-initialized");
            Stage("constructor-complete");
            }
            catch (Exception error)
            {
                startupFailure = error;
                Log("qa-errors.txt", "Constructor: " + error);
                Stage("constructor-failed");
            }
        }
        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            Stage("OnLaunched-enter");
            if (qaLaunched)
            {
                // Shell activation can be retried while a native probe is still running.
                // Keep that one production page and its pending evidence intact.
                Stage("OnLaunched-reactivate-existing-QA");
                Window.Current.Activate();
                return;
            }
            qaLaunched = true;
            if (startupFailure != null) { ShowFailure(startupFailure); return; }
            try
            {
            EnsureAppearanceResources();
            ApplicationView.PreferredLaunchViewSize = new Windows.Foundation.Size(1120, 860);
            ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.PreferredLaunchViewSize;
            var root = new Frame();
            root.NavigationFailed += (sender, failure) =>
            {
                Log("qa-errors.txt", "NavigationFailed: " + failure.Exception);
                Stage("navigation-failed: " + failure.SourcePageType);
                failure.Handled = true;
            };
            Window.Current.Content = root;
            Stage("root-frame-attached");
            AppThemeService.Apply(root);
            Stage("theme-applied");
            Windows11VisualStyleService.InitializeWindow(root);
            PointerLightService.InitializeWindow(root);
            Stage("visual-service-initialized");
            BackgroundPersonalizationService.Initialize(root);
            Stage("background-service-initialized");
            Stage("shell-navigation-begin");
            if (!root.Navigate(typeof(FullPageQaShell)))
                throw new InvalidOperationException("QA shell navigation returned false. See qa-errors.txt.");
            Stage("shell-navigation-complete");
            Window.Current.Activate();
            Stage("window-activated");
            }
            catch (Exception error)
            {
                Log("qa-errors.txt", "OnLaunched: " + error);
                Stage("launch-failed");
                ShowFailure(error);
            }
        }
        internal static void EnsureAppearanceResources()
        {
            if (appearanceResourcesReady) return;
            string themePath = UiStyleService.IsMdl2 ? "ms-appx:///Themes/Mdl2.xaml" : "ms-appx:///Themes/Current.xaml";
            Stage("appearance-theme-load-begin: " + themePath);
            var dictionary = new ResourceDictionary { Source = new Uri(themePath) };
            Stage("appearance-theme-loaded");
            Application.Current.Resources.MergedDictionaries.Add(dictionary);
            appearanceResourcesReady = true;
            Stage("appearance-resources-merged");
        }
        internal static void Stage(string message) => Log("qa-startup-stages.txt", message);
        private static void Log(string name, string message)
        {
            try { File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, name), DateTimeOffset.Now.ToString("o") + " " + message + "\r\n", new UTF8Encoding(false)); }
            catch { }
        }
        private static void ShowFailure(Exception error)
        {
            Window.Current.Content = new ScrollViewer { Content = new TextBlock { Text = "Offline QA startup failure. See LocalState qa-errors.txt and qa-startup-stages.txt.\r\n" + error, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) } };
            Window.Current.Activate();
        }
        public Task ProcessPendingCrfFileAsync() => Task.CompletedTask;
        internal Task ExitForAutomaticUpdateAsync() => Task.CompletedTask;
    }
}
'@).Replace('__STYLE__', $taskStyle).Replace('__AUTHENTICATED_STARTUP__', $AuthenticatedStartupProbe.IsPresent.ToString().ToLowerInvariant())
    WriteQaSource 'FullPageQaShell.cs' (@'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using CX_RAI.Models;
using CX_RAI.Services;
using CX_RAI.Views;
namespace CX_RAI
{
    public sealed class FullPageQaShell : Page
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Grid surface = new Grid();
        private readonly Frame host = new Frame();
        private double requestedWidth = double.NaN;
        private bool commandBarProbeStarted;
        private bool automaticProbesStarted;
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 4, 12, 8) };
        private readonly Dictionary<string, Type> pages = new Dictionary<string, Type>
        {
            { "Main", typeof(MainPage) }, { "Personalization", typeof(SettingsPersonalizationPage) },
            { "Settings", typeof(SettingsPage) }, { "Login", typeof(LoginPage) },
            { "Account", typeof(SettingsAccountPage) }, { "Notifications", typeof(SettingsNotificationsPage) },
            { "Storage", typeof(SettingsStoragePage) }, { "Custom API", typeof(SettingsCustomApiPage) }
        };
        public FullPageQaShell()
        {
            App.Stage("shell-constructor-enter");
            Background = Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] as Brush;
            surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var toolbar = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right };
            foreach (var pair in pages)
            {
                string label = pair.Key; Type pageType = pair.Value;
                AddCommand(toolbar, label, () => ShowPage(pageType));
            }
            AddCommand(toolbar, "Desktop", () => SetWidth(double.NaN));
            AddCommand(toolbar, "Phone 360", () => SetWidth(360));
            AddCommand(toolbar, "Light", () => { ServerConfig.SetAppThemeMode("light"); AppThemeService.ApplyToAllWindows(); });
            AddCommand(toolbar, "Dark", () => { ServerConfig.SetAppThemeMode("dark"); AppThemeService.ApplyToAllWindows(); });
            AddCommand(toolbar, "Snapshot", async () => await SnapshotAsync());
            AddCommand(toolbar, "Background probe", async () =>
            {
                toolbar.IsEnabled = false;
                try { await FullPageBackgroundProbe.RunAsync(this, host, ShowPage, text => status.Text = text); }
                finally { toolbar.IsEnabled = true; }
            });
            AddCommand(toolbar, "Reveal diagnostics", async () =>
            {
                toolbar.IsEnabled = false;
                try { await FullPageRevealProbe.RunAsync(surface, text => status.Text = text); }
                finally { toolbar.IsEnabled = true; }
            });
            AddCommand(toolbar, "CommandBar labels", async () =>
            {
                toolbar.IsEnabled = false;
                try { await FullPageCommandBarProbe.RunAsync(surface, host, ShowPage, text => status.Text = text); }
                finally { toolbar.IsEnabled = true; }
            });
            surface.Children.Add(toolbar);
            Grid.SetRow(host, 1); surface.Children.Add(host);
            Grid.SetRow(status, 2); surface.Children.Add(status);
            host.HorizontalAlignment = HorizontalAlignment.Left;
            host.Navigated += (sender, args) =>
            {
                if (args.Content is MainPage main) SeedMain(main);
                NavigationService.Instance.Frame = host;
                NavigationService.Instance.SettingsNavigate = (type, parameter) => host.Navigate(type, parameter);
                UpdateStatus();
            };
            host.NavigationFailed += (sender, args) => { args.Handled = true; status.Text = args.Exception.ToString(); App.Stage("host-NavigationFailed: " + args.Exception); };
            SizeChanged += (sender, args) => { if (double.IsNaN(requestedWidth)) UpdateWidth(); };
            Content = surface;
            Loaded += async (sender, args) =>
            {
                if (automaticProbesStarted) return;
                automaticProbesStarted = true;
                toolbar.IsEnabled = false;
                try
                {
                UpdateWidth();
                App.Stage("automatic-probes-begin");
                if (__DECISION_PROBE__)
                {
                    SetWidth(960);
                    var chat = new ChatPage();
                    host.Content = chat;
                    UpdateLayout();
                    await chat.ProbeDecisionInputsAsync();
                    return;
                }
                if (__RUN_STARTUP_PROBE__)
                {
                    await MainPageStartupNativeProbe.RunAsync();
                    App.Stage("automatic-startup-probe-end");
                    return;
                }
                if (__RUN_COMPACT_SIDEBAR_PROBE__)
                {
                    App.Stage("automatic-compact-sidebar-probe-begin");
                    SetWidth(1100);
                    await Task.Delay(400);
                    await FullPageCompactSidebarProbe.RunAsync(host, text => status.Text = text, __CAPTURE_SIDEBAR_FRAMES__);
                    App.Stage("automatic-compact-sidebar-probe-end");
                }
                if (__RUN_MOBILE_TITLE_PROBE__)
                {
                    App.Stage("automatic-title-probe-begin");
                    ShowPage(typeof(MainPage));
                    SetWidth(360);
                    await Task.Delay(400);
                    await FullPageMobileSwipeProbe.RunTitleAsync(host, text => status.Text = text);
                    App.Stage("automatic-title-probe-end");
                }
                if (__RUN_SKILL_PROBE__)
                {
                    App.Stage("automatic-skill-probe-begin");
                    await Task.Delay(400);
                    await FullPageSkillProbe.RunAsync(host, text => status.Text = text);
                    App.Stage("automatic-skill-probe-end");
                }
                if (__RUN_MOBILE_SWIPE_PROBE__)
                {
                    SetWidth(360);
                    await Task.Delay(400);
                    await FullPageMobileSwipeProbe.RunAsync(host, text => status.Text = text);
                }
                if (__RUN_COMMAND_BAR_PROBE__ && !commandBarProbeStarted && UiStyleService.IsMdl2)
                {
                    commandBarProbeStarted = true;
                    await Task.Delay(500);
                    await FullPageCommandBarProbe.RunAsync(surface, host, ShowPage, text => status.Text = text);
                }
                App.Stage("automatic-probes-end");
                }
                catch (Exception error)
                {
                    App.Stage("automatic-probes-failed: " + error);
                    status.Text = "FAIL automatic probes: " + error.Message;
                }
                finally { toolbar.IsEnabled = true; }
            };
            ShowPage(typeof(MainPage));
            App.Stage("shell-constructor-complete");
        }
        private static void AddCommand(CommandBar toolbar, string label, Action action)
        {
            var button = new AppBarButton { Label = label, IsCompact = false };
            button.Click += (sender, args) => action();
            toolbar.SecondaryCommands.Add(button);
            if (toolbar.PrimaryCommands.Count < 4) { toolbar.SecondaryCommands.Remove(button); toolbar.PrimaryCommands.Add(button); }
        }
        private void ShowPage(Type pageType)
        {
            App.Stage("host-navigation-begin: " + pageType.FullName);
            try { bool navigated = host.Navigate(pageType); UpdateWidth(); App.Stage("host-navigation-complete: " + pageType.FullName + "; success=" + navigated); }
            catch (Exception error) { status.Text = error.ToString(); App.Stage("host-navigation-failed: " + error); }
        }
        private static void SetField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, Private);
            if (field == null) throw new InvalidOperationException("Production field moved: " + name);
            field.SetValue(target, value);
        }
        private static object Invoke(object target, string name, params object[] args)
        {
            var method = target.GetType().GetMethod(name, Private);
            if (method == null) throw new InvalidOperationException("Production method moved: " + name);
            return method.Invoke(target, args);
        }
        private void SeedMain(MainPage main)
        {
            var pinned = new SessionInfo { Id = "qa-pinned", Title = "Pinned conversation", IsPinned = true, UpdatedAt = "2026-11-01T08:00:00Z" };
            var folderOne = new SessionInfo { Id = "qa-folder-one", Title = "Native group header and MDL2 list", UpdatedAt = "2026-11-01T07:00:00Z" };
            var folderTwo = new SessionInfo { Id = "qa-folder-two", Title = "A longer conversation title for ellipsis and focus", UpdatedAt = "2026-10-31T22:00:00Z", LocalComputerUsedFlag = 1 };
            var loose = new SessionInfo { Id = "qa-loose", Title = "Uncategorized conversation", UpdatedAt = "2026-11-01T06:00:00Z" };
            SetField(main, "_sessions", new List<SessionInfo> { pinned, folderOne, folderTwo, loose });
            SetField(main, "_folders", new List<ChatFolder> {
                new ChatFolder { Id = "qa-folder", Name = "Offline QA folder", IsExpanded = true, SessionCount = 2, Sessions = new List<SessionInfo> { folderOne, folderTwo } }
            });
            SetField(main, "_areFoldersExpanded", true);
            SetField(main, "_arePinnedSessionsExpanded", true);
            SetField(main, "_areUncategorizedSessionsExpanded", true);
            SetField(main, "_initialized", true);
            Invoke(main, "RefreshSessionList", "", true, false);
            main.SetTopBarTitle("Offline native full-page QA");
            // QA uses its own standard title bar so the harness toolbar remains reachable.
            Windows.ApplicationModel.Core.CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = false;
            Window.Current.SetTitleBar(null);
        }
        private void SetWidth(double width) { requestedWidth = width; UpdateWidth(); }
        private void UpdateWidth()
        {
            host.Width = double.IsNaN(requestedWidth) ? Math.Max(360, ActualWidth) : requestedWidth;
            if (host.Content is MainPage main)
            {
                double width = host.Width > 0 ? host.Width : 1120;
                Invoke(main, "UpdateSidebarLayout", width);
                if (UiStyleService.IsMdl2 && width < 1008) Invoke(main, "SetMdl2PaneOpen", true);
            }
            UpdateStatus();
        }
        private void UpdateStatus()
        {
            status.Text = "OFFLINE QA | effective=" + (UiStyleService.IsMdl2 ? "MDL2" : "Current") +
                " | page=" + (host.Content == null ? "none" : host.Content.GetType().Name) +
                " | width=" + host.Width + " | no network capabilities / no helper startup / fixture data only";
        }
        private async Task SnapshotAsync()
        {
            try
            {
                var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(surface);
                var pixels = await bitmap.GetPixelsAsync();
                string name = "qa-" + (UiStyleService.IsMdl2 ? "mdl2" : "current") + "-" + host.Content.GetType().Name + "-" + DateTime.Now.ToString("HHmmss") + ".png";
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
                using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
                    await encoder.FlushAsync();
                }
                status.Text = "Snapshot: " + file.Path;
            }
            catch (Exception error) { status.Text = error.ToString(); }
        }
    }
}
'@).Replace('__DECISION_PROBE__', $RunDecisionProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_COMMAND_BAR_PROBE__', $RunCommandBarProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_MOBILE_TITLE_PROBE__', $RunMobileTitleProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_MOBILE_SWIPE_PROBE__', $RunMobileSwipeProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_SKILL_PROBE__', $RunSkillSelectionProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_COMPACT_SIDEBAR_PROBE__', $RunCompactSidebarProbeOnLoad.IsPresent.ToString().ToLowerInvariant()).Replace('__CAPTURE_SIDEBAR_FRAMES__', $CaptureCompactSidebarFrames.IsPresent.ToString().ToLowerInvariant()).Replace('__RUN_STARTUP_PROBE__', $RunStartupProbeOnLoad.IsPresent.ToString().ToLowerInvariant())
    WriteQaSource 'FullPageBackgroundProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mdl2FullPageBackgroundProbe.cs')))
    WriteQaSource 'FullPageRevealProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mdl2FullPageRevealProbe.cs')))
    WriteQaSource 'FullPageCommandBarProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mdl2CommandBarLayoutProbe.cs')))
    WriteQaSource 'FullPageMobileSwipeProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mdl2MobileSwipeProbe.cs')))
    WriteQaSource 'FullPageSkillProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Mdl2SkillSelectionProbe.cs')))
    WriteQaSource 'FullPageCompactSidebarProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'CompactSidebarNativeProbe.cs')))
    WriteQaSource 'MainPageStartupNativeProbe.cs' ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'MainPageStartupNativeProbe.cs')))
    WriteQaSource 'Package.appxmanifest' @"
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" xmlns:mp="http://schemas.microsoft.com/appx/2014/phone/manifest" IgnorableNamespaces="uap mp">
 <Identity Name="$taskIdentity" Publisher="CN=CXRAI.FullPages.QA" Version="$QaVersion"/>
 <mp:PhoneIdentity PhoneProductId="$taskPhoneProductId" PhonePublisherId="00000000-0000-0000-0000-000000000000"/>
 <Properties><DisplayName>$taskDisplayName</DisplayName><PublisherDisplayName>Offline QA</PublisherDisplayName><Logo>Assets\StoreLogo.png</Logo></Properties>
 <Dependencies><TargetDeviceFamily Name="Windows.Universal" MinVersion="10.0.14393.0" MaxVersionTested="10.0.19041.0"/></Dependencies>
 <Resources><Resource Language="zh-CN"/><Resource Language="en-US"/></Resources>
 <Applications><Application Id="QA" Executable="`$targetnametoken`$.exe" EntryPoint="CX_RAI.App"><uap:VisualElements DisplayName="$taskDisplayName" Description="Independent offline QA of actual production MainPage and settings XAML." BackgroundColor="#202020" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png"/></Application></Applications>
</Package>
"@
    $taskItems = [Text.StringBuilder]::new()
    [void]$taskItems.AppendLine('<Compile Include="' + (EscapeXml (Join-Path $PSScriptRoot 'DecisionInteractionNativeProbe.cs')) + '"/>')
    if ($RunDecisionProbeOnLoad) {
        [void]$taskItems.AppendLine('<Content Include="' + (EscapeXml (Join-Path $PSScriptRoot 'Fixtures/server-allocation-form.json')) + '"><Link>Fixtures\server-allocation-form.json</Link></Content>')
    }
    foreach ($taskItem in $taskSourceProject.SelectNodes('/m:Project/m:ItemGroup/*', $taskNs)) {
        if ($taskItem.LocalName -notin @('Compile', 'Page', 'Content', 'PRIResource', 'EmbeddedResource', 'Reference', 'PackageReference')) { continue }
        if ($taskItem.LocalName -eq 'Reference' -or $taskItem.LocalName -eq 'PackageReference') {
            [void]$taskItems.AppendLine($taskItem.OuterXml); continue
        }
        $taskInclude = $taskItem.GetAttribute('Include')
        if ($taskInclude -eq 'App.xaml.cs') { continue }
        $taskClone = $taskItem.CloneNode($true)
        if ($taskInclude -eq 'Views\MainPage.xaml.cs') { $taskClone.SetAttribute('Include', 'QaSources\Views\MainPage.xaml.cs') }
        elseif ($MobileProfile -and $taskInclude -eq 'Services\DeviceCompatibilityService.cs') { $taskClone.SetAttribute('Include', 'QaSources\Services\DeviceCompatibilityService.cs') }
        elseif ($taskInclude.StartsWith('Assets\')) { $taskClone.SetAttribute('Include', $taskInclude) }
        else { $taskClone.SetAttribute('Include', [IO.Path]::GetFullPath((Join-Path $taskSourceRoot $taskInclude))) }
        if ($taskClone.LocalName -ne 'Content' -or -not $taskInclude.StartsWith('Assets\')) {
            $taskLink = $taskClone.SelectSingleNode('m:Link', $taskNs)
            if (-not $taskLink) {
                $taskLink = $taskSourceProject.CreateElement('Link', 'http://schemas.microsoft.com/developer/msbuild/2003')
                $taskLink.InnerText = $taskInclude
                [void]$taskClone.AppendChild($taskLink)
            }
        }
        if ($taskClone.LocalName -eq 'Page') {
            $taskTargetPath = $taskSourceProject.CreateElement('TargetPath', 'http://schemas.microsoft.com/developer/msbuild/2003')
            $taskTargetPath.InnerText = $taskInclude
            [void]$taskClone.AppendChild($taskTargetPath)
        }
        [void]$taskItems.AppendLine($taskClone.OuterXml)
    }
    WriteQaSource 'FullPageQA.csproj' @"
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <Import Project="`$(MSBuildExtensionsPath)\`$(MSBuildToolsVersion)\Microsoft.Common.props"/>
 <PropertyGroup>
  <Configuration>Debug</Configuration><Platform>x64</Platform><ProjectGuid>{41C08B01-5A08-45A8-85D8-BA53B58BB0BB}</ProjectGuid>
  <OutputType>AppContainerExe</OutputType><RootNamespace>CX_RAI</RootNamespace><AssemblyName>FullPageQA</AssemblyName><DefaultLanguage>zh-cn</DefaultLanguage>
  <TargetPlatformIdentifier>UAP</TargetPlatformIdentifier><TargetPlatformVersion>10.0.19041.0</TargetPlatformVersion><TargetPlatformMinVersion>10.0.14393.0</TargetPlatformMinVersion>
  <MinimumVisualStudioVersion>14</MinimumVisualStudioVersion><VisualStudioVersion>17.0</VisualStudioVersion><FileAlignment>512</FileAlignment><LangVersion>7.3</LangVersion>
  <ProjectTypeGuids>{A5A43C5B-DE2A-4C0C-9213-0A381AF9435A};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}</ProjectTypeGuids>
  <OutputPath>bin\x64\Debug\</OutputPath><PlatformTarget>x64</PlatformTarget><DefineConstants>DEBUG;TRACE;NETFX_CORE;WINDOWS_UWP</DefineConstants>
  <DebugSymbols>true</DebugSymbols><DebugType>full</DebugType><UseDotNetNativeToolchain>false</UseDotNetNativeToolchain><Prefer32Bit>false</Prefer32Bit>
  <AppxPackageSigningEnabled>false</AppxPackageSigningEnabled><AppxAutoIncrementPackageRevision>false</AppxAutoIncrementPackageRevision><AppxBundle>Never</AppxBundle>
  <GenerateTestArtifacts>false</GenerateTestArtifacts><GenerateAppxPackageOnBuild>true</GenerateAppxPackageOnBuild><AppxPackageDir>AppPackages/</AppxPackageDir><RestoreProjectStyle>PackageReference</RestoreProjectStyle>
  <DisableEmbeddedXbf>true</DisableEmbeddedXbf>
  <RestoreSources>`$(UserProfile)\.nuget\packages</RestoreSources><RestoreIgnoreFailedSources>true</RestoreIgnoreFailedSources>
 </PropertyGroup>
 <ItemGroup><ApplicationDefinition Include="App.xaml"><Generator>MSBuild:Compile</Generator><SubType>Designer</SubType></ApplicationDefinition><Compile Include="App.xaml.cs"><DependentUpon>App.xaml</DependentUpon></Compile><Compile Include="FullPageQaShell.cs"/><Compile Include="FullPageBackgroundProbe.cs"/><Compile Include="FullPageRevealProbe.cs"/><Compile Include="FullPageCommandBarProbe.cs"/><Compile Include="FullPageMobileSwipeProbe.cs"/><Compile Include="FullPageSkillProbe.cs"/><Compile Include="FullPageCompactSidebarProbe.cs"/><Compile Include="MainPageStartupNativeProbe.cs"/><AppxManifest Include="Package.appxmanifest"/>$taskItems</ItemGroup>
 <Import Project="`$(MSBuildExtensionsPath)\Microsoft\WindowsXaml\v`$(VisualStudioVersion)\Microsoft.Windows.UI.Xaml.CSharp.targets"/>
</Project>
"@
    $taskEvidence = @($taskSourceProject.SelectNodes('/m:Project/m:ItemGroup/m:Compile|/m:Project/m:ItemGroup/m:Page|/m:Project/m:ItemGroup/m:PRIResource', $taskNs) | ForEach-Object {
        $taskEvidencePath = [IO.Path]::GetFullPath((Join-Path $taskSourceRoot $_.GetAttribute('Include')))
        if (Test-Path -LiteralPath $taskEvidencePath -PathType Leaf) { Get-FileHash -LiteralPath $taskEvidencePath -Algorithm SHA256 | Select-Object Path, Hash }
    })
    WriteQaSource 'source-hashes.json' ($taskEvidence | ConvertTo-Json -Depth 4)
    WriteQaSource 'QA-BOUNDARY.md' @"
Actual production XAML, theme dictionaries, controls and code are linked from the current checkout. Assets are copied from source; bin/obj are never copied. This is not an installation or device acceptance result.

MobileProfile=$MobileProfile replaces only the QA clone's device-family string with Windows.Mobile and uses a separate package identity. The swipe probe drives the production gesture policy and presentation methods in the real XAML visual tree; this does not inject native touch events or prove phone hardware behavior.

The dedicated CX_RAI.App starts no helper, background agent, login, network loop or production activation handler. The independent manifest has no capabilities or application extensions such as FullTrust, protocol or AppService. CaptureCompactSidebarFrames=$CaptureCompactSidebarFrames marks real sidebar text and glyphs with diagnostic colors and adds a timing cue for the external desktop frame recorder. LocalSettings and snapshots belong to $taskIdentity only. The local server URL is a closed loopback endpoint as an additional fail-closed fixture value.

MainPage.xaml.cs is a QA-only clone with two documented offline guards: skip the authenticated-constructor branch, and return from MainPage_Loaded. All initial visual construction, actual MainPage.Mdl2 partial, native SplitView, grouped ListView, DataTemplates, bindings and style services remain production code. Reflection fills four sample SessionInfo records and one folder, then calls the actual RefreshSessionList. The QA shell restores a standard title bar to keep its own toolbar reachable; production custom-title-bar behavior is outside this harness.

AuthenticatedStartupProbe=$AuthenticatedStartupProbe. When enabled, neither of those guards is injected: the actual authenticated constructor and Loaded handler run using a synthetic session stored only in this QA identity. The manifest still has no network capabilities and uses a closed loopback endpoint; no real account or server is used.

The first four toolbar buttons switch actual MainPage, Personalization, Settings and Login pages. The overflow menu contains other local settings pages, Phone 360/Desktop, Light/Dark and Snapshot. The actual personalization style selector saves a pending preference; after full process exit its change is honored on next launch. Initial $taskStyle is written only when this QA identity has no preference.

The Background probe overflow command operates on actual MainPage and Personalization pages and native Grid, Border and StackPanel fixtures in their visual trees. It calls production registration, SetImageAsync with a locally encoded PNG, SetMode, RefreshAll and AppThemeService, then checks native ThemeResource colors, absent local Background values and production NativeStyle state through image/Acrylic and light/dark transitions. It writes qa-background-results.txt under this identity's LocalState and restores prior background/theme preferences. System-disabled Acrylic is recorded as a skip with the solid fallback asserted; high contrast asserts image suppression while retaining the preference. The probe never toggles operating-system accessibility or transparency settings.

The Reveal diagnostics overflow command reports system resource lookups, the production Reveal helper result, direct native XAML resolution and final live Style/Template/brush objects in qa-reveal-results.txt. It does not certify pointer lighting. Constructor-first synchronous qa-startup-stages.txt and qa-errors.txt record managed startup progress and failures. XBF embedding is disabled for this QA build so Themes/ and Views/ target paths can be audited directly in the appx.

This generator never registers, installs or launches a package. Build was requested: $Build. Registration and runtime inspection must be performed explicitly by the caller.

Automatic probes run once per QA shell and sequentially: mobile title including screenshots, skill selection including screenshots, mobile swipe, then CommandBar labels. Repeated app activation reuses the existing shell. Native geometry probes require an active visible QA window; Windows may suspend an obscured/minimized UWP process before asynchronous checks run. A startup log without final PASS/FAIL is incomplete evidence. Run fresh-default checks with a new QaIdentitySuffix, since this isolated QA identity intentionally retains its own preferences between process restarts.
"@
    $taskManifestPath = Join-Path $taskStyleOutput 'bin/x64/Debug/AppxManifest.xml'
    $taskAppxPath = Join-Path $taskStyleOutput ('AppPackages/FullPageQA_{0}_x64_Debug_Test/FullPageQA_{0}_x64_Debug.appx' -f $QaVersion)
    $taskPlan = [ordered]@{ style = $taskStyle; identity = $taskIdentity; version = $QaVersion; project = (Join-Path $taskStyleOutput 'FullPageQA.csproj'); manifest = $taskManifestPath; appx = $taskAppxPath; generated = $true; built = $false; registered = $false; activated = $false }
    if ($Build) {
        if (-not $MSBuildPath) {
            $taskVswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
            $taskVs = & $taskVswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
            if (-not $taskVs) { throw 'Visual Studio MSBuild installation not found' }
            $MSBuildPath = Join-Path $taskVs 'MSBuild/Current/Bin/MSBuild.exe'
        }
        $taskBuildLog = Join-Path $taskStyleOutput 'build.log'
        & $MSBuildPath $taskPlan.project /restore /t:Build /m:1 /nr:false /p:Configuration=Debug /p:Platform=x64 /p:GenerateAppxPackageOnBuild=true /p:AppxPackageSigningEnabled=false /v:minimal *> $taskBuildLog
        if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $taskBuildLog -Encoding UTF8 -Tail 55; throw "Full-page offline QA build failed: $taskBuildLog" }
        if (-not (Test-Path -LiteralPath $taskManifestPath)) { throw "Build did not produce the expected registration manifest: $taskManifestPath" }
        $taskBuiltManifest = [xml][IO.File]::ReadAllText($taskManifestPath)
        if ($taskBuiltManifest.Package.Identity.Name -ne $taskIdentity -or $taskBuiltManifest.Package.Capabilities -or $taskBuiltManifest.Package.Applications.Application.Extensions) {
            throw 'Generated QA manifest identity/capability isolation failed'
        }
        if ($taskBuiltManifest.Package.Extensions -and @($taskBuiltManifest.Package.Extensions.Extension | Where-Object { $_.Category -ne 'windows.activatableClass.inProcessServer' }).Count) {
            throw 'Generated QA manifest declares an unexpected package extension'
        }
        if (-not (Test-Path -LiteralPath $taskAppxPath)) { throw "Expected appx missing: $taskAppxPath" }
        $taskAppxArchive = [IO.Compression.ZipFile]::OpenRead($taskAppxPath)
        try {
            $taskPayloadNames = @($taskAppxArchive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
            foreach ($taskRequiredPayload in @('App.xbf', 'Themes/Mdl2.xbf', 'Themes/Current.xbf', 'Views/MainPage.xbf', 'Views/SettingsPersonalizationPage.xbf', 'Views/LoginPage.xbf')) {
                if ($taskPayloadNames -notcontains $taskRequiredPayload) { throw "Missing physical appx XAML target path: $taskRequiredPayload" }
            }
            WriteQaSource 'appx-payload.json' ($taskPayloadNames | ConvertTo-Json)
        }
        finally { $taskAppxArchive.Dispose() }
        $taskPlan.built = $true
    }
    $taskPlans += [pscustomobject]$taskPlan
    Write-Output "Full-page native QA ready: style=$taskStyle; built=$($taskPlan.built); appx=$taskAppxPath; manifest=$taskManifestPath; no registration or activation performed"
}
[IO.File]::WriteAllText((Join-Path $taskOutput 'registration-plan.json'), ($taskPlans | ConvertTo-Json -Depth 5), $taskEncoding)
