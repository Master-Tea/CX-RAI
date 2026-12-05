using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
using CX_RAI.Helpers;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public sealed class CrfConversation
    {
        public string Title { get; set; }
        public string Model { get; set; }
        public string Source { get; set; } = "custom";
        public string WorkDirectory { get; set; }
        public CrfSignatureStatus SignatureStatus { get; set; } = CrfSignatureStatus.Unsigned;
        public long SignatureTimestamp { get; set; }
        public List<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    }

    public static class CrfConversationService
    {
        private const string Header = "<!-- CX RAI CRF v1 -->";
        private const string TitlePrefix = "<!-- title: ";
        private const string ModelPrefix = "<!-- model: ";
        private const string SourcePrefix = "<!-- source: ";
        private const string WorkDirectoryPrefix = "<!-- workdir: ";
        private const string UserHeading = "## 用户";
        private const string AssistantHeading = "## AI 回复";
        private const string MessagePrefix = "<!-- message: ";
        private const string MessageEnd = "<!-- end message -->";
        private const string ImageTokenPrefix = "crf-image://";
        private const ulong MaximumCrfFileSize = 16 * 1024 * 1024;
        private const int MaximumEmbeddedImageBytes = 8 * 1024 * 1024;
        private static readonly Regex MarkdownImageRegex = new Regex(@"!\[([^\]]*)\]\(([^\s\)]+)(?:\s+""[^"" ]*"")?\)", RegexOptions.Compiled);
        private static readonly Regex ImageTokenRegex = new Regex(@"crf-image://([^\s\)]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ImageMimeType = new Regex(@"\Aimage/[a-z0-9.+-]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static async Task<CrfExportResult> ExportAsync(StorageFile file, string title, string model, IList<ChatMessage> messages, string source = "custom", string workDirectory = null)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));

            int generation = ServerConfig.AuthGeneration;
            string content = await BuildMarkdownAsync(title, model, messages, source, workDirectory);
            if (generation != ServerConfig.AuthGeneration) throw new OperationCanceledException();
            CheckExportSize(Encoding.UTF8.GetByteCount(content));
            CrfSignatureData signature = await CrfSignatureService.TrySignAsync(content);
            if (generation != ServerConfig.AuthGeneration) throw new OperationCanceledException();
            if (signature != null)
            {
                content = InsertSignature(content, signature);
                CheckExportSize(Encoding.UTF8.GetByteCount(content));
            }
            using (var transaction = await file.OpenTransactedWriteAsync())
            using (var stream = transaction.Stream.AsStreamForWrite())
            {
                stream.SetLength(0);
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                {
                    await writer.WriteAsync(content);
                    await writer.FlushAsync();
                }
                if (generation != ServerConfig.AuthGeneration) throw new OperationCanceledException();
                await transaction.CommitAsync();
            }
            return new CrfExportResult { IsSigned = signature != null };
        }

        private static void CheckExportSize(int size)
        {
            if ((ulong)size > MaximumCrfFileSize)
                throw new InvalidDataException(UiText.Get("CRF 文件超过 16 MB，无法导出。", "The CRF file exceeds the 16 MB export limit.", "CRF 檔案超過 16 MB，無法匯出。"));
        }

        public static async Task<CrfConversation> ImportAsync(StorageFile file)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));

            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > MaximumCrfFileSize)
                throw new InvalidDataException(UiText.T("CRF 文件超过 16 MB，无法在此设备上导入。"));

            string content;
            using (var stream = await file.OpenStreamForReadAsync())
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                content = await reader.ReadToEndAsync();

            CrfSignatureVerificationResult verification = await CrfSignatureService.VerifyAsync(content);
            CrfConversation conversation = ParseMarkdown(content);
            conversation.SignatureStatus = verification.Status;
            conversation.SignatureTimestamp = verification.Timestamp;
            return conversation;
        }

        public static string BuildMarkdown(string title, string model, IList<ChatMessage> messages)
        {
            return BuildMarkdownAsync(title, model, messages, "custom").GetAwaiter().GetResult();
        }

        public static async Task<string> BuildMarkdownAsync(string title, string model, IList<ChatMessage> messages, string source = "custom", string workDirectory = null)
        {
            var builder = new StringBuilder();
            var imageTokenCache = new Dictionary<string, string>(StringComparer.Ordinal);
            builder.AppendLine(Header);
            builder.AppendLine(TitlePrefix + EscapeMetadata(title, UiText.T("新对话")) + " -->");
            builder.AppendLine(ModelPrefix + EscapeMetadata(model, "auto") + " -->");
            builder.AppendLine(SourcePrefix + NormalizeSource(source) + " -->");
            if (!string.IsNullOrWhiteSpace(workDirectory))
                builder.AppendLine(WorkDirectoryPrefix + EscapeMetadata(workDirectory, string.Empty) + " -->");
            builder.AppendLine(CrfSignatureService.VerifyPrefix + ServerConfig.GetCrfVerifyUrl() + " -->");
            builder.AppendLine();

            bool hasMessage = false;
            foreach (ChatMessage message in messages ?? new List<ChatMessage>())
            {
                if (message == null || (string.IsNullOrWhiteSpace(message.Content) &&
                    (message.Attachments == null || message.Attachments.Count == 0)))
                    continue;

                bool isUser = string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase);
                bool isAssistant = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase);
                if (!isUser && !isAssistant)
                    continue;

                builder.AppendLine(MessagePrefix + (isUser ? "user" : "assistant") + " -->");
                builder.AppendLine(isUser ? UserHeading : AssistantHeading);
                builder.AppendLine();
                string messageContent = await EncodeImagesAsync(
                    (message.Content ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n"), imageTokenCache);
                messageContent = await AppendImageAttachmentsAsync(messageContent, message.Attachments, imageTokenCache);
                builder.AppendLine(messageContent);
                if (isAssistant && !string.IsNullOrWhiteSpace(message.ReasoningContent))
                {
                    builder.AppendLine();
                    builder.AppendLine(UiText.T("> [推理过程]"));
                    foreach (string line in message.ReasoningContent.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n'))
                        builder.AppendLine("> " + line);
                }
                builder.AppendLine(MessageEnd);
                builder.AppendLine();
                CheckExportSize(builder.Length);
                hasMessage = true;
            }

            if (!hasMessage)
                builder.AppendLine(UiText.T("<!-- 此对话暂无消息 -->"));

            return builder.ToString();
        }

        private static CrfConversation ParseMarkdown(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidDataException(UiText.T("CRF 文件为空。"));

            string normalized = content.IndexOf('\r') >= 0
                ? content.Replace("\r\n", "\n").Replace("\r", "\n")
                : content;
            string[] lines = normalized.Split('\n');
            bool hasHeader = lines.Any(line => string.Equals(line.Trim(), Header, StringComparison.Ordinal));
            if (!hasHeader)
                throw new InvalidDataException(UiText.T("这不是有效的 CX RAI CRF 文件。"));

            var result = new CrfConversation
            {
                Title = ReadMetadata(lines, TitlePrefix, UiText.T("新对话")),
                Model = ReadMetadata(lines, ModelPrefix, "auto"),
                Source = NormalizeSource(ReadMetadata(lines, SourcePrefix, "custom")),
                WorkDirectory = ReadMetadata(lines, WorkDirectoryPrefix, null)
            };

            int index = 0;
            while (index < lines.Length)
            {
                string marker = lines[index].Trim();
                if (!marker.StartsWith(MessagePrefix, StringComparison.Ordinal) || !marker.EndsWith(" -->", StringComparison.Ordinal))
                {
                    index++;
                    continue;
                }

                string role = marker.Substring(MessagePrefix.Length, marker.Length - MessagePrefix.Length - 4).Trim();
                bool isUser = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
                bool isAssistant = string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase);
                if (!isUser && !isAssistant)
                {
                    index++;
                    continue;
                }

                index++;
                var body = new List<string>();
                while (index < lines.Length && !string.Equals(lines[index].Trim(), MessageEnd, StringComparison.Ordinal))
                {
                    body.Add(lines[index]);
                    index++;
                }
                if (index < lines.Length)
                    index++;

                if (body.Count > 0 && (string.Equals(body[0].Trim(), UserHeading, StringComparison.Ordinal) ||
                    string.Equals(body[0].Trim(), AssistantHeading, StringComparison.Ordinal)))
                    body.RemoveAt(0);
                while (body.Count > 0 && string.IsNullOrWhiteSpace(body[0]))
                    body.RemoveAt(0);

                while (body.Count > 0 && string.IsNullOrWhiteSpace(body[body.Count - 1]))
                    body.RemoveAt(body.Count - 1);

                string reasoning = null;
                if (isAssistant)
                {
                    int reasoningIndex = body.FindIndex(line => string.Equals(line.Trim(), "> [推理过程]", StringComparison.Ordinal));
                    if (reasoningIndex >= 0)
                    {
                        var reasoningLines = body.Skip(reasoningIndex + 1)
                            .Select(line => line.StartsWith("> ", StringComparison.Ordinal) ? line.Substring(2) : line.TrimStart('>').TrimStart())
                            .ToList();
                        reasoning = string.Join("\n", reasoningLines).Trim();
                        body.RemoveRange(reasoningIndex, body.Count - reasoningIndex);
                        while (body.Count > 0 && string.IsNullOrWhiteSpace(body[body.Count - 1]))
                            body.RemoveAt(body.Count - 1);
                    }
                }

                string messageContent = RestoreImages(string.Join("\n", body).Trim());
                if (!string.IsNullOrWhiteSpace(messageContent))
                {
                    result.Messages.Add(new ChatMessage
                    {
                        Role = isUser ? "user" : "assistant",
                        Content = messageContent,
                        ReasoningContent = reasoning
                    });
                }
            }

            if (result.Messages.Count == 0)
                throw new InvalidDataException(UiText.T("CRF 文件中没有可导入的用户问题或 AI 回复。"));

            return result;
        }

        private static string ReadMetadata(string[] lines, string prefix, string fallback)
        {
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith(prefix, StringComparison.Ordinal) || !trimmed.EndsWith(" -->", StringComparison.Ordinal))
                    continue;

                string value = trimmed.Substring(prefix.Length, trimmed.Length - prefix.Length - 4).Trim();
                return string.IsNullOrWhiteSpace(value) ? fallback : value;
            }
            return fallback;
        }

        private static string EscapeMetadata(string value, string fallback)
        {
            string result = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("-->", "");
            return string.IsNullOrWhiteSpace(result) ? fallback : result.Trim();
        }

        private static string NormalizeSource(string source)
        {
            if (string.Equals(source, "official", StringComparison.OrdinalIgnoreCase))
                return "official";
            if (!string.IsNullOrWhiteSpace(source) && source.StartsWith("thirdparty:", StringComparison.OrdinalIgnoreCase))
            {
                string apiName = EscapeMetadata(source.Substring("thirdparty:".Length), "API");
                return "thirdparty:" + apiName;
            }
            return "custom";
        }

        public static string GetThirdPartySource(string apiName)
        {
            return "thirdparty:" + EscapeMetadata(apiName, "API");
        }

        public static bool IsThirdPartySource(string source)
        {
            return !string.Equals(source, "official", StringComparison.OrdinalIgnoreCase);
        }

        private static string InsertSignature(string content, CrfSignatureData signature)
        {
            string normalized = CrfSignatureService.Normalize(content);
            string signatureLine = CrfSignatureService.SignaturePrefix + "v1." + signature.KeyId + "." +
                signature.Signature + "." + signature.Timestamp.ToString(CultureInfo.InvariantCulture) + " -->";
            int verifyLineIndex = normalized.IndexOf(CrfSignatureService.VerifyPrefix, StringComparison.Ordinal);
            return verifyLineIndex < 0
                ? normalized
                : normalized.Insert(verifyLineIndex, signatureLine + "\n");
        }

        private static async Task<string> EncodeImagesAsync(string content, IDictionary<string, string> imageTokenCache)
        {
            if (string.IsNullOrEmpty(content))
                return content;

            MatchCollection matches = MarkdownImageRegex.Matches(content);
            if (matches.Count == 0)
                return content;

            IList<KeyValuePair<int, int>> codeSpans = MarkdownHelper.FindCodeSpans(content);
            var builder = new StringBuilder(content.Length);
            int contentIndex = 0;
            foreach (Match match in matches)
            {
                if (MarkdownHelper.IsInsideCodeSpan(codeSpans, match.Index))
                    continue;

                builder.Append(content, contentIndex, match.Index - contentIndex);
                string imageUrl = match.Groups[2].Value;
                string imageToken = await TryBuildImageTokenAsync(imageUrl, imageTokenCache);
                builder.Append("![");
                builder.Append(match.Groups[1].Value);
                builder.Append("](");
                builder.Append(imageToken ?? imageUrl);
                builder.Append(")");
                contentIndex = match.Index + match.Length;
            }
            builder.Append(content, contentIndex, content.Length - contentIndex);
            return builder.ToString();
        }

        private static async Task<string> TryBuildImageTokenAsync(string imageUrl, IDictionary<string, string> imageTokenCache = null)
        {
            try
            {
                if (imageTokenCache != null && imageTokenCache.TryGetValue(imageUrl, out string cachedToken))
                    return cachedToken;

                byte[] bytes;
                string contentType;
                string token;
                if (!TryDecodeDataImageUri(imageUrl, out contentType, out bytes))
                {
                    string server = ServerConfig.GetServerUrl();
                    Uri uri = ChatMediaUri.Image(server, imageUrl);
                    if (uri == null) return null;
                    ImageDownloadResult image = ChatMediaUri.IsPrivateImage(server, uri)
                        ? await ChatService.Instance.GetGeneratedImageAsync(uri.AbsoluteUri)
                        : await ChatService.Instance.GetSearchImageAsync(uri.AbsoluteUri);
                    if (image?.File == null)
                        return null;
                    contentType = image.ContentType;
                    bytes = await ReadBytesAsync(image.File);
                }

                if (bytes == null || bytes.Length == 0 || string.IsNullOrWhiteSpace(contentType))
                    return null;
                token = ImageTokenPrefix + contentType + "/" + BytesToHex(bytes);
                imageTokenCache?.Add(imageUrl, token);
                return token;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> AppendImageAttachmentsAsync(
            string content, IList<ChatAttachment> attachments, IDictionary<string, string> imageTokenCache)
        {
            var builder = new StringBuilder(content ?? string.Empty);
            foreach (ChatAttachment attachment in attachments ?? new List<ChatAttachment>())
            {
                if (attachment == null || !string.Equals(attachment.Type, "image", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(attachment.FilePath))
                    continue;

                string token = await TryBuildImageTokenAsync(attachment.FilePath, imageTokenCache);
                if (string.IsNullOrWhiteSpace(token))
                    continue;

                if (builder.Length > 0 && !char.IsWhiteSpace(builder[builder.Length - 1]))
                    builder.AppendLine();
                builder.Append("![");
                builder.Append(string.IsNullOrWhiteSpace(attachment.OriginalName) ? attachment.FileName : attachment.OriginalName);
                builder.Append("](");
                builder.Append(token);
                builder.AppendLine(")");
            }
            return builder.ToString();
        }

        private static string RestoreImages(string content)
        {
            return ImageTokenRegex.Replace(content ?? string.Empty, match =>
            {
                string token = match.Groups[1].Value;
                int separator = token.IndexOf('/', token.IndexOf('/') + 1);
                if (separator <= 0 || separator == token.Length - 1)
                    return match.Value;

                string contentType = token.Substring(0, separator);
                if (!ImageMimeType.IsMatch(contentType)) return match.Value;
                string hex = token.Substring(separator + 1);
                if (hex.Length > MaximumEmbeddedImageBytes * 2)
                    throw new InvalidDataException("CRF 文件中的图片超过 8 MB，无法在此设备上导入。");

                byte[] bytes = HexToBytes(hex);
                return bytes == null || bytes.Length == 0
                    ? match.Value
                    : "data:" + contentType + ";base64," + Convert.ToBase64String(bytes);
            });
        }

        private static bool TryDecodeDataImageUri(string value, out string contentType, out byte[] bytes)
        {
            contentType = null;
            bytes = null;
            if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                return false;

            int comma = value.IndexOf(',');
            if (comma < 0)
                return false;

            string header = value.Substring(5, comma - 5);
            if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                return false;

            contentType = header.Substring(0, header.Length - ";base64".Length);
            if (!ImageMimeType.IsMatch(contentType)) return false;
            try
            {
                if (value.Length - comma - 1 > ((MaximumEmbeddedImageBytes + 2) / 3) * 4)
                    throw new InvalidDataException(UiText.T("图片超过 8 MB，无法导出到 CRF。"));
                bytes = Convert.FromBase64String(value.Substring(comma + 1));
                if (bytes.Length > MaximumEmbeddedImageBytes)
                    throw new InvalidDataException(UiText.T("图片超过 8 MB，无法导出到 CRF。"));
                return bytes.Length > 0;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch
            {
                contentType = null;
                return false;
            }
        }

        private static async Task<byte[]> ReadBytesAsync(StorageFile file)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > MaximumEmbeddedImageBytes)
                throw new InvalidDataException(UiText.T("图片超过 8 MB，无法在此设备上导出到 CRF。"));

            using (Stream input = await file.OpenStreamForReadAsync())
            using (var output = new MemoryStream())
            {
                var buffer = new byte[81920];
                while (true)
                {
                    int remaining = MaximumEmbeddedImageBytes + 1 - (int)output.Length;
                    int read = await input.ReadAsync(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (read == 0)
                        return output.ToArray();
                    if (output.Length + read > MaximumEmbeddedImageBytes)
                        throw new InvalidDataException(UiText.T("图片超过 8 MB，无法在此设备上导出到 CRF。"));
                    output.Write(buffer, 0, read);
                }
            }
        }

        private static string BytesToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes)
                builder.Append(value.ToString("X2"));
            return builder.ToString();
        }

        private static byte[] HexToBytes(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || (value.Length % 2) != 0)
                return null;

            var bytes = new byte[value.Length / 2];
            for (int index = 0; index < bytes.Length; index++)
            {
                int high = HexValue(value[index * 2]);
                int low = HexValue(value[index * 2 + 1]);
                if (high < 0 || low < 0)
                    return null;
                bytes[index] = (byte)((high << 4) | low);
            }
            return bytes;
        }

        private static int HexValue(char value)
        {
            if (value >= '0' && value <= '9') return value - '0';
            if (value >= 'A' && value <= 'F') return value - 'A' + 10;
            if (value >= 'a' && value <= 'f') return value - 'a' + 10;
            return -1;
        }
    }
}
