using System;
using System.Collections.Generic;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace CX_RAI.Helpers
{
    // Coordinate native text owners without flattening tables, links or message bubbles.
    public sealed class MessageSelectionHost : UserControl
    {
        internal const string ContentTag = "ConversationSelectableContent";

        private sealed class Part
        {
            internal FrameworkElement Element;
            internal object Message;
            internal MathFormulaRenderer.FormulaInfo Formula;
            internal TextPointer Start, End;
            internal Rect Bounds;
            internal readonly Dictionary<int, Rect> Characters = new Dictionary<int, Rect>();
            internal int AppliedStart = -1, AppliedEnd = -1;
            private object highlighter;
            private string selectedText;
            internal TextPointer Position(int offset)
            {
                if (offset <= Start.Offset) return Start;
                if (offset >= End.Offset) return End;
                return Start.GetPositionAtOffset(offset - Start.Offset, LogicalDirection.Forward) ?? End;
            }
            internal Rect Character(int offset)
            {
                Rect rectangle;
                if (!Characters.TryGetValue(offset, out rectangle))
                    Characters[offset] = rectangle = Position(offset).GetCharacterRect(LogicalDirection.Forward);
                return rectangle;
            }
            internal void Select(TextPointer start, TextPointer end)
            {
                if (AppliedStart == start.Offset && AppliedEnd == end.Offset) return;
                int prefixLength = 0;
                if (SupportsHighlighting)
                {
                    SelectNative(Start, start);
                    prefixLength = NativeSelectedText?.Length ?? 0;
                }
                SelectNative(start, end);
                selectedText = NativeSelectedText;
                if (SupportsHighlighting) Highlight(prefixLength, selectedText?.Length ?? 0);
                AppliedStart = start.Offset; AppliedEnd = end.Offset;
            }
            private void SelectNative(TextPointer start, TextPointer end)
            {
                var rich = Element as RichTextBlock;
                if (rich != null) rich.Select(start, end);
                else ((TextBlock)Element).Select(start, end);
            }
            private string NativeSelectedText => (Element as RichTextBlock)?.SelectedText ?? ((TextBlock)Element).SelectedText;
            internal string Text => selectedText;
            private bool SupportsHighlighting => ApiInformation.IsPropertyPresent(
                Element is RichTextBlock ? "Windows.UI.Xaml.Controls.RichTextBlock" : "Windows.UI.Xaml.Controls.TextBlock", "TextHighlighters");

            // Native selection only paints the focused owner. Explicit highlights keep
            // every selected message/cell/glyph visible without flattening the layout.
            private void Highlight(int start, int length)
            {
                var rich = Element as RichTextBlock;
                var highlights = rich != null ? rich.TextHighlighters : ((TextBlock)Element).TextHighlighters;
                if (length == 0)
                {
                    if (highlighter != null) highlights.Remove((TextHighlighter)highlighter);
                    highlighter = null;
                    return;
                }
                if (highlighter == null)
                {
                    var accent = Application.Current.Resources["SystemControlHighlightAccentBrush"] as Brush
                        ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 215));
                    var resources = Application.Current.Resources;
                    highlighter = new TextHighlighter
                    {
                        Background = resources.ContainsKey("RAI_SelectionBackgroundBrush") ? resources["RAI_SelectionBackgroundBrush"] as Brush : accent,
                        Foreground = (resources.ContainsKey("RAI_SelectionForegroundBrush") ? resources["RAI_SelectionForegroundBrush"] as Brush : null)
                            ?? Application.Current.Resources["SystemControlHighlightAltBaseHighBrush"] as Brush
                            ?? new SolidColorBrush(Windows.UI.Colors.White)
                    };
                    highlights.Add((TextHighlighter)highlighter);
                }
                var highlight = (TextHighlighter)highlighter;
                highlight.Ranges.Clear();
                highlight.Ranges.Add(new TextRange { StartIndex = start, Length = length });
            }
            internal string FullText
            {
                get
                {
                    var text = Element as TextBlock;
                    var output = new StringBuilder();
                    if (text != null)
                    {
                        if (text.Inlines.Count == 0) return text.Text;
                        AppendInlines(output, text.Inlines);
                        return output.ToString();
                    }
                    bool first = true;
                    foreach (Block block in ((RichTextBlock)Element).Blocks)
                        if (block is Paragraph paragraph)
                        {
                            if (!first) output.Append('\n');
                            AppendInlines(output, paragraph.Inlines);
                            first = false;
                        }
                    return output.ToString();
                }
            }
        }

        private static void AppendInlines(StringBuilder output, InlineCollection inlines)
        {
            foreach (Inline inline in inlines)
            {
                if (inline is Run run) output.Append(run.Text);
                else if (inline is Span span) AppendInlines(output, span.Inlines);
                else if (inline is LineBreak) output.Append('\n');
            }
        }

        private readonly List<Part> parts = new List<Part>();
        private readonly PointerEventHandler pressed, moved, released;
        private readonly HashSet<int> selected = new HashSet<int>();
        private bool dragging, coordinated;
        private uint pointerId;
        private int anchorIndex;
        private TextPointer anchor;
        private Pointer capturedPointer;
        private ScrollViewer selectionViewport;
        private DispatcherTimer autoScrollTimer;
        private Point viewportPoint;
        private bool dynamicContent = true;
        private string retainedText;
        internal bool IsSelectionEnabled { get; set; } = true;
        internal bool HasSelection { get; private set; }
        internal bool IsSelecting => dragging || HasSelection;

        internal bool ContainsSelection(DependencyObject element)
        {
            foreach (int index in selected)
                for (DependencyObject current = parts[index].Element; current != null; current = VisualTreeHelper.GetParent(current))
                    if (ReferenceEquals(current, element)) return true;
            return false;
        }

        internal void RetainSelection(DependencyObject element)
        {
            if (!ContainsSelection(element)) return;
            ResetSelection(retainCopyRange: true);
        }

        public MessageSelectionHost()
        {
            IsTabStop = true;
            pressed = Pressed; moved = Moved; released = Released;
            AddHandler(PointerPressedEvent, pressed, true);
            AddHandler(PointerMovedEvent, moved, true);
            AddHandler(PointerReleasedEvent, released, true);
            PointerCanceled += Canceled;
            PointerCaptureLost += Canceled;
            Unloaded += (sender, args) => Clear();
            AddHandler(KeyDownEvent, new KeyEventHandler(SelectionKeyDown), true);
        }

        internal void ResetSelection(bool retainCopyRange = false)
        {
            string text = retainCopyRange ? SelectedText : null;
            Clear();
            parts.Clear();
            if (text != null)
            {
                retainedText = text;
                coordinated = HasSelection = true;
            }
        }

        internal MessageSelectionHost(FrameworkElement content) : this()
        {
            dynamicContent = false;
            Content = content;
            Collect(content);
            IsTabStop = parts.Count > 1;
        }

        private void RefreshParts()
        {
            parts.Clear();
            if (Content is DependencyObject content) Collect(content);
        }

        private void Collect(DependencyObject element, object message = null, List<Part> exportParts = null,
            MathFormulaRenderer.FormulaInfo formula = null)
        {
            if (element is ButtonBase || element is TextBox) return;
            if (element is FrameworkElement chrome && Equals(chrome.Tag, MarkdownHelper.NonSelectableTag)) return;
            if (element is FrameworkElement root && Equals(root.Tag, ContentTag)) message = root;
            if (element is FrameworkElement formulaRoot && formulaRoot.Tag is MathFormulaRenderer.FormulaInfo formulaInfo) formula = formulaInfo;
            var rich = element as RichTextBlock;
            var text = element as TextBlock;
            if ((!dynamicContent || message != null) && (rich != null || (text != null && (exportParts != null || text.IsTextSelectionEnabled))))
            {
                var part = new Part { Element = (FrameworkElement)element, Message = message, Formula = formula };
                // Export must not touch pointer/selection APIs disabled on older phones.
                if (exportParts == null)
                {
                    part.Start = rich != null ? rich.ContentStart : text.ContentStart;
                    part.End = rich != null ? rich.ContentEnd : text.ContentEnd;
                }
                (exportParts ?? parts).Add(part);
                return;
            }
            var panel = element as Panel;
            if (panel != null) { foreach (var child in panel.Children) Collect(child, message, exportParts, formula); return; }
            var border = element as Border;
            if (border != null) { if (border.Child != null) Collect(border.Child, message, exportParts, formula); return; }
            var user = element as UserControl;
            if (user?.Content is DependencyObject userContent) { Collect(userContent, message, exportParts, formula); return; }
            var control = element as ContentControl;
            if (control?.Content is DependencyObject childContent) Collect(childContent, message, exportParts, formula);
        }

        private bool InteractiveSource(DependencyObject source)
        {
            for (int count = 0; source != null && !ReferenceEquals(source, this) && count < 64; count++)
            {
                if (source is ButtonBase || source is TextBox || source is ScrollBar || source is Hyperlink) return true;
                if (!(source is UIElement)) return false;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }

        private void RefreshBounds()
        {
            foreach (var part in parts)
            {
                part.Bounds = part.Element.TransformToVisual(this).TransformBounds(
                    new Rect(0, 0, part.Element.ActualWidth, part.Element.ActualHeight));
                part.Characters.Clear(); part.AppliedStart = part.AppliedEnd = -1;
            }
        }

        private int FindPart(Point point, bool insideOnly)
        {
            int closest = -1; double distance = double.MaxValue;
            for (int i = 0; i < parts.Count; i++)
            {
                Rect rectangle = parts[i].Bounds;
                if (rectangle.Width <= 0 || rectangle.Height <= 0) continue;
                if (rectangle.Contains(point)) return i;
                if (insideOnly) continue;
                double dx = Math.Max(rectangle.Left - point.X, Math.Max(0, point.X - rectangle.Right));
                double dy = Math.Max(rectangle.Top - point.Y, Math.Max(0, point.Y - rectangle.Bottom));
                double current = dx * dx + dy * dy;
                if (current < distance) { distance = current; closest = i; }
            }
            return closest;
        }

        private TextPointer HitPosition(Part part, Point point)
        {
            Point local = TransformToVisual(part.Element).TransformPoint(point);
            var rich = part.Element as RichTextBlock;
            if (rich != null) return rich.GetPositionFromPoint(local) ?? (local.Y <= 0 ? part.Start : part.End);
            if (local.Y < 0) return part.Start;
            if (local.Y > part.Element.ActualHeight) return part.End;
            // TextBlock has no GetPositionFromPoint. Locate the line by native
            // glyph geometry, then inspect that line; cache geometry for this drag.
            int low = part.Start.Offset, high = part.End.Offset;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (part.Character(middle).Bottom < local.Y) low = middle + 1;
                else high = middle;
            }
            int best = low; double bestDistance = double.MaxValue;
            for (int offset = low; offset < part.End.Offset; offset++)
            {
                Rect rectangle = part.Character(offset);
                if (rectangle.Top > local.Y && offset > low) break;
                double left = Math.Abs(local.X - rectangle.Left), right = Math.Abs(local.X - rectangle.Right);
                bool rtl = part.Element.FlowDirection == FlowDirection.RightToLeft;
                if (offset + 1 < part.End.Offset)
                {
                    Rect next = part.Character(offset + 1);
                    if (Math.Abs(next.Top - rectangle.Top) < 1 && next.Left != rectangle.Left) rtl = next.Left < rectangle.Left;
                }
                double distance = Math.Min(left, right);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = ((right < left) != rtl) ? offset + 1 : offset;
                }
            }
            return part.Position(best);
        }

        private void Pressed(object sender, PointerRoutedEventArgs args)
        {
            if (!IsSelectionEnabled || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
                !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Clear();
            if (InteractiveSource(args.OriginalSource as DependencyObject)) return;
            try
            {
                RefreshParts();
                RefreshBounds();
                Point point = args.GetCurrentPoint(this).Position;
                int index = FindPart(point, true);
                if (index < 0) return;
                anchorIndex = index; anchor = HitPosition(parts[index], point);
                pointerId = args.Pointer.PointerId; dragging = true;
                CX_RAI.Services.DiagnosticLog.Write("selection", "drag_begin", count: parts.Count);
            }
            catch (Exception ex) { Clear(); CX_RAI.Services.DiagnosticLog.Write("selection", "range_failed", status: ex.HResult); }
        }

        private void Moved(object sender, PointerRoutedEventArgs args)
        {
            if (!dragging || args.Pointer.PointerId != pointerId) return;
            if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { EndDrag(); return; }
            try
            {
                Point point = args.GetCurrentPoint(this).Position;
                int index = FindPart(point, false);
                if (index < 0 || (!coordinated && index == anchorIndex)) return;
                if (!coordinated)
                {
                    // The native text owner captures the initial mouse press. Release
                    // that owner before handing a cross-control drag to the host.
                    parts[anchorIndex].Element.ReleasePointerCapture(args.Pointer);
                    if (!CapturePointer(args.Pointer))
                    {
                        dragging = false;
                        CX_RAI.Services.DiagnosticLog.Write("selection", "capture_failed");
                        return;
                    }
                    capturedPointer = args.Pointer; coordinated = true;
                    StartAutoScroll();
                    CX_RAI.Services.DiagnosticLog.Write("selection", "range_begin", count: parts.Count);
                    Focus(FocusState.Pointer);
                }
                if (selectionViewport != null)
                    viewportPoint = TransformToVisual(selectionViewport).TransformPoint(point);
                Apply(index, HitPosition(parts[index], point));
                args.Handled = true;
            }
            catch (Exception ex) { Clear(); CX_RAI.Services.DiagnosticLog.Write("selection", "range_failed", status: ex.HResult); }
        }

        private void Apply(int focusIndex, TextPointer focus)
        {
            bool forward = focusIndex > anchorIndex || (focusIndex == anchorIndex && focus.Offset >= anchor.Offset);
            int first = Math.Min(anchorIndex, focusIndex), last = Math.Max(anchorIndex, focusIndex);
            HasSelection = first != last || anchor.Offset != focus.Offset;
            foreach (int old in new List<int>(selected))
                if (old < first || old > last) { parts[old].Select(parts[old].Start, parts[old].Start); selected.Remove(old); }
            for (int i = first; i <= last; i++)
            {
                var part = parts[i];
                part.Select(i == first ? (forward ? anchor : focus) : part.Start,
                    i == last ? (forward ? focus : anchor) : part.End);
                selected.Add(i);
            }
        }

        private void Released(object sender, PointerRoutedEventArgs args)
        {
            if (!dragging || args.Pointer.PointerId != pointerId) return;
            if (coordinated)
            {
                try
                {
                    Point point = args.GetCurrentPoint(this).Position;
                    int index = FindPart(point, false);
                    if (index >= 0) Apply(index, HitPosition(parts[index], point));
                }
                catch (Exception ex) { Clear(); CX_RAI.Services.DiagnosticLog.Write("selection", "range_failed", status: ex.HResult); }
                args.Handled = true;
            }
            EndDrag();
        }
        private void EndDrag()
        {
            dragging = false;
            StopAutoScroll();
            if (capturedPointer != null) { var pointer = capturedPointer; capturedPointer = null; ReleasePointerCapture(pointer); }
        }

        private void StartAutoScroll()
        {
            DependencyObject parent = VisualTreeHelper.GetParent(this);
            while (parent != null && !(parent is ScrollViewer)) parent = VisualTreeHelper.GetParent(parent);
            selectionViewport = parent as ScrollViewer;
            if (selectionViewport == null) return;
            if (autoScrollTimer == null)
            {
                autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                autoScrollTimer.Tick += AutoScrollTick;
            }
            autoScrollTimer.Start();
        }

        private void StopAutoScroll()
        {
            autoScrollTimer?.Stop();
            selectionViewport = null;
        }

        private void AutoScrollTick(object sender, object args)
        {
            if (!dragging || !coordinated || selectionViewport == null) { StopAutoScroll(); return; }
            double height = selectionViewport.ViewportHeight;
            if (height <= 0) return;
            const double edge = 32;
            double delta = viewportPoint.Y < edge ? -Math.Min(32, (edge - viewportPoint.Y) * 0.65) :
                viewportPoint.Y > height - edge ? Math.Min(32, (viewportPoint.Y - height + edge) * 0.65) : 0;
            if (delta == 0) return;
            try
            {
                double offset = Math.Max(0, Math.Min(selectionViewport.ScrollableHeight, selectionViewport.VerticalOffset + delta));
                selectionViewport.ChangeView(null, offset, null, true);
                Point point = selectionViewport.TransformToVisual(this).TransformPoint(viewportPoint);
                int index = FindPart(point, false);
                if (index >= 0) Apply(index, HitPosition(parts[index], point));
            }
            catch (Exception ex) { Clear(); CX_RAI.Services.DiagnosticLog.Write("selection", "scroll_failed", status: ex.HResult); }
        }

        private void Canceled(object sender, PointerRoutedEventArgs args)
        {
            // Capturing the host releases the original TextBlock capture. Its
            // bubbled notification must not cancel the newly coordinated drag.
            if (!ReferenceEquals(args.OriginalSource, this)) return;
            dragging = false; capturedPointer = null; StopAutoScroll();
        }

        internal string SelectedText
        {
            get
            {
                if (!coordinated || !HasSelection) return null;
                if (retainedText != null) return retainedText;
                return BuildCopyText(parts, selected);
            }
        }

        internal string CopyableText
        {
            get
            {
                var exportParts = new List<Part>();
                if (Content is DependencyObject content) Collect(content, exportParts: exportParts);
                return BuildCopyText(exportParts, null);
            }
        }

        private static string BuildCopyText(List<Part> source, HashSet<int> range)
        {
            var output = new StringBuilder();
            Part previous = null;
            for (int i = 0; i < source.Count; i++)
            {
                if (range != null && !range.Contains(i)) continue;
                var part = source[i];
                var cell = part.Element.Tag as MarkdownHelper.TableCellInfo;
                var previousCell = previous?.Element.Tag as MarkdownHelper.TableCellInfo;
                if (previous != null) output.Append(!ReferenceEquals(previous.Message, part.Message) ? "\n\n" :
                    part.Formula != null && ReferenceEquals(previous.Formula, part.Formula) ? "" :
                    previousCell != null && cell != null && ReferenceEquals(previousCell.Table, cell.Table) && previousCell.Row == cell.Row ? "\t" : "\n");

                int end = i;
                if (part.Formula != null && (i == 0 || !ReferenceEquals(source[i - 1].Formula, part.Formula)))
                {
                    while (end + 1 < source.Count && ReferenceEquals(source[end + 1].Formula, part.Formula)) end++;
                    bool complete = true;
                    for (int j = i; j <= end && complete; j++)
                        complete = range == null || range.Contains(j) && source[j].Text == source[j].FullText;
                    if (complete)
                    {
                        output.Append("$$").Append(part.Formula.Source).Append("$$");
                        previous = source[end];
                        i = end;
                        continue;
                    }
                }
                output.Append((range == null ? part.FullText : part.Text)?.Replace("\r\n", "\n"));
                previous = part;
            }
            return output.ToString();
        }

        private void SelectionKeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (!IsSelectionEnabled || InteractiveSource(args.OriginalSource as DependencyObject)) return;
            bool control = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
            if (control && args.Key == VirtualKey.A)
            {
                Clear(); RefreshParts();
                if (parts.Count == 0) return;
                RefreshBounds(); anchorIndex = 0; anchor = parts[0].Start; coordinated = true;
                Apply(parts.Count - 1, parts[parts.Count - 1].End); args.Handled = true;
            }
            else if (control && args.Key == VirtualKey.C && HasSelection)
            {
                string text = SelectedText;
                if (string.IsNullOrEmpty(text)) return;
                try
                {
                    var data = new DataPackage(); data.SetText(text); Clipboard.SetContent(data);
                }
                catch (Exception ex)
                {
                    CX_RAI.Services.DiagnosticLog.Write("selection", "copy_failed", status: ex.HResult);
                }
                args.Handled = true;
            }
            else if (args.Key == VirtualKey.Escape && coordinated) { Clear(); args.Handled = true; }
        }

        private void Clear()
        {
            dragging = coordinated = HasSelection = false;
            retainedText = null;
            anchor = null;
            StopAutoScroll();
            if (capturedPointer != null) { var pointer = capturedPointer; capturedPointer = null; ReleasePointerCapture(pointer); }
            foreach (int index in selected)
            { try { parts[index].Select(parts[index].Start, parts[index].Start); } catch { } }
            selected.Clear();
        }
    }
}
