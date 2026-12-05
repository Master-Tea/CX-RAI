using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation.Metadata;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using CX_RAI.Services;
using CX_RAI.Models;

namespace CX_RAI.Helpers
{
    public static class MarkdownHelper
    {
        internal const string NonSelectableTag = "MarkdownNonSelectable";
        private const double TableMinimumColumnWidth = 100;
        public static StackPanel RenderMarkdown(string markdown, double fontSize = 14, bool normalizeCompactMarkdown = false, bool isStreaming = false)
        {
            var container = new StackPanel();
            RichTextBlock textFlow = null;

            if (string.IsNullOrEmpty(markdown))
                return container;

            // Table recovery is shared by live and completed replies, independent of model.
            var normalizedMarkdown = normalizeCompactMarkdown
                ? NormalizeCompactMarkdown(markdown)
                : NormalizeMalformedTables(markdown);
            var lines = normalizedMarkdown.Split('\n');

            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var trimmed = line.TrimEnd('\r');

                string fence;
                string language;
                if (TryGetFenceStart(trimmed, out fence, out language))
                {
                    var code = new List<string>();
                    index++;

                    bool isMermaid = string.Equals(language, "mermaid", StringComparison.OrdinalIgnoreCase);
                    while (index < lines.Length && !IsFenceClose(lines[index].TrimEnd('\r'), fence) &&
                        !(!isStreaming && isMermaid && fence == "```" && lines[index].Trim() == "``"))
                    {
                        code.Add(lines[index].TrimEnd('\r'));
                        index++;
                    }

                    textFlow = null;
                    string fencedCode = string.Join("\n", code);
                    FrameworkElement codeBlock = CreateCodeBlock(fencedCode, language, fontSize);
                    // A completed diagram may end at EOF or have a model-generated two-backtick close.
                    // Keep partial streaming output and every other code language literal.
                    container.Children.Add(!isStreaming && fencedCode.Length <= 60000 && isMermaid
                        ? MermaidRenderer.Create(fencedCode, codeBlock) : codeBlock);
                    continue;
                }

                string bareFormula;
                int bareFormulaEnd;
                if (TryGetBareDisplayFormula(lines, index, out bareFormula, out bareFormulaEnd))
                {
                    textFlow = null;
                    container.Children.Add(CreateDisplayFormula(bareFormula, fontSize));
                    index = bareFormulaEnd;
                    continue;
                }

                string displayFormula;
                int displayFormulaEnd;
                if (TryGetDisplayFormula(lines, index, out displayFormula, out displayFormulaEnd, isStreaming))
                {
                    textFlow = null;
                    container.Children.Add(CreateDisplayFormula(displayFormula, fontSize));
                    index = displayFormulaEnd;
                    continue;
                }

                if (trimmed.TrimStart().StartsWith(">"))
                {
                    var quote = new List<string>();

                    while (index < lines.Length && lines[index].TrimEnd('\r').TrimStart().StartsWith(">"))
                    {
                        quote.Add(GetQuoteText(lines[index].TrimEnd('\r')));
                        index++;
                    }

                    AppendTextFlow(container, ref textFlow, string.Join("\n", quote), fontSize, quote: true);
                    index--;
                    continue;
                }

                if (index + 1 < lines.Length && IsTableRow(trimmed) && IsTableSeparator(lines[index + 1].TrimEnd('\r')))
                {
                    var headerCells = GetTableCells(trimmed);
                    var separatorCells = GetTableCells(lines[index + 1].TrimEnd('\r'));

                    if (headerCells.Count == separatorCells.Count ||
                        (headerCells.Count >= 3 && headerCells.Count == separatorCells.Count + 1))
                    {
                        var rows = new List<IList<string>> { headerCells };
                        index += 2;

                        while (index < lines.Length)
                        {
                            string row = lines[index].Trim();
                            var rowCells = GetTableCells(row);
                            if (rowCells.Count != headerCells.Count)
                            {
                                bool leadingPipe = row.StartsWith("|");
                                bool delimited = row.Length > 1 && row.EndsWith("|") && IsUnescapedPipe(row, row.Length - 1) &&
                                    (leadingPipe || rowCells.Count > 1);
                                bool partial = isStreaming && index == lines.Length - 1 && leadingPipe;
                                if (rowCells.Count > headerCells.Count || !(delimited || partial)) break;
                                while (rowCells.Count < headerCells.Count) rowCells.Add(string.Empty);
                            }

                            rows.Add(rowCells);
                            index++;
                        }

                        textFlow = null;
                        container.Children.Add(CreateTable(rows, headerCells.Count, fontSize));
                        index--;
                        continue;
                    }
                }

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    AppendTextFlow(container, ref textFlow, string.Empty, fontSize);
                    continue;
                }

                var heading = Regex.Match(trimmed, @"^(#{1,6})\s+(.+)$");
                if (heading.Success)
                {
                    AppendTextFlow(container, ref textFlow, heading.Groups[2].Value, fontSize, heading.Groups[1].Value.Length);
                }
                else if (IsTaskListItem(trimmed))
                {
                    var task = Regex.Match(trimmed, @"^[-*+]\s+\[([ xX])\]\s+(.*)$");
                    AppendTextFlow(container, ref textFlow, task.Groups[2].Value, fontSize,
                        prefix: string.IsNullOrWhiteSpace(task.Groups[1].Value) ? "☐ " : "☑ ");
                }
                else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                {
                    AppendTextFlow(container, ref textFlow, trimmed.Substring(2), fontSize, prefix: "• ");
                }
                else if (IsOrderedListItem(trimmed))
                {
                    var orderedItem = Regex.Match(trimmed, @"^(\d+)\.\s+(.+)$");
                    AppendTextFlow(container, ref textFlow, orderedItem.Groups[2].Value, fontSize,
                        prefix: orderedItem.Groups[1].Value + ". ");
                }
                else if (IsHorizontalRule(trimmed))
                {
                    textFlow = null;
                    container.Children.Add(CreateHorizontalRule());
                }
                else
                {
                    AppendTextFlow(container, ref textFlow, trimmed, fontSize);
                }
            }

            return container;
        }

        private static string NormalizeCompactMarkdown(string markdown)
        {
            var normalized = markdown.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');
            var result = new List<string>();
            var currentFence = string.Empty;
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var trimmed = line.TrimStart();

                if (!string.IsNullOrEmpty(currentFence))
                {
                    result.Add(line);
                    if (IsFenceClose(trimmed, currentFence))
                        currentFence = string.Empty;
                    continue;
                }

                string fence;
                string language;
                if (TryGetFenceStart(line, out fence, out language))
                {
                    result.Add(line);
                    currentFence = fence;
                    continue;
                }

                if (TryGetBareDisplayFormula(lines, index, out string bareFormula, out int bareFormulaEnd))
                {
                    for (; index <= bareFormulaEnd; index++) result.Add(lines[index]);
                    index--;
                    continue;
                }

                if (TryGetDisplayFormula(lines, index, out string formula, out int formulaEnd, true))
                {
                    for (; index <= formulaEnd; index++) result.Add(lines[index]);
                    index--;
                    continue;
                }

                result.Add(NormalizeCompactLine(line));
            }

            return NormalizeHeadingTableHeaders(string.Join("\n", result));
        }

        private static string NormalizeMalformedTables(string markdown)
        {
            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            var fence = string.Empty;
            for (int index = 0; index < lines.Length; index++)
            {
                string nextFence, language;
                if (!string.IsNullOrEmpty(fence))
                {
                    if (IsFenceClose(lines[index], fence)) fence = string.Empty;
                    continue;
                }
                if (TryGetFenceStart(lines[index], out nextFence, out language)) { fence = nextFence; continue; }
                lines[index] = NormalizeCompactTableLine(lines[index]);
            }
            return string.Join("\n", lines);
        }

        private static string NormalizeHeadingTableHeaders(string markdown)
        {
            var lines = markdown.Split('\n');
            var result = new List<string>();

            for (var index = 0; index < lines.Length; index++)
            {
                string heading;
                string header;
                if (index + 1 < lines.Length && IsTableSeparator(lines[index + 1]) &&
                    TrySplitHeadingTableHeader(lines[index], out heading, out header))
                {
                    result.Add(heading);
                    result.Add(header);
                }
                else
                {
                    result.Add(lines[index]);
                }
            }

            return string.Join("\n", result);
        }

        private static bool TrySplitHeadingTableHeader(string line, out string heading, out string header)
        {
            heading = null;
            header = null;
            var headingMatch = Regex.Match(line, @"^(#{1,6}\s+)(.+)$");
            if (!headingMatch.Success)
                return false;

            var contentStart = headingMatch.Groups[1].Length;
            for (var index = contentStart; index < line.Length; index++)
            {
                if (line[index] != '|' || !IsUnescapedPipe(line, index))
                    continue;

                var candidateHeading = line.Substring(0, index).TrimEnd();
                var candidateHeader = line.Substring(index).Trim();
                var headerCells = GetTableCells(candidateHeader);
                if (candidateHeading.Length <= contentStart || headerCells.Count < 2 ||
                    !HasNonEmptyCell(headerCells))
                    return false;

                heading = candidateHeading;
                header = candidateHeader;
                return true;
            }

            return false;
        }

        private static bool TryGetDisplayFormula(string[] lines, int start, out string formula, out int end, bool allowIncomplete = false)
        {
            formula = null;
            end = start;
            if (lines == null || start < 0 || start >= lines.Length)
                return false;

            var first = lines[start].TrimEnd('\r').Trim();
            if (first.StartsWith("$$") && !IsEscaped(first, 0))
                return TryGetDisplayFormula(lines, start, "$$", "$$", out formula, out end, allowIncomplete);
            if (first.StartsWith("\\[") && !IsEscaped(first, 0))
                return TryGetDisplayFormula(lines, start, "\\[", "\\]", out formula, out end, allowIncomplete);

            return false;
        }

        private static bool TryGetDisplayFormula(string[] lines, int start, string openingDelimiter,
            string closingDelimiter, out string formula, out int end, bool allowIncomplete)
        {
            formula = null;
            end = start;
            var first = lines[start].TrimEnd('\r').Trim();
            if (!first.StartsWith(openingDelimiter) || IsEscaped(first, 0))
                return false;

            int openingLength = openingDelimiter.Length;
            var firstBody = first.Substring(openingLength);
            var sameLineClose = FindMathClose(first, openingLength, closingDelimiter, false);
            if (sameLineClose >= 0 && string.IsNullOrWhiteSpace(first.Substring(sameLineClose + closingDelimiter.Length)))
            {
                formula = firstBody.Substring(0, sameLineClose - openingLength);
                end = start;
                return true;
            }

            if (sameLineClose >= 0)
                return false;

            var body = new List<string>();
            if (!string.IsNullOrEmpty(firstBody)) body.Add(firstBody);
            int length = firstBody.Length;
            int lastMathLine = start;
            // Never pair an orphan delimiter with a later section's formula opener.
            // The limit also bounds work for malformed/streaming answers on phones.
            for (var index = start + 1; index < lines.Length && index <= start + 128; index++)
            {
                var current = lines[index].TrimEnd('\r');
                string candidate = current.Trim();
                int close = FindMathClose(current, 0, closingDelimiter, false);
                if (close >= 0 && string.IsNullOrWhiteSpace(current.Substring(close + closingDelimiter.Length)))
                {
                    if (close > 0) body.Add(current.Substring(0, close));
                    if (body.Count == 0 || string.IsNullOrWhiteSpace(string.Join("\n", body))) return false;
                    formula = string.Join("\n", body);
                    end = index;
                    return true;
                }

                if (IsFormulaMarkdownBoundary(candidate) ||
                    candidate.StartsWith(openingDelimiter, StringComparison.Ordinal) ||
                    candidate.StartsWith("\\[", StringComparison.Ordinal) ||
                    candidate.StartsWith("\\]", StringComparison.Ordinal) ||
                    length + current.Length > 16384)
                {
                    if (!allowIncomplete || body.Count == 0) return false;
                    formula = string.Join("\n", body);
                    end = lastMathLine;
                    return true;
                }

                body.Add(current);
                length += current.Length + 1;
                lastMathLine = index;
            }

            if (!allowIncomplete || body.Count == 0) return false;
            formula = string.Join("\n", body);
            end = lastMathLine;
            return true;
        }

        private static bool TryGetBareDisplayFormula(string[] lines, int start, out string formula, out int end)
        {
            formula = null;
            end = start;
            if (lines == null || start < 0 || start >= lines.Length)
                return false;

            string first = lines[start].TrimEnd('\r').Trim();
            if (string.IsNullOrWhiteSpace(first) || first.StartsWith("#", StringComparison.Ordinal) ||
                first.StartsWith(">", StringComparison.Ordinal) || TryGetFenceStart(first, out _, out _))
                return false;

            bool labelledEnvironment = Regex.IsMatch(first, @"^[^#\r\n]{1,80}=\s*$") &&
                start + 1 < lines.Length && lines[start + 1].TrimStart().StartsWith("\\begin{", StringComparison.Ordinal);
            bool explicitOperator = Regex.IsMatch(first,
                @"^\\(?:int|iint|iiint|oint|sum|prod|frac|sqrt|begin|det|lim)(?![A-Za-z])");
            if (!labelledEnvironment && !explicitOperator)
                return false;

            int length = 0;
            int cursor = start;
            bool environmentStarted = false;
            bool environmentEnded = false;
            for (; cursor < lines.Length && cursor - start < 128; cursor++)
            {
                string raw = lines[cursor].TrimEnd('\r');
                string candidate = raw.Trim();
                if (cursor > start && (string.IsNullOrWhiteSpace(candidate) || IsFormulaMarkdownBoundary(candidate)))
                    break;
                if (cursor > start && !IsBareMathContinuation(candidate))
                    break;

                length += raw.Length + 1;
                if (length > 16384)
                    return false;
                if (candidate.IndexOf("\\begin{", StringComparison.Ordinal) >= 0) environmentStarted = true;
                if (candidate.IndexOf("\\end{", StringComparison.Ordinal) >= 0) environmentEnded = true;
            }

            int last = cursor - 1;
            if (last < start || (labelledEnvironment || environmentStarted) && !environmentEnded)
                return false;
            var formulaLines = new List<string>();
            for (int index = start; index <= last; index++)
                formulaLines.Add(lines[index].TrimEnd('\r'));
            formula = string.Join("\n", formulaLines).Trim();
            end = last;
            return !string.IsNullOrWhiteSpace(formula);
        }

        private static bool IsBareMathContinuation(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal) ||
                line.StartsWith(">", StringComparison.Ordinal) || line.StartsWith("|", StringComparison.Ordinal))
                return false;
            if (line.IndexOf('\\') >= 0)
                return true;
            if (line.StartsWith("=", StringComparison.Ordinal))
                return true;
            return Regex.IsMatch(line, @"^[A-Za-z0-9\s{}_^=+*/().,&|<>\-]+[,]?$") &&
                Regex.IsMatch(line, @"[0-9=+*/&|<>^_]") &&
                !Regex.IsMatch(line, @"\b(?:and|the|this|that|with|from|then|result|therefore)\b", RegexOptions.IgnoreCase);
        }

        private static bool IsFormulaMarkdownBoundary(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            string fence, language;
            if (TryGetFenceStart(line, out fence, out language) ||
                Regex.IsMatch(line, @"^#{1,6}(?:\s|[^#\w])") ||
                line.StartsWith(">", StringComparison.Ordinal) ||
                line.StartsWith("|", StringComparison.Ordinal) ||
                Regex.IsMatch(line, @"^(?:[-*+]\s+|\d+\.\s+)") ||
                IsHorizontalRule(line)) return true;
            // Plain prose is not a continuation of an unclosed display formula.
            if (line.IndexOf('\\') < 0 && line.IndexOf('=') < 0 && line.IndexOf('^') < 0 &&
                line.IndexOf('_') < 0 && line.IndexOf('&') < 0)
                return Regex.IsMatch(line, @"[\u3400-\u9fff]{2,}|^[A-Za-z]{3,}(?:\s+[A-Za-z]{2,}){2,}[.!?:]?$" );
            return false;
        }

        private static FrameworkElement CreateDisplayFormula(string formula, double fontSize)
        {
            var copyButton = Mdl2ThemeResources.Apply(new Button
            {
                Content = "复制 LaTeX",
                FontSize = 12,
                Height = 28,
                MinWidth = 92,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Colors.Transparent),
                Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.White),
                BorderThickness = new Thickness(0)
            }, "Background", "SystemControlBackgroundBaseMediumLowBrush", "Foreground", "SystemControlForegroundBaseHighBrush");
            RestoreMdl2CodeCommand(copyButton);

            copyButton.Click += (sender, args) =>
            {
                try
                {
                    var dataPackage = new DataPackage();
                    dataPackage.SetText(formula ?? string.Empty);
                    Clipboard.SetContent(dataPackage);
                    copyButton.Content = "已复制";
                }
                catch
                {
                    copyButton.Content = "复制失败";
                }
            };

            var formulaContent = MathFormulaRenderer.Render(formula ?? string.Empty, fontSize + 1,
                GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.Black));
            formulaContent.Margin = new Thickness(8, 6, 8, 6);

            var header = Mdl2ThemeResources.Apply(new Grid
            {
                Tag = NonSelectableTag,
                Padding = new Thickness(8, 4, 4, 4),
                Background = new SolidColorBrush(Colors.Transparent)
            }, "Background", "SystemControlBackgroundBaseMediumLowBrush");
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = "公式",
                FontSize = 12,
                Foreground = GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlForegroundBaseMediumBrush"));
            Grid.SetColumn(copyButton, 1);
            header.Children.Add(copyButton);

            var content = new ScrollViewer
            {
                Content = formulaContent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled
            };

            var panel = new Grid();
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.Children.Add(header);
            Grid.SetRow(content, 1);
            panel.Children.Add(content);

            var card = Mdl2ThemeResources.Apply(new Border
            {
                Tag = "MarkdownFormulaSurface",
                Margin = new Thickness(0, 6, 0, 6),
                Background = new SolidColorBrush(Color.FromArgb(8, 128, 128, 128)),
                BorderThickness = new Thickness(0),
                Child = panel
            }, "BorderBrush", "SystemControlForegroundBaseLowBrush");
            if (UiStyleService.IsCurrent)
            {
                Windows11VisualStyleService.StyleMarkdownCard(card);
                Windows11VisualStyleService.StyleRoundedControl(copyButton);
            }
            return card;
        }

        private static int FindMathClose(string text, int start, string delimiter, bool requireNonEmpty)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(delimiter) || start < 0)
                return -1;

            var position = start;
            while (position <= text.Length - delimiter.Length)
            {
                var close = text.IndexOf(delimiter, position, StringComparison.Ordinal);
                if (close < 0)
                    return -1;
                if (!IsEscaped(text, close) && (!requireNonEmpty || close > start))
                    return close;
                position = close + delimiter.Length;
            }

            return -1;
        }

        private static bool IsInlineFormulaToken(string token)
        {
            if (string.IsNullOrEmpty(token) || IsEscaped(token, 0))
                return false;
            return token.StartsWith("\\(") && token.EndsWith("\\)") ||
                   token.StartsWith("$") && !token.StartsWith("$$") && token.EndsWith("$") && !token.EndsWith("$$");
        }

        private static string GetFormulaBody(string token)
        {
            if (string.IsNullOrEmpty(token))
                return string.Empty;
            if (token.StartsWith("\\(") && token.EndsWith("\\)"))
                return token.Substring(2, token.Length - 4);
            if (token.StartsWith("$") && token.EndsWith("$"))
                return token.Substring(1, token.Length - 2);
            return token;
        }

        private static bool IsEscaped(string text, int index)
        {
            if (string.IsNullOrEmpty(text) || index <= 0 || index > text.Length)
                return false;

            var slashCount = 0;
            for (var position = index - 1; position >= 0 && text[position] == '\\'; position--)
                slashCount++;
            return (slashCount & 1) != 0;
        }

        private static string NormalizeCompactLine(string line)
        {
            var protectedValues = new List<string>();
            var protectedLine = Regex.Replace(line,
                @"`[^`\r\n]*`|!\[[^\]]*\]\([^\r\n)]*\)|\[[^\]]+\]\([^\r\n)]*\)|https?://[^\s)<>]+|(?<!\\)\$\$(?:[^$\r\n]|\$(?!\$))*\$\$|(?<!\\)(?<!\$)\$(?!\$|\d)(?:\\.|[^$\\\r\n])+\$(?!\$)|(?<!\\)\\\((?:\\.|[^\\\r\n])*?\\\)",
                match =>
                {
                    protectedValues.Add(match.Value);
                    return "\u0001MD_INLINE_" + (protectedValues.Count - 1) + "\u0002";
                });

            protectedLine = NormalizeCompactHeadingLine(protectedLine);

            if (Regex.IsMatch(protectedLine, @"^[-*+]\s*\[[ xX]\](?=\S)"))
            {
                protectedLine = Regex.Replace(protectedLine, @"^([-*+])\s*\[([ xX])\](?=\S)", "$1 [$2] ");
                protectedLine = Regex.Replace(protectedLine,
                    @"\s+([-*+])\s*\[([ xX])\](?=\S)", "\n$1 [$2] ");
            }
            else if (Regex.IsMatch(protectedLine, @"^[-*+](?=\S)"))
            {
                protectedLine = Regex.Replace(protectedLine, @"^([-*+])(?=[^-*+\s])", "$1 ");
                protectedLine = Regex.Replace(protectedLine, @"\s+([-*+])(?=[^-*+\s])", "\n$1 ");
            }
            else if (Regex.IsMatch(protectedLine, @"^\d+\.(?=\S)"))
            {
                protectedLine = Regex.Replace(protectedLine, @"^(\d+)\.(?=\S)", "$1. ");
                protectedLine = Regex.Replace(protectedLine, @"\s+(\d+)\.(?=\S)", "\n$1. ");
            }

            protectedLine = NormalizeCompactTableLine(protectedLine);

            for (var index = 0; index < protectedValues.Count; index++)
                protectedLine = protectedLine.Replace("\u0001MD_INLINE_" + index + "\u0002", protectedValues[index]);

            return protectedLine;
        }

        private static string NormalizeCompactTableLine(string line)
        {
            var cells = GetTableCells(line);
            if (cells.Count == 0)
                return line;

            // A complete separator row already belongs to a normal multiline table.
            if (cells.Count > 1 && IsTableSeparator(cells))
                return line;

            for (var columnCount = cells.Count / 2; columnCount >= 1; columnCount--)
            {
                var headerCells = cells.GetRange(0, columnCount);
                if (!HasNonEmptyCell(headerCells) || IsTableSeparator(headerCells))
                    continue;

                var separatorStart = columnCount;
                if (separatorStart < cells.Count && string.IsNullOrEmpty(cells[separatorStart]))
                    separatorStart++;

                int separatorCount = 0;
                while (separatorStart + separatorCount < cells.Count &&
                    IsTableSeparatorCell(cells[separatorStart + separatorCount])) separatorCount++;
                // DeepSeek occasionally omits the last separator cell. Require at
                // least two explicit separator cells and a matching complete data row.
                if (separatorCount != columnCount &&
                    !(columnCount >= 3 && separatorCount == columnCount - 1)) continue;
                var separatorCells = cells.GetRange(separatorStart, separatorCount);
                if (!IsTableSeparator(separatorCells))
                    continue;

                var dataStart = separatorStart + separatorCount;
                var dataCells = dataStart <= cells.Count
                    ? cells.GetRange(dataStart, cells.Count - dataStart)
                    : new List<string>();
                if (dataCells.Count % columnCount != 0)
                {
                    var boundarySeparatedRows = GetBoundarySeparatedRows(dataCells, columnCount);
                    if (boundarySeparatedRows == null)
                        continue;
                    dataCells = boundarySeparatedRows;
                }

                var rows = new List<string>
                {
                    JoinTableCells(headerCells),
                    JoinTableCells(separatorCells)
                };
                for (var rowStart = 0; rowStart < dataCells.Count; rowStart += columnCount)
                    rows.Add(JoinTableCells(dataCells.GetRange(rowStart, columnCount)));

                return string.Join("\n", rows);
            }

            return line;
        }

        private static string JoinTableCells(IList<string> cells)
        {
            var escaped = new List<string>();
            foreach (string cell in cells)
            {
                var value = new System.Text.StringBuilder();
                for (int index = 0; index < cell.Length; index++)
                {
                    int protectedEnd = GetProtectedTableSpanEnd(cell, index);
                    if (protectedEnd > index) { value.Append(cell.Substring(index, protectedEnd - index)); index = protectedEnd - 1; }
                    else if (cell[index] == '|') value.Append("\\|");
                    else value.Append(cell[index]);
                }
                escaped.Add(value.ToString());
            }
            return "| " + string.Join(" | ", escaped) + " |";
        }

        private static List<string> GetBoundarySeparatedRows(IList<string> cells, int columnCount)
        {
            if (cells.Count <= columnCount || !string.IsNullOrEmpty(cells[0]))
                return null;

            var rows = new List<string>();
            for (var rowStart = 0; rowStart < cells.Count; rowStart += columnCount + 1)
            {
                if (rowStart + columnCount >= cells.Count ||
                    !string.IsNullOrEmpty(cells[rowStart]))
                    return null;

                for (var column = 1; column <= columnCount; column++)
                    rows.Add(cells[rowStart + column]);
            }

            return rows.Count % columnCount == 0 ? rows : null;
        }

        private static bool HasNonEmptyCell(IList<string> cells)
        {
            foreach (var cell in cells)
            {
                if (!string.IsNullOrWhiteSpace(cell))
                    return true;
            }

            return false;
        }

        private static string NormalizeCompactHeadingLine(string line)
        {
            var firstHeading = Regex.Match(line,
                @"^(#{1,6})(?=[\p{IsCJKUnifiedIdeographs}\p{IsCJKCompatibilityIdeographs}\d])");
            if (!firstHeading.Success)
                return line;

            var result = firstHeading.Value + " ";
            var position = firstHeading.Length;
            while (position < line.Length)
            {
                if (line[position] != '#')
                {
                    result += line[position];
                    position++;
                    continue;
                }

                var markerStart = position;
                while (position < line.Length && line[position] == '#')
                    position++;

                var marker = line.Substring(markerStart, position - markerStart);
                if (marker.Length <= 6 && position < line.Length &&
                    IsCompactHeadingContentStart(line[position]))
                    result += "\n" + marker + " ";
                else
                    result += marker;
            }

            return result;
        }

        private static bool IsCompactHeadingContentStart(char character)
        {
            return char.IsDigit(character) ||
                (character >= '\u4e00' && character <= '\u9fff');
        }

        private static bool TryGetFenceStart(string line, out string fence, out string language)
        {
            fence = null;
            language = null;
            if (string.IsNullOrEmpty(line))
                return false;

            var trimmed = line.TrimStart();
            if (trimmed.Length < 3)
                return false;

            char fenceCharacter = trimmed[0];
            if (fenceCharacter != '`' && fenceCharacter != '~')
                return false;

            int fenceLength = 1;
            while (fenceLength < trimmed.Length && trimmed[fenceLength] == fenceCharacter)
                fenceLength++;
            if (fenceLength < 3)
                return false;

            // CommonMark: an opening fence's info string must not contain a backtick,
            // otherwise inline code at line start (e.g. ```code```) would be mistaken
            // for a fence and swallow the rest of the document as a code block.
            var info = trimmed.Substring(fenceLength);
            if (fenceCharacter == '`' && info.IndexOf('`') >= 0)
                return false;

            fence = trimmed.Substring(0, fenceLength);
            language = info.Trim();
            return true;
        }

        private static bool IsFenceClose(string line, string openingFence)
        {
            if (string.IsNullOrEmpty(line) || string.IsNullOrEmpty(openingFence))
                return false;

            var trimmed = line.TrimStart();
            char fenceCharacter = openingFence[0];
            int openingLength = openingFence.Length;
            if (trimmed.Length < openingLength || trimmed[0] != fenceCharacter)
                return false;

            int fenceLength = 1;
            while (fenceLength < trimmed.Length && trimmed[fenceLength] == fenceCharacter)
                fenceLength++;
            if (fenceLength < openingLength)
                return false;

            for (int index = fenceLength; index < trimmed.Length; index++)
            {
                if (trimmed[index] != ' ' && trimmed[index] != '\r')
                    return false;
            }

            return true;
        }

        public static IList<KeyValuePair<int, int>> FindCodeSpans(string content)
        {
            var spans = new List<KeyValuePair<int, int>>();
            if (string.IsNullOrEmpty(content))
                return spans;

            int index = 0;
            bool atLineStart = true;
            while (index < content.Length)
            {
                int fenceLength;
                char fenceCharacter;
                if (atLineStart && TryGetMarkdownFence(content, index, out fenceCharacter, out fenceLength))
                {
                    int fenceEnd = FindMarkdownFenceEnd(content, index, fenceCharacter, fenceLength);
                    spans.Add(new KeyValuePair<int, int>(index, fenceEnd - index));
                    index = fenceEnd;
                    atLineStart = index == 0 || content[index - 1] == '\n';
                    continue;
                }

                if (content[index] == '`')
                {
                    int tickLength = 1;
                    while (index + tickLength < content.Length && content[index + tickLength] == '`')
                        tickLength++;

                    int closingTick = content.IndexOf(new string('`', tickLength), index + tickLength, StringComparison.Ordinal);
                    if (closingTick < 0)
                    {
                        spans.Add(new KeyValuePair<int, int>(index, content.Length - index));
                        break;
                    }

                    int codeEnd = closingTick + tickLength;
                    spans.Add(new KeyValuePair<int, int>(index, codeEnd - index));
                    index = codeEnd;
                    atLineStart = index == 0 || content[index - 1] == '\n';
                    continue;
                }

                char character = content[index++];
                atLineStart = character == '\n';
            }

            return spans;
        }

        public static bool IsInsideCodeSpan(IList<KeyValuePair<int, int>> codeSpans, int position)
        {
            foreach (var span in codeSpans)
            {
                if (position < span.Key)
                    return false;
                if (position < span.Key + span.Value)
                    return true;
            }

            return false;
        }

        public static bool TryGetMarkdownFence(string content, int index, out char fenceCharacter, out int fenceLength)
        {
            fenceCharacter = '\0';
            fenceLength = 0;
            int cursor = index;
            int spaces = 0;
            while (cursor < content.Length && spaces < 4 && content[cursor] == ' ')
            {
                cursor++;
                spaces++;
            }

            if (spaces > 3 || cursor >= content.Length ||
                (content[cursor] != '`' && content[cursor] != '~'))
                return false;

            fenceCharacter = content[cursor];
            fenceLength = 0;
            while (cursor + fenceLength < content.Length && content[cursor + fenceLength] == fenceCharacter)
                fenceLength++;
            if (fenceLength < 3)
                return false;

            // An opening fence's info string must not contain a backtick (CommonMark).
            if (fenceCharacter == '`')
            {
                for (int infoIndex = cursor + fenceLength; infoIndex < content.Length && content[infoIndex] != '\n'; infoIndex++)
                {
                    if (content[infoIndex] == '`')
                        return false;
                }
            }

            return true;
        }

        public static int FindMarkdownFenceEnd(string content, int openingIndex, char fenceCharacter, int fenceLength)
        {
            int lineEnd = content.IndexOf('\n', openingIndex);
            if (lineEnd < 0)
                return content.Length;

            int lineStart = lineEnd + 1;
            while (lineStart < content.Length)
            {
                int cursor = lineStart;
                int spaces = 0;
                while (cursor < content.Length && spaces < 4 && content[cursor] == ' ')
                {
                    cursor++;
                    spaces++;
                }

                int markerCount = 0;
                while (cursor + markerCount < content.Length && content[cursor + markerCount] == fenceCharacter)
                    markerCount++;
                int closingLineEnd = content.IndexOf('\n', lineStart);
                int effectiveLineEnd = closingLineEnd < 0 ? content.Length : closingLineEnd;
                bool closingFence = spaces <= 3 && markerCount >= fenceLength;
                for (int remainder = cursor + markerCount; closingFence && remainder < effectiveLineEnd; remainder++)
                    closingFence = content[remainder] == ' ' || content[remainder] == '\r';

                if (closingFence)
                    return closingLineEnd < 0 ? content.Length : closingLineEnd + 1;
                if (closingLineEnd < 0)
                    return content.Length;
                lineStart = closingLineEnd + 1;
            }

            return content.Length;
        }

        private static string GetQuoteText(string line)
        {
            var content = line.TrimStart().Substring(1);
            return content.StartsWith(" ") ? content.Substring(1) : content;
        }

        private static bool IsTaskListItem(string line)
        {
            return Regex.IsMatch(line, @"^[-*+]\s+\[[ xX]\]\s+");
        }

        private static bool IsOrderedListItem(string line)
        {
            return Regex.IsMatch(line, @"^\d+\.\s+.+$");
        }

        private static bool IsTableRow(string line)
        {
            return GetTableCells(line).Count > 1;
        }

        private static bool IsTableSeparator(string line)
        {
            var cells = GetTableCells(line);

            return IsTableSeparator(cells);
        }

        private static bool IsTableSeparator(IList<string> cells)
        {

            if (cells.Count == 0)
                return false;

            foreach (var cell in cells)
            {
                if (!IsTableSeparatorCell(cell))
                    return false;
            }

            return true;
        }

        private static bool IsTableSeparatorCell(string cell)
        {
            return Regex.IsMatch(cell.Trim(), @"^:?-{3,}:?$");
        }

        private static List<string> GetTableCells(string line)
        {
            var content = line.Trim();
            var result = new List<string>();
            var cellStart = 0;

            for (var index = 0; index < content.Length; index++)
            {
                // Skip pipes belonging to inline constructs before treating one as a cell delimiter.
                var protectedEnd = GetProtectedTableSpanEnd(content, index);
                if (protectedEnd > index)
                {
                    index = protectedEnd - 1;
                    continue;
                }

                if (content[index] != '|')
                    continue;

                var slashCount = 0;
                for (var slash = index - 1; slash >= 0 && content[slash] == '\\'; slash--)
                    slashCount++;

                if (IsUnescapedPipe(slashCount))
                {
                    result.Add(UnescapeTableCell(content.Substring(cellStart, index - cellStart).Trim()));
                    cellStart = index + 1;
                }
            }

            result.Add(UnescapeTableCell(content.Substring(cellStart).Trim()));

            if (content.StartsWith("|") && result.Count > 0)
                result.RemoveAt(0);
            if (content.EndsWith("|") && result.Count > 0 &&
                IsUnescapedPipe(content, content.Length - 1))
                result.RemoveAt(result.Count - 1);

            return result;
        }

        private static string UnescapeTableCell(string cell)
        {
            var result = new System.Text.StringBuilder();
            for (var index = 0; index < cell.Length; index++)
            {
                if (cell[index] != '|')
                {
                    result.Append(cell[index]);
                    continue;
                }

                var slashCount = 0;
                for (var slash = index - 1; slash >= 0 && cell[slash] == '\\'; slash--)
                    slashCount++;

                if ((slashCount & 1) != 0)
                    result.Remove(result.Length - 1, 1);
                result.Append('|');
            }

            return result.ToString();
        }

        private static bool IsUnescapedPipe(int slashCount)
        {
            return (slashCount & 1) == 0;
        }

        private static bool IsUnescapedPipe(string line, int index)
        {
            var slashCount = 0;
            for (var slash = index - 1; slash >= 0 && line[slash] == '\\'; slash--)
                slashCount++;

            return IsUnescapedPipe(slashCount);
        }

        private static int GetProtectedTableSpanEnd(string line, int start)
        {
            if (line[start] == '`')
            {
                var end = line.IndexOf('`', start + 1);
                return end < 0 ? line.Length : end + 1;
            }

            if (line[start] == '$' && !IsEscaped(line, start))
            {
                var delimiterLength = start + 1 < line.Length && line[start + 1] == '$' ? 2 : 1;
                var close = FindMathClose(line, start + delimiterLength, delimiterLength == 2 ? "$$" : "$", false);
                return close < 0 ? line.Length : close + delimiterLength;
            }

            if (line[start] == '\\' && start + 1 < line.Length && line[start + 1] == '(')
            {
                var close = line.IndexOf("\\)", start + 2, StringComparison.Ordinal);
                return close < 0 ? line.Length : close + 2;
            }

            var linkStart = line[start] == '!' ? start + 1 : start;
            if (linkStart < line.Length && line[linkStart] == '[')
            {
                var closeText = line.IndexOf(']', linkStart + 1);
                if (closeText >= 0 && closeText + 1 < line.Length && line[closeText + 1] == '(')
                {
                    var depth = 1;
                    var end = closeText + 2;
                    while (end < line.Length && depth > 0)
                    {
                        if (line[end] == '(')
                            depth++;
                        else if (line[end] == ')')
                            depth--;
                        end++;
                    }

                    if (depth == 0)
                        return end;
                }
            }

            if (line.Substring(start).StartsWith("http://") || line.Substring(start).StartsWith("https://"))
            {
                var end = start;
                while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] != '<' && line[end] != '>')
                    end++;
                return end;
            }

            return start;
        }

        private static bool IsHorizontalRule(string line)
        {
            return Regex.IsMatch(line, @"^\s{0,3}((\*\s*){3,}|(-\s*){3,}|(_\s*){3,})$");
        }

        internal sealed class TableCellInfo
        {
            internal object Table;
            internal int Row;
        }

        private static FrameworkElement CreateTable(IList<IList<string>> rows, int columnCount, double fontSize)
        {
            var grid = Mdl2ThemeResources.Apply(new Grid
            {
                BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Color.FromArgb(255, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 6)
            }, "BorderBrush", "SystemControlForegroundBaseLowBrush");

            for (var column = 0; column < columnCount; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TableMinimumColumnWidth) });

            for (var row = 0; row < rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                for (var column = 0; column < columnCount; column++)
                {
                    var textBlock = Mdl2ThemeResources.Apply(new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = fontSize,
                        Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.Black),
                        FontWeight = row == 0 ? FontWeights.Bold : FontWeights.Normal,
                        Tag = new TableCellInfo { Table = grid, Row = row }
                    }, "Foreground", "SystemControlForegroundBaseHighBrush");
                    SetTextSelectionEnabled(textBlock);

                    var cell = Mdl2ThemeResources.Apply(new Border
                    {
                        Padding = new Thickness(8, 5, 8, 5),
                        Background = row == 0
                            ? GetThemeBrush("SystemControlBackgroundBaseMediumLowBrush", Color.FromArgb(255, 230, 230, 230))
                            : GetThemeBrush("SystemControlBackgroundBaseLowBrush", Colors.White),
                        BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Color.FromArgb(255, 128, 128, 128)),
                        BorderThickness = new Thickness(0, 0, column == columnCount - 1 ? 0 : 1, row == rows.Count - 1 ? 0 : 1)
                    }, "BorderBrush", "SystemControlForegroundBaseLowBrush", "Background",
                        row == 0 ? "SystemControlBackgroundBaseMediumLowBrush" : "SystemControlBackgroundBaseLowBrush");

                    if (column < rows[row].Count)
                        ParseInlineFormatting(textBlock, rows[row][column]);

                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, column);
                    cell.Child = textBlock;
                    grid.Children.Add(cell);
                }
            }

            var scroll = new ScrollViewer
            {
                Content = grid,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled
            };
            scroll.SizeChanged += (sender, args) => UpdateTableViewport(scroll, grid, columnCount, args.NewSize.Width);
            grid.PointerWheelChanged += (sender, args) =>
            {
                var wheel = args.GetCurrentPoint(grid).Properties;
                if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 ||
                    args.KeyModifiers != Windows.System.VirtualKeyModifiers.None || scroll.ScrollableWidth < 1) return;
                double delta = -wheel.MouseWheelDelta * 0.4;
                double next = Math.Max(0, Math.Min(scroll.ScrollableWidth, scroll.HorizontalOffset + delta));
                if (Math.Abs(next - scroll.HorizontalOffset) > 0.5)
                    args.Handled = scroll.ChangeView(next, null, null, true);
                else
                    for (var parent = VisualTreeHelper.GetParent(scroll); parent != null; parent = VisualTreeHelper.GetParent(parent))
                        if (parent is ScrollViewer outer && outer.ScrollableHeight > 0 && outer.VerticalScrollMode != ScrollMode.Disabled)
                        {
                            args.Handled = outer.ChangeView(null, Math.Max(0, Math.Min(outer.ScrollableHeight, outer.VerticalOffset + delta)), null, true);
                            break;
                        }
            };
            return scroll;
        }

        private static void UpdateTableViewport(ScrollViewer scroll, Grid grid, int columnCount, double width)
        {
            if (columnCount <= 0 || width <= 0 || double.IsNaN(width) || double.IsInfinity(width)) return;
            double minimumWidth = columnCount * TableMinimumColumnWidth + 2;
            // Disable the nested scroller when the table fits, including subpixel layout rounding.
            // Its vertical wheel input can then continue to the conversation's scroll viewer.
            bool overflow = minimumWidth > width + 1;
            grid.Width = overflow ? minimumWidth : width;
            var columnWidth = new GridLength((grid.Width - 2) / columnCount);
            foreach (var definition in grid.ColumnDefinitions) definition.Width = columnWidth;
            scroll.HorizontalScrollMode = overflow ? ScrollMode.Enabled : ScrollMode.Disabled;
            scroll.HorizontalScrollBarVisibility = overflow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (!overflow && scroll.HorizontalOffset > 0)
                scroll.ChangeView(0, null, null, true);
        }

        private static FrameworkElement CreateHorizontalRule()
        {
            return Mdl2ThemeResources.Apply(new Border
            {
                Height = 1,
                Background = GetThemeBrush("SystemControlForegroundBaseLowBrush", Color.FromArgb(255, 128, 128, 128)),
                Margin = new Thickness(0, 8, 0, 8)
            }, "Background", "SystemControlForegroundBaseLowBrush");
        }

        private static FrameworkElement CreateCodeBlock(string code, string language, double fontSize)
        {
            var textBlock = Mdl2ThemeResources.Apply(new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = fontSize - 1,
                Foreground = UiStyleService.IsMdl2
                    ? GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.Black)
                    : new SolidColorBrush(Color.FromArgb(255, 220, 220, 220)),
                TextWrapping = TextWrapping.NoWrap
            }, "Foreground", "SystemControlForegroundBaseHighBrush");
            SetTextSelectionEnabled(textBlock);

            if (UiStyleService.IsMdl2) textBlock.Inlines.Add(new Run { Text = code });
            else ParseCodeFormatting(textBlock, code, language);

            var copyButton = new Button
            {
                Content = "复制",
                FontSize = 12,
                MinWidth = 52,
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromArgb(255, 62, 62, 66)),
                Foreground = new SolidColorBrush(Colors.White),
                BorderThickness = new Thickness(0)
            };
            RestoreMdl2CodeCommand(copyButton);

            copyButton.Click += (sender, args) =>
            {
                var dataPackage = new DataPackage();
                dataPackage.SetText(code);
                Clipboard.SetContent(dataPackage);
                copyButton.Content = "已复制";
            };

            // 长命令折叠：超过 6 行或 350 字符默认收起，可展开到完整高度
            int lineCount = 1;
            foreach (char c in code)
            {
                if (c == '\n')
                    lineCount++;
            }
            bool isLongCode = lineCount > 6 || code.Length > 350;
            const double collapsedHeight = 120;
            const double expandedHeight = 360;

            var toggleButton = new Button
            {
                Content = "展开",
                FontSize = 12,
                MinWidth = 52,
                Height = 28,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(8, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromArgb(255, 62, 62, 66)),
                Foreground = new SolidColorBrush(Colors.White),
                BorderThickness = new Thickness(0),
                Visibility = isLongCode ? Visibility.Visible : Visibility.Collapsed
            };
            RestoreMdl2CodeCommand(toggleButton);

            var content = new ScrollViewer
            {
                Content = textBlock,
                Padding = new Thickness(10, 8, 10, 10),
                MaxHeight = isLongCode ? collapsedHeight : expandedHeight,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Auto
            };
            bool codeExpanded = !isLongCode;
            toggleButton.Click += (sender, args) =>
            {
                codeExpanded = !codeExpanded;
                content.MaxHeight = codeExpanded ? expandedHeight : collapsedHeight;
                toggleButton.Content = codeExpanded ? "收起" : "展开";
            };

            var header = Mdl2ThemeResources.Apply(new Grid
            {
                Tag = NonSelectableTag,
                Background = UiStyleService.IsMdl2
                    ? GetThemeBrush("SystemControlBackgroundBaseMediumLowBrush", Colors.Transparent)
                    : new SolidColorBrush(Color.FromArgb(255, 45, 45, 48)),
                Padding = new Thickness(8, 4, 4, 4)
            }, "Background", "SystemControlBackgroundBaseMediumLowBrush");
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            header.Children.Add(Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = string.IsNullOrEmpty(language) ? "代码" : language,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = UiStyleService.IsMdl2
                    ? GetThemeBrush("SystemControlForegroundBaseMediumBrush", Colors.Gray)
                    : new SolidColorBrush(Color.FromArgb(255, 190, 190, 190)),
                VerticalAlignment = VerticalAlignment.Center
            }, "Foreground", "SystemControlForegroundBaseMediumBrush"));
            Grid.SetColumn(toggleButton, 1);
            header.Children.Add(toggleButton);
            Grid.SetColumn(copyButton, 2);
            header.Children.Add(copyButton);

            var panel = new Grid();
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.Children.Add(header);
            Grid.SetRow(content, 1);
            panel.Children.Add(content);

            var card = Mdl2ThemeResources.Apply(new Border
            {
                Tag = "MarkdownCodeSurface",
                Background = UiStyleService.IsMdl2
                    ? GetThemeBrush("SystemControlBackgroundBaseLowBrush", Colors.Transparent)
                    : new SolidColorBrush(Color.FromArgb(255, 30, 30, 30)),
                BorderBrush = UiStyleService.IsMdl2
                    ? GetThemeBrush("SystemControlForegroundBaseLowBrush", Colors.Transparent)
                    : new SolidColorBrush(Color.FromArgb(255, 62, 62, 66)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 6),
                Child = panel
            }, "Background", "SystemControlBackgroundBaseLowBrush", "BorderBrush", "SystemControlForegroundBaseLowBrush");
            if (UiStyleService.IsCurrent)
            {
                Windows11VisualStyleService.StyleMarkdownCard(card);
                Windows11VisualStyleService.StyleRoundedControl(copyButton);
                Windows11VisualStyleService.StyleRoundedControl(toggleButton);
            }
            return card;
        }

        private static void ParseCodeFormatting(TextBlock textBlock, string code, string language)
        {
            var normalizedLanguage = language.ToLowerInvariant();
            var pattern = normalizedLanguage == "html" || normalizedLanguage == "xml"
                ? "<!--[\\s\\S]*?-->|</?[\\w-]+(?:\\s+[^>]*?)?/?>|\\\"(?:\\\\.|[^\\\"\\\\])*\\\"|'(?:\\\\.|[^'\\\\])*'"
                : "//.*$|#.*$|/\\*[\\s\\S]*?\\*/|\\\"(?:\\\\.|[^\\\"\\\\])*\\\"|'(?:\\\\.|[^'\\\\])*'|\\b(?:abstract|async|await|bool|break|case|catch|class|const|def|else|enum|false|finally|for|foreach|function|if|import|in|int|interface|let|namespace|new|null|private|public|return|static|string|true|try|using|var|void|while)\\b|\\b\\d+(?:\\.\\d+)?\\b";
            var lastIndex = 0;

            foreach (Match match in Regex.Matches(code, pattern, RegexOptions.Multiline))
            {
                if (match.Index > lastIndex)
                    textBlock.Inlines.Add(new Run { Text = code.Substring(lastIndex, match.Index - lastIndex) });

                var value = match.Value;
                var color = Color.FromArgb(255, 220, 220, 220);
                if (value.StartsWith("//") || value.StartsWith("#") || value.StartsWith("/*") || value.StartsWith("<!--"))
                    color = Color.FromArgb(255, 106, 153, 85);
                else if (value.StartsWith("\"") || value.StartsWith("'"))
                    color = Color.FromArgb(255, 206, 145, 120);
                else if (char.IsDigit(value[0]))
                    color = Color.FromArgb(255, 181, 206, 168);
                else if (value.StartsWith("<"))
                    color = Color.FromArgb(255, 86, 156, 214);
                else
                    color = Color.FromArgb(255, 86, 156, 214);

                textBlock.Inlines.Add(new Run
                {
                    Text = value,
                    Foreground = new SolidColorBrush(color)
                });
                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < code.Length)
                textBlock.Inlines.Add(new Run { Text = code.Substring(lastIndex) });
        }

        private static void RestoreMdl2CodeCommand(Button button)
        {
            if (!UiStyleService.IsMdl2) return;
            button.ClearValue(FrameworkElement.StyleProperty);
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
            button.ClearValue(Control.BorderThicknessProperty);
            button.Height = double.NaN;
            button.MinHeight = 32;
        }

        // Adjacent prose shares one native selection owner. Paragraph boundaries carry
        // formatting but no longer break mouse selection at every source line. Interactive
        // code/table/formula cards retain their own controls, scrolling and copy actions.
        private static void AppendTextFlow(StackPanel container, ref RichTextBlock flow, string text,
            double fontSize, int heading = 0, string prefix = null, bool quote = false)
        {
            if (flow == null)
            {
                flow = Mdl2ThemeResources.Apply(new RichTextBlock {
                    FontSize = fontSize, TextWrapping = TextWrapping.Wrap,
                    Foreground = GetThemeBrush("SystemControlForegroundBaseHighBrush", Colors.Black),
                    IsTextSelectionEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch
                }, "Foreground", "SystemControlForegroundBaseHighBrush");
                container.Children.Add(flow);
            }
            double size = fontSize;
            switch (heading) {
                case 1: size += 10; break;
                case 2: size += 7; break;
                case 3: size += 4; break;
                case 4: size += 2; break;
                case 6: size -= 1; break;
            }
            var paragraph = new Paragraph {
                FontSize = string.IsNullOrEmpty(text) ? fontSize * 0.43 : size,
                FontWeight = heading > 0 ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(prefix != null || quote ? 12 : 0, heading > 0 ? 8 : 2, 0, heading > 0 ? 4 : 2)
            };
            if (quote) paragraph.FontStyle = FontStyle.Italic;
            if (prefix != null) paragraph.Inlines.Add(new Run { Text = prefix });
            ParseInlineFormatting(paragraph.Inlines, text ?? string.Empty);
            // An empty paragraph preserves a selectable blank line between sections.
            if (paragraph.Inlines.Count == 0) paragraph.Inlines.Add(new Run { Text = string.Empty });
            flow.Blocks.Add(paragraph);
        }

        private static void ParseInlineFormatting(TextBlock tb, string text)
        {
            ParseInlineFormatting(tb.Inlines, text);
        }

        private static void ParseInlineFormatting(InlineCollection inlines, string text)
        {
            const string InlinePattern = @"`[^`\r\n]*`|!\[[^\]]*\]\([^\r\n)]*\)|\[[^\]]+\]\([^\r\n)]*\)|https?://[^\s)<>]+|(?<!\\)(?<!\$)\$(?!\$|\s)(?:\\.|[^$\\\r\n])+\$(?!\$|\d)|(?<!\\)\\\((?:\\.|[^\\\r\n])*?\\\)|\*\*\*[^*\r\n]+\*\*\*|___[^_\r\n]+___|~~[^~\r\n]+~~|\*\*[^*\r\n]+\*\*|__[^_\r\n]+__|\*[^*\r\n]+\*|_[^_\r\n]+_";
            var lastIndex = 0;

            foreach (Match match in Regex.Matches(text, InlinePattern))
            {
                if (match.Index > lastIndex)
                    inlines.Add(new Run { Text = text.Substring(lastIndex, match.Index - lastIndex) });

                var token = match.Value;
                var run = new Run();
                if (token.StartsWith("http://") || token.StartsWith("https://") || token.StartsWith("["))
                {
                    var link = Regex.Match(token, @"^\[([^\]]+)\]\(([^)]*)\)$");
                    string label = link.Success ? link.Groups[1].Value : token;
                    string address = link.Success ? link.Groups[2].Value : token;
                    Uri uri;
                    if (Uri.TryCreate(address, UriKind.Absolute, out uri) &&
                        (uri.Scheme == "http" || uri.Scheme == "https"))
                    {
                        var hyperlink = new Hyperlink { NavigateUri = uri };
                        hyperlink.Inlines.Add(new Run { Text = label });
                        inlines.Add(hyperlink);
                    }
                    else inlines.Add(new Run { Text = label });
                    lastIndex = match.Index + match.Length;
                    continue;
                }
                if (token.StartsWith("!["))
                    run.Text = token; // Keep failed image placeholders readable.
                else if (IsInlineFormulaToken(token))
                {
                    MathFormulaRenderer.AppendInlines(inlines, GetFormulaBody(token));
                    lastIndex = match.Index + match.Length;
                    continue;
                }
                else if (token.StartsWith("`"))
                {
                    run.Text = token.Substring(1, token.Length - 2);
                    run.FontFamily = new FontFamily("Consolas");
                    run.FontWeight = FontWeights.SemiBold;
                    if (!UiStyleService.IsMdl2)
                        run.Foreground = AppThemeService.IsDarkThemeActive()
                            ? new SolidColorBrush(Color.FromArgb(255, 255, 170, 170))
                            : new SolidColorBrush(Color.FromArgb(255, 139, 0, 0));
                }
                else if (token.StartsWith("~~"))
                {
                    run.Text = token.Substring(2, token.Length - 4);
                    if (!ServerConfig.Get14393CompatibilityModeEnabled() &&
                        ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Documents.TextElement", "TextDecorations"))
                        ApplyStrikethrough(run);
                }
                else if (token.StartsWith("***") || token.StartsWith("___"))
                {
                    run.Text = token.Substring(3, token.Length - 6);
                    run.FontWeight = FontWeights.Bold;
                    run.FontStyle = FontStyle.Italic;
                }
                else if (token.StartsWith("**") || token.StartsWith("__"))
                {
                    run.Text = token.Substring(2, token.Length - 4);
                    run.FontWeight = FontWeights.Bold;
                }
                else
                {
                    run.Text = token.Substring(1, token.Length - 2);
                    run.FontStyle = FontStyle.Italic;
                }

                inlines.Add(run);
                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
                inlines.Add(new Run { Text = text.Substring(lastIndex) });
        }

        private static void ApplyStrikethrough(Run run)
        {
            run.TextDecorations = TextDecorations.Strikethrough;
        }

        private static Brush GetThemeBrush(string resourceKey, Color fallbackColor)
        {
            return Application.Current.Resources[resourceKey] as Brush ?? new SolidColorBrush(fallbackColor);
        }

        private static void SetTextSelectionEnabled(TextBlock textBlock)
        {
            if (!ServerConfig.Get14393CompatibilityModeEnabled() &&
                ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBlock", "IsTextSelectionEnabled"))
            {
                textBlock.IsTextSelectionEnabled = true;
            }
        }
    }
}
