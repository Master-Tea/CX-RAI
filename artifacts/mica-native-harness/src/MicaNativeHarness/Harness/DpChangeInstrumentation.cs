using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace MicaNativeHarness.Harness
{
    internal sealed class DpWindowResult
    {
        public int Total;
        public int BrushChurn;
        public int DistinctBrushes;
        public string Summary;
    }

    // Counts real XAML dependency-property mutations (not simulated calls) on the
    // live tree. Each attached element reports Background/Foreground/BorderBrush
    // changes through RegisterPropertyChangedCallback.
    internal static class DpChangeInstrumentation
    {
        private sealed class Entry
        {
            public string Key;
            public DependencyProperty Property;
            public long Token;
            public Brush LastBrush;
            public bool HasLast;
            public int Changes;
        }

        private sealed class ElementState
        {
            public readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>();
        }

        private static readonly ConditionalWeakTable<DependencyObject, ElementState> States =
            new ConditionalWeakTable<DependencyObject, ElementState>();
        private static readonly HashSet<Brush> WindowBrushes = new HashSet<Brush>(ReferenceComparer.Instance);
        private static readonly List<WeakReference> Owners = new List<WeakReference>();
        private static int _windowTotal;
        private static int _windowChurn;
        private static int _lifetimeTotal;
        public static int LifetimeChanges { get { return _lifetimeTotal; } }

        public static void AttachTree(DependencyObject root)
        {
            if (root == null) return;
            Attach(root);
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++) AttachTree(VisualTreeHelper.GetChild(root, i));
        }

        public static void Attach(DependencyObject element)
        {
            if (element == null) return;
            ElementState state;
            if (!States.TryGetValue(element, out state))
            {
                state = new ElementState(); States.Add(element, state); Owners.RemoveAll(weak => !weak.IsAlive || ReferenceEquals(weak.Target, element)); Owners.Add(new WeakReference(element));
                var framework = element as FrameworkElement;
                if (framework != null) framework.Unloaded += OnUnloaded;
            }

            var border = element as Border;
            if (border != null) Register(border, Border.BackgroundProperty, "Background", border.Background, state);

            var panel = element as Panel;
            if (panel != null) Register(panel, Panel.BackgroundProperty, "Background", panel.Background, state);

            var control = element as Control;
            if (control != null)
            {
                Register(control, Control.BackgroundProperty, "Background", control.Background, state);
                Register(control, Control.ForegroundProperty, "Foreground", control.Foreground, state);
                Register(control, Control.BorderBrushProperty, "BorderBrush", control.BorderBrush, state);
            }

            var text = element as TextBlock;
            if (text != null) Register(text, TextBlock.ForegroundProperty, "Foreground", text.Foreground, state);
        }

        private static void Register(DependencyObject owner, DependencyProperty property, string propertyName, Brush initial, ElementState state)
        {
            if (owner == null || property == null) return;
            string key = owner.GetType().Name + ":" + propertyName;
            if (state.Entries.ContainsKey(key)) return;

            var entry = new Entry { Key = key, LastBrush = initial, HasLast = initial != null };
            state.Entries[key] = entry;
            entry.Property = property;
            entry.Token = owner.RegisterPropertyChangedCallback(property, (sender, dp) => OnChanged(sender, propertyName));
        }

        private static void OnChanged(DependencyObject sender, string propertyName)
        {
            ElementState state;
            if (!States.TryGetValue(sender, out state)) return;
            string key = sender.GetType().Name + ":" + propertyName;
            Entry entry;
            if (!state.Entries.TryGetValue(key, out entry)) return;

            entry.Changes++;
            _windowTotal++;
            _lifetimeTotal++;

            Brush brush = null;
            var control = sender as Control;
            if (control != null)
            {
                if (propertyName == "Background") brush = control.Background;
                else if (propertyName == "Foreground") brush = control.Foreground;
                else if (propertyName == "BorderBrush") brush = control.BorderBrush;
            }
            else
            {
                var border = sender as Border;
                if (border != null && propertyName == "Background") brush = border.Background;
                else
                {
                    var panel = sender as Panel;
                    if (panel != null && propertyName == "Background") brush = panel.Background;
                    else
                    {
                        var text = sender as TextBlock;
                        if (text != null && propertyName == "Foreground") brush = text.Foreground;
                    }
                }
            }

            if (brush != null && !ReferenceEquals(brush, entry.LastBrush)) _windowChurn++;
            entry.LastBrush = brush;
            entry.HasLast = brush != null;
            if (brush != null) WindowBrushes.Add(brush);
        }

        private static void OnUnloaded(object sender, RoutedEventArgs args) { Detach(sender as DependencyObject); }
        private static void Detach(DependencyObject owner)
        {
            ElementState state;
            if (owner == null || !States.TryGetValue(owner, out state)) return;
            foreach (var entry in state.Entries.Values) { owner.UnregisterPropertyChangedCallback(entry.Property, entry.Token); entry.LastBrush = null; }
            var framework = owner as FrameworkElement;
            if (framework != null) framework.Unloaded -= OnUnloaded;
            state.Entries.Clear(); States.Remove(owner);
        }
        public static void DetachTree(DependencyObject root)
        {
            if (root == null) return;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) DetachTree(VisualTreeHelper.GetChild(root, i));
            Detach(root);
        }
        public static void DetachAll()
        {
            foreach (var weak in Owners) Detach(weak.Target as DependencyObject);
            Owners.Clear(); ReleaseWindowReferences();
        }
        public static int ActiveCallbacks
        {
            get {
                int count = 0;
                foreach (var weak in Owners) { var owner = weak.Target as DependencyObject; ElementState state; if (owner != null && States.TryGetValue(owner, out state)) count += state.Entries.Count; }
                return count;
            }
        }
        public static void ReleaseWindowReferences() { WindowBrushes.Clear(); }

        public static void BeginWindow()
        {
            _windowTotal = 0;
            _windowChurn = 0;
            WindowBrushes.Clear();
        }

        public static DpWindowResult EndWindow()
        {
            return new DpWindowResult
            {
                Total = _windowTotal,
                BrushChurn = _windowChurn,
                DistinctBrushes = WindowBrushes.Count,
                Summary = "dp_changes=" + _windowTotal + ";brush_object_churn=" + _windowChurn + ";distinct_brushes=" + WindowBrushes.Count + ";lifetime=" + _lifetimeTotal
            };
        }

        private sealed class ReferenceComparer : IEqualityComparer<Brush>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public bool Equals(Brush x, Brush y) { return ReferenceEquals(x, y); }
            public int GetHashCode(Brush obj) { return RuntimeHelpers.GetHashCode(obj); }
        }
    }
}