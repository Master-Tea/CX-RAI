using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Windows.Storage.Streams
{
    public interface IBuffer { byte[] Bytes { get; } }
    public sealed class Buffer : IBuffer { public byte[] Bytes { get; set; } }
    public interface IRandomAccessStream : IDisposable { Stream AsStreamForWrite(); }
}
namespace Windows.Security.Cryptography
{
    public enum BinaryStringEncoding { Utf8 }
    public static class CryptographicBuffer
    {
        public static IBuffer ConvertStringToBinary(string text, BinaryStringEncoding encoding)
        { return new Windows.Storage.Streams.Buffer { Bytes = Encoding.UTF8.GetBytes(text) }; }
        public static string EncodeToHexString(IBuffer buffer)
        { return BitConverter.ToString(buffer.Bytes).Replace("-", "").ToLowerInvariant(); }
    }
}
namespace Windows.Security.Cryptography.Core
{
    public static class HashAlgorithmNames { public const string Sha256 = "SHA256"; }
    public sealed class HashAlgorithmProvider
    {
        public static HashAlgorithmProvider OpenAlgorithm(string algorithm)
        {
            if (algorithm != HashAlgorithmNames.Sha256) throw new NotSupportedException(algorithm);
            return new HashAlgorithmProvider();
        }
        public IBuffer HashData(IBuffer source)
        {
            using (var sha = SHA256.Create())
                return new Windows.Storage.Streams.Buffer { Bytes = sha.ComputeHash(source.Bytes) };
        }
    }
}
namespace Windows.Storage
{
    public enum CreationCollisionOption { OpenIfExists, FailIfExists, ReplaceExisting }
    public enum NameCollisionOption { ReplaceExisting }
    public enum StorageDeleteOption { PermanentDelete }
    public enum FileAccessMode { ReadWrite }
    public sealed class PropertySet : Dictionary<string, object>
    {
        public new object this[string key]
        {
            get { object result; return TryGetValue(key, out result) ? result : null; }
            set { base[key] = value; }
        }
    }
    public sealed class ApplicationDataContainer { public readonly PropertySet Values = new PropertySet(); }
    public sealed class ApplicationData
    {
        public readonly StorageFolder TemporaryFolder = new StorageFolder("temp", null);
        public static ApplicationData Current = new ApplicationData();
        public readonly StorageFolder LocalCacheFolder = new StorageFolder("root", null);
        public readonly ApplicationDataContainer LocalSettings = new ApplicationDataContainer();
    }
    public static class StorageProbe
    {
        public static TaskCompletionSource<bool> RenameGate, RenameEntered;
        public static bool FailRename;
        public static int Renames, Deletes, Opens;
        public static void Reset()
        {
            ApplicationData.Current = new ApplicationData();
            RenameGate = null; RenameEntered = null; FailRename = false;
            Renames = Deletes = Opens = 0;
        }
    }
    public sealed class StorageFolder
    {
        public readonly string Name;
        private readonly StorageFolder _parent;
        private readonly Dictionary<string, StorageFolder> _folders = new Dictionary<string, StorageFolder>();
        internal readonly Dictionary<string, StorageFile> Files = new Dictionary<string, StorageFile>();
        internal readonly object Sync = new object();
        public StorageFolder(string name, StorageFolder parent) { Name = name; _parent = parent; }
        public Task<StorageFolder> CreateFolderAsync(string name, CreationCollisionOption option)
        {
            lock (Sync)
            {
                StorageFolder folder;
                if (!_folders.TryGetValue(name, out folder)) _folders.Add(name, folder = new StorageFolder(name, this));
                return Task.FromResult(folder);
            }
        }
        public Task<StorageFolder> GetFolderAsync(string name)
        {
            lock (Sync)
            {
                StorageFolder folder;
                if (!_folders.TryGetValue(name, out folder)) throw new FileNotFoundException(name);
                return Task.FromResult(folder);
            }
        }
        public Task<StorageFile> CreateFileAsync(string name, CreationCollisionOption option)
        {
            lock (Sync)
            {
                if (Files.ContainsKey(name)) throw new IOException("File already exists: " + name);
                var file = new StorageFile(name, this); Files.Add(name, file); return Task.FromResult(file);
            }
        }
        public Task<StorageFile> GetFileAsync(string name)
        {
            lock (Sync)
            {
                StorageFile file;
                if (!Files.TryGetValue(name, out file)) throw new FileNotFoundException(name);
                return Task.FromResult(file);
            }
        }
        public Task<IReadOnlyList<StorageFile>> GetFilesAsync()
        { lock (Sync) return Task.FromResult((IReadOnlyList<StorageFile>)Files.Values.ToList()); }
        public Task DeleteAsync(StorageDeleteOption option)
        {
            if (_parent != null) lock (_parent.Sync) _parent._folders.Remove(Name);
            lock (Sync) { Files.Clear(); _folders.Clear(); }
            return Task.CompletedTask;
        }
    }
    public sealed class StorageFile
    {
        private readonly StorageFolder _folder;
        internal readonly MemoryStream Data = new MemoryStream();
        public string Name { get; private set; }
        public bool Flushed, WriterDisposed, OutputDisposed, RenamedAfterFlushAndClose;
        public byte[] Bytes { get { return Data.ToArray(); } }
        internal StorageFile(string name, StorageFolder folder) { Name = name; _folder = folder; }
        public Task<IRandomAccessStream> OpenAsync(FileAccessMode mode)
        { StorageProbe.Opens++; return Task.FromResult((IRandomAccessStream)new Output(this)); }
        public Task<Stream> OpenStreamForWriteAsync() => Task.FromResult<Stream>(new Writer(this));
        public async Task RenameAsync(string name, NameCollisionOption option)
        {
            RenamedAfterFlushAndClose = Flushed && WriterDisposed && OutputDisposed;
            StorageProbe.RenameEntered?.TrySetResult(true);
            if (StorageProbe.RenameGate != null) await StorageProbe.RenameGate.Task;
            if (StorageProbe.FailRename) throw new IOException("Injected atomic rename failure");
            lock (_folder.Sync)
            {
                _folder.Files.Remove(Name); _folder.Files.Remove(name);
                Name = name; _folder.Files.Add(name, this); StorageProbe.Renames++;
            }
        }
        public Task DeleteAsync(StorageDeleteOption option)
        { lock (_folder.Sync) { _folder.Files.Remove(Name); StorageProbe.Deletes++; } return Task.CompletedTask; }
        private sealed class Output : IRandomAccessStream
        {
            private readonly StorageFile _file;
            public Output(StorageFile file) { _file = file; }
            public Stream AsStreamForWrite() { return new Writer(_file); }
            public void Dispose() { _file.OutputDisposed = true; }
        }
        private sealed class Writer : Stream
        {
            private readonly StorageFile _file;
            public Writer(StorageFile file) { _file = file; }
            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { return _file.Data.Length; } }
            public override long Position { get { return _file.Data.Position; } set { throw new NotSupportedException(); } }
            public override void Flush() { _file.Flushed = true; }
            public override Task FlushAsync(CancellationToken token) { Flush(); return Task.CompletedTask; }
            public override void Write(byte[] buffer, int offset, int count) { _file.Data.Write(buffer, offset, count); }
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
            { Write(buffer, offset, count); return Task.CompletedTask; }
            protected override void Dispose(bool disposing) { _file.WriterDisposed = true; base.Dispose(disposing); }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }
    }
}
namespace CX_RAI.Services
{
    public static class UiText { public static string T(string value) { return value; } public static string Format(string value, params object[] args) => string.Format(value,args); }
    public static class FileLibraryService { public static string AccountContext => ServerConfig.GetCacheScope(); }
    public static class ServerConfig
    {
        public static string Account = "first";
        public static int AuthGeneration;
        public static string GetCacheScope() { return Account; }
        public static string GetServerUrl() { return "https://account.example.test"; }
        public static string GetToken() { return "synthetic-account-token"; }
    }
    public static class ClientIdentity
    { public static void AddHeaders(HttpRequestMessage request) { request.Headers.Add("X-RAI-Device", "synthetic-device"); } }
    public static class ReplyNotificationService
    { public static int Count; public static void NotifyGeneratedImageDownloadCompleted() { Count++; } }
    public static class ApiRequestHelper
    {
        public static int Calls;
        public static Task<HttpResponseMessage> SendWithAuthRetryAsync(HttpClient client, Func<HttpRequestMessage> factory,
            HttpCompletionOption completion, CancellationToken cancellation, Action onAuthFailed)
        { Calls++; return client.SendAsync(factory(), completion, cancellation); }
    }
    public partial class ChatService
    {
        private readonly HttpClient _httpClient, _externalImageHttpClient;
        private readonly object _imageDownloadLock = new object();
        private readonly Dictionary<string, Task<ImageDownloadResult>> _activeImageDownloads = new Dictionary<string, Task<ImageDownloadResult>>();
        public ChatService(HttpMessageHandler authenticated, HttpMessageHandler external)
        {
            _httpClient = new HttpClient(authenticated);
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-account-token");
            _httpClient.DefaultRequestHeaders.Add("Cookie", "synthetic-account-cookie");
            _externalImageHttpClient = new HttpClient(external);
        }
        private void HandleUnauthorized() { throw new InvalidOperationException("External image used account auth handling"); }
        public Task<ImageDownloadResult> ProbeCached(string url) { return TryGetCachedGeneratedImageAsync(ProbeKey(url)); }
        public static string ProbeKey(string url) { return GetGeneratedImageCacheKey("public\n" + url); }
        public static string RawKey(string value) { return GetGeneratedImageCacheKey(value); }
        public int ActiveDownloads { get { lock (_imageDownloadLock) return _activeImageDownloads.Count; } }
    }
}

internal sealed class RequestSnapshot
{
    public string Url, Method;
    public string[] Headers;
}
internal sealed class ProbeHandler : HttpMessageHandler
{
    private readonly Func<int, HttpRequestMessage, Task<HttpResponseMessage>> _send;
    public readonly List<RequestSnapshot> Requests = new List<RequestSnapshot>();
    public ProbeHandler(Func<int, HttpRequestMessage, Task<HttpResponseMessage>> send) { _send = send; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        int call;
        lock (Requests)
        {
            Requests.Add(new RequestSnapshot { Url = request.RequestUri.AbsoluteUri, Method = request.Method.Method,
                Headers = request.Headers.Select(pair => pair.Key + ":" + string.Join(",", pair.Value)).ToArray() });
            call = Requests.Count;
        }
        return _send(call, request);
    }
}
internal sealed class PatternStream : Stream
{
    private readonly long _length;
    private long _position;
    public int Reads;
    public long FailAt = -1, PauseAt = -1;
    public readonly TaskCompletionSource<bool> Paused = NewGate(), Continue = NewGate();
    public PatternStream(long length) { _length = length; }
    public static TaskCompletionSource<bool> NewGate()
    { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        Reads++;
        if (PauseAt >= 0 && _position >= PauseAt) { Paused.TrySetResult(true); await Continue.Task; }
        if (FailAt >= 0 && _position >= FailAt) throw new IOException("Injected body read failure");
        int remaining = (int)Math.Min(count, _length - _position);
        for (int i = 0; i < remaining; i++) buffer[offset + i] = 0x4a;
        _position += remaining; return remaining;
    }
    public override int Read(byte[] buffer, int offset, int count) { return ReadAsync(buffer, offset, count).GetAwaiter().GetResult(); }
    public override bool CanRead { get { return true; } }
    public override bool CanWrite { get { return false; } }
    public override bool CanSeek { get { return false; } }
    public override long Length { get { return _length; } }
    public override long Position { get { return _position; } set { throw new NotSupportedException(); } }
    public override void Flush() { }
    public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }
}
internal sealed class ProbeContent : HttpContent
{
    private readonly PatternStream _stream;
    private readonly long? _declaredLength;
    public int OpenCalls;
    public ProbeContent(PatternStream stream, string mime, long? length)
    {
        _stream = stream; _declaredLength = length;
        if (mime != null) Headers.ContentType = new MediaTypeHeaderValue(mime);
        if (length.HasValue) Headers.ContentLength = length;
    }
    protected override Task<Stream> CreateContentReadStreamAsync() { OpenCalls++; return Task.FromResult((Stream)_stream); }
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) { throw new InvalidOperationException("Unexpected buffered HTTP body"); }
    protected override bool TryComputeLength(out long length) { length = _declaredLength.GetValueOrDefault(); return _declaredLength.HasValue; }
}
internal sealed class ProgressProbe : IProgress<int>
{
    public readonly List<int> Values = new List<int>();
    public void Report(int value) { Values.Add(value); }
}
internal static class SearchImageCacheHarness
{
    private const long Limit = 20L * 1024 * 1024;
    private const string BaseUrl = "https://third-party.example.test/";
    private static int _assertions;
    private static void Assert(bool condition, string message)
    { _assertions++; if (!condition) throw new InvalidOperationException("FAIL: " + message); }
    private static void Reset() { StorageProbe.Reset(); ReplyNotificationService.Count = ApiRequestHelper.Calls = 0; }
    private static HttpResponseMessage Response(PatternStream stream, string mime = "image/png", long? length = null, HttpStatusCode status = HttpStatusCode.OK)
    { return new HttpResponseMessage(status) { Content = new ProbeContent(stream, mime, length) }; }
    private static ProbeHandler SuccessHandler(long bytes = 4)
    { return new ProbeHandler((call, request) => Task.FromResult(Response(new PatternStream(bytes), "image/png", bytes))); }
    private static async Task Await(Task task, string name)
    {
        Assert(ReferenceEquals(await Task.WhenAny(task, Task.Delay(5000)), task), name + " completed within deterministic timeout");
        await task;
    }
    private static async Task ExpectFailure<T>(Func<Task> operation, string name) where T : Exception
    {
        Exception error = null;
        try { await operation(); } catch (Exception ex) { error = ex; }
        Assert(error is T, name + " rejected with " + typeof(T).Name + " (actual " + (error?.GetType().Name ?? "success") + ")");
    }
    private static async Task<IReadOnlyList<StorageFile>> Files()
    {
        var root = ApplicationData.Current.LocalCacheFolder;
        var folder = await root.CreateFolderAsync("GeneratedImages", CreationCollisionOption.OpenIfExists);
        return await folder.GetFilesAsync();
    }
    private static async Task AssertNoFiles(string name)
    { Assert((await Files()).Count == 0, name + " left no partial or final cache file"); }
    private static void AssertNoCredentials(ProbeHandler handler, string name)
    {
        Assert(handler.Requests.Count > 0, name + " used external HTTP handler");
        foreach (var request in handler.Requests)
        {
            Assert(request.Method == "GET", name + " uses HTTP GET");
            Assert(request.Headers.Length == 0, name + " carries no account/default/request identity headers");
        }
        Assert(ApiRequestHelper.Calls == 0, name + " bypasses authenticated retry helper");
    }
    private static async Task ValidationAndExternalRequests()
    {
        Reset(); var account = SuccessHandler(); var external = SuccessHandler(); var service = new ChatService(account, external);
        foreach (var url in new[] { null, "", " ", "relative.png", "file:///c:/x.png", "ftp://host/x.png", "data:image/png;base64,AA==" })
            await ExpectFailure<ArgumentException>(() => service.GetSearchImageAsync(url), "Invalid external URL");
        await ExpectFailure<ArgumentException>(() => service.GetGeneratedImageAsync(" "), "Empty generated image URL");
        Assert(account.Requests.Count == 0 && external.Requests.Count == 0, "Validation sends no HTTP request");
        foreach (var url in new[] { "http://third-party.example.test/plain.png", BaseUrl + "secure.png" })
        {
            var progress = new ProgressProbe();
            var image = await service.GetSearchImageAsync(url, progress);
            Assert(!image.FromCache && image.ContentType == "image/png", "External HTTP(S) download returns image MIME");
            Assert(image.File.Name == ChatService.ProbeKey(url) + ".img", "Only completed file has stable SHA256 final name");
            Assert(image.File.Bytes.SequenceEqual(new byte[] { 0x4a, 0x4a, 0x4a, 0x4a }), "Image cache contains exact downloaded bytes");
            Assert(image.File.RenamedAfterFlushAndClose, "Final rename follows flush and all writer closes");
            Assert(progress.Values.First() == 0 && progress.Values.Last() == 100, "Download progress reaches completed state");
            Assert(progress.Values.All(p => p >= 0 && p <= 100), "Progress remains within native percentage range");
            var cacheProgress = new ProgressProbe();
            var cached = await service.GetSearchImageAsync(url, cacheProgress);
            Assert(cached.FromCache && ReferenceEquals(cached.File, image.File), "Completed external image is reused from cache");
            Assert(cacheProgress.Values.SequenceEqual(new[] { 100 }), "Cache hit reports completion without a second transfer");
        }
        Assert(external.Requests.Count == 2 && account.Requests.Count == 0, "HTTP and HTTPS use only external client, including cache reuse");
        AssertNoCredentials(external, "Search-image HTTP(S)");
        Assert(ReplyNotificationService.Count == 0, "Search-image loading does not generate completion notifications");
        Assert(service.ActiveDownloads == 0, "Completed downloads release deduplication entries");
        var hash = ChatService.RawKey("abc");
        Assert(hash == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "Actual cache-key method computes SHA256 UTF8");
    }
    private static async Task DeduplicationAndAtomicPublication()
    {
        Reset();
        var stream = new PatternStream(81923) { PauseAt = 81920 };
        var external = new ProbeHandler((call, request) => Task.FromResult(Response(stream, "image/jpeg", 81923)));
        var service = new ChatService(SuccessHandler(), external);
        var progress = new ProgressProbe(); string url = BaseUrl + "concurrent.jpg";
        var first = service.GetSearchImageAsync(url, progress);
        await Await(stream.Paused.Task, "Paused in body stream");
        var joins = Enumerable.Range(0, 12).Select(_ => service.GetSearchImageAsync(url)).ToArray();
        Assert(external.Requests.Count == 1 && service.ActiveDownloads == 1, "Concurrent requests share one actual HTTP transfer");
        var parts = await Files();
        Assert(parts.Count == 1 && parts[0].Name.EndsWith(".part", StringComparison.Ordinal), "Unfinished download has only a unique .part staging name");
        Assert(parts[0].Bytes.Length == 81920, "Staging file already holds a real partial body");
        Assert(await service.ProbeCached(url) == null, "Partial body cannot be returned as a completed cache hit");
        Assert(!first.IsCompleted && joins.All(task => !task.IsCompleted), "All concurrent readers wait while body is unfinished");
        Assert(!progress.Values.Contains(100), "Incomplete body never reports completion");
        StorageProbe.RenameGate = PatternStream.NewGate(); StorageProbe.RenameEntered = PatternStream.NewGate();
        stream.Continue.TrySetResult(true);
        await Await(StorageProbe.RenameEntered.Task, "Paused at atomic rename");
        Assert(parts[0].Flushed && parts[0].WriterDisposed && parts[0].OutputDisposed, "Entire body is flushed and closed before publication");
        Assert(parts[0].Bytes.Length == 81923, "Full body is present before rename");
        Assert(await service.ProbeCached(url) == null, "Even complete .part file stays invisible until rename commits");
        Assert(!first.IsCompleted && !progress.Values.Contains(100), "Rename pending keeps result and final progress pending");
        StorageProbe.RenameGate.TrySetResult(true);
        await Await(Task.WhenAll(joins.Concat(new[] { first })), "Concurrent downloads after rename");
        var image = await first;
        Assert(joins.All(task => ReferenceEquals(task.Result, image)), "Deduplicated callers receive the completed download result");
        Assert(!image.FromCache && image.ContentType == "image/jpeg", "Network result retains actual image MIME");
        Assert(StorageProbe.Renames == 1 && service.ActiveDownloads == 0, "One atomic commit releases active transfer");
        Assert((await Files()).Count == 1 && image.File.Name.EndsWith(".img", StringComparison.Ordinal), "Successful commit leaves no .part file");
        var cached = await new ChatService(SuccessHandler(), external).GetSearchImageAsync(url);
        Assert(cached.FromCache && cached.ContentType == "image/jpeg", "New service instance reuses committed file and persisted MIME");
        Assert(external.Requests.Count == 1, "Committed cache reuse sends no second HTTP request");
        AssertNoCredentials(external, "Concurrent search-image transfer");
    }
    private static async Task ContentValidationAndLimits()
    {
        foreach (var mime in new[] { null, "text/html", "application/json", "imagefake/png" })
        {
            Reset(); var stream = new PatternStream(8);
            var external = new ProbeHandler((call, request) => Task.FromResult(Response(stream, mime, 8)));
            var service = new ChatService(SuccessHandler(), external);
            await ExpectFailure<InvalidDataException>(() => service.GetSearchImageAsync(BaseUrl + "invalid-mime"), "Missing or non-image MIME");
            Assert(stream.Reads == 0 && StorageProbe.Opens == 0, "MIME rejection happens before body read or cache writer open");
            await AssertNoFiles("MIME rejection");
            Assert(service.ActiveDownloads == 0, "MIME failure does not poison deduplication map");
        }
        Reset(); var headerStream = new PatternStream(1); var headerResponse = Response(headerStream, "image/png", Limit + 1);
        var headerHandler = new ProbeHandler((call, request) => Task.FromResult(headerResponse));
        var headerService = new ChatService(SuccessHandler(), headerHandler);
        await ExpectFailure<InvalidDataException>(() => headerService.GetSearchImageAsync(BaseUrl + "header-limit"), "Declared Content-Length above 20 MB");
        Assert(headerStream.Reads == 0 && ((ProbeContent)headerResponse.Content).OpenCalls == 0, "Oversized header never opens HTTP body");
        Assert(StorageProbe.Opens == 0, "Oversized header never opens cache writer");
        await AssertNoFiles("Header limit rejection");
        foreach (long? header in new long?[] { null, 1 })
        {
            Reset(); var body = new PatternStream(Limit + 1);
            var external = new ProbeHandler((call, request) => Task.FromResult(Response(body, "image/png", header)));
            var service = new ChatService(SuccessHandler(), external); var progress = new ProgressProbe();
            await ExpectFailure<InvalidDataException>(() => service.GetSearchImageAsync(BaseUrl + "body-limit", progress), "Unknown or misleading length cannot bypass 20 MB stream limit");
            Assert(body.Position == Limit + 1, "Streaming cap checks actual received bytes");
            await AssertNoFiles("Streaming limit rejection");
            Assert(StorageProbe.Renames == 0 && !progress.Values.Contains(100), "Rejected stream is never committed or reported complete");
            Assert(service.ActiveDownloads == 0, "Stream-size failure releases active transfer");
        }
        foreach (long? header in new long?[] { Limit, null })
        {
            Reset(); var external = new ProbeHandler((call, request) => Task.FromResult(Response(new PatternStream(Limit), "IMAGE/PNG", header)));
            var service = new ChatService(SuccessHandler(), external);
            var result = await service.GetSearchImageAsync(BaseUrl + "exact-limit");
            Assert(result.File.Bytes.LongLength == Limit && result.File.Bytes[0] == 0x4a && result.File.Bytes[Limit - 1] == 0x4a, "Exactly 20 MB is accepted for known and unknown lengths");
            Assert(result.ContentType.Equals("image/png", StringComparison.OrdinalIgnoreCase), "Image MIME accepts HTTP case-insensitivity");
            Assert(StorageProbe.Renames == 1 && result.File.RenamedAfterFlushAndClose, "Boundary success commits exactly one closed complete image");
        }
    }
    private static async Task FailureCleanupAndRetry()
    {
        foreach (string fault in new[] { "network", "http", "body", "rename" })
        {
            Reset(); string url = BaseUrl + "retry-" + fault;
            var external = new ProbeHandler((call, request) =>
            {
                if (call == 1)
                {
                    if (fault == "network") return Task.FromException<HttpResponseMessage>(new HttpRequestException("Injected connection failure"));
                    if (fault == "http") return Task.FromResult(Response(new PatternStream(4), "image/png", 4, HttpStatusCode.Forbidden));
                    if (fault == "body") return Task.FromResult(Response(new PatternStream(81923) { FailAt = 81920 }, "image/png", 81923));
                    StorageProbe.FailRename = true;
                }
                return Task.FromResult(Response(new PatternStream(4), "image/webp", 4));
            });
            var service = new ChatService(SuccessHandler(), external);
            await ExpectFailure<Exception>(() => service.GetSearchImageAsync(url), fault + " failure");
            Assert(StorageProbe.Deletes == 1, fault + " deletes its staging file");
            await AssertNoFiles(fault + " failure cleanup");
            Assert(await service.ProbeCached(url) == null, fault + " failure cannot produce cache hit");
            Assert(service.ActiveDownloads == 0, fault + " failure releases deduplication entry");
            Assert(ReplyNotificationService.Count == 0, fault + " failure sends no completion notification");
            StorageProbe.FailRename = false;
            var retry = await service.GetSearchImageAsync(url);
            Assert(!retry.FromCache && retry.ContentType == "image/webp" && retry.File.Bytes.Length == 4, fault + " allows a complete retry");
            Assert(external.Requests.Count == 2 && service.ActiveDownloads == 0, fault + " retry creates exactly one new transfer");
            Assert((await Files()).Count == 1 && retry.File.Name.EndsWith(".img", StringComparison.Ordinal), fault + " retry leaves only completed file");
            Assert((await service.GetSearchImageAsync(url)).FromCache, fault + " retry can subsequently be cached");
            Assert(external.Requests.Count == 2, fault + " completed retry is reused without HTTP");
        }
    }
    private static async Task GeneratedPathAndCacheClear()
    {
        Reset(); var account = SuccessHandler(); var external = SuccessHandler(); var service = new ChatService(account, external);
        string generatedUrl = "https://account.example.test/generated-images/one.png";
        var image = await service.GetGeneratedImageAsync(generatedUrl);
        Assert(ApiRequestHelper.Calls == 1 && account.Requests.Count == 1 && external.Requests.Count == 0, "Generated image retains its authenticated route");
        Assert(account.Requests[0].Headers.Any(h => h.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)), "Actual production CreateRequest applies synthetic account authorization");
        Assert(account.Requests[0].Headers.Any(h => h.StartsWith("X-RAI-Device:", StringComparison.OrdinalIgnoreCase)), "Actual production CreateRequest applies client identity");
        Assert(ReplyNotificationService.Count == 1, "Generated image sends one completion notification after commit");
        Assert((await service.GetGeneratedImageAsync(generatedUrl)).FromCache && ReplyNotificationService.Count == 1, "Generated cache reuse does not notify again");
        await service.GetGeneratedImageAsync("https://account.example.test/generated-images/quiet.png", notifyOnDownload: false);
        Assert(ReplyNotificationService.Count == 1, "Explicitly quiet generated downloads stay quiet");
        ApplicationData.Current.LocalSettings.Values["unrelated-setting"] = "preserve";
        Assert(ApplicationData.Current.LocalSettings.Values.Keys.Count(key => key.StartsWith("RAI_GeneratedImageContentType_", StringComparison.Ordinal)) == 2, "Successful images persist their MIME metadata");
        Assert(await service.ClearGeneratedImageCacheAsync() == 2, "Cache clearing reports all completed image files");
        await AssertNoFiles("Explicit cache clear");
        Assert(ApplicationData.Current.LocalSettings.Values.Count == 1 && (string)ApplicationData.Current.LocalSettings.Values["unrelated-setting"] == "preserve", "Cache clear removes image MIME keys and preserves unrelated settings");
        Assert(await service.ClearGeneratedImageCacheAsync() == 0, "Repeated empty cache clearing succeeds");
        await service.GetSearchImageAsync(BaseUrl + "after-clear");
        Assert(external.Requests.Count == 1 && account.Requests.Count == 2, "Cache clearing preserves external/authenticated routing");
    }
    private static async Task Run()
    {
        await ValidationAndExternalRequests();
        await DeduplicationAndAtomicPublication();
        await ContentValidationAndLimits();
        await FailureCleanupAndRetry();
        await GeneratedPathAndCacheClear();
        Reset();
        var account = SuccessHandler(); var external = SuccessHandler(); var service = new ChatService(account, external);
        const string url = "https://account.example.test/api/uploads/sample.png";
        await service.GetGeneratedImageAsync(url);
        ServerConfig.Account = "second"; ServerConfig.AuthGeneration++;
        Assert(!(await service.GetGeneratedImageAsync(url)).FromCache && account.Requests.Count == 2, "Each login account needs its own private image bytes");
        Assert(!(await service.GetSearchImageAsync(url)).FromCache && external.Requests.Count == 1, "Anonymous reads cannot reuse private image bytes");
        await ExpectFailure<ArgumentException>(() => service.GetGeneratedImageAsync(BaseUrl + "image.png"), "External hosts never receive a private image request");
        Assert(account.Requests.Count == 2, "Rejected target must not reach account transport");
        var pending = PatternStream.NewGate(); var entered = PatternStream.NewGate();
        var slow = new ProbeHandler(async (index, request) => { entered.TrySetResult(true); await pending.Task; return Response(new PatternStream(4), "image/png", 4); });
        var old = new ChatService(slow, external).GetGeneratedImageAsync("https://account.example.test/generated-images/late.png");
        await Await(entered.Task, "Wait for private download");
        ServerConfig.AuthGeneration++; pending.SetResult(true);
        await ExpectFailure<OperationCanceledException>(() => old, "A previous login cannot deliver a private image or completion notification");
        foreach (bool declared in new[] { true, false })
        {
            var body = new PatternStream(Limit + 1);
            var handler = new ProbeHandler((index, request) => Task.FromResult(Response(body, "application/octet-stream", declared ? Limit + 1 : (long?)null)));
            await ExpectFailure<InvalidDataException>(() => new ChatService(handler, external).DownloadFileToCacheAsync(url, "sample.bin"), "Authenticated downloads enforce the limit");
            var folder = await ApplicationData.Current.TemporaryFolder.GetFolderAsync("FileDownloads");
            Assert((await folder.GetFilesAsync()).Count == 0 && (declared ? body.Reads == 0 : body.Reads > 0), "Rejected downloads leave no partial file");
        }
        var file = await service.DownloadFileToCacheAsync(url, "photo.png");
        Assert(file.Bytes.Length == 4, "A valid private download remains available to its caller");
        Console.WriteLine("PASS: " + _assertions + " actual production image-cache assertions; credential-free HTTP(S), deduplication, invisible partial files, atomic publication, MIME/20MB limits, cleanup/retry, generated auth and cache clearing.");
    }
    public static int Main()
    {
        try { Run().GetAwaiter().GetResult(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
