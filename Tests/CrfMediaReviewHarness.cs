using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CX_RAI.Services;
using Windows.Storage;

namespace Windows.Storage
{
    public sealed class StorageFile
    {
        public StorageFile(byte[] bytes) { Bytes = bytes; }
        public byte[] Bytes { get; private set; }
        public ulong? ReportedSize;
        public bool FailCommit;
        public Action OpenWrite;
        public Task<Stream> OpenStreamForReadAsync() => Task.FromResult<Stream>(new MemoryStream(Bytes));
        public Task<Transaction> OpenTransactedWriteAsync() { OpenWrite?.Invoke(); return Task.FromResult(new Transaction(this)); }
        public Task<Properties> GetBasicPropertiesAsync() => Task.FromResult(new Properties { Size = ReportedSize ?? (ulong)Bytes.Length });
        public sealed class Transaction : IDisposable
        {
            private readonly StorageFile file;
            public Transaction(StorageFile file) { this.file = file; }
            public TransactionStream Stream = new TransactionStream();
            public Task CommitAsync() { if (file.FailCommit) throw new IOException("fixture"); file.Bytes = Stream.ToArray(); return Task.CompletedTask; }
            public void Dispose() => Stream.Dispose();
        }
        public sealed class TransactionStream : MemoryStream { public Stream AsStreamForWrite() => this; }
    }
    public sealed class Properties { public ulong Size; }
}

namespace CX_RAI.Models
{
    public static class ServerConfig
    {
        public static int AuthGeneration;
        public static string GetServerUrl() => "https://account.example.test";
        public static string GetCrfVerifyUrl() => GetServerUrl() + "/verify";
    }
}

namespace CX_RAI.Helpers
{
    public static class MarkdownHelper
    {
        public static IList<KeyValuePair<int, int>> FindCodeSpans(string content) => new List<KeyValuePair<int, int>>();
        public static bool IsInsideCodeSpan(IList<KeyValuePair<int, int>> spans, int index) => false;
    }
}

namespace CX_RAI.Services
{
    public class ChatMessage { public string Role, Content, ReasoningContent; public List<ChatAttachment> Attachments; }
    public class ChatAttachment { public string FilePath, Type, OriginalName, FileName; }
    public class ImageDownloadResult { public StorageFile File; public string ContentType; }
    public class ChatService
    {
        public static readonly ChatService Instance = new ChatService();
        public readonly List<string> Private = new List<string>(), Public = new List<string>();
        public byte[] NextImageBytes;
        public ulong? ReportedImageSize;
        private Task<ImageDownloadResult> Image(List<string> requests, string url)
        {
            requests.Add(url);
            var file = new StorageFile(NextImageBytes ?? new byte[] { (byte)requests.Count }) { ReportedSize = ReportedImageSize };
            NextImageBytes = null;
            ReportedImageSize = null;
            return Task.FromResult(new ImageDownloadResult { File = file, ContentType = "image/png" });
        }
        public Task<ImageDownloadResult> GetSearchImageAsync(string url) => Image(Public, url);
        public Task<ImageDownloadResult> GetGeneratedImageAsync(string url) => Image(Private, url);
    }
    public enum CrfSignatureStatus { Unsigned }
    public class CrfExportResult { public bool IsSigned; }
    public class CrfSignatureData { public string KeyId, Signature; public long Timestamp; }
    public class CrfSignatureVerificationResult { public CrfSignatureStatus Status; public long Timestamp; }
    public static class CrfSignatureService
    {
        public const string VerifyPrefix = "<!-- crf-verify: ", SignaturePrefix = "<!-- crf-signature: ";
        public static Action Signing;
        public static Task<CrfSignatureData> TrySignAsync(string content) { Signing?.Invoke(); return Task.FromResult<CrfSignatureData>(null); }
        public static Task<CrfSignatureVerificationResult> VerifyAsync(string content) => Task.FromResult(new CrfSignatureVerificationResult());
        public static string Normalize(string content) => content;
    }
}

internal static class CrfMediaReviewHarness
{
    private static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
    private static async Task Run()
    {
        var server = CX_RAI.Models.ServerConfig.GetServerUrl();
        var artifact = "/api/file-jobs/" + new string('a', 48) + "/artifacts/" + new string('b', 32) + "?sessionId=fixture";
        Check(ChatMediaUri.Download(server, artifact) == server + artifact && ChatMediaUri.Image(server, artifact) == null, "Artifacts download but never preload");
        Check(ChatMediaUri.Download(server, "https://public.example.test/a.png") == null && ChatMediaUri.Download(server, "/api/health") == null, "Only supported server downloads");
        var messages = new List<ChatMessage> {
            new ChatMessage { Role = "user", Attachments = new List<ChatAttachment> { new ChatAttachment { Type = "image", FileName = "photo", FilePath = "/api/uploads/photo.png" } } },
            new ChatMessage { Role = "assistant", Content = "![one](https://public.example.test/A.png) ![two](https://public.example.test/a.png) ![not embedded](file:///fixture.png)" }
        };
        var file = new StorageFile(new byte[0]);
        await CrfConversationService.ExportAsync(file, "Review", "test", messages);
        var saved = await CrfConversationService.ImportAsync(file);
        Check(saved.Messages.Count == 2 && saved.Messages[0].Content.Contains("data:image/png;base64,AQ=="), "An attachment-only message round trips");
        Check(ChatService.Instance.Private.SequenceEqual(new[] { server + "/api/uploads/photo.png" }) && ChatService.Instance.Public.Count == 2, "External URLs never use account credentials, case-sensitive paths remain distinct");
        Check(saved.Messages[1].Content.Contains("data:image/png;base64,Ag==") && saved.Messages[1].Content.Contains("file:///fixture.png"), "Only supported image bytes enter the export");
        ChatService.Instance.NextImageBytes = new byte[8 * 1024 * 1024 + 1];
        ChatService.Instance.ReportedImageSize = 1;
        try
        {
            await CrfConversationService.BuildMarkdownAsync("Review", "test", new List<ChatMessage> {
                new ChatMessage { Role = "assistant", Content = "![oversized](https://public.example.test/large.png)" }
            });
            throw new Exception("Expected actual stream byte limit");
        }
        catch (InvalidDataException error)
        {
            Check(error.Message.Contains("图片超过 8 MB"), "A false declared size must not bypass the embedded-image limit");
        }
        var original = new byte[] { 9, 8, 7 };
        file = new StorageFile(original);
        messages[1].Content = new string('\u4e2d', 6 * 1024 * 1024);
        try { await CrfConversationService.ExportAsync(file, "Review", "test", messages); throw new Exception("Expected UTF-8 byte limit"); } catch (InvalidDataException) { }
        Check(file.Bytes.SequenceEqual(original), "Oversize export must preserve destination");
        messages[1].Content = "done";
        CrfSignatureService.Signing = () => CX_RAI.Models.ServerConfig.AuthGeneration++;
        try { await CrfConversationService.ExportAsync(file, "Review", "test", messages); throw new Exception("Expected stale export cancellation"); } catch (OperationCanceledException) { }
        Check(file.Bytes.SequenceEqual(original), "Stale export must preserve destination");
        CrfSignatureService.Signing = null;
        file.OpenWrite = () => CX_RAI.Models.ServerConfig.AuthGeneration++;
        try { await CrfConversationService.ExportAsync(file, "Review", "test", messages); throw new Exception("Expected cancellation before commit"); } catch (OperationCanceledException) { }
        Check(file.Bytes.SequenceEqual(original), "A switch during file access cannot commit an old export");
        file.OpenWrite = null; file.FailCommit = true;
        try { await CrfConversationService.ExportAsync(file, "Review", "test", messages); throw new Exception("Expected commit failure"); } catch (IOException) { }
        Check(file.Bytes.SequenceEqual(original), "Failed commit must preserve destination");
        Console.WriteLine("PASS: CRF image routing, attachment-only round trip, distinct paths, UTF-8 budget, account change and preserved destination");
    }
    public static int Main() { try { Run().GetAwaiter().GetResult(); return 0; } catch (Exception error) { Console.Error.WriteLine(error); return 1; } }
}
