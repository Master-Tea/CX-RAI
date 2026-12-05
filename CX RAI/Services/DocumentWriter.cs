using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;

namespace CX_RAI.Services
{
    /// <summary>
    /// Office 文档生成器：把约定格式的文本内容生成为 docx / xlsx / pptx 文件。
    ///
    /// 内容格式约定（与 write_document 工具描述保持一致）：
    ///   docx：Markdown 风格 —— "# 标题"（# 到 ##### 五级）、"- 列表项"、"**粗体**"、"*斜体*"、
    ///         空行分段；以 | 开头的连续行为表格（首行为表头，|---| 分隔行可省略）；
    ///         "#smartart: 流程" 后跟 "- 节点" 列表生成编号流程段落
    ///   xlsx：每行一个数据行、单元格用 Tab 分隔；独立一行 "### 工作表名" 开始新工作表；
    ///         首行自动为表头样式（加粗+填充）；单元格以 "=" 开头为公式；"**值**" 单元格加粗
    ///   pptx：每页之间用独立一行 "---" 分隔，每页第一行为标题、其余为正文；
    ///         首行 "#theme: 名称" 指定主题（office/blue/green/purple/red/orange/dark）；
    ///         "!img:相对路径" 行在页中插入工作目录图片；"#smartart: 流程" 后跟节点生成图形列表
    /// </summary>
    public static class DocumentWriter
    {
        private const string PackageRelationshipsContentType = "application/vnd.openxmlformats-package.relationships+xml";
        private const string OfficeDocumentRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";

        /// <summary>
        /// 生成文档并写入工作目录。返回结果摘要；不支持或失败返回带「错误：」前缀的文本。
        /// </summary>
        public static async Task<string> WriteAsync(StorageFolder folder, string fileName, string content, StorageFolder destination = null)
        {
            string extension = GetExtension(fileName);
            byte[] bytes;
            string summary;
            switch (extension)
            {
                case ".docx":
                    bytes = await BuildDocxAsync(folder, content);
                    summary = "已写入 Word 文档 " + fileName + "（" + CountParagraphs(content) + " 段）";
                    break;
                case ".xlsx":
                    bytes = BuildXlsx(content);
                    summary = "已写入 Excel 表格 " + fileName + "（" + CountRows(content) + " 行数据）";
                    break;
                case ".pptx":
                    bytes = await BuildPptxAsync(folder, content);
                    summary = "已写入 PowerPoint 演示 " + fileName + "（" + CountSlides(content) + " 页）";
                    break;
                default:
                    return "错误：不支持的文档格式（仅支持 docx / xlsx / pptx）。纯文本请使用 write_file。";
            }

            StorageFile file = await (destination ?? folder).CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
            using (Stream output = await file.OpenStreamForWriteAsync())
            {
                await output.WriteAsync(bytes, 0, bytes.Length);
                await output.FlushAsync();
            }
            return summary;
        }

        private static string GetExtension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            int dot = fileName.LastIndexOf('.');
            return dot < 0 ? string.Empty : fileName.Substring(dot).ToLowerInvariant();
        }

        // ════════════════════════════════════════════════════════════════════
        // Word（docx）
        // ════════════════════════════════════════════════════════════════════

        private static async Task<byte[]> BuildDocxAsync(StorageFolder folder, string content)
        {
            // 第一遍：收集 !img: 图片行（按出现顺序）
            var imagePaths = new List<string>();
            foreach (string rawLine in SplitLines(content))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("!img:", StringComparison.OrdinalIgnoreCase))
                {
                    string imagePath = line.Substring(5).Trim();
                    if (imagePath.Length > 0)
                        imagePaths.Add(imagePath);
                }
            }

            // 读取图片尺寸
            var images = new List<DocxImage>();
            foreach (string imagePath in imagePaths)
            {
                StorageFile imageFile = await ResolveImageFileAsync(folder, imagePath);
                if (imageFile == null)
                    continue;
                try
                {
                    using (IRandomAccessStream imageStream = await imageFile.OpenAsync(FileAccessMode.Read))
                    {
                        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(imageStream);
                        images.Add(new DocxImage { Path = imagePath, PixelWidth = decoder.PixelWidth, PixelHeight = decoder.PixelHeight });
                    }
                }
                catch
                {
                }
            }

            // 第二遍：构建 body（!img: 行输出图片段落）
            var body = new StringBuilder();
            int imageIndex = 0;
            var lines = SplitLines(content);
            int index = 0;
            while (index < lines.Length)
            {
                string line = lines[index].Trim();
                if (line.Length == 0)
                {
                    index++;
                    continue;
                }

                if (line.StartsWith("!img:", StringComparison.OrdinalIgnoreCase))
                {
                    if (imageIndex < images.Count)
                    {
                        DocxImage image = images[imageIndex];
                        if (image.PixelWidth > 0 && image.PixelHeight > 0)
                        {
                            long widthEmu = (long)image.PixelWidth * 9525;
                            long heightEmu = (long)image.PixelHeight * 9525;
                            const long maxWidthEmu = 5029200;
                            const long maxHeightEmu = 6400800;
                            if (widthEmu > maxWidthEmu)
                            {
                                heightEmu = heightEmu * maxWidthEmu / widthEmu;
                                widthEmu = maxWidthEmu;
                            }
                            if (heightEmu > maxHeightEmu)
                            {
                                widthEmu = widthEmu * maxHeightEmu / heightEmu;
                                heightEmu = maxHeightEmu;
                            }
                            body.Append(BuildDocxImageParagraph(widthEmu, heightEmu, "rIdImg" + (imageIndex + 1), imageIndex + 1));
                        }
                    }
                    imageIndex++;
                    index++;
                    continue;
                }

                // SmartArt 流程：节点列表 → 编号段落
                if (line.StartsWith("#smartart:", StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                    var nodes = new List<string>();
                    while (index < lines.Length)
                    {
                        string node = lines[index].Trim();
                        if (node.Length == 0)
                            break;
                        if (node.StartsWith("- ", StringComparison.Ordinal) || node.StartsWith("* ", StringComparison.Ordinal))
                            nodes.Add(node.Substring(2).Trim());
                        else
                            break;
                        index++;
                    }
                    for (int n = 0; n < nodes.Count; n++)
                        body.Append(BuildParagraph((n + 1) + ". " + nodes[n]));
                    continue;
                }

                // 表格：以 | 开头的连续行
                if (line.StartsWith("|", StringComparison.Ordinal))
                {
                    var rows = new List<string[]>();
                    while (index < lines.Length && lines[index].Trim().StartsWith("|"))
                    {
                        string rowLine = lines[index].Trim();
                        if (!IsTableSeparatorRow(rowLine))
                            rows.Add(ParseTableRow(rowLine));
                        index++;
                    }
                    if (rows.Count > 0)
                        body.Append(BuildTable(rows));
                    continue;
                }

                body.Append(BuildParagraph(line));
                index++;
            }

            string documentXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"" +
                " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"" +
                " xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"" +
                " xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"" +
                " xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                "<w:body>" + body +
                "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
                "<w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr>" +
                "</w:body></w:document>";

            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["word/document.xml"] = Encoding.UTF8.GetBytes(documentXml),
                ["_rels/.rels"] = Encoding.UTF8.GetBytes(
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"" + OfficeDocumentRelationshipType + "\" Target=\"word/document.xml\"/>" +
                    "</Relationships>")
            };

            var contentTypesBuilder = new StringBuilder();
            contentTypesBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            contentTypesBuilder.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            contentTypesBuilder.Append("<Default Extension=\"rels\" ContentType=\"" + PackageRelationshipsContentType + "\"/>");
            contentTypesBuilder.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            contentTypesBuilder.Append("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>");
            if (images.Count > 0)
            {
                var relsBuilder = new StringBuilder();
                relsBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                relsBuilder.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                var seenExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < images.Count; i++)
                {
                    DocxImage image = images[i];
                    string extension = GetExtension(image.Path);
                    string mediaExtension = extension == ".jpeg" ? "jpeg" : extension.TrimStart('.');
                    string mediaName = "image" + (i + 1) + "." + mediaExtension;
                    relsBuilder.Append("<Relationship Id=\"rIdImg" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/" + mediaName + "\"/>");

                    StorageFile imageFile = await ResolveImageFileAsync(folder, image.Path);
                    if (imageFile != null)
                    {
                        using (Stream stream = await imageFile.OpenStreamForReadAsync())
                        using (var memory = new MemoryStream())
                        {
                            await stream.CopyToAsync(memory);
                            files["word/media/" + mediaName] = memory.ToArray();
                        }
                    }
                    string mime = "image/" + (mediaExtension == "jpg" ? "jpeg" : mediaExtension);
                    if (!seenExtensions.Contains(mediaExtension))
                    {
                        seenExtensions.Add(mediaExtension);
                        contentTypesBuilder.Append("<Default Extension=\"" + mediaExtension + "\" ContentType=\"" + mime + "\"/>");
                    }
                }
                relsBuilder.Append("</Relationships>");
                files["word/_rels/document.xml.rels"] = Encoding.UTF8.GetBytes(relsBuilder.ToString());
            }
            contentTypesBuilder.Append("</Types>");
            files["[Content_Types].xml"] = Encoding.UTF8.GetBytes(contentTypesBuilder.ToString());

            return BuildZipBytes(files);
        }

        private static string BuildDocxImageParagraph(long widthEmu, long heightEmu, string rid, int docPrId)
        {
            var sb = new StringBuilder();
            sb.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing>");
            sb.Append("<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">");
            sb.Append("<wp:extent cx=\"" + widthEmu + "\" cy=\"" + heightEmu + "\"/>");
            sb.Append("<wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>");
            sb.Append("<wp:docPr id=\"" + docPrId + "\" name=\"Picture " + docPrId + "\"/>");
            sb.Append("<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>");
            sb.Append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">");
            sb.Append("<pic:pic><pic:nvPicPr><pic:cNvPr id=\"" + docPrId + "\" name=\"Picture " + docPrId + "\"/><pic:cNvPicPr/></pic:nvPicPr>");
            sb.Append("<pic:blipFill><a:blip r:embed=\"" + rid + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>");
            sb.Append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + widthEmu + "\" cy=\"" + heightEmu + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>");
            sb.Append("</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
            return sb.ToString();
        }

        private sealed class DocxImage
        {
            public string Path;
            public uint PixelWidth;
            public uint PixelHeight;
        }

        private static string BuildParagraph(string line)
        {
            string text;
            string runProperties = string.Empty;

            int headingLevel = CountHeadingLevel(line);
            if (headingLevel > 0)
            {
                text = StripHeadingPrefix(line);
                int size = new[] { 36, 32, 28, 24, 22, 20 }[headingLevel - 1];
                runProperties = "<w:b/><w:sz w:val=\"" + size + "\"/>";
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                text = "• " + line.Substring(2);
            }
            else
            {
                text = line;
            }

            var runs = new StringBuilder();
            runs.Append(BuildInlineRuns(text, runProperties));
            return "<w:p>" + runs + "</w:p>";
        }

        /// <summary>统计行首 Markdown 标题级数（1-6），不带空格（####标题）与带空格（#### 标题）均可识别。</summary>
        private static int CountHeadingLevel(string line)
        {
            int count = 0;
            while (count < line.Length && count < 6 && line[count] == '#')
                count++;
            if (count == 0)
                return 0;
            string rest = line.Substring(count).TrimStart(' ', '\t');
            if (rest.Length == 0)
                return 0;
            return count;
        }

        private static string StripHeadingPrefix(string line)
        {
            int count = CountHeadingLevel(line);
            if (count == 0)
                return line;
            return line.Substring(count).TrimStart(' ', '\t');
        }

        // ── docx 表格 ────────────────────────────────────────────────────────

        private static bool IsTableSeparatorRow(string line)
        {
            // Markdown 分隔行：| --- | :---: | 等
            string middle = line.Trim('|').Trim();
            if (middle.Length == 0)
                return false;
            foreach (string cell in middle.Split('|'))
            {
                string trimmed = cell.Trim();
                if (trimmed.Length == 0)
                    continue;
                bool valid = trimmed.Length > 0 && trimmed.All(c => c == '-' || c == ':' || c == ' ');
                if (!valid)
                    return false;
            }
            return true;
        }

        private static string[] ParseTableRow(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("|", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith("|", StringComparison.Ordinal))
                trimmed = trimmed.Substring(0, trimmed.Length - 1);
            return trimmed.Split('|').Select(cell => cell.Trim()).ToArray();
        }

        private static string BuildTable(List<string[]> rows)
        {
            int columnCount = rows.Max(row => row.Length);
            if (columnCount <= 0)
                return string.Empty;

            int cellWidth = Math.Max(900, 9360 / columnCount);
            var builder = new StringBuilder();
            builder.Append("<w:tbl>");
            builder.Append("<w:tblPr><w:tblW w:w=\"9360\" w:type=\"dxa\"/>");
            builder.Append("<w:tblBorders>");
            foreach (string edge in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
                builder.Append("<w:" + edge + " w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"8EAADB\"/>");
            builder.Append("</w:tblBorders></w:tblPr>");
            builder.Append("<w:tblGrid>");
            for (int c = 0; c < columnCount; c++)
                builder.Append("<w:gridCol w:w=\"" + cellWidth + "\"/>");
            builder.Append("</w:tblGrid>");

            for (int r = 0; r < rows.Count; r++)
            {
                string[] cells = rows[r];
                builder.Append("<w:tr>");
                for (int c = 0; c < columnCount; c++)
                {
                    string value = c < cells.Length ? cells[c] : string.Empty;
                    bool isHeader = r == 0;
                    builder.Append("<w:tc><w:tcPr><w:tcW w:w=\"" + cellWidth + "\" w:type=\"dxa\"/></w:tcPr>");
                    builder.Append("<w:p><w:r>");
                    if (isHeader)
                        builder.Append("<w:rPr><w:b/></w:rPr>");
                    builder.Append("<w:t xml:space=\"preserve\">" + EscapeXml(value) + "</w:t></w:r></w:p></w:tc>");
                }
                builder.Append("</w:tr>");
            }
            builder.Append("</w:tbl>");
            return builder.ToString();
        }

        private static string BuildInlineRuns(string text, string baseRunProperties)
        {
            var builder = new StringBuilder();
            int index = 0;
            bool bold = false;
            bool italic = false;
            var buffer = new StringBuilder();

            while (index < text.Length)
            {
                if (text[index] == '*' && index + 1 < text.Length && text[index + 1] == '*')
                {
                    FlushInlineRun(builder, buffer, baseRunProperties, bold, italic);
                    bold = !bold;
                    index += 2;
                    continue;
                }
                if (text[index] == '*' && !bold)
                {
                    FlushInlineRun(builder, buffer, baseRunProperties, bold, italic);
                    italic = !italic;
                    index += 1;
                    continue;
                }
                buffer.Append(text[index]);
                index++;
            }
            FlushInlineRun(builder, buffer, baseRunProperties, bold, italic);
            return builder.ToString();
        }

        private static void FlushInlineRun(StringBuilder builder, StringBuilder buffer, string baseRunProperties, bool bold, bool italic)
        {
            if (buffer.Length == 0)
                return;
            string properties = baseRunProperties;
            if (bold)
                properties += "<w:b/>";
            if (italic)
                properties += "<w:i/>";
            string run = "<w:r>";
            if (properties.Length > 0)
                run += "<w:rPr>" + properties + "</w:rPr>";
            run += "<w:t xml:space=\"preserve\">" + EscapeXml(buffer.ToString()) + "</w:t></w:r>";
            builder.Append(run);
            buffer.Clear();
        }

        // ════════════════════════════════════════════════════════════════════
        // Excel（xlsx）
        // ════════════════════════════════════════════════════════════════════

        private static byte[] BuildXlsx(string content)
        {
            var sheets = ParseXlsxSheets(content);
            if (sheets.Count == 0)
                sheets.Add(new List<string>());

            var files = new Dictionary<string, string>();

            var contentTypesBuilder = new StringBuilder();
            contentTypesBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            contentTypesBuilder.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            contentTypesBuilder.Append("<Default Extension=\"rels\" ContentType=\"" + PackageRelationshipsContentType + "\"/>");
            contentTypesBuilder.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            contentTypesBuilder.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            contentTypesBuilder.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int sheetIndex = 0; sheetIndex < sheets.Count; sheetIndex++)
            {
                contentTypesBuilder.Append("<Override PartName=\"/xl/worksheets/sheet" + (sheetIndex + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            }
            contentTypesBuilder.Append("</Types>");
            files["[Content_Types].xml"] = contentTypesBuilder.ToString();

            files["_rels/.rels"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"" + OfficeDocumentRelationshipType + "\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>";

            var workbookBuilder = new StringBuilder();
            workbookBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            workbookBuilder.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
            for (int sheetIndex = 0; sheetIndex < sheets.Count; sheetIndex++)
            {
                string sheetName = "Sheet" + (sheetIndex + 1);
                workbookBuilder.Append("<sheet name=\"" + EscapeXml(sheetName) + "\" sheetId=\"" + (sheetIndex + 1) + "\" r:id=\"rId" + (sheetIndex + 1) + "\"/>");
            }
            workbookBuilder.Append("</sheets></workbook>");
            files["xl/workbook.xml"] = workbookBuilder.ToString();

            var workbookRelsBuilder = new StringBuilder();
            workbookRelsBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            workbookRelsBuilder.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int sheetIndex = 0; sheetIndex < sheets.Count; sheetIndex++)
            {
                workbookRelsBuilder.Append("<Relationship Id=\"rId" + (sheetIndex + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + (sheetIndex + 1) + ".xml\"/>");
            }
            workbookRelsBuilder.Append("<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            workbookRelsBuilder.Append("</Relationships>");
            files["xl/_rels/workbook.xml.rels"] = workbookRelsBuilder.ToString();

            // 单元格样式：0 默认、1 表头（加粗+浅蓝填充）、2 加粗
            files["xl/styles.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<fonts count=\"2\"><font><sz val=\"11\"/></font><font><b/><sz val=\"11\"/></font></fonts>" +
                "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFD9E2F3\"/></patternFill></fill></fills>" +
                "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"3\">" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
                "</cellXfs>" +
                "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
                "</styleSheet>";

            for (int sheetIndex = 0; sheetIndex < sheets.Count; sheetIndex++)
            {
                var worksheetBuilder = new StringBuilder();
                worksheetBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                worksheetBuilder.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
                int rowNumber = 0;
                foreach (string rowLine in sheets[sheetIndex])
                {
                    if (string.IsNullOrWhiteSpace(rowLine))
                        continue;
                    rowNumber++;
                    string[] cells = rowLine.Split('\t');
                    worksheetBuilder.Append("<row r=\"" + rowNumber + "\">");
                    for (int columnIndex = 0; columnIndex < cells.Length; columnIndex++)
                    {
                        string value = cells[columnIndex].Trim();
                        if (value.Length == 0)
                            continue;
                        bool isHeader = rowNumber == 1;
                        bool isBold = value.StartsWith("**", StringComparison.Ordinal) && value.EndsWith("**", StringComparison.Ordinal);
                        if (isBold)
                            value = value.Substring(2, value.Length - 4).Trim();
                        int styleIndex = isHeader ? 1 : (isBold ? 2 : 0);
                        string styleAttr = styleIndex > 0 ? " s=\"" + styleIndex + "\"" : string.Empty;
                        string reference = GetColumnName(columnIndex) + rowNumber;

                        // 公式：以 = 开头（非 == 转义）
                        if (value.StartsWith("=", StringComparison.Ordinal) && !value.StartsWith("==", StringComparison.Ordinal))
                        {
                            worksheetBuilder.Append("<c r=\"" + reference + "\" t=\"str\"><f>" + EscapeXml(value.Substring(1)) + "</f></c>");
                            continue;
                        }
                        // 数值：纯数字写为数值类型（t 省略 + <v>），图表 numRef 才能读到；
                        // 前导零（如 010）保持文本，避免丢失格式
                        if (TryParseNumber(value, out string numberText))
                        {
                            worksheetBuilder.Append("<c r=\"" + reference + "\"" + styleAttr + "><v>" + numberText + "</v></c>");
                            continue;
                        }
                        worksheetBuilder.Append("<c r=\"" + reference + "\"" + styleAttr + " t=\"inlineStr\"><is><t xml:space=\"preserve\">" + EscapeXml(value) + "</t></is></c>");
                    }
                    worksheetBuilder.Append("</row>");
                }
                worksheetBuilder.Append("</sheetData></worksheet>");
                files["xl/worksheets/sheet" + (sheetIndex + 1) + ".xml"] = worksheetBuilder.ToString();
            }

            return BuildZip(files);
        }

        private static List<List<string>> ParseXlsxSheets(string content)
        {
            var sheets = new List<List<string>>();
            List<string> current = null;
            foreach (string rawLine in SplitLines(content))
            {
                string line = rawLine.TrimEnd();
                if (line.TrimStart().StartsWith("### ", StringComparison.Ordinal))
                {
                    current = new List<string>();
                    sheets.Add(current);
                    continue;
                }
                if (current == null)
                {
                    current = new List<string>();
                    sheets.Add(current);
                }
                current.Add(line);
            }
            return sheets;
        }

        private static string GetColumnName(int index)
        {
            var builder = new StringBuilder();
            index++;
            while (index > 0)
            {
                index--;
                builder.Insert(0, (char)('A' + index % 26));
                index /= 26;
            }
            return builder.ToString();
        }

        // ════════════════════════════════════════════════════════════════════
        // PowerPoint（pptx）
        // ════════════════════════════════════════════════════════════════════

        /// <summary>
        /// 基于内嵌的 Office 标准骨架构建 pptx：骨架提供 master / layout / theme /
        /// docProps 等完整部件（PowerPoint 对裁剪骨架会拒绝打开），这里只动态
        /// 追加幻灯片并改写 presentation / rels / content types。
        /// 支持：#theme: 主题色、!img: 图片、#smartart: 图形节点、艺术字标题。
        /// </summary>
        private static async Task<byte[]> BuildPptxAsync(StorageFolder folder, string content)
        {
            string themeName = "office";
            foreach (string rawLine in SplitLines(content))
            {
                string line = rawLine.Trim();
                if (line.Length == 0)
                    continue;
                if (line.StartsWith("#theme:", StringComparison.OrdinalIgnoreCase))
                {
                    themeName = line.Substring(7).Trim().ToLowerInvariant();
                    if (!ThemeColors.ContainsKey(themeName))
                        themeName = "office";
                }
                break;
            }

            var slides = ParsePptxSlides(content);
            if (slides.Count == 0)
                slides.Add(new SlideContent { Title = "演示文稿" });

            byte[] skeleton = LoadPptxSkeleton();
            if (skeleton == null)
                throw new InvalidDataException("缺少演示文稿模板资源。");

            using (var skeletonStream = new MemoryStream(skeleton))
            using (var skeletonZip = new ZipArchive(skeletonStream, ZipArchiveMode.Read))
            {
                // 骨架条目名归一化为正斜杠：Windows 下打包工具可能生成反斜杠
                // 条目名，与 OOXML 规范的正斜杠冲突会形成同名双条目导致打不开
                var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in skeletonZip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    using (Stream stream = entry.Open())
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        entries[name] = memory.ToArray();
                    }
                }

                // 应用主题色（替换 theme1.xml 的 clrScheme）
                if (themeName != "office" && entries.ContainsKey("ppt/theme/theme1.xml"))
                    entries["ppt/theme/theme1.xml"] = ApplyThemeColors(entries["ppt/theme/theme1.xml"], ThemeColors[themeName]);

                var extra = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                int nextShapeId = 4;
                int nextMediaIndex = 1;
                string[] accentColors = themeName != "office" && ThemeColors.ContainsKey(themeName) ? ThemeColors[themeName] : null;
                string accent1 = accentColors != null ? accentColors[2] : "4472C4";

                for (int slideIndex = 0; slideIndex < slides.Count; slideIndex++)
                {
                    SlideContent slide = slides[slideIndex];
                    int shapeIdBase = nextShapeId;
                    nextShapeId += 2 + slide.SmartArtNodes.Count + slide.Images.Count;

                    // 读取图片尺寸
                    var imageInfos = new List<ImageInfo>();
                    foreach (string imagePath in slide.Images)
                    {
                        StorageFile imageFile = await ResolveImageFileAsync(folder, imagePath);
                        if (imageFile == null)
                            continue;
                        try
                        {
                            using (IRandomAccessStream imageStream = await imageFile.OpenAsync(FileAccessMode.Read))
                            {
                                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(imageStream);
                                imageInfos.Add(new ImageInfo
                                {
                                    Path = imagePath,
                                    PixelWidth = decoder.PixelWidth,
                                    PixelHeight = decoder.PixelHeight
                                });
                            }
                        }
                        catch
                        {
                        }
                    }

                    string slideXml = BuildSlideXml(slide, shapeIdBase, accent1, imageInfos);
                    extra["ppt/slides/slide" + (slideIndex + 1) + ".xml"] = Encoding.UTF8.GetBytes(slideXml);

                    // slide rels：layout 关系 + 图片关系 + media 文件
                    var slideRels = new StringBuilder();
                    slideRels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    slideRels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                    slideRels.Append("<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/>");
                    int relIndex = 2;
                    foreach (ImageInfo info in imageInfos)
                    {
                        string extension = GetExtension(info.Path);
                        string mediaExtension = extension == ".jpeg" ? "jpeg" : extension.TrimStart('.');
                        string mediaName = "image" + nextMediaIndex + "." + mediaExtension;
                        nextMediaIndex++;
                        slideRels.Append("<Relationship Id=\"rId" + relIndex + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"../media/" + mediaName + "\"/>");
                        info.RelationshipId = "rId" + relIndex;
                        info.MediaName = mediaName;
                        relIndex++;

                        StorageFile imageFile = await ResolveImageFileAsync(folder, info.Path);
                        if (imageFile != null)
                        {
                            using (Stream stream = await imageFile.OpenStreamForReadAsync())
                            using (var memory = new MemoryStream())
                            {
                                await stream.CopyToAsync(memory);
                                entries["ppt/media/" + mediaName] = memory.ToArray();
                            }
                        }
                    }
                    slideRels.Append("</Relationships>");
                    extra["ppt/slides/_rels/slide" + (slideIndex + 1) + ".xml.rels"] = Encoding.UTF8.GetBytes(slideRels.ToString());
                }

                // presentation.xml：插入 sldIdLst
                string presentation = GetEntryText(entries, "ppt/presentation.xml");
                var sldIds = new StringBuilder();
                for (int slideIndex = 0; slideIndex < slides.Count; slideIndex++)
                    sldIds.Append("<p:sldId id=\"" + (256 + slideIndex) + "\" r:id=\"rIdSlide" + (slideIndex + 1) + "\"/>");
                if (presentation.IndexOf("<p:sldIdLst", StringComparison.Ordinal) >= 0)
                {
                    presentation = presentation.Replace("<p:sldIdLst>", "<p:sldIdLst>" + sldIds);
                    presentation = presentation.Replace("<p:sldIdLst/>", "<p:sldIdLst>" + sldIds + "</p:sldIdLst>");
                }
                else
                {
                    presentation = presentation.Replace("</p:sldMasterIdLst>", "</p:sldMasterIdLst><p:sldIdLst>" + sldIds + "</p:sldIdLst>");
                }
                extra["ppt/presentation.xml"] = Encoding.UTF8.GetBytes(presentation);

                // presentation rels：追加幻灯片关系
                string presentationRels = GetEntryText(entries, "ppt/_rels/presentation.xml.rels");
                var relsBuilder = new StringBuilder();
                for (int slideIndex = 0; slideIndex < slides.Count; slideIndex++)
                {
                    relsBuilder.Append("<Relationship Id=\"rIdSlide" + (slideIndex + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide" + (slideIndex + 1) + ".xml\"/>");
                }
                presentationRels = presentationRels.Replace("</Relationships>", relsBuilder.ToString() + "</Relationships>");
                extra["ppt/_rels/presentation.xml.rels"] = Encoding.UTF8.GetBytes(presentationRels);

                // content types：追加幻灯片 Override + 图片 Default
                string contentTypes = GetEntryText(entries, "[Content_Types].xml");
                var overrides = new StringBuilder();
                for (int slideIndex = 0; slideIndex < slides.Count; slideIndex++)
                {
                    overrides.Append("<Override PartName=\"/ppt/slides/slide" + (slideIndex + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>");
                }
                contentTypes = contentTypes.Replace("</Types>", overrides.ToString() + "</Types>");
                foreach (string extension in new[] { "png", "jpg", "jpeg", "gif", "bmp" })
                {
                    string decl = "<Default Extension=\"" + extension + "\" ContentType=\"image/" + (extension == "jpg" ? "jpeg" : extension) + "\"/>";
                    if (contentTypes.IndexOf("Extension=\"" + extension + "\"", StringComparison.OrdinalIgnoreCase) < 0)
                        contentTypes = contentTypes.Replace("</Types>", decl + "</Types>");
                }
                extra["[Content_Types].xml"] = Encoding.UTF8.GetBytes(contentTypes);

                // 合并并写出（[Content_Types].xml 保持第一位）
                foreach (var pair in extra)
                    entries[pair.Key] = pair.Value;
                byte[] contentTypesBytes = entries["[Content_Types].xml"];
                entries.Remove("[Content_Types].xml");

                using (var memory = new MemoryStream())
                {
                    using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                    {
                        ZipArchiveEntry firstEntry = zip.CreateEntry("[Content_Types].xml", CompressionLevel.Optimal);
                        using (Stream stream = firstEntry.Open())
                            stream.Write(contentTypesBytes, 0, contentTypesBytes.Length);
                        foreach (var pair in entries)
                        {
                            ZipArchiveEntry entry = zip.CreateEntry(pair.Key, CompressionLevel.Optimal);
                            using (Stream stream = entry.Open())
                                stream.Write(pair.Value, 0, pair.Value.Length);
                        }
                    }
                    return memory.ToArray();
                }
            }
        }

        private static async Task<StorageFile> ResolveImageFileAsync(StorageFolder folder, string relativePath)
        {
            if (folder == null || string.IsNullOrWhiteSpace(relativePath))
                return null;
            try
            {
                return await folder.GetFileAsync(relativePath.Replace('\\', '/'));
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ApplyThemeColors(byte[] themeBytes, string[] colors)
        {
            try
            {
                XDocument document;
                using (var memory = new MemoryStream(themeBytes))
                    document = XDocument.Load(memory);
                XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
                XElement clrScheme = document.Descendants(a + "clrScheme").FirstOrDefault();
                if (clrScheme == null)
                    return themeBytes;

                // 顺序：dk2, lt2, accent1..accent6
                string[] elementNames = { "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6" };
                for (int i = 0; i < elementNames.Length && i < colors.Length; i++)
                {
                    XElement element = clrScheme.Element(a + elementNames[i]);
                    XElement srgb = element?.Element(a + "srgbClr");
                    if (srgb != null)
                        srgb.SetAttributeValue("val", colors[i]);
                }
                using (var memory = new MemoryStream())
                {
                    document.Save(memory);
                    return memory.ToArray();
                }
            }
            catch
            {
                return themeBytes;
            }
        }

        // dk2, lt2, accent1..6（主题色板）
        private static readonly Dictionary<string, string[]> ThemeColors = new Dictionary<string, string[]>
        {
            ["blue"] = new[] { "1F4E79", "D6E4F0", "2E75B6", "9DC3E6", "4472C4", "8EAADB", "BDD7EE", "2F5496" },
            ["green"] = new[] { "375623", "E2EFDA", "70AD47", "A9D18E", "548235", "C5E0B4", "9BBB59", "375623" },
            ["purple"] = new[] { "5B2C6F", "E6DCEF", "7030A0", "B4A7D6", "8452B0", "CCC0DA", "E0D7EE", "5B2C6F" },
            ["red"] = new[] { "833C00", "FBE5D6", "C55A11", "F4B183", "ED7D31", "F8CBAD", "BF8F00", "833C00" },
            ["orange"] = new[] { "833C00", "FBE5D6", "ED7D31", "F8CBAD", "C55A11", "F4B183", "FCE4D6", "833C00" },
            ["dark"] = new[] { "262626", "D9D9D9", "007ACC", "2B88D9", "515151", "6F6F6F", "9E9E9E", "343434" }
        };

        private static byte[] LoadPptxSkeleton()
        {
            var assembly = typeof(DocumentWriter).GetTypeInfo().Assembly;
            foreach (string resourceName in assembly.GetManifestResourceNames())
            {
                if (resourceName.IndexOf("PptxSkeleton", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    using (Stream stream = assembly.GetManifestResourceStream(resourceName))
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        return memory.ToArray();
                    }
                }
            }
            return null;
        }

        private static string GetEntryText(Dictionary<string, byte[]> entries, string name)
        {
            byte[] bytes;
            if (entries.TryGetValue(name, out bytes))
                return Encoding.UTF8.GetString(bytes);
            return string.Empty;
        }

        private static string BuildSlideXml(SlideContent slide, int shapeIdBase, string accentColor, List<ImageInfo> imageInfos)
        {
            var builder = new StringBuilder();
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            builder.Append("<p:sld xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\">");
            builder.Append("<p:cSld><p:spTree>");
            builder.Append("<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>");
            builder.Append("<p:grpSpPr/>");

            int shapeId = shapeIdBase;
            int bottomUsed = slide.SmartArtNodes.Count * 520000 + (slide.Images.Count > 0 ? 660000 : 0);

            // 标题文本框（艺术字：渐变填充）
            builder.Append("<p:sp><p:nvSpPr><p:cNvPr id=\"" + shapeId + "\" name=\"Title\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>");
            builder.Append("<p:spPr><a:xfrm><a:off x=\"457200\" y=\"457200\"/><a:ext cx=\"11277600\" cy=\"1143000\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>");
            builder.Append("<p:txBody><a:bodyPr/><a:lstStyle/>");
            builder.Append("<a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"zh-CN\" sz=\"3600\" b=\"1\">");
            builder.Append("<a:gradFill rotWithShape=\"1\"><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"" + accentColor + "\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"" + LightenColor(accentColor) + "\"/></a:gs></a:gsLst></a:gradFill>");
            builder.Append("</a:rPr><a:t>" + EscapeXml(slide.Title) + "</a:t></a:r></a:p>");
            builder.Append("</p:txBody></p:sp>");
            shapeId++;

            // 正文文本框（含表格时压缩高度，为表格留出空间）
            long bodyCy = slide.Tables.Count > 0 ? 2200000 : (4429800 - bottomUsed);
            if (bodyCy < 1400000)
                bodyCy = 1400000;
            builder.Append("<p:sp><p:nvSpPr><p:cNvPr id=\"" + shapeId + "\" name=\"Content\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>");
            builder.Append("<p:spPr><a:xfrm><a:off x=\"457200\" y=\"1828800\"/><a:ext cx=\"11277600\" cy=\"" + bodyCy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>");
            builder.Append("<p:txBody><a:bodyPr wrap=\"square\"/><a:lstStyle/>");
            if (slide.BodyLines.Count == 0)
            {
                builder.Append("<a:p/>");
            }
            else
            {
                foreach (SlideLine slideLine in slide.BodyLines)
                {
                    if (slideLine.IsHeading)
                    {
                        // 级标题：加粗 + 主题色，字号随级别递减，段前留白
                        int[] headingSizes = { 2600, 2400, 2200, 2000, 1800, 1600 };
                        int size = headingSizes[Math.Max(0, Math.Min(slideLine.Level - 1, 5))];
                        builder.Append("<a:p><a:pPr marL=\"0\" spcBef=\"600\" spcAft=\"200\"><a:rPr lang=\"zh-CN\" sz=\"" + size + "\" b=\"1\"><a:solidFill><a:srgbClr val=\"" + accentColor + "\"/></a:solidFill></a:rPr></a:pPr>");
                        builder.Append("<a:r><a:rPr lang=\"zh-CN\" sz=\"" + size + "\" b=\"1\"><a:solidFill><a:srgbClr val=\"" + accentColor + "\"/></a:solidFill></a:rPr><a:t>" + EscapeXml(slideLine.Text) + "</a:t></a:r></a:p>");
                    }
                    else
                    {
                        builder.Append("<a:p><a:r><a:rPr lang=\"zh-CN\" sz=\"1800\"/><a:t>" + EscapeXml(slideLine.Text) + "</a:t></a:r></a:p>");
                    }
                }
            }
            builder.Append("</p:txBody></p:sp>");
            shapeId++;

            // 表格：以 | 行呈现（首行表头，主题色填充），自正文下方依次排列
            long tableTop = 1828800 + bodyCy + 120000;
            for (int tableIndex = 0; tableIndex < slide.Tables.Count; tableIndex++)
            {
                List<string[]> rows = slide.Tables[tableIndex];
                int columnCount = rows.Count == 0 ? 1 : rows.Max(row => row.Length);
                if (columnCount <= 0)
                    columnCount = 1;
                long tableWidth = 11277600;
                long columnWidth = tableWidth / columnCount;
                long headerHeight = 480000;
                long rowHeight = 400000;
                long tableHeight = headerHeight + (rows.Count > 0 ? (rows.Count - 1) : 0) * rowHeight;

                builder.Append("<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"" + shapeId + "\" name=\"Table " + (tableIndex + 1) + "\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>");
                builder.Append("<p:xfrm><a:off x=\"457200\" y=\"" + tableTop + "\"/><a:ext cx=\"" + tableWidth + "\" cy=\"" + tableHeight + "\"/></p:xfrm>");
                builder.Append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\">");
                builder.Append("<a:tbl><a:tblPr firstRow=\"1\" bandRow=\"1\"><a:tcTxStyle/><a:tcStyle/></a:tblPr><a:tblGrid>");
                for (int c = 0; c < columnCount; c++)
                    builder.Append("<a:gridCol w=\"" + columnWidth + "\"/>");
                builder.Append("</a:tblGrid>");
                for (int r = 0; r < rows.Count; r++)
                {
                    string[] cells = rows[r];
                    bool isHeader = r == 0;
                    builder.Append("<a:tr h=\"" + (isHeader ? headerHeight : rowHeight) + "\">");
                    for (int c = 0; c < columnCount; c++)
                    {
                        string value = c < cells.Length ? cells[c] : string.Empty;
                        builder.Append("<a:tc><a:txBody><a:bodyPr/><a:lstStyle/>");
                        if (value.Length == 0)
                        {
                            builder.Append("<a:p/>");
                        }
                        else
                        {
                            builder.Append("<a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"zh-CN\" sz=\"1400\"");
                            if (isHeader)
                                builder.Append(" b=\"1\"");
                            builder.Append(">");
                            if (isHeader)
                                builder.Append("<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>");
                            builder.Append("</a:rPr><a:t>" + EscapeXml(value) + "</a:t></a:r></a:p>");
                        }
                        builder.Append("</a:txBody><a:tcPr>");
                        if (isHeader)
                            builder.Append("<a:solidFill><a:srgbClr val=\"" + accentColor + "\"/></a:solidFill>");
                        else
                            builder.Append("<a:noFill/>");
                        builder.Append("<a:lnL><a:noFill/></a:lnL><a:lnR><a:noFill/></a:lnR><a:lnT><a:noFill/></a:lnT><a:lnB><a:noFill/></a:lnB></a:tcPr></a:tc>");
                    }
                    builder.Append("</a:tr>");
                }
                builder.Append("</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
                shapeId++;
                tableTop += tableHeight + 120000;
            }

            // SmartArt 图形节点：底部圆角矩形列表
            for (int nodeIndex = 0; nodeIndex < slide.SmartArtNodes.Count; nodeIndex++)
            {
                long nodeY = 6260000 - (slide.SmartArtNodes.Count - 1 - nodeIndex) * 520000;
                builder.Append("<p:sp><p:nvSpPr><p:cNvPr id=\"" + shapeId + "\" name=\"SmartArt " + (nodeIndex + 1) + "\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>");
                builder.Append("<p:spPr><a:xfrm><a:off x=\"457200\" y=\"" + nodeY + "\"/><a:ext cx=\"11277600\" cy=\"480000\"/></a:xfrm><a:prstGeom prst=\"roundRect\"><a:avLst/></a:prstGeom>");
                builder.Append("<a:solidFill><a:srgbClr val=\"" + accentColor + "\"/></a:solidFill></p:spPr>");
                builder.Append("<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"zh-CN\" sz=\"1600\" b=\"1\"><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:rPr><a:t>" + EscapeXml(slide.SmartArtNodes[nodeIndex]) + "</a:t></a:r></a:p></p:txBody></p:sp>");
                shapeId++;
            }

            // 图片：底部一行（等宽并排）
            if (imageInfos != null && imageInfos.Count > 0)
            {
                long totalWidth = 11277600;
                long perWidth = totalWidth / imageInfos.Count - 200000;
                if (perWidth > 5500000)
                    perWidth = 5500000;
                long gap = (totalWidth - perWidth * imageInfos.Count) / (imageInfos.Count + 1);
                long imageBottom = 6260000;
                for (int imageIndex = 0; imageIndex < imageInfos.Count; imageIndex++)
                {
                    ImageInfo info = imageInfos[imageIndex];
                    if (info.PixelWidth == 0 || info.PixelHeight == 0)
                        continue;
                    long imageHeight = perWidth * info.PixelHeight / info.PixelWidth;
                    if (imageHeight > 600000)
                        imageHeight = 600000;
                    long left = gap + imageIndex * (perWidth + gap);
                    long top = imageBottom - imageHeight;
                    builder.Append("<p:pic><p:nvPicPr><p:cNvPr id=\"" + shapeId + "\" name=\"Picture " + (imageIndex + 1) + "\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr>");
                    builder.Append("<p:blipFill><a:blip r:embed=\"" + info.RelationshipId + "\"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>");
                    builder.Append("<p:spPr><a:xfrm><a:off x=\"" + left + "\" y=\"" + top + "\"/><a:ext cx=\"" + perWidth + "\" cy=\"" + imageHeight + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>");
                    builder.Append("</p:pic>");
                    shapeId++;
                }
            }

            builder.Append("</p:spTree></p:cSld>");
            builder.Append("<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr>");
            builder.Append("</p:sld>");
            return builder.ToString();
        }

        private static string LightenColor(string hexColor)
        {
            try
            {
                int r = Convert.ToInt32(hexColor.Substring(0, 2), 16);
                int g = Convert.ToInt32(hexColor.Substring(2, 2), 16);
                int b = Convert.ToInt32(hexColor.Substring(4, 2), 16);
                r = r + (255 - r) * 55 / 100;
                g = g + (255 - g) * 55 / 100;
                b = b + (255 - b) * 55 / 100;
                return r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
            }
            catch
            {
                return "7FA8E0";
            }
        }

        private sealed class SlideContent
        {
            public string Title = string.Empty;
            public List<SlideLine> BodyLines = new List<SlideLine>();
            public List<string> Images = new List<string>();
            public List<string> SmartArtNodes = new List<string>();
            public List<List<string[]>> Tables = new List<List<string[]>>();
        }

        private sealed class SlideLine
        {
            public bool IsHeading;
            public int Level;
            public string Text = string.Empty;
        }

        private sealed class ImageInfo
        {
            public string Path;
            public uint PixelWidth;
            public uint PixelHeight;
            public string RelationshipId;
            public string MediaName;
        }

        private static List<SlideContent> ParsePptxSlides(string content)
        {
            var slides = new List<SlideContent>();
            SlideContent current = null;
            bool smartArtPending = false;
            string[] lines = SplitLines(content);

            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index].Trim();
                if (line.Length == 0)
                    continue;
                if (line == "---")
                {
                    if (current != null)
                        slides.Add(current);
                    current = null;
                    smartArtPending = false;
                    continue;
                }
                if (line.StartsWith("#theme:", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (current == null)
                {
                    // 首页标题：去掉 Markdown # 前缀（# 标题 / ## 标题 均视为标题）
                    current = new SlideContent { Title = StripHeadingPrefix(line) };
                    continue;
                }

                if (line.StartsWith("#smartart:", StringComparison.OrdinalIgnoreCase))
                {
                    smartArtPending = true;
                    continue;
                }
                if (smartArtPending && (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)))
                {
                    current.SmartArtNodes.Add(line.Substring(2).Trim());
                    continue;
                }
                if (line.StartsWith("!img:", StringComparison.OrdinalIgnoreCase))
                {
                    string imagePath = line.Substring(5).Trim();
                    if (imagePath.Length > 0)
                        current.Images.Add(imagePath);
                    smartArtPending = false;
                    continue;
                }
                if (line.StartsWith("|", StringComparison.Ordinal))
                {
                    // 表格：以 | 开头的连续行（首行为表头；| --- | 分隔行跳过）
                    var rows = new List<string[]>();
                    while (index < lines.Length && lines[index].Trim().StartsWith("|"))
                    {
                        string rowLine = lines[index].Trim();
                        if (!IsTableSeparatorRow(rowLine))
                            rows.Add(ParseTableRow(rowLine));
                        index++;
                    }
                    index--;
                    if (rows.Count > 0)
                        current.Tables.Add(rows);
                    smartArtPending = false;
                    continue;
                }
                int headingLevel = CountHeadingLevel(line);
                if (headingLevel > 0)
                {
                    current.BodyLines.Add(new SlideLine { IsHeading = true, Level = headingLevel, Text = StripHeadingPrefix(line) });
                    smartArtPending = false;
                    continue;
                }
                smartArtPending = false;
                current.BodyLines.Add(new SlideLine { IsHeading = false, Level = 0, Text = line });
            }
            if (current != null)
                slides.Add(current);
            return slides;
        }

        // ════════════════════════════════════════════════════════════════════
        // 通用
        // ════════════════════════════════════════════════════════════════════

        private static string[] SplitLines(string content)
        {
            if (content == null)
                return new string[0];
            return content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        private static int CountParagraphs(string content)
        {
            return SplitLines(content).Count(line => !string.IsNullOrWhiteSpace(line));
        }

        private static int CountRows(string content)
        {
            int count = 0;
            foreach (string line in SplitLines(content))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                if (line.TrimStart().StartsWith("### ", StringComparison.Ordinal))
                    continue;
                count++;
            }
            return count;
        }

        private static int CountSlides(string content)
        {
            int count = 0;
            bool haveCurrent = false;
            foreach (string rawLine in SplitLines(content))
            {
                string line = rawLine.Trim();
                if (line == "---")
                {
                    if (haveCurrent)
                        count++;
                    haveCurrent = false;
                }
                else
                {
                    haveCurrent = true;
                }
            }
            if (haveCurrent)
                count++;
            return count;
        }

        private static byte[] BuildZip(Dictionary<string, string> files)
        {
            var byteFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in files)
                byteFiles[pair.Key] = Encoding.UTF8.GetBytes(pair.Value);
            return BuildZipBytes(byteFiles);
        }

        private static byte[] BuildZipBytes(Dictionary<string, byte[]> files)
        {
            using (var memory = new MemoryStream())
            {
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    foreach (var pair in files)
                    {
                        ZipArchiveEntry entry = zip.CreateEntry(pair.Key, CompressionLevel.Optimal);
                        using (Stream entryStream = entry.Open())
                            entryStream.Write(pair.Value, 0, pair.Value.Length);
                    }
                }
                return memory.ToArray();
            }
        }

        /// <summary>纯数字 → 数值单元格（InvariantCulture），前导零保持文本。</summary>
        private static bool TryParseNumber(string value, out string numberText)
        {
            numberText = null;
            if (string.IsNullOrWhiteSpace(value))
                return false;
            if (value.Length > 1 && value[0] == '0' && char.IsDigit(value[1]))
                return false;
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                numberText = number.ToString("R", CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }

        private static string EscapeXml(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            var builder = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '>': builder.Append("&gt;"); break;
                    case '"': builder.Append("&quot;"); break;
                    case '\'': builder.Append("&apos;"); break;
                    default: builder.Append(c); break;
                }
            }
            return builder.ToString();
        }
    }
}
