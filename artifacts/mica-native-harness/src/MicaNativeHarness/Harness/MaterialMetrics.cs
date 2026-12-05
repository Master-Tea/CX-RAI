using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using MicaNativeHarness.Stubs;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MicaNativeHarness.Harness
{
    internal sealed class MaterialMetricsSnapshot
    {
        public string Name;
        public int Sweep;
        public int ElementCount;
        public int BrushSlotCount;
        public int HostBackdropBackgrounds;
        public int AcrylicCount;
        public int SolidCount;
        public int ImageBrushCount;
        public int OtherBrushCount;
        public int DistinctBrushObjects;
        public int RepeatedBrushObjects;
        public int RepeatedSolidSlots;
        public int RepeatedAcrylicSlots;
        public int DpChanges;
        public int DpBrushChurn;
        public int DpDistinctBrushes;
        public string DpSummary;
        public string BrushTypeSummary;
        public string Totals;
        public string Markdown;
        public string BrushRecords;

        public string ToJsonFragment()
        {
            var sb = new StringBuilder();
            sb.Append('{');
            sb.Append("\"name\":").Append(MaterialMetrics.JsonString(Name)).Append(',');
            sb.Append("\"sweep\":").Append(Sweep).Append(',');
            sb.Append("\"elements\":").Append(ElementCount).Append(',');
            sb.Append("\"brush_slots\":").Append(BrushSlotCount).Append(',');
            sb.Append("\"host_backdrop_backgrounds\":").Append(HostBackdropBackgrounds).Append(',');
            sb.Append("\"distinct_brush_objects\":").Append(DistinctBrushObjects).Append(',');
            sb.Append("\"repeated_brush_objects\":").Append(RepeatedBrushObjects).Append(',');
            sb.Append("\"repeated_solid_slots\":").Append(RepeatedSolidSlots).Append(',');
            sb.Append("\"repeated_acrylic_slots\":").Append(RepeatedAcrylicSlots).Append(',');
            sb.Append("\"dp_changes\":").Append(DpChanges).Append(',');
            sb.Append("\"dp_brush_object_churn\":").Append(DpBrushChurn).Append(',');
            sb.Append("\"dp_distinct_brushes\":").Append(DpDistinctBrushes).Append(',');
            sb.Append("\"dp_summary\":").Append(MaterialMetrics.JsonString(DpSummary)).Append(',');
            sb.Append("\"brush_type_summary\":").Append(MaterialMetrics.JsonString(BrushTypeSummary));
            sb.Append('}');
            return sb.ToString();
        }
    }

    internal static class MaterialMetrics
    {
        private sealed class BrushRecord
        {
            public Brush Object;
            public BrushKind Kind;
            public int HostBackdropBackgrounds;
            public string TypeName;
            public string Detail;
            public readonly Dictionary<string, int> SlotCounts = new Dictionary<string, int>();
        }

        private sealed class BrushReferenceComparer : IEqualityComparer<Brush>
        {
            public static readonly BrushReferenceComparer Instance = new BrushReferenceComparer();
            public bool Equals(Brush x, Brush y) { return ReferenceEquals(x, y); }
            public int GetHashCode(Brush obj) { return RuntimeHelpers.GetHashCode(obj); }
        }

        private static readonly List<BrushRecord> Records = new List<BrushRecord>();
        private static readonly Dictionary<Brush, BrushRecord> RecordMap =
            new Dictionary<Brush, BrushRecord>(BrushReferenceComparer.Instance);

        public static Task<MaterialMetricsSnapshot> CaptureAsync(string name, FrameworkElement probe, int sweep, DpWindowResult dpResult)
        {
            FrameworkElement[] probes = probe == null ? new FrameworkElement[0] : new[] { probe };
            return CaptureCoreAsync(name, probes, sweep, dpResult);
        }

        public static Task<MaterialMetricsSnapshot> CaptureAsync(string name, FrameworkElement[] probes, int sweep, DpWindowResult dpResult)
        {
            return CaptureCoreAsync(name, probes, sweep, dpResult);
        }

        private static async Task<MaterialMetricsSnapshot> CaptureCoreAsync(string name, FrameworkElement[] probes, int sweep, DpWindowResult dpResult)
        {
            Records.Clear();
            RecordMap.Clear();

            var counters = new Counters();
            if (probes != null && probes.Length > 0 && probes[0] != null)
            {
                await probes[0].Dispatcher.RunAsync(CoreDispatcherPriority.High, () =>
                {
                    foreach (FrameworkElement probe in probes)
                    {
                        if (probe == null) continue;
                        var stack = new Stack<DependencyObject>();
                        stack.Push(probe);
                        while (stack.Count > 0)
                        {
                            DependencyObject element = stack.Pop();
                            counters.Elements++;

                            var border = element as Border;
                            if (border != null) CountBorder(border, counters);
                            var panel = element as Panel;
                            if (panel != null) CountElement(border != null ? null : element, panel.Background, element is Control, false, counters, "Background");
                            var control = element as Control;
                            if (control != null) CountControl(control, counters);
                            var text = element as TextBlock;
                            if (text != null) CountElement(element, text.Foreground, false, false, counters, "Foreground");

                            int childCount = VisualTreeHelper.GetChildrenCount(element);
                            for (int i = 0; i < childCount; i++) stack.Push(VisualTreeHelper.GetChild(element, i));
                        }
                    }
                });
            }

            var distinctByKind = new Dictionary<BrushKind, int>();
            var typeCounts = new Dictionary<string, int>();
            foreach (BrushRecord record in Records)
            {
                int typeCount;
                if (!typeCounts.TryGetValue(record.TypeName, out typeCount)) typeCount = 0;
                typeCounts[record.TypeName] = typeCount + 1;

                int kindCount;
                if (!distinctByKind.TryGetValue(record.Kind, out kindCount)) kindCount = 0;
                distinctByKind[record.Kind] = kindCount + 1;
            }

            int repeatedTotal = 0;
            int repeatedSolid = 0;
            int repeatedAcrylic = 0;
            var repeatedSlotSummary = new Dictionary<string, int>();
            foreach (BrushRecord record in Records)
            {
                int occurrences = 0;
                foreach (KeyValuePair<string, int> slot in record.SlotCounts) occurrences += slot.Value;
                int repeats = occurrences - 1;
                if (repeats <= 0) continue;

                repeatedTotal += repeats;
                if (record.Kind == BrushKind.Solid) repeatedSolid += repeats;
                else if (record.Kind == BrushKind.Acrylic) repeatedAcrylic += repeats;

                string slotName = TopSlot(record);
                int summaryCount;
                if (!repeatedSlotSummary.TryGetValue(slotName, out summaryCount)) summaryCount = 0;
                repeatedSlotSummary[slotName] = summaryCount + repeats;
            }

            var markdown = new StringBuilder();
            markdown.Append("- elements ").Append(counters.Elements)
                .Append(" | brush slots ").Append(Records.Count)
                .Append(" | host-backdrop bg ").Append(counters.HostBackdropBackgrounds)
                .Append(" | distinct objects ").Append(Records.Count)
                .Append(" | repeated ").Append(repeatedTotal).AppendLine();
            markdown.Append("- acrylic ").Append(counters.Acrylic)
                .Append(" | solid ").Append(counters.Solid)
                .Append(" | image ").Append(counters.Image)
                .Append(" | other ").Append(counters.Other).AppendLine();
            markdown.Append("- repeated solid ").Append(repeatedSolid).Append(" | repeated acrylic ").Append(repeatedAcrylic).AppendLine();
            if (dpResult != null) markdown.Append("- ").Append(dpResult.Summary).AppendLine();
            AppendTopRepeatedSlots(markdown, repeatedSlotSummary);

            var recordLines = new StringBuilder();
            foreach (BrushRecord record in Records)
            {
                int occurrences = 0;
                foreach (KeyValuePair<string, int> slot in record.SlotCounts) occurrences += slot.Value;
                recordLines.Append("brush\t").Append(record.Kind).Append('\t').Append(occurrences).Append("x\t")
                    .Append(TopSlot(record)).Append('\t').Append(record.TypeName).Append('\t')
                    .Append(record.HostBackdropBackgrounds).Append(" hostbg\t").Append(record.Detail ?? string.Empty).AppendLine();
            }

            var snapshot = new MaterialMetricsSnapshot
            {
                Name = name ?? "unnamed",
                Sweep = sweep,
                ElementCount = counters.Elements,
                BrushSlotCount = Records.Count,
                HostBackdropBackgrounds = counters.HostBackdropBackgrounds,
                AcrylicCount = counters.Acrylic,
                SolidCount = counters.Solid,
                ImageBrushCount = counters.Image,
                OtherBrushCount = counters.Other,
                DistinctBrushObjects = Records.Count,
                RepeatedBrushObjects = repeatedTotal,
                RepeatedSolidSlots = repeatedSolid,
                RepeatedAcrylicSlots = repeatedAcrylic,
                DpChanges = dpResult == null ? 0 : dpResult.Total,
                DpBrushChurn = dpResult == null ? 0 : dpResult.BrushChurn,
                DpDistinctBrushes = dpResult == null ? 0 : dpResult.DistinctBrushes,
                DpSummary = dpResult == null ? string.Empty : dpResult.Summary,
                BrushTypeSummary = SummarizeTypes(typeCounts) + (distinctByKind.ContainsKey(BrushKind.Acrylic) ? "; acrylicDistinct=" + distinctByKind[BrushKind.Acrylic] : string.Empty),
                Totals = "elements=" + counters.Elements + "; brushSlots=" + Records.Count + "; hostBackdrop=" + counters.HostBackdropBackgrounds,
                Markdown = markdown.ToString().TrimEnd(),
                BrushRecords = recordLines.ToString().TrimEnd()
            };
            Records.Clear(); RecordMap.Clear();
            return snapshot;
        }

        public static void ReleaseReferences() { Records.Clear(); RecordMap.Clear(); }

        private sealed class Counters
        {
            public int Elements;
            public int Acrylic;
            public int Solid;
            public int Image;
            public int Other;
            public int HostBackdropBackgrounds;
        }

        private static void CountBorder(Border border, Counters counters)
        {
            CountBrush("Border#" + DescribeElement(border) + ".Background", border.Background, true, counters);
            CountBrush("Border#" + DescribeElement(border) + ".BorderBrush", border.BorderBrush, false, counters);
        }

        private static void CountControl(Control control, Counters counters)
        {
            string prefix = control.GetType().Name + "#" + DescribeElement(control);
            CountBrush(prefix + ".Background", control.Background, true, counters);
            CountBrush(prefix + ".Foreground", control.Foreground, false, counters);
            CountBrush(prefix + ".BorderBrush", control.BorderBrush, false, counters);
        }

        private static void CountElement(DependencyObject element, Brush brush, bool isControl, bool isBorder, Counters counters, string property)
        {
            if (brush == null) return;
            string prefix = element.GetType().Name + "#" + DescribeElement(element as FrameworkElement);
            CountBrush(prefix + "." + property, brush, property == "Background", counters);
        }

        private static void AppendTopRepeatedSlots(StringBuilder markdown, Dictionary<string, int> repeatedSlots)
        {
            if (repeatedSlots.Count == 0) return;
            markdown.Append("- top repeated slots: ");
            int index = 0;
            foreach (KeyValuePair<string, int> pair in repeatedSlots)
            {
                if (index > 0) markdown.Append(", ");
                markdown.Append(pair.Key).Append(" x").Append(pair.Value);
                index++;
                if (index >= 6) break;
            }
            markdown.AppendLine();
        }

        private static string TopSlot(BrushRecord record)
        {
            string best = "unknown";
            int bestCount = 0;
            foreach (KeyValuePair<string, int> pair in record.SlotCounts)
            {
                if (pair.Value <= bestCount) continue;
                best = pair.Key;
                bestCount = pair.Value;
            }
            return best;
        }

        private static string DescribeElement(FrameworkElement element)
        {
            if (element == null) return "(null)";
            string name = string.IsNullOrEmpty(element.Name) ? "(unnamed)" : element.Name;
            string tag = element.Tag as string;
            if (!string.IsNullOrEmpty(tag)) name = name + "[" + tag + "]";
            return element.GetType().Name + "#" + name;
        }

        private static string SummarizeTypes(Dictionary<string, int> typeCounts)
        {
            var sb = new StringBuilder();
            int index = 0;
            foreach (KeyValuePair<string, int> pair in typeCounts)
            {
                if (index > 0) sb.Append("; ");
                sb.Append(pair.Key).Append('=').Append(pair.Value);
                index++;
            }
            return sb.ToString();
        }

        private static void CountBrush(string slot, Brush brush, bool isBackground, Counters counters)
        {
            if (brush == null) return;
            var solidBrush = brush as SolidColorBrush;
            if (solidBrush != null && solidBrush.Color.A == 0) return;

            bool isHostBackdropAcrylic = false;
            BrushKind kind;
            var acrylicBrush = brush as AcrylicBrush;
            if (acrylicBrush != null)
            {
                kind = BrushKind.Acrylic;
                counters.Acrylic++;
                object source = ReadProperty(acrylicBrush, "BackgroundSource");
                if (source != null && string.Equals(source.ToString(), "HostBackdrop", StringComparison.Ordinal))
                {
                    isHostBackdropAcrylic = true;
                }
                if (isHostBackdropAcrylic && isBackground) counters.HostBackdropBackgrounds++;
            }
            else if (brush is ImageBrush) { kind = BrushKind.Image; counters.Image++; }
            else if (solidBrush != null) { kind = BrushKind.Solid; counters.Solid++; }
            else { kind = BrushKind.Other; counters.Other++; }

            BrushRecord record;
            if (!RecordMap.TryGetValue(brush, out record))
            {
                record = new BrushRecord
                {
                    Object = brush,
                    Kind = kind,
                    TypeName = brush.GetType().FullName,
                    Detail = Describe(brush)
                };
                RecordMap.Add(brush, record);
                Records.Add(record);
            }
            if (isHostBackdropAcrylic && isBackground) record.HostBackdropBackgrounds++;

            int count;
            if (!record.SlotCounts.TryGetValue(slot, out count)) count = 0;
            record.SlotCounts[slot] = count + 1;
        }

        private static string Describe(Brush brush)
        {
            var acrylicBrush = brush as AcrylicBrush;
            if (acrylicBrush != null)
            {
                object tint = ReadProperty(acrylicBrush, "TintColor");
                object opacity = ReadProperty(acrylicBrush, "TintOpacity");
                object source = ReadProperty(acrylicBrush, "BackgroundSource");
                return "tint=" + (tint ?? "n/a") + "; tintOpacity=" + (opacity ?? "n/a") + "; source=" + (source ?? "n/a");
            }
            var solidBrush = brush as SolidColorBrush;
            if (solidBrush != null) return solidBrush.Color.ToString();
            var imageBrush = brush as ImageBrush;
            if (imageBrush != null) return "image=" + imageBrush.ImageSource;
            return brush.ToString();
        }

        private static object ReadProperty(object instance, string propertyName)
        {
            if (instance == null) return null;
            PropertyInfo property = instance.GetType().GetProperty(propertyName);
            if (property == null) return null;
            try { return property.GetValue(instance); }
            catch { return null; }
        }

        internal static string JsonString(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 8);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}