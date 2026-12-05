using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Windows.Storage;

namespace CX_RAI.Services
{
    /// <summary>
    /// 文档文本提取器：把 Word（docx）/Excel（xlsx）/PPT（pptx）/PDF 提取为纯文本，
    /// 供 AI 阅读分析。docx/xlsx/pptx 本质是 zip + XML（UWP 自带 ZipArchive 与
    /// XDocument 可直接解析）；PDF 做精简文本提取（flate 解压 + Tj/TJ 文本流解析，
    /// 中文 CID 字体可能无法提取，属已知限制）。
    /// </summary>
    public static class DocumentTextExtractor
    {
        private const int MaxTextLength = 30000;
        private const int MaxFileSize = 50 * 1024 * 1024;

        private static readonly XNamespace WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace DrawingNamespace = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace RelationshipsNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly Regex PdfTextRegex = new Regex(
            @"\(((?:[^()\\]|\\.)*)\)\s*Tj|\[((?:[^()\\]|\\.|\[|\])*)\]\s*TJ",
            RegexOptions.Compiled);

        public static bool IsSupportedDocument(string fileName)
        {
            switch (GetExtension(fileName))
            {
                case ".docx":
                case ".xlsx":
                case ".pptx":
                case ".pdf":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 提取文档文本。不支持的格式返回带「错误：」前缀的说明。
        /// </summary>
        public static async Task<string> ExtractTextAsync(StorageFile file)
        {
            try
            {
                string extension = GetExtension(file.Name);
                switch (extension)
                {
                    case ".docx":
                        using (Stream stream = await file.OpenStreamForReadAsync())
                            return TrimText(ExtractDocx(stream));
                    case ".xlsx":
                        using (Stream stream = await file.OpenStreamForReadAsync())
                            return TrimText(ExtractXlsx(stream));
                    case ".pptx":
                        using (Stream stream = await file.OpenStreamForReadAsync())
                            return TrimText(ExtractPptx(stream));
                    case ".pdf":
                        byte[] bytes = await ReadAllBytesAsync(file);
                        return TrimText(ExtractPdf(bytes));
                    default:
                        return UiText.T("错误：不支持该文档格式（仅支持 docx / xlsx / pptx / pdf）。");
                }
            }
            catch (Exception ex)
            {
                return UiText.T("读取文档失败: ") + ex.Message;
            }
        }

        private static string GetExtension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            int dot = fileName.LastIndexOf('.');
            return dot < 0 ? string.Empty : fileName.Substring(dot).ToLowerInvariant();
        }

        private static string TrimText(string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length > MaxTextLength)
                trimmed = trimmed.Substring(0, MaxTextLength) + UiText.T("\n\n[内容过长，已截断]");
            return trimmed;
        }

        // ── Word（docx）──────────────────────────────────────────────────────

        private static string ExtractDocx(Stream stream)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                ZipArchiveEntry documentEntry = zip.GetEntry("word/document.xml");
                if (documentEntry == null)
                    return UiText.T("(文档中未找到正文内容)");

                using (Stream entryStream = documentEntry.Open())
                {
                    XDocument document = XDocument.Load(entryStream);
                    var builder = new StringBuilder();

                    // 段落优先：每段一行；表格单元格内容以段落行出现
                    foreach (XElement paragraph in document.Descendants(XName.Get("p", WordNamespace.NamespaceName)))
                    {
                        string text = string.Concat(paragraph.Descendants(XName.Get("t", WordNamespace.NamespaceName)).Select(t => t.Value));
                        if (!string.IsNullOrWhiteSpace(text))
                            builder.AppendLine(text);
                    }
                    return builder.ToString();
                }
            }
        }

        // ── Excel（xlsx）─────────────────────────────────────────────────────

        private static string ExtractXlsx(Stream stream)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                // 共享字符串表
                var sharedStrings = new List<string>();
                ZipArchiveEntry sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
                if (sharedEntry != null)
                {
                    using (Stream entryStream = sharedEntry.Open())
                    {
                        XDocument sharedDocument = XDocument.Load(entryStream);
                        sharedStrings = sharedDocument.Root
                            .Elements(XName.Get("si", SpreadsheetNamespace.NamespaceName))
                            .Select(si => string.Concat(si.Descendants(XName.Get("t", SpreadsheetNamespace.NamespaceName)).Select(t => t.Value)))
                            .ToList();
                    }
                }

                // workbook.xml → sheet 名称与顺序；rels 映射 sheet 文件
                var sheetFiles = new List<string>();
                var sheetNames = new List<string>();
                ZipArchiveEntry workbookEntry = zip.GetEntry("xl/workbook.xml");
                if (workbookEntry != null)
                {
                    using (Stream entryStream = workbookEntry.Open())
                    {
                        XDocument workbookDocument = XDocument.Load(entryStream);
                        foreach (XElement sheet in workbookDocument.Root.Elements(XName.Get("sheet", SpreadsheetNamespace.NamespaceName)))
                        {
                            sheetNames.Add((string)sheet.Attribute("name") ?? "Sheet");
                            sheetFiles.Add(ResolveSheetTarget(zip, (string)sheet.Attribute(XName.Get("id", RelationshipsNamespace.NamespaceName))) ?? string.Empty);
                        }
                    }
                }

                if (sheetFiles.Count == 0)
                {
                    sheetFiles = zip.Entries
                        .Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => e.FullName, StringComparer.Ordinal)
                        .Select(e => e.FullName)
                        .ToList();
                    sheetNames = sheetFiles.Select(f => "Sheet").ToList();
                }

                var builder = new StringBuilder();
                for (int sheetIndex = 0; sheetIndex < sheetFiles.Count; sheetIndex++)
                {
                    if (string.IsNullOrEmpty(sheetFiles[sheetIndex]))
                        continue;
                    ZipArchiveEntry sheetEntry = zip.GetEntry(sheetFiles[sheetIndex]);
                    if (sheetEntry == null)
                        continue;

                    builder.AppendLine(UiText.T("【工作表：") + (sheetIndex < sheetNames.Count ? sheetNames[sheetIndex] : ("Sheet" + (sheetIndex + 1))) + "】");
                    using (Stream entryStream = sheetEntry.Open())
                    {
                        XDocument sheetDocument = XDocument.Load(entryStream);
                        XElement sheetData = sheetDocument.Root.Element(XName.Get("sheetData", SpreadsheetNamespace.NamespaceName));
                        if (sheetData == null)
                            continue;

                        foreach (XElement row in sheetData.Elements(XName.Get("row", SpreadsheetNamespace.NamespaceName)))
                        {
                            var cells = new List<string>();
                            foreach (XElement cell in row.Elements(XName.Get("c", SpreadsheetNamespace.NamespaceName)))
                            {
                                cells.Add(ResolveCellValue(cell, sharedStrings));
                            }
                            while (cells.Count > 0 && string.IsNullOrEmpty(cells[cells.Count - 1]))
                                cells.RemoveAt(cells.Count - 1);
                            if (cells.Count > 0)
                                builder.AppendLine(string.Join("\t", cells));
                        }
                    }
                }
                return builder.ToString();
            }
        }

        private static string ResolveSheetTarget(ZipArchive zip, string relationshipId)
        {
            if (string.IsNullOrEmpty(relationshipId))
                return null;
            ZipArchiveEntry relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
            if (relsEntry == null)
                return null;
            using (Stream entryStream = relsEntry.Open())
            {
                XDocument relsDocument = XDocument.Load(entryStream);
                XElement relationship = relsDocument.Root
                    .Elements()
                    .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), relationshipId, StringComparison.Ordinal));
                if (relationship == null)
                    return null;
                string target = (string)relationship.Attribute("Target");
                if (string.IsNullOrEmpty(target))
                    return null;
                target = target.Replace('/', '\\');
                if (target.StartsWith("worksheets\\", StringComparison.OrdinalIgnoreCase))
                    return "xl/" + target.Replace('\\', '/');
                return "xl/worksheets/" + target.Replace('\\', '/');
            }
        }

        private static string ResolveCellValue(XElement cell, List<string> sharedStrings)
        {
            string type = (string)cell.Attribute("t");
            if (string.Equals(type, "inlineStr", StringComparison.OrdinalIgnoreCase))
                return string.Concat(cell.Descendants(XName.Get("t", SpreadsheetNamespace.NamespaceName)).Select(t => t.Value));

            XElement valueElement = cell.Element(XName.Get("v", SpreadsheetNamespace.NamespaceName));
            string value = valueElement?.Value ?? string.Empty;

            if (string.Equals(type, "s", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int index))
            {
                return index >= 0 && index < sharedStrings.Count ? sharedStrings[index] : string.Empty;
            }
            return value;
        }

        // ── PowerPoint（pptx）────────────────────────────────────────────────

        private static string ExtractPptx(Stream stream)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var slideEntries = zip.Entries
                    .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.Ordinal)
                    .ToList();

                var builder = new StringBuilder();
                int pageNumber = 0;
                foreach (ZipArchiveEntry slideEntry in slideEntries)
                {
                    pageNumber++;
                    builder.AppendLine(UiText.T("【第 ") + pageNumber + UiText.T(" 页】"));
                    using (Stream entryStream = slideEntry.Open())
                    {
                        XDocument slideDocument = XDocument.Load(entryStream);
                        foreach (XElement paragraph in slideDocument.Descendants(XName.Get("p", DrawingNamespace.NamespaceName)))
                        {
                            string text = string.Concat(paragraph.Descendants(XName.Get("t", DrawingNamespace.NamespaceName)).Select(t => t.Value));
                            if (!string.IsNullOrWhiteSpace(text))
                                builder.AppendLine(text);
                        }
                    }
                }
                return builder.ToString();
            }
        }

        // ── PDF（精简文本提取）──────────────────────────────────────────────

        private static string ExtractPdf(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return UiText.T("(PDF 内容为空)");

            var builder = new StringBuilder();

            // 定位流对象并解压（flate 流通常以 0x78 开头的 zlib 头）
            string raw = Latin1ToString(bytes);
            int searchFrom = 0;
            int guard = 0;
            while (guard++ < 2000)
            {
                int streamIndex = raw.IndexOf("stream", searchFrom, StringComparison.Ordinal);
                if (streamIndex < 0)
                    break;
                int newlineIndex = raw.IndexOf('\n', streamIndex);
                if (newlineIndex < 0)
                    break;
                int dataStart = newlineIndex + 1;
                int endIndex = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (endIndex < 0)
                    break;
                searchFrom = endIndex + 9;

                int length = endIndex - dataStart;
                if (length <= 0)
                    continue;

                byte[] streamBytes = new byte[length];
                Array.Copy(bytes, dataStart, streamBytes, 0, length);
                TrimTrailingWhitespace(ref streamBytes);

                byte[] inflated = TryInflate(streamBytes);
                if (inflated != null)
                    builder.Append(ExtractPdfText(Latin1ToString(inflated)));
            }

            // 未压缩的文本流
            builder.Append(ExtractPdfText(raw));

            string result = builder.ToString();
            if (string.IsNullOrWhiteSpace(result))
                return UiText.T("(未能从 PDF 中提取文本：可能是扫描件或使用了不支持的中文字体编码)");
            return result;
        }

        private static void TrimTrailingWhitespace(ref byte[] data)
        {
            int end = data.Length;
            while (end > 0 && (data[end - 1] == 10 || data[end - 1] == 13 || data[end - 1] == 32))
                end--;
            if (end != data.Length)
            {
                var trimmed = new byte[end];
                Array.Copy(data, trimmed, end);
                data = trimmed;
            }
        }

        private static byte[] TryInflate(byte[] data)
        {
            if (data == null || data.Length < 2)
                return null;
            try
            {
                using (var input = new MemoryStream(data))
                {
                    if (data[0] == 0x78)
                    {
                        input.ReadByte();
                        input.ReadByte();
                    }
                    using (var inflater = new DeflateStream(input, CompressionMode.Decompress))
                    using (var output = new MemoryStream())
                    {
                        inflater.CopyTo(output);
                        return output.ToArray();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>字节 → 字符串的 1:1 映射（等效 ISO-8859-1，UWP 无 Encoding.Latin1）。</summary>
        private static string Latin1ToString(byte[] bytes)
        {
            var chars = new char[bytes.Length];
            for (int index = 0; index < bytes.Length; index++)
                chars[index] = (char)bytes[index];
            return new string(chars);
        }

        private static string ExtractPdfText(string streamText)
        {
            if (string.IsNullOrEmpty(streamText))
                return string.Empty;
            var builder = new StringBuilder();
            foreach (Match match in PdfTextRegex.Matches(streamText))
            {
                string captured = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                builder.Append(DecodePdfString(captured));
            }
            return builder.ToString();
        }

        private static string DecodePdfString(string captured)
        {
            var builder = new StringBuilder(captured.Length);
            for (int index = 0; index < captured.Length; index++)
            {
                char c = captured[index];
                if (c == '\\' && index + 1 < captured.Length)
                {
                    char escaped = captured[++index];
                    switch (escaped)
                    {
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case '(': builder.Append('('); break;
                        case ')': builder.Append(')'); break;
                        case '\\': builder.Append('\\'); break;
                        default:
                            if (escaped >= '0' && escaped <= '7' && index + 2 < captured.Length &&
                                captured[index + 1] >= '0' && captured[index + 1] <= '7' &&
                                captured[index + 2] >= '0' && captured[index + 2] <= '7')
                            {
                                int octal = (escaped - '0') * 64 + (captured[index + 1] - '0') * 8 + (captured[index + 2] - '0');
                                builder.Append((char)octal);
                                index += 2;
                            }
                            else
                            {
                                builder.Append(escaped);
                            }
                            break;
                    }
                }
                else
                {
                    builder.Append(c);
                }
            }
            return builder.ToString();
        }

        private static async Task<byte[]> ReadAllBytesAsync(StorageFile file)
        {
            using (Stream stream = await file.OpenStreamForReadAsync())
            {
                if (stream.Length > MaxFileSize)
                    throw new InvalidDataException(UiText.T("文档过大（超过 50 MB），无法解析。"));
                using (var memory = new MemoryStream())
                {
                    await stream.CopyToAsync(memory);
                    return memory.ToArray();
                }
            }
        }
    }
}
