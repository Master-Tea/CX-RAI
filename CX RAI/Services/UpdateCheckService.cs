using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Certificates;
using Windows.Storage;
using Windows.System.Profile;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using Newtonsoft.Json;
using CXUpdate;

using NetHttpClient = System.Net.Http.HttpClient;
using NetHttpCompletionOption = System.Net.Http.HttpCompletionOption;
using NetHttpMethod = System.Net.Http.HttpMethod;
using NetHttpRequestMessage = System.Net.Http.HttpRequestMessage;

namespace CX_RAI.Services
{
    public enum UpdateSource
    {
        GitHub,
        OneDrive,
        Automatic,
        Server
    }

    internal enum ManualUpdateChoice { Preferred, Setup, SystemBundle }

    public enum UpdateServiceErrorKind
    {
        Timeout,
        Network,
        Http,
        InvalidResponse,
        Download
    }

    public sealed class UpdateServiceException : Exception
    {
        public UpdateServiceErrorKind Kind { get; private set; }
        public int? HttpStatusCode { get; private set; }

        public UpdateServiceException(UpdateServiceErrorKind kind, string message, Exception innerException = null, int? httpStatusCode = null)
            : base(message, innerException)
        {
            Kind = kind;
            HttpStatusCode = httpStatusCode;
        }
    }

    public sealed class GitHubRelease
    {
        [JsonProperty("tag_name")]
        public string TagName { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("assets")]
        public GitHubReleaseAsset[] Assets { get; set; }

        [JsonIgnore]
        public Version Version { get; internal set; }

        [JsonIgnore]
        public GitHubReleaseAsset AppxBundle { get; internal set; }

        [JsonIgnore]
        public GitHubReleaseAsset Setup { get; internal set; }

        [JsonIgnore]
        internal bool Server { get; set; }
    }

    public sealed class GitHubReleaseAsset
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("browser_download_url")]
        public string DownloadUrl { get; set; }

    }

    public sealed class OneDrivePackage
    {
        public string Name { get; internal set; }
        public string DownloadUrl { get; internal set; }
        public Version Version { get; internal set; }
    }

    public sealed class UpdateCheckResult
    {
        public Version CurrentVersion { get; internal set; }
        public UpdateSource Source { get; internal set; }
        public bool HasUpdate { get; internal set; }
        public GitHubRelease LatestRelease { get; internal set; }
        public OneDrivePackage LatestPackage { get; internal set; }
        public Version LatestVersion => Source == UpdateSource.OneDrive ? LatestPackage?.Version : LatestRelease?.Version;
        public IReadOnlyList<UpdateCheckResult> AvailableSources { get; internal set; }
    }

    public sealed class OneDriveChildrenResponse
    {
        [JsonProperty("value")]
        public OneDriveChild[] Value { get; set; }

        [JsonProperty("@odata.nextLink")]
        public string NextLink { get; set; }
    }

    public sealed class OneDriveChild
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("folder")]
        public Newtonsoft.Json.Linq.JObject Folder { get; set; }

        [JsonProperty("@microsoft.graph.downloadUrl")]
        public string DownloadUrl { get; set; }

        public bool IsFolder => Folder != null;
    }

    public sealed class UpdateDownloadResult
    {
        public StorageFile File { get; internal set; }
        public string FileName { get; internal set; }
        public long BytesDownloaded { get; internal set; }
        public UpdateSource Source { get; internal set; }
        internal string SetupUrl { get; set; }
        internal bool CachedBundle { get; set; }
        internal Version Version { get; set; }
    }

    public sealed class UpdateCheckService
    {
        public const string Repository = "Master-Tea/CX-RAI";
        public const string LatestReleaseUrl = "https://api.github.com/repos/Master-Tea/CX-RAI/releases/latest";
        public const string ServerManifestUrl = UpdatePolicy.ServerRoot + "latest.json";
        public const string OneDriveFolderUrl = "https://0p6g5-my.sharepoint.com/:f:/g/personal/mastertea_0p6g5_onmicrosoft_com/IgDAdirFYun2TYDn_97o7xnFARHtKfA93ZtAjxMYqRVscq4?e=vATHRF";

        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan OneDrivePageTimeout = TimeSpan.FromMinutes(5);
        private static readonly SemaphoreSlim Transfer = new SemaphoreSlim(1, 1);
        private static Version _manualVersion;
        private static UpdateDownloadResult _backgroundBundle;
        private const int MaxCollectDepth = 4;
        private readonly NetHttpClient _httpClient;
        private readonly NetHttpClient _downloadHttpClient;
        private readonly Windows.Web.Http.HttpClient _oneDrivePageClient;

        public UpdateCheckService()
        {
            _httpClient = new NetHttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = RequestTimeout };
            _downloadHttpClient = new NetHttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = DownloadTimeout };

            var filter = new HttpBaseProtocolFilter { AllowAutoRedirect = false };
            _oneDrivePageClient = new Windows.Web.Http.HttpClient(filter);
            _oneDrivePageClient.DefaultRequestHeaders.UserAgent.TryParseAdd("CX-RAI-Update-Checker");
            _oneDrivePageClient.DefaultRequestHeaders.Accept.TryParseAdd("text/html");
        }

        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
            CheckReleaseAsync(UpdateSource.GitHub, cancellationToken);

        public Task<UpdateCheckResult> CheckServerForUpdatesAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
            CheckReleaseAsync(UpdateSource.Server, cancellationToken);

        private async Task<UpdateCheckResult> CheckReleaseAsync(UpdateSource source, CancellationToken cancellationToken)
        {
            bool server = source == UpdateSource.Server;
            string sourceName = server ? "RAI" : "GitHub";
            try
            {
                using (var request = CreateRequest(server ? ServerManifestUrl : LatestReleaseUrl))
                using (var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.Format("{0} 返回了错误状态。", sourceName), null, (int)response.StatusCode);

                    var release = JsonConvert.DeserializeObject<GitHubRelease>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    PopulateRelease(release, server);

                    var current = GetCurrentVersion();
                    return new UpdateCheckResult
                    {
                        CurrentVersion = current,
                        Source = source,
                        LatestRelease = release,
                        HasUpdate = current.CompareTo(release.Version) < 0
                    };
                }
            }
            catch (UpdateServiceException)
            {
                throw;
            }
            catch (TaskCanceledException exception)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new UpdateServiceException(UpdateServiceErrorKind.Timeout, UiText.Format("{0} 连接超时。", sourceName), exception);
            }
            catch (HttpRequestException exception)
            {
                throw new UpdateServiceException(UpdateServiceErrorKind.Network, UiText.Format("无法连接到 {0}。", sourceName), exception);
            }
            catch (JsonException exception)
            {
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.Format("{0} 返回的数据格式无效。", sourceName), exception);
            }
        }

        public async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // Each source has its own deadline: an unavailable mirror must not hide a healthy release.
            var results = await Task.WhenAll(CheckSourceAsync(UpdateSource.Server, cancellationToken),
                CheckSourceAsync(UpdateSource.GitHub, cancellationToken),
                CheckSourceAsync(UpdateSource.OneDrive, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var latest = UpdatePolicy.Newest(results, item => item.LatestVersion);
            if (latest == null)
                throw new UpdateServiceException(UpdateServiceErrorKind.Network, UiText.T("更新服务器、GitHub 和 OneDrive 暂时都不可用；稍后会自动重试。"));
            latest.AvailableSources = results.Where(item => item != null && item.LatestVersion == latest.LatestVersion).ToArray();
            return latest;
        }

        private async Task<UpdateCheckResult> CheckSourceAsync(UpdateSource source, CancellationToken cancellationToken)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                try
                {
                    if (source == UpdateSource.OneDrive)
                        return await CheckOneDriveForUpdatesAsync(deadline.Token).ConfigureAwait(false);
                    return await CheckReleaseAsync(source, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    DiagnosticLog.Write("update", "source-unavailable", status: (long)source);
                    return null;
                }
            }
        }

        internal Task<UpdateCheckResult> CheckSelectedAsync(int index, CancellationToken token)
        {
            switch (index)
            {
                case 0: return CheckLatestAsync(token);
                case 1: return CheckForUpdatesAsync(token);
                case 2: return CheckOneDriveForUpdatesAsync(token);
                case 3: return CheckServerForUpdatesAsync(token);
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        internal static bool HasManualSetup(UpdateCheckResult latest) => latest?.HasUpdate == true &&
            (latest.AvailableSources ?? new[] { latest }).Any(source => IsManualSetupSource(source, latest.LatestVersion));

        private static bool IsManualSetupSource(UpdateCheckResult source, Version target) =>
            (source.Source == UpdateSource.GitHub || source.Source == UpdateSource.Server) && source.LatestVersion == target &&
            source.LatestRelease?.Setup != null && UpdatePolicy.IsSetupAsset(source.LatestRelease.Setup.DownloadUrl,
                source.LatestRelease.TagName, target, source.Source == UpdateSource.Server);

        internal async Task<UpdateDownloadResult> DownloadManualAsync(UpdateCheckResult latest, bool desktop,
            ManualUpdateChoice choice, IProgress<double> progress, CancellationToken token)
        {
            if (!latest.HasUpdate || latest.LatestVersion <= GetCurrentVersion()) throw new InvalidOperationException("No newer update");
            Volatile.Write(ref _manualVersion, latest.LatestVersion);
            await Transfer.WaitAsync(token);
            try { return await PrepareManualFileAsync(latest, desktop && !IsMobileDevice, choice, progress, token); }
            finally { Transfer.Release(); }
        }

        internal static void ReleaseManual(Version version) => Interlocked.CompareExchange(ref _manualVersion, null, version);

        private async Task<UpdateDownloadResult> PrepareManualFileAsync(UpdateCheckResult latest, bool desktop, ManualUpdateChoice choice, IProgress<double> progress, CancellationToken token)
        {
            var sources = latest.AvailableSources ?? new[] { latest };
            var setups = sources.Where(source => desktop && choice != ManualUpdateChoice.SystemBundle && IsManualSetupSource(source, latest.LatestVersion)).ToArray();
            foreach (var source in setups)
            {
                token.ThrowIfCancellationRequested();
                var folder = await GetManualFolderAsync(source.Source, latest.LatestVersion);
                var saved = await folder.TryGetItemAsync(UpdatePolicy.SetupFile) as StorageFile;
                if (saved != null) return new UpdateDownloadResult { File = saved, FileName = saved.Name, Source = source.Source, SetupUrl = source.LatestRelease.Setup.DownloadUrl };
            }
            if (choice != ManualUpdateChoice.Setup)
            {
                var cached = await FindCachedBundleAsync(latest);
                token.ThrowIfCancellationRequested();
                if (cached != null) return cached;
                foreach (var source in sources)
                {
                    token.ThrowIfCancellationRequested();
                    var folder = await GetManualFolderAsync(source.Source, latest.LatestVersion);
                    var saved = await folder.TryGetItemAsync("update.appxbundle") as StorageFile;
                    if (saved != null) return new UpdateDownloadResult { File = saved, FileName = saved.Name, Source = source.Source, CachedBundle = true };
                }
            }
            UpdateServiceException unavailable = null;
            foreach (var source in setups)
            {
                token.ThrowIfCancellationRequested();
                var folder = await GetManualFolderAsync(source.Source, latest.LatestVersion);
                string url = source.LatestRelease.Setup.DownloadUrl;
                try
                {
                    var setup = await DownloadFileAsync(url, "download.tmp", source.Source, folder, progress, token);
                    try { await setup.File.RenameAsync(UpdatePolicy.SetupFile, NameCollisionOption.FailIfExists); }
                    catch { await DeleteIncompleteFileAsync(setup.File); throw; }
                    setup.FileName = setup.File.Name;
                    setup.SetupUrl = url;
                    return setup;
                }
                catch (UpdateServiceException error) when (CanTryAnotherAsset(error) && !token.IsCancellationRequested) { unavailable = error; }
            }
            token.ThrowIfCancellationRequested();
            if (choice == ManualUpdateChoice.Setup)
                throw new UpdateServiceException(UpdateServiceErrorKind.Download, UiText.Get("此来源的同版 CX RAI 更新程序暂不可用。", "The same-version CX RAI updater is unavailable from this source.", "此來源的同版 CX RAI 更新程式暫不可用。"), unavailable);
            var staging = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(UpdatePolicy.ManualDirectory, CreationCollisionOption.OpenIfExists);
            var bundle = await DownloadBundleFromMirrorsAsync(latest, staging, progress, token, manual: true);
            try { await bundle.File.MoveAsync(await GetManualFolderAsync(bundle.Source, latest.LatestVersion), "update.appxbundle", NameCollisionOption.ReplaceExisting); }
            catch { await DeleteIncompleteFileAsync(bundle.File); throw; }
            bundle.FileName = bundle.File.Name;
            return bundle;
        }

        private static async Task<StorageFolder> GetManualFolderAsync(UpdateSource source, Version version)
        {
            var root = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(UpdatePolicy.ManualDirectory, CreationCollisionOption.OpenIfExists);
            var mirror = await root.CreateFolderAsync(source.ToString(), CreationCollisionOption.OpenIfExists);
            return await mirror.CreateFolderAsync(version.ToString(), CreationCollisionOption.OpenIfExists);
        }

        private static async Task<UpdateDownloadResult> FindCachedBundleAsync(UpdateCheckResult latest)
        {
            try
            {
                var folder = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync("AutomaticUpdates") as StorageFolder;
                if (folder == null) return null;
                var sources = latest.AvailableSources ?? new[] { latest };
                var cached = _backgroundBundle;
                if (cached != null && cached.Version == latest.LatestVersion && sources.Any(source => source.Source == cached.Source) &&
                    await folder.TryGetItemAsync(cached.FileName) is StorageFile) return cached;
                var pending = await folder.TryGetItemAsync("pending.json") as StorageFile;
                if (pending == null) return null;
                var plan = JsonConvert.DeserializeObject<UpdatePlan>(await FileIO.ReadTextAsync(pending));
                if (plan == null || plan.PackageFamilyName != Package.Current.Id.FamilyName || UpdatePolicy.ParseVersion(plan.Version) != latest.LatestVersion ||
                    !sources.Any(source => source.Source.ToString() == plan.Source) ||
                    string.IsNullOrEmpty(plan.FileName) || Path.GetFileName(plan.FileName) != plan.FileName || !plan.FileName.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase)) return null;
                var file = await folder.TryGetItemAsync(plan.FileName) as StorageFile;
                if (file == null || plan.Length <= 0 || plan.Length > UpdatePolicy.MaxPackageBytes || (await file.GetBasicPropertiesAsync()).Size != (ulong)plan.Length) return null;
                return new UpdateDownloadResult { File = file, FileName = file.Name, BytesDownloaded = plan.Length, Source = (UpdateSource)Enum.Parse(typeof(UpdateSource), plan.Source), CachedBundle = true };
            }
            catch (Exception error) when (error is IOException || error is JsonException || error is ArgumentException || error is UnauthorizedAccessException) { return null; }
        }

        public async Task<UpdateDownloadResult> DownloadLatestAsync(UpdateCheckResult result, StorageFolder targetFolder = null,
            IProgress<double> progress = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            await Transfer.WaitAsync(cancellationToken);
            try
            {
                bool background = targetFolder?.Name == "AutomaticUpdates";
                if (background && Volatile.Read(ref _manualVersion) == result.LatestVersion) throw new OperationCanceledException();
                var bundle = await DownloadBundleFromMirrorsAsync(result, targetFolder, progress, cancellationToken);
                if (background)
                {
                    bundle.CachedBundle = true;
                    bundle.Version = result.LatestVersion;
                    _backgroundBundle = bundle;
                }
                return bundle;
            }
            finally { Transfer.Release(); }
        }

        private async Task<UpdateDownloadResult> DownloadBundleFromMirrorsAsync(UpdateCheckResult result, StorageFolder targetFolder,
            IProgress<double> progress, CancellationToken cancellationToken, bool manual = false)
        {
            Exception failure = null;
            foreach (var source in result.AvailableSources ?? new[] { result })
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var downloaded = source.Source == UpdateSource.OneDrive
                        ? await DownloadOneDriveUpdateAsync(source.LatestPackage, progress, cancellationToken, targetFolder)
                        : await DownloadUpdateAsync(source.LatestRelease, progress, cancellationToken, targetFolder);
                    downloaded.Source = source.Source;
                    return downloaded;
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                    (!manual || error is UpdateServiceException serviceError && CanTryAnotherAsset(serviceError)))
                {
                    failure = error;
                }
            }
            throw new UpdateServiceException(UpdateServiceErrorKind.Download, UiText.T("最新版本下载未完成；不会降级安装，稍后会重试。"), failure);
        }

        public Task<UpdateDownloadResult> DownloadUpdateAsync(
            GitHubRelease release,
            IProgress<double> progress = null,
            CancellationToken cancellationToken = default(CancellationToken), StorageFolder targetFolder = null)
        {
            if (release == null || release.AppxBundle == null || string.IsNullOrEmpty(release.AppxBundle.DownloadUrl))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("没有可下载的 appxbundle 更新包。"));

            var asset = release.AppxBundle;
            if (!UpdatePolicy.IsReleaseAsset(asset.DownloadUrl, asset.Name, release.TagName, release.Version, release.Server))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("更新服务器返回的下载地址无效。"));
            return DownloadFileAsync(asset.DownloadUrl, asset.Name, release.Server ? UpdateSource.Server : UpdateSource.GitHub,
                targetFolder, progress, cancellationToken);
        }

        internal static bool CanTryAnotherAsset(UpdateServiceException error) => error.Kind == UpdateServiceErrorKind.Timeout ||
            error.Kind == UpdateServiceErrorKind.Network || error.Kind == UpdateServiceErrorKind.Http;

        private async Task<UpdateDownloadResult> DownloadFileAsync(string url, string fileName, UpdateSource source, StorageFolder targetFolder,
            IProgress<double> progress, CancellationToken cancellationToken)
        {
            StorageFile file = null;
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    deadline.CancelAfter(DownloadTimeout);
                    using (var response = await OpenDownloadAsync(url, source, deadline.Token).ConfigureAwait(false))
                    {
                        var totalBytes = response.Content.Headers.ContentLength;
                        if (totalBytes > UpdatePolicy.MaxPackageBytes || totalBytes == 0)
                            throw new InvalidDataException("Invalid update size");
                        file = targetFolder == null ? await DownloadsFolder.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName) :
                            await targetFolder.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName);
                        long downloadedBytes = 0;
                        progress?.Report(0d);
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = await file.OpenStreamForWriteAsync().ConfigureAwait(false))
                        {
                            var buffer = new byte[81920];
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) > 0)
                            {
                                if (downloadedBytes + read > UpdatePolicy.MaxPackageBytes) throw new InvalidDataException("Update exceeds the package size limit");
                                await output.WriteAsync(buffer, 0, read, deadline.Token).ConfigureAwait(false);
                                downloadedBytes += read;
                                if (totalBytes.HasValue) progress?.Report(Math.Min(1d, (double)downloadedBytes / totalBytes.Value));
                            }
                            if (downloadedBytes == 0 || totalBytes.HasValue && downloadedBytes != totalBytes.Value) throw new InvalidDataException("Incomplete update");
                            await output.FlushAsync(deadline.Token).ConfigureAwait(false);
                        }
                        deadline.Token.ThrowIfCancellationRequested();
                        progress?.Report(1d);
                        return new UpdateDownloadResult { File = file, FileName = file.Name, BytesDownloaded = downloadedBytes, Source = source };
                    }
                }
            }
            catch (UpdateServiceException)
            {
                await DeleteIncompleteFileAsync(file);
                throw;
            }
            catch (OperationCanceledException exception)
            {
                await DeleteIncompleteFileAsync(file);
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new UpdateServiceException(file == null ? UpdateServiceErrorKind.Timeout : UpdateServiceErrorKind.Download, UiText.T("更新包下载超时。"), exception);
            }
            catch (HttpRequestException exception)
            {
                await DeleteIncompleteFileAsync(file);
                throw new UpdateServiceException(file == null ? UpdateServiceErrorKind.Network : UpdateServiceErrorKind.Download, UiText.T("无法连接到更新源。"), exception);
            }
            catch (Exception exception)
            {
                await DeleteIncompleteFileAsync(file);
                throw new UpdateServiceException(UpdateServiceErrorKind.Download, UiText.T("更新包保存失败。"), exception);
            }
        }

        private async Task<System.Net.Http.HttpResponseMessage> OpenDownloadAsync(string url, UpdateSource source, CancellationToken token)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) throw new InvalidDataException("Invalid update address");
            for (int hops = 0; hops < 6 && UpdatePolicy.IsDownloadHost(uri, source == UpdateSource.Server, source == UpdateSource.OneDrive); hops++)
            {
                using (var request = CreateRequest(uri.AbsoluteUri, "application/octet-stream"))
                {
                    var response = await _downloadHttpClient.SendAsync(request, NetHttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if ((int)response.StatusCode == 200) return response;
                    using (response)
                    {
                        int status = (int)response.StatusCode;
                        if (status < 300 || status >= 400 || response.Headers.Location == null)
                            throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.T("更新包下载失败。"), null, status);
                        uri = new Uri(uri, response.Headers.Location);
                    }
                }
            }
            throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("更新服务器返回的下载地址无效。"));
        }

        private NetHttpRequestMessage CreateRequest(string url, string accept = "application/vnd.github+json")
        {
            var request = new NetHttpRequestMessage(NetHttpMethod.Get, url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("CX-RAI", GetCurrentVersion().ToString()));
            if (!string.IsNullOrEmpty(accept))
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            return request;
        }

        public async Task<UpdateCheckResult> CheckOneDriveForUpdatesAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            try
            {
                var html = await LoadOneDrivePageHtmlAsync(cancellationToken);
                var token = ExtractOneDriveToken(html);
                var driveUrl = ExtractOneDriveDriveUrl(html);

                if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(driveUrl))
                    throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("无法连接，请从Github页面手动下载最新版本。"));

                var packages = new List<OneDrivePackage>();
                await CollectAppxPackagesRecursiveAsync(packages, driveUrl, "root", token, cancellationToken, 0);

                var latest = packages.OrderByDescending(item => item.Version).FirstOrDefault();
                if (latest == null)
                    throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("OneDrive 中没有找到 appxbundle 更新包。"));

                var current = GetCurrentVersion();
                return new UpdateCheckResult
                {
                    CurrentVersion = current,
                    Source = UpdateSource.OneDrive,
                    LatestPackage = latest,
                    HasUpdate = current.CompareTo(latest.Version) < 0
                };
            }
            catch (UpdateServiceException)
            {
                throw;
            }
            catch (TaskCanceledException exception)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new UpdateServiceException(UpdateServiceErrorKind.Timeout, UiText.T("无法连接，请从Github页面手动下载最新版本。"), exception);
            }
            catch (HttpRequestException exception)
            {
                throw new UpdateServiceException(UpdateServiceErrorKind.Network, UiText.T("无法连接，请从Github页面手动下载最新版本。"), exception);
            }
            catch (JsonException exception)
            {
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("OneDrive 返回的数据格式无效。"), exception);
            }
        }

        public Task<UpdateDownloadResult> DownloadOneDriveUpdateAsync(
            OneDrivePackage package,
            IProgress<double> progress = null,
            CancellationToken cancellationToken = default(CancellationToken), StorageFolder targetFolder = null)
        {
            if (package == null || string.IsNullOrEmpty(package.DownloadUrl))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("没有可下载的 OneDrive 更新包。"));

            var fileName = Path.GetFileName(package.Name);
            if (string.IsNullOrWhiteSpace(fileName) || fileName != package.Name || !fileName.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("更新包文件名无效。"));
            return DownloadFileAsync(package.DownloadUrl, fileName, UpdateSource.OneDrive, targetFolder, progress, cancellationToken);
        }

        internal static async Task VerifyManualBundleAsync(StorageFile file, Version target, CancellationToken token)
        {
            if (file == null || !file.Name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase) || target == null || target <= GetCurrentVersion())
                throw new InvalidDataException("Invalid update bundle or version");
            bool mobile = IsMobileDevice;
            using (var input = await file.OpenStreamForReadAsync().ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                VerifyBundleForSystem(input, target, mobile);
            }
            token.ThrowIfCancellationRequested();
        }

        internal static void VerifyBundleForSystem(Stream input, Version target, bool mobile)
        {
            if (input.Length <= 0 || input.Length > UpdatePolicy.MaxPackageBytes) throw new InvalidDataException("Invalid bundle size");
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, true))
            {
                var manifest = archive.GetEntry("AppxMetadata/AppxBundleManifest.xml");
                var signature = archive.GetEntry("AppxSignature.p7x");
                if (manifest == null || manifest.Length > 1024 * 1024 || signature == null || signature.Length < 5 || signature.Length > 1024 * 1024)
                    throw new InvalidDataException("Missing bundle identity or signature");
                XDocument document;
                using (var xml = manifest.Open()) document = XDocument.Load(xml);
                var root = document.Root;
                var identity = root?.Element(root.Name.Namespace + "Identity");
                if ((string)identity?.Attribute("Name") != UpdatePolicy.PackageName || (string)identity.Attribute("Publisher") != UpdatePolicy.Publisher ||
                    UpdatePolicy.ParseVersion((string)identity.Attribute("Version")) != target ||
                    !root.Descendants(root.Name.Namespace + "Package").Any(item => (string)item.Attribute("Type") == "application" &&
                        (mobile ? (string)item.Attribute("Architecture") == "arm" : (string)item.Attribute("Architecture") == "x86" || (string)item.Attribute("Architecture") == "x64")))
                    throw new InvalidDataException("Update identity, publisher, version or architecture mismatch");
                using (var reader = new BinaryReader(signature.Open()))
                {
                    if (reader.ReadUInt32() != 0x58434B50) throw new InvalidDataException("Invalid package signature header");
                    var signed = new CmsAttachedSignature(CryptographicBuffer.CreateFromByteArray(reader.ReadBytes((int)signature.Length - 4)));
                    if (signed.VerifySignature() != SignatureValidationResult.Success || signed.Signers.Count != 1 ||
                        BitConverter.ToString(signed.Signers[0].Certificate.GetHashValue()).Replace("-", "") != UpdatePolicy.SignerThumbprint)
                        throw new InvalidDataException("Unexpected package signer");
                }
            }
        }

        private static void PopulateRelease(GitHubRelease release, bool server)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("GitHub release 缺少版本标签。"));

            var versionText = release.TagName.Trim();
            if (versionText.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                versionText = versionText.Substring(1);

            // GitHub commonly uses three-part tags; Version needs an explicit revision for four-part normalization.
            if (versionText.Count(character => character == '.') == 2)
                versionText += ".0";

            Version version;
            if (!Version.TryParse(versionText, out version) || version.Build < 0 || version.Revision < 0)
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("GitHub release 版本标签无效。"));

            var asset = (release.Assets ?? new GitHubReleaseAsset[0])
                .FirstOrDefault(item => item != null && !string.IsNullOrEmpty(item.Name) &&
                    item.Name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase) &&
                    IsPackageForThisDevice(item.Name) &&
                    UpdatePolicy.IsReleaseAsset(item.DownloadUrl, item.Name, release.TagName, version, server));
            if (asset == null)
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("GitHub release 缺少 appxbundle 资产。"));

            release.Version = new Version(
                version.Major,
                version.Minor,
                version.Build < 0 ? 0 : version.Build,
                version.Revision < 0 ? 0 : version.Revision);
            release.AppxBundle = asset;
            release.Server = server;
            release.Setup = release.Assets.FirstOrDefault(item => item != null &&
                UpdatePolicy.IsReleaseAsset(item.DownloadUrl, item.Name, release.TagName, version, server) &&
                UpdatePolicy.IsSetupAsset(item.DownloadUrl, release.TagName, version, server));
            if (release.Setup == null && server)
            {
                string name = "CX_RAI_" + release.TagName.TrimStart('v', 'V') + "_Setup.exe";
                string url = UpdatePolicy.ServerRoot + release.TagName + "/" + name;
                if (UpdatePolicy.IsSetupAsset(url, release.TagName, version, true)) release.Setup = new GitHubReleaseAsset { Name = name, DownloadUrl = url };
            }
        }

        private static Version GetCurrentVersion()
        {
            var version = Package.Current.Id.Version;
            return new Version(version.Major, version.Minor, version.Build, version.Revision);
        }

        internal static async Task DeleteIncompleteFileAsync(StorageFile file)
        {
            if (file == null)
                return;
            try { await file.DeleteAsync(); } catch { }
        }

        private async Task<string> LoadOneDrivePageHtmlAsync(CancellationToken cancellationToken)
        {
            var url = OneDriveFolderUrl;
            string cookie = null;

            try
            {
                for (var i = 0; i < 5; i++)
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(OneDrivePageTimeout);

                        var request = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Get, new Uri(url));
                        if (request.RequestUri.Host != new Uri(OneDriveFolderUrl).Host || !UpdatePolicy.IsOneDriveListing(request.RequestUri))
                            throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("更新服务器返回的下载地址无效。"));
                        if (!string.IsNullOrEmpty(cookie))
                            request.Headers.TryAppendWithoutValidation("Cookie", cookie);

                        using (var response = await _oneDrivePageClient.SendRequestAsync(request).AsTask(cts.Token).ConfigureAwait(false))
                        {
                            var statusCode = (int)response.StatusCode;
                            if (statusCode >= 300 && statusCode < 400)
                            {
                                var location = GetOneDriveHeader(response, "Location");
                                if (string.IsNullOrEmpty(location))
                                    throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.T("无法连接，请从Github页面手动下载最新版本。"), null, statusCode);

                                var setCookie = GetOneDriveHeader(response, "Set-Cookie");
                                if (!string.IsNullOrEmpty(setCookie) && setCookie.StartsWith("FedAuth=", StringComparison.OrdinalIgnoreCase))
                                    cookie = setCookie.Split(';')[0];

                                url = new Uri(new Uri(url), location).ToString();
                                continue;
                            }

                            if (!response.IsSuccessStatusCode)
                                throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.T("无法连接，请从Github页面手动下载最新版本。"), null, statusCode);

                            return await response.Content.ReadAsStringAsync().AsTask(cts.Token).ConfigureAwait(false);
                        }
                    }
                }

                throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.T("无法连接，请从Github页面手动下载最新版本。"));
            }
            catch (UpdateServiceException)
            {
                throw;
            }
            catch (TaskCanceledException exception)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new UpdateServiceException(UpdateServiceErrorKind.Timeout, UiText.T("无法连接，请从Github页面手动下载最新版本。"), exception);
            }
            catch (Exception exception)
            {
                throw new UpdateServiceException(UpdateServiceErrorKind.Network, UiText.T("无法连接，请从Github页面手动下载最新版本。"), exception);
            }
        }

        private static string GetOneDriveHeader(Windows.Web.Http.HttpResponseMessage response, string name)
        {
            foreach (var header in response.Headers)
            {
                if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
                    return header.Value;
            }
            return null;
        }

        private static string ExtractOneDriveToken(string html)
        {
            var match = Regex.Match(html, "\"\\.driveAccessToken\"\\s*:\\s*(\"(?:\\\\.|[^\"\\\\])*\")");
            if (!match.Success)
                return null;
            var token = JsonConvert.DeserializeObject<string>(match.Groups[1].Value);
            if (token.StartsWith("access_token=", StringComparison.OrdinalIgnoreCase))
                token = token.Substring("access_token=".Length);
            return token;
        }

        private static string ExtractOneDriveDriveUrl(string html)
        {
            var match = Regex.Match(html, "\"\\.driveUrl\"\\s*:\\s*(\"(?:\\\\.|[^\"\\\\])*\")");
            return match.Success ? JsonConvert.DeserializeObject<string>(match.Groups[1].Value) : null;
        }

        private async Task<List<OneDriveChild>> ListOneDriveChildrenAsync(string driveUrl, string itemId, string token, CancellationToken cancellationToken)
        {
            var children = new List<OneDriveChild>();
            var url = $"{driveUrl}/items/{itemId}/children?$top=999&access_token={token}";
            while (!string.IsNullOrEmpty(url))
            {
                Uri pageUri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out pageUri) || !UpdatePolicy.IsOneDriveListing(pageUri))
                    throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("更新服务器返回的下载地址无效。"));
                using (var request = CreateRequest(url, "application/json"))
                using (var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new UpdateServiceException(UpdateServiceErrorKind.Http, UiText.T("无法连接，请从Github页面手动下载最新版本。"), null, (int)response.StatusCode);

                    var page = JsonConvert.DeserializeObject<OneDriveChildrenResponse>(
                        await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (page?.Value != null)
                        children.AddRange(page.Value);

                    url = null;
                    if (!string.IsNullOrEmpty(page?.NextLink))
                    {
                        url = page.NextLink;
                        if (!url.Contains("access_token="))
                            url += (url.Contains("?") ? "&" : "?") + "access_token=" + token;
                    }
                }
            }
            return children;
        }

        private async Task CollectAppxPackagesRecursiveAsync(
            List<OneDrivePackage> packages, string driveUrl, string itemId, string token, CancellationToken cancellationToken, int depth)
        {
            if (depth > MaxCollectDepth)
                return;

            var children = await ListOneDriveChildrenAsync(driveUrl, itemId, token, cancellationToken);
            foreach (var child in children)
            {
                if (child == null || string.IsNullOrEmpty(child.Name) || string.IsNullOrEmpty(child.Id))
                    continue;

                if (child.IsFolder)
                {
                    await CollectAppxPackagesRecursiveAsync(packages, driveUrl, child.Id, token, cancellationToken, depth + 1);
                    continue;
                }

                if (!child.Name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!IsPackageForThisDevice(child.Name))
                    continue;

                try
                {
                    packages.Add(new OneDrivePackage
                    {
                        Name = child.Name,
                        DownloadUrl = !string.IsNullOrEmpty(child.DownloadUrl)
                            ? child.DownloadUrl
                            : $"{driveUrl}/items/{child.Id}/content?access_token={token}",
                        Version = ParseFileNameVersion(child.Name)
                    });
                }
                catch (UpdateServiceException)
                {
                    // skip appxbundle whose name has no valid version
                }
            }
        }

        /// <summary>
        /// Windows 10 Mobile 只能安装不含 runFullTrust 的纯 ARM 包（文件名含 _arm 且不含 x86/x64；
        /// 历史混合包 _x86_x64_arm 的 ARM 包带 runFullTrust，WP 装不上），桌面端安装含 x86/x64 的包。
        /// </summary>
        private static bool IsPackageForThisDevice(string fileName)
        {
            string name = fileName ?? string.Empty;
            bool hasX86 = name.IndexOf("x86", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasX64 = name.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasArm = name.IndexOf("_arm", StringComparison.OrdinalIgnoreCase) >= 0;

            if (IsMobileDevice)
                return hasArm && !hasX86 && !hasX64;

            return hasX86 || hasX64;
        }

        private static bool IsMobileDevice => DeviceCompatibilityService.IsWindowsMobile;

        private static Version ParseFileNameVersion(string fileName)
        {
            var match = Regex.Match(fileName, @"_(\d+(?:\.\d+){2,3})_");
            if (!match.Success)
                match = Regex.Match(fileName, @"(\d+(?:\.\d+){2,3})");
            if (!match.Success)
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("OneDrive 更新包文件名版本号无效。"));

            var versionText = match.Groups[1].Value;
            if (versionText.Count(character => character == '.') == 2)
                versionText += ".0";

            Version version;
            if (!Version.TryParse(versionText, out version))
                throw new UpdateServiceException(UpdateServiceErrorKind.InvalidResponse, UiText.T("OneDrive 更新包文件名版本号无效。"));
            return version;
        }
    }
}
