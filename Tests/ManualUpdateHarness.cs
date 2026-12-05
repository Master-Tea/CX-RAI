using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CXUpdate;
using CX_RAI.Services;
using CXRAIHelper;
using Newtonsoft.Json;
using Windows.Storage;

namespace CX_RAI.Services
{
    internal static class DeviceCompatibilityService { public static bool IsWindowsMobile { get; set; } }
    internal static class DiagnosticLog { public static void Write(string area, string name, long status) { } }
}

namespace CXRAIHelper
{
    internal static class HelperUiText { public static string T(string message) => message; }
}

internal sealed class OfflineUpdate : HttpMessageHandler
{
    internal const string Git = "https://github.com/Master-Tea/CX-RAI/releases/download/v1.8.75/";
    internal const string Server = UpdatePolicy.ServerRoot + "v1.8.75/";
    internal const string Listing = "https://0p6g5-my.sharepoint.com/drive";
    internal const string OneDrivePage = "{\".driveAccessToken\":\"access_token=fixture\",\".driveUrl\":\"" + Listing + "\"}";
    internal const string Setup = "CX_RAI_1.8.75_Setup.exe", Desktop = "CX_RAI_1.8.75_x86_x64.appxbundle", Arm = "CX_RAI_1.8.75_arm.appxbundle";
    internal static readonly OfflineUpdate Identity = new OfflineUpdate();
    internal readonly Version Version = new Version(1, 8, 0, 0);
    internal readonly string FamilyName = UpdatePolicy.PackageFamilyName;
    internal static StorageFolder Temp, Cache;
    internal static OfflineUpdate Handler;
    internal readonly ConcurrentQueue<string> Assets = new ConcurrentQueue<string>();
    internal string Release = "1.8.75";
    internal bool MissingSetup, Truncate;
    internal TaskCompletionSource<bool> Hold;
    internal readonly TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task<UpdateCheckService> ResetAsync(bool mobile = false)
    {
        DeviceCompatibilityService.IsWindowsMobile = mobile;
        var parent = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(typeof(OfflineUpdate).Assembly.Location));
        var folder = await parent.CreateFolderAsync(Guid.NewGuid().ToString("N"));
        Temp = await folder.CreateFolderAsync("TempState");
        Cache = await folder.CreateFolderAsync("LocalCache");
        Handler = new OfflineUpdate();
        return new UpdateCheckService();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string url = request.RequestUri.AbsoluteUri;
        if (url == UpdateCheckService.LatestReleaseUrl || url == UpdateCheckService.ServerManifestUrl)
        {
            string root = (url == UpdateCheckService.LatestReleaseUrl ? Git : Server).Replace("1.8.75", Release);
            var names = url == UpdateCheckService.LatestReleaseUrl ? new[] { Desktop, Arm, Setup } : new[] { Desktop, Arm };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonConvert.SerializeObject(new {
                tag_name = "v" + Release, assets = names.Select(name => name.Replace("1.8.75", Release)).Select(name => new { name, browser_download_url = root + name }) })) };
        }
        if (url.StartsWith(Listing + "/items/root/children?", StringComparison.Ordinal))
        {
            const string name = "CX_RAI_1.8.76_x86_x64.appxbundle";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"value\":[{\"id\":\"desktop\",\"name\":\"" + name + "\",\"@microsoft.graph.downloadUrl\":\"" + Listing + "/" + name + "\"}]}") };
        }
        if (!(url.StartsWith(Git.Replace("1.8.75", Release), StringComparison.Ordinal) || url.StartsWith(Server.Replace("1.8.75", Release), StringComparison.Ordinal) || url.StartsWith(Listing + "/CX_RAI_", StringComparison.Ordinal)))
            throw new InvalidOperationException("Unexpected fixture URL: " + url);
        Assets.Enqueue(url);
        Started.TrySetResult(true);
        if (Hold != null) await Hold.Task;
        token.ThrowIfCancellationRequested();
        if (MissingSetup && url.EndsWith(".exe")) return new HttpResponseMessage(HttpStatusCode.NotFound);
        var bytes = new ByteArrayContent(new byte[] { 1, 2, 3, 4 });
        if (Truncate) bytes.Headers.ContentLength = 5;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = bytes };
    }
}

internal static class ManualUpdateHarness
{
    private static int _checks;
    internal static void Check(bool value, string message) { if (!value) throw new Exception(message); _checks++; }
    private static void Reject(Action action, string message)
    {
        try { action(); } catch (InvalidDataException) { _checks++; return; }
        throw new Exception(message);
    }

    private static void Requests(params string[] urls) => Check(OfflineUpdate.Handler.Assets.SequenceEqual(urls),
        "Wrong asset requests; expected [" + string.Join(", ", urls) + "], got [" + string.Join(", ", OfflineUpdate.Handler.Assets) + "]");

    private static Task<UpdateDownloadResult> Prepare(UpdateCheckService service, UpdateCheckResult latest, ManualUpdateChoice choice = ManualUpdateChoice.Preferred,
        CancellationToken token = default(CancellationToken), IProgress<double> progress = null) => service.DownloadManualAsync(latest, true, choice, progress, token);

    private static async Task FailsAsync(Func<Task> action)
    {
        try { await action(); } catch (UpdateServiceException) { _checks++; return; }
        throw new Exception("Unexpected successful download");
    }

    internal static async Task WritePendingAsync(Version version, string source, string signedFile = null)
    {
        var folder = await OfflineUpdate.Cache.CreateFolderAsync("AutomaticUpdates");
        string name = "background.appxbundle";
        string path = Path.Combine(folder.Path, name);
        if (signedFile == null) File.WriteAllBytes(path, new byte[] { 7, 8 }); else File.Copy(signedFile, path);
        File.WriteAllText(Path.Combine(folder.Path, "pending.json"), JsonConvert.SerializeObject(new UpdatePlan { Version = version.ToString(),
            PackageFamilyName = UpdatePolicy.PackageFamilyName, Source = source, FileName = name, Length = new FileInfo(path).Length }));
    }

    private sealed class CancelOnBytes : IProgress<double>
    {
        internal readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
        public void Report(double value) { if (value > 0) Cancellation.Cancel(); }
    }

    private static async Task TransfersAsync()
    {
        var service = await OfflineUpdate.ResetAsync();
        var none = CancellationToken.None;
        var automatic = await service.CheckSelectedAsync(0, none);
        var git = await service.CheckSelectedAsync(1, none);
        var drive = await service.CheckSelectedAsync(2, none);
        var server = await service.CheckSelectedAsync(3, none);
        Check(automatic.Source == UpdateSource.OneDrive && automatic.LatestVersion == new Version(1, 8, 76, 0) &&
            automatic.AvailableSources.Count == 1 && !UpdateCheckService.HasManualSetup(automatic), "Older mirrored Setup displaced the latest bundle");
        Check(git.Source == UpdateSource.GitHub && drive.Source == UpdateSource.OneDrive && server.Source == UpdateSource.Server &&
            UpdateCheckService.HasManualSetup(git) && UpdateCheckService.HasManualSetup(server) && !UpdateCheckService.HasManualSetup(drive), "Source picker or per-source Setup eligibility changed");
        var file = await Prepare(service, automatic);
        Check(file.SetupUrl == null && file.Source == UpdateSource.OneDrive, "Latest OneDrive must not switch to an older installer");
        Requests(OfflineUpdate.Listing + "/CX_RAI_1.8.76_x86_x64.appxbundle");
        await FailsAsync(() => Prepare(service, drive, ManualUpdateChoice.Setup));
        Requests(OfflineUpdate.Listing + "/CX_RAI_1.8.76_x86_x64.appxbundle");

        service = await OfflineUpdate.ResetAsync();
        await WritePendingAsync(server.LatestVersion, "Server");
        file = await Prepare(service, server);
        Check(file.CachedBundle && file.SetupUrl == null && UpdateCheckService.HasManualSetup(server), "Cached system bundle hid the desktop Setup option");
        Requests();
        string original = file.File.Path;
        OfflineUpdate.Handler.MissingSetup = true;
        await FailsAsync(() => Prepare(service, server, ManualUpdateChoice.Setup));
        Check(File.Exists(original) && (await Prepare(service, server, ManualUpdateChoice.SystemBundle)).File.Path == original, "Unavailable alternate discarded the cached bundle");
        Requests(OfflineUpdate.Server + OfflineUpdate.Setup);
        OfflineUpdate.Handler.MissingSetup = false;
        file = await Prepare(service, server, ManualUpdateChoice.Setup);
        Check(file.SetupUrl == OfflineUpdate.Server + OfflineUpdate.Setup && File.Exists(original), "Explicit switch did not use the checked source/version");
        Check((await Prepare(service, server)).File.Path == file.File.Path && (await Prepare(service, server, ManualUpdateChoice.Setup)).File.Path == file.File.Path,
            "Cached Setup was not immediately ready when both files exist");
        Requests(OfflineUpdate.Server + OfflineUpdate.Setup, OfflineUpdate.Server + OfflineUpdate.Setup);
        using (var locked = File.OpenRead(file.File.Path)) Reject(() => UpdatePackageVerifier.VerifySetup(file.File.Path, locked, server.LatestVersion), "Unsigned installer accepted");
        Requests(OfflineUpdate.Server + OfflineUpdate.Setup, OfflineUpdate.Server + OfflineUpdate.Setup);

        service = await OfflineUpdate.ResetAsync();
        await WritePendingAsync(server.LatestVersion, "Server");
        file = await Prepare(service, git);
        Check(file.SetupUrl == OfflineUpdate.Git + OfflineUpdate.Setup, "Selected GitHub used a cached server artifact");
        Requests(OfflineUpdate.Git + OfflineUpdate.Setup);

        service = await OfflineUpdate.ResetAsync();
        OfflineUpdate.Handler.MissingSetup = true;
        file = await Prepare(service, server);
        Check(file.SetupUrl == null && file.File.FileType == ".appxbundle", "Absent Setup did not fall back to system confirmation");
        file = await Prepare(service, server);
        Check(file.CachedBundle, "Manual bundle cache ignored on second check");
        Requests(OfflineUpdate.Server + OfflineUpdate.Setup, OfflineUpdate.Server + OfflineUpdate.Desktop);
        OfflineUpdate.Handler.MissingSetup = false;
        var click = new CancelOnBytes();
        using (click.Cancellation)
        {
            try { await Prepare(service, server, ManualUpdateChoice.Setup, click.Cancellation.Token, click); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { _checks++; }
        }
        Check(File.Exists(file.File.Path) && !Directory.GetFiles(OfflineUpdate.Temp.Path, "*.tmp", SearchOption.AllDirectories).Any(), "Cancelled switch damaged the previous bundle or left partial bytes");
        Requests(OfflineUpdate.Server + OfflineUpdate.Setup, OfflineUpdate.Server + OfflineUpdate.Desktop, OfflineUpdate.Server + OfflineUpdate.Setup);

        service = await OfflineUpdate.ResetAsync();
        OfflineUpdate.Handler.Truncate = true;
        await FailsAsync(() => Prepare(service, git));
        Check(!Directory.GetFiles(OfflineUpdate.Temp.Path, "*", SearchOption.AllDirectories).Any(), "Truncated installer persisted");
        Requests(OfflineUpdate.Git + OfflineUpdate.Setup);
        server.AvailableSources = new[] { server, git };
        await FailsAsync(() => Prepare(service, server, ManualUpdateChoice.SystemBundle));
        Requests(OfflineUpdate.Git + OfflineUpdate.Setup, OfflineUpdate.Server + OfflineUpdate.Desktop);
        server.AvailableSources = null;

        service = await OfflineUpdate.ResetAsync(true);
        var phone = await service.CheckSelectedAsync(3, none);
        file = await Prepare(service, phone);
        Check(file.SetupUrl == null && file.File.FileType == ".appxbundle", "Mobile selected Setup");
        await FailsAsync(() => Prepare(service, phone, ManualUpdateChoice.Setup));
        try { await UpdateCheckService.VerifyManualBundleAsync(file.File, phone.LatestVersion, none); throw new Exception("Unsigned mobile bundle accepted"); }
        catch (InvalidDataException) { _checks++; }
        Requests(OfflineUpdate.Server + OfflineUpdate.Arm);
        UpdateCheckService.ReleaseManual(phone.LatestVersion);

        service = await OfflineUpdate.ResetAsync();
        var automaticFolder = await OfflineUpdate.Cache.CreateFolderAsync("AutomaticUpdates");
        OfflineUpdate.Handler.Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var background = service.DownloadLatestAsync(server, automaticFolder);
        try
        {
            if (await Task.WhenAny(OfflineUpdate.Handler.Started.Task, Task.Delay(5000)) != OfflineUpdate.Handler.Started.Task) throw new Exception("Background transfer did not start");
            var foreground = Prepare(service, server);
            OfflineUpdate.Handler.Hold.SetResult(true);
            Check((await foreground).File.Path == (await background).File.Path, "Foreground did not reuse the in-flight background bundle");
            Requests(OfflineUpdate.Server + OfflineUpdate.Desktop);
        }
        finally { OfflineUpdate.Handler.Hold.TrySetResult(true); UpdateCheckService.ReleaseManual(server.LatestVersion); }
    }

    private static int Main(string[] args)
    {
        try
        {
            var version = new Version(1, 8, 75, 0);
            const string tag = "v1.8.75";
            string git = "https://github.com/Master-Tea/CX-RAI/releases/download/" + tag + "/";
            string server = UpdatePolicy.ServerRoot + tag + "/";
            const string setup = "CX_RAI_1.8.75_Setup.exe";
            const string bundle = "CX_RAI_1.8.75_x86_x64.appxbundle";
            Check(UpdatePolicy.IsOfficialSetup(git + setup, version) && UpdatePolicy.IsOfficialSetup(server + setup, version), "Both official mirrors must work");
            foreach (string invalid in new[] { git.ToLowerInvariant().Replace("master-tea", "fork") + setup, server + "Other.exe", git + setup + "?download=1", git + setup + "#a", git.Replace("https:", "http:") + setup,
                server.Replace("rai.rick.sarl", "rai.rick.sarl.invalid") + setup, git.Replace(tag, "v1.8.74") + setup, git + setup.Replace("1.8.75", "1.8.74"), "file:///C:/" + setup })
                Check(!UpdatePolicy.IsOfficialSetup(invalid, version), "Accepted nonofficial setup: " + invalid);
            Check(UpdatePolicy.IsDownloadHost(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/file"), false, false), "GitHub release CDN rejected");
            Check(!UpdatePolicy.IsDownloadHost(new Uri("https://objects.githubusercontent.com.invalid/file"), false, false) &&
                !UpdatePolicy.IsDownloadHost(new Uri("https://rai.rick.sarl/offsite/file"), true, false), "External redirect trusted");
            Check(UpdatePolicy.IsOneDriveListing(new Uri("https://0p6g5-my.sharepoint.com/drive")) && !UpdatePolicy.IsOneDriveListing(new Uri("https://another-my.sharepoint.com/drive")), "OneDrive token scope changed");
            Check(!UpdatePolicy.IsDownloadHost(new Uri("https://user@rai.rick.sarl/updates/cx-rai/file"), true, false), "Userinfo accepted");
            var prepare = typeof(UpdateCheckService).GetMethod("PopulateRelease", BindingFlags.Static | BindingFlags.NonPublic);
            var release = new GitHubRelease { TagName = tag, Assets = new[] { new GitHubReleaseAsset { Name = bundle, DownloadUrl = git + bundle } } };
            prepare.Invoke(null, new object[] { release, false });
            Check(release.AppxBundle.Name == bundle && release.Setup == null, "GitHub missing setup must retain its safe bundle");
            release.Assets = release.Assets.Concat(new[] { new GitHubReleaseAsset { Name = setup, DownloadUrl = git + setup } }).ToArray();
            prepare.Invoke(null, new object[] { release, false });
            Check(release.Setup.DownloadUrl == git + setup, "GitHub setup not selected");
            release.Assets = new[] { new GitHubReleaseAsset { Name = bundle, DownloadUrl = server + bundle } };
            prepare.Invoke(null, new object[] { release, true });
            Check(release.Setup.DownloadUrl == server + setup, "Missing server listing must resolve only the fixed same-version route");
            Check(UpdateCheckService.CanTryAnotherAsset(new UpdateServiceException(UpdateServiceErrorKind.Http, "missing", null, 404)) &&
                !UpdateCheckService.CanTryAnotherAsset(new UpdateServiceException(UpdateServiceErrorKind.Download, "partial")) &&
                !UpdateCheckService.CanTryAnotherAsset(new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, "untrusted redirect")), "Unsafe automatic second download");
            TransfersAsync().GetAwaiter().GetResult();
            CX_RAI.Views.ManualUpdateControl.ExerciseLoginAsync().GetAwaiter().GetResult();
            string bridge = Path.Combine(Path.GetTempPath(), "cxrai-consent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(bridge);
            string lease = Path.Combine(bridge, "app-lifetime.json");
            string consent = Guid.NewGuid().ToString("N");
            var hasConsent = typeof(UpdatePackageVerifier).GetMethod("HasManualConsent", BindingFlags.Static | BindingFlags.NonPublic);
            Func<bool> consentValid = () => (bool)hasConsent.Invoke(null, new object[] { bridge, consent });
            Action<string, bool, bool, int> publish = (id, closed, resident, age) => File.WriteAllText(lease, "{\"manualUpdate\":\"" + id + "\",\"closed\":" + (closed ? "true" : "false") + ",\"resident\":" + (resident ? "true" : "false") + ",\"time\":\"" + DateTimeOffset.UtcNow.AddSeconds(-age).ToString("o", CultureInfo.InvariantCulture) + "\"}");
            try
            {
                publish(consent, false, false, 0); Check(consentValid(), "Explicit foreground consent refused");
                publish("other", false, false, 0); Check(!consentValid(), "Unrelated request reused consent");
                publish(consent, true, false, 0); Check(!consentValid(), "Closed app launched interactive UI");
                publish(consent, false, true, 0); Check(!consentValid(), "Tray app launched interactive UI");
                publish(consent, false, false, 80); Check(!consentValid(), "Expired request launched interactive UI");
            }
            finally { File.Delete(lease); Directory.Delete(bridge); }
            if (args.Length == 1)
            {
                string path = Directory.GetFiles(args[0], "*_Setup.exe").Single();
                string number = Regex.Match(Path.GetFileName(path), @"^(?:CX_RAI|CX\.RAI|CX RAI)_(\d+\.\d+\.\d+(?:\.\d+)?)_Setup\.exe$").Groups[1].Value;
                Version fixture = UpdatePolicy.ParseVersion(number);
                Version folderVersion = UpdatePolicy.ParseVersion(new DirectoryInfo(args[0]).Name);
                Check(fixture != null && (folderVersion == null || folderVersion == fixture), "Unexpected signed Setup filename or versioned directory");
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    UpdatePackageVerifier.VerifySetup(path, locked, fixture); _checks++;
                    Reject(() => UpdatePackageVerifier.VerifySetup(path, locked, new Version(0, 0, 0, 0)), "Different signed installer version accepted");
                }
                foreach (bool mobile in new[] { true, false })
                {
                    string package = Directory.GetFiles(args[0], mobile ? "*_arm.appxbundle" : "*_x86_x64.appxbundle").Single();
                    using (var stream = File.OpenRead(package))
                    {
                        UpdateCheckService.VerifyBundleForSystem(stream, fixture, mobile); _checks++;
                        Reject(() => UpdateCheckService.VerifyBundleForSystem(stream, fixture, !mobile), "Incompatible device accepted");
                        Reject(() => UpdateCheckService.VerifyBundleForSystem(stream, new Version(0, 0, 0, 0), mobile), "Wrong bundle version accepted");
                    }
                    CX_RAI.Views.ManualUpdateControl.ExerciseCachedPageAsync(package, number, mobile).GetAwaiter().GetResult();
                }
            }
            Console.WriteLine("PASS: " + _checks + " foreground update assertions; " + (args.Length == 1 ? "signed local Setup, ARM and desktop bundles verified read-only" : "no local signed fixture requested") + "; nothing installed or launched");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
