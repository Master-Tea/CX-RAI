using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Foundation.Metadata;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using CX_RAI.Models;

namespace CX_RAI.Helpers
{
    // Keep formula glyphs native/selectable; no WebView or network renderer is needed.
    internal static class MathFormulaRenderer
    {
        internal sealed class FormulaInfo
        {
            internal string Source;
        }

        private sealed class Node
        {
            internal string Kind = "text", Text = "";
            internal readonly List<Node> Children = new List<Node>();
            internal readonly List<List<Node>> Rows = new List<List<Node>>();
            internal Node Upper, Lower;
        }

        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>
        {
            { "alpha", "\u03b1" }, { "beta", "\u03b2" }, { "gamma", "\u03b3" }, { "delta", "\u03b4" },
            { "epsilon", "\u03b5" }, { "varepsilon", "\u03b5" }, { "zeta", "\u03b6" }, { "eta", "\u03b7" },
            { "theta", "\u03b8" }, { "vartheta", "\u03d1" }, { "iota", "\u03b9" }, { "kappa", "\u03ba" },
            { "lambda", "\u03bb" }, { "mu", "\u03bc" }, { "nu", "\u03bd" }, { "xi", "\u03be" },
            { "pi", "\u03c0" }, { "rho", "\u03c1" }, { "sigma", "\u03c3" }, { "tau", "\u03c4" },
            { "upsilon", "\u03c5" }, { "phi", "\u03c6" }, { "varphi", "\u03d5" }, { "chi", "\u03c7" },
            { "psi", "\u03c8" }, { "omega", "\u03c9" }, { "Gamma", "\u0393" }, { "Delta", "\u0394" },
            { "Theta", "\u0398" }, { "Lambda", "\u039b" }, { "Xi", "\u039e" }, { "Pi", "\u03a0" },
            { "Sigma", "\u03a3" }, { "Phi", "\u03a6" }, { "Psi", "\u03a8" }, { "Omega", "\u03a9" },
            { "sum", "\u2211" }, { "prod", "\u220f" }, { "int", "\u222b" }, { "iint", "\u222c" },
            { "iiint", "\u222d" }, { "vdots", "\u22ee" }, { "ddots", "\u22f1" },
            { "oint", "\u222e" }, { "partial", "\u2202" }, { "nabla", "\u2207" }, { "infty", "\u221e" },
            { "times", "\u00d7" }, { "cdot", "\u00b7" }, { "div", "\u00f7" }, { "pm", "\u00b1" },
            { "mp", "\u2213" }, { "le", "\u2264" }, { "leq", "\u2264" }, { "ge", "\u2265" },
            { "geq", "\u2265" }, { "ne", "\u2260" }, { "neq", "\u2260" }, { "approx", "\u2248" },
            { "equiv", "\u2261" }, { "sim", "\u223c" }, { "propto", "\u221d" }, { "in", "\u2208" },
            { "notin", "\u2209" }, { "subset", "\u2282" }, { "subseteq", "\u2286" }, { "cup", "\u222a" },
            { "cap", "\u2229" }, { "emptyset", "\u2205" }, { "forall", "\u2200" }, { "exists", "\u2203" },
            { "to", "\u2192" }, { "rightarrow", "\u2192" }, { "leftarrow", "\u2190" },
            { "Rightarrow", "\u21d2" }, { "Leftrightarrow", "\u21d4" }, { "leftrightarrow", "\u2194" },
            { "ldots", "\u2026" }, { "cdots", "\u22ef" }, { "vert", "|" }, { "lvert", "|" },
            { "rvert", "|" }, { "Vert", "\u2016" }, { "langle", "\u27e8" }, { "rangle", "\u27e9" },
            { "quad", "\u2003" }, { "qquad", "\u2003\u2003" }, { " ", " " }, { ",", "\u2009" },
            { ";", "\u2002" }, { ":", "\u2005" }, { "!", "" }, { "{", "{" }, { "}", "}" },
            { "%", "%" }, { "$", "$" }, { "_", "_" }, { "#", "#" }, { "&", "&" }, { "\\", "\n" }
        };

        private sealed class Parser
        {
            private readonly string source;
            private int position, depth;
            private readonly Budget budget;
            internal bool Incomplete { get; private set; }
            internal bool Unsupported { get; private set; }
            internal Parser(string value, int nesting = 0, Budget sharedBudget = null)
            { source = value ?? ""; depth = nesting; budget = sharedBudget ?? new Budget(); }

            internal Node ReadRow(bool group = false)
            {
                var row = new Node { Kind = "row" };
                bool closed = !group;
                while (position < source.Length)
                {
                    if (group && source[position] == '}') { position++; closed = true; break; }
                    if (budget.Remaining-- <= 0)
                    {
                        Incomplete = true;
                        position = source.Length;
                        break;
                    }
                    int before = position;
                    Node atom = ReadAtom();
                    if (atom.Kind == "operator")
                    {
                        SkipWhitespace();
                        if (StartsWith("\\limits")) position += 7;
                        else if (StartsWith("\\nolimits")) { position += 9; atom.Kind = "text"; }
                        SkipWhitespace();
                    }
                    while (position < source.Length && (source[position] == '^' || source[position] == '_'))
                    {
                        bool upper = source[position++] == '^';
                        var argument = ReadArgument();
                        if (atom.Kind != "script") atom = new Node { Kind = "script", Children = { atom } };
                        if (upper) atom.Upper = argument; else atom.Lower = argument;
                        int afterArgument = position;
                        SkipWhitespace();
                        if (position >= source.Length || source[position] != '^' && source[position] != '_') position = afterArgument;
                    }
                    row.Children.Add(atom);
                    if (position == before) position++;
                }
                if (!closed) Incomplete = true;
                return row;
            }

            private Node ReadArgument()
            {
                while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
                if (position >= source.Length) { Incomplete = true; return new Node(); }
                return ReadAtom();
            }

            private string ReadLiteralGroup()
            {
                while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
                if (position >= source.Length || source[position] != '{') { Incomplete = true; return ""; }
                int start = ++position, nesting = 1;
                while (position < source.Length)
                {
                    char current = source[position++];
                    if (current == '\\' && position < source.Length) { position++; continue; }
                    if (current == '{') nesting++;
                    else if (current == '}' && --nesting == 0) return source.Substring(start, position - start - 1);
                }
                Incomplete = true;
                return source.Substring(start);
            }

            private Node ReadAtom()
            {
                if (position >= source.Length) return new Node();
                if (depth >= 32)
                {
                    Incomplete = true;
                    return new Node { Text = source[position++].ToString() };
                }
                depth++;
                try { return ReadAtomCore(); }
                finally { depth--; }
            }

            private Node ReadAtomCore()
            {
                char current = source[position++];
                if (current == '{')
                    return ReadRow(true);
                if (current == '}') Incomplete = true;
                if (current != '\\') return new Node { Text = current.ToString() };
                int start = position;
                while (position < source.Length && char.IsLetter(source[position])) position++;
                if (position == start && position < source.Length) position++;
                string command = source.Substring(start, position - start), symbol;
                if (command == "begin") return ReadEnvironment(start - 1);
                if (command == "frac" || command == "dfrac" || command == "tfrac")
                    return new Node { Kind = "fraction", Children = { ReadArgument(), ReadArgument() } };
                if (command == "sqrt")
                {
                    Node index = null;
                    if (position < source.Length && source[position] == '[')
                    {
                        int close = source.IndexOf(']', position + 1);
                        if (close >= 0)
                        {
                            index = ParseChild(source.Substring(position + 1, close - position - 1));
                            position = close + 1;
                        }
                    }
                    return new Node { Kind = "root", Upper = index, Children = { ReadArgument() } };
                }
                if (command == "text" || command == "mathrm" || command == "operatorname")
                    return new Node { Kind = "roman", Text = ReadLiteralGroup() };
                if (command == "mathbf" || command == "mathit")
                    return new Node { Kind = command == "mathbf" ? "bold" : "italic", Children = { ReadArgument() } };
                if (command == "left" || command == "right")
                {
                    if (position < source.Length && source[position] == '.') { position++; return new Node(); }
                    return ReadArgument();
                }
                if (command == "displaystyle" || command == "textstyle" || command == "limits" || command == "nolimits")
                    return new Node();
                if (command == "sin" || command == "cos" || command == "tan" || command == "log" ||
                    command == "ln" || command == "exp" || command == "lim" || command == "max" || command == "min" ||
                    command == "det" || command == "gcd" || command == "sup" || command == "inf")
                    return new Node { Kind = "roman", Text = command };
                if (command == "sum" || command == "prod" || command == "int" || command == "iint" || command == "iiint" || command == "oint")
                    return new Node { Kind = "operator", Text = Symbols[command] };
                // Unknown commands remain visible instead of silently losing their backslash.
                if (Symbols.TryGetValue(command, out symbol)) return new Node { Text = symbol };
                Unsupported = true;
                return new Node { Text = "\\" + command };
            }

            private bool StartsWith(string value)
            {
                return position + value.Length <= source.Length &&
                    string.CompareOrdinal(source, position, value, 0, value.Length) == 0;
            }

            private void SkipWhitespace()
            {
                while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
            }

            private Node ParseChild(string value)
            {
                var child = new Parser(value, depth + 1, budget);
                Node parsed = child.ReadRow();
                Incomplete |= child.Incomplete;
                Unsupported |= child.Unsupported;
                return parsed;
            }

            private Node ReadEnvironment(int start)
            {
                string name = ReadLiteralGroup();
                bool supported = name == "matrix" || name == "pmatrix" || name == "bmatrix" ||
                    name == "Bmatrix" || name == "vmatrix" || name == "Vmatrix" || name == "cases" ||
                    name == "aligned" || name == "align" || name == "align*" || name == "gathered";
                int bodyStart = position, nesting = 1, bodyEnd = -1;
                var marker = new Regex(@"\\(begin|end)\{([^}]+)\}");
                for (Match match = marker.Match(source, position); match.Success; match = match.NextMatch())
                {
                    nesting += match.Groups[1].Value == "begin" ? 1 : -1;
                    if (nesting != 0) continue;
                    bodyEnd = match.Index;
                    position = match.Index + match.Length;
                    if (match.Groups[2].Value != name) supported = false;
                    break;
                }
                if (bodyEnd < 0)
                {
                    Incomplete = true;
                    position = source.Length;
                    return new Node { Text = source.Substring(start) };
                }
                if (!supported) return new Node { Text = source.Substring(start, position - start) };

                var environment = new Node { Kind = "environment", Text = name };
                var row = new List<Node>();
                int cellStart = bodyStart, braces = 0, environments = 0;
                for (int index = bodyStart; index <= bodyEnd; index++)
                {
                    bool last = index == bodyEnd;
                    char current = last ? '\0' : source[index];
                    if (!last && current == '\\')
                    {
                        Match nested = marker.Match(source, index);
                        if (nested.Success && nested.Index == index)
                        {
                            environments += nested.Groups[1].Value == "begin" ? 1 : -1;
                            index += nested.Length - 1;
                            continue;
                        }
                        if (index + 1 < bodyEnd && source[index + 1] != '\\') { index++; continue; }
                    }
                    bool rowBreak = !last && current == '\\' && index + 1 < bodyEnd && source[index + 1] == '\\' && braces == 0 && environments == 0;
                    bool cellBreak = !last && current == '&' && braces == 0 && environments == 0;
                    if (last || rowBreak || cellBreak)
                    {
                        row.Add(ParseChild(source.Substring(cellStart, index - cellStart).Trim()));
                        if (row.Count > 12) return new Node { Text = source.Substring(start, position - start) };
                        if (last || rowBreak)
                        {
                            environment.Rows.Add(row);
                            if (environment.Rows.Count > 32) return new Node { Text = source.Substring(start, position - start) };
                            row = new List<Node>();
                        }
                        if (rowBreak) index++;
                        cellStart = index + 1;
                        continue;
                    }
                    if (current == '{') braces++;
                    else if (current == '}') braces--;
                }
                return environment;
            }

            internal sealed class Budget
            {
                internal int Remaining = 4096;
            }
        }

        internal static FrameworkElement Render(string formula, double fontSize, Brush foreground)
        {
            formula = formula ?? string.Empty;
            var parser = new Parser(formula);
            Node parsed = formula.Length <= 16384 ? parser.ReadRow() : null;
            var content = parsed == null || parser.Incomplete || parser.Unsupported
                ? Glyph(formula, fontSize, foreground, true) : Layout(parsed, fontSize, foreground);
            content.Tag = new FormulaInfo { Source = formula ?? string.Empty };
            return content;
        }

        private static TextBlock Glyph(string text, double size, Brush foreground, bool roman = false, bool bold = false)
        {
            var block = Mdl2ThemeResources.Apply(new TextBlock
            {
                Text = text, FontFamily = new FontFamily("Cambria Math"), FontSize = size,
                FontStyle = roman ? FontStyle.Normal : FontStyle.Italic, Foreground = foreground,
                TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal
            }, "Foreground", "SystemControlForegroundBaseHighBrush");
            if (!ServerConfig.Get14393CompatibilityModeEnabled() &&
                ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBlock", "IsTextSelectionEnabled"))
                block.IsTextSelectionEnabled = true;
            return block;
        }

        private static FrameworkElement Layout(Node node, double size, Brush foreground, bool bold = false)
        {
            bold = bold || node.Kind == "bold";
            if (node.Kind == "text" || node.Kind == "roman" || node.Kind == "operator")
                return Glyph(node.Text, node.Kind == "operator" ? size * 1.8 : size, foreground, node.Kind != "text", bold);
            if (node.Kind == "environment") return LayoutEnvironment(node, size, foreground, bold);
            if (node.Kind == "row" || node.Kind == "bold" || node.Kind == "italic")
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var text = new StringBuilder();
                foreach (var child in node.Children)
                {
                    if (child.Kind == "text") { text.Append(child.Text); continue; }
                    if (text.Length > 0) { row.Children.Add(Glyph(text.ToString(), size, foreground, bold: bold)); text.Clear(); }
                    row.Children.Add(Layout(child, size, foreground, bold));
                }
                if (text.Length > 0) row.Children.Add(Glyph(text.ToString(), size, foreground, bold: bold));
                return row;
            }
            if (node.Kind == "fraction")
            {
                var fraction = new Grid { Margin = new Thickness(3, 1, 3, 1), VerticalAlignment = VerticalAlignment.Center };
                for (int i = 0; i < 3; i++) fraction.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var numerator = Layout(node.Children[0], size * 0.88, foreground, bold);
                numerator.HorizontalAlignment = HorizontalAlignment.Center;
                fraction.Children.Add(numerator);
                var line = Mdl2ThemeResources.Apply(new Border { Height = 1, Background = foreground, Margin = new Thickness(2, 2, 2, 2) },
                    "Background", "SystemControlForegroundBaseHighBrush");
                Grid.SetRow(line, 1); fraction.Children.Add(line);
                var denominator = Layout(node.Children[1], size * 0.88, foreground, bold);
                denominator.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetRow(denominator, 2); fraction.Children.Add(denominator);
                return fraction;
            }
            if (node.Kind == "root")
            {
                var root = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (node.Upper != null) root.Children.Add(Layout(node.Upper, size * 0.65, foreground, bold));
                root.Children.Add(Glyph("\u221a", size * 1.35, foreground, true));
                root.Children.Add(Mdl2ThemeResources.Apply(new Border { BorderBrush = foreground, BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(1, 2, 2, 0), Child = Layout(node.Children[0], size, foreground, bold) },
                    "BorderBrush", "SystemControlForegroundBaseHighBrush"));
                return root;
            }
            if (node.Kind == "script" && node.Children[0].Kind == "operator")
            {
                var limits = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
                for (int index = 0; index < 3; index++) limits.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var large = Layout(node.Children[0], size, foreground, bold);
                large.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetRow(large, 1); limits.Children.Add(large);
                if (node.Upper != null)
                {
                    var upperLimit = Layout(node.Upper, size * .65, foreground, bold);
                    upperLimit.HorizontalAlignment = HorizontalAlignment.Center;
                    limits.Children.Add(upperLimit);
                }
                if (node.Lower != null)
                {
                    var lowerLimit = Layout(node.Lower, size * .65, foreground, bold);
                    lowerLimit.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetRow(lowerLimit, 2); limits.Children.Add(lowerLimit);
                }
                return limits;
            }
            var scripts = new Grid { VerticalAlignment = VerticalAlignment.Center };
            scripts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            scripts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            scripts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            scripts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var basis = Layout(node.Children[0], size, foreground, bold);
            Grid.SetRowSpan(basis, 2); scripts.Children.Add(basis);
            // Both rows exist even when one script is absent, preserving the baseline offset.
            var upper = node.Upper == null ? Glyph(" ", size * 0.65, foreground) : Layout(node.Upper, size * 0.65, foreground, bold);
            var lower = node.Lower == null ? Glyph(" ", size * 0.65, foreground) : Layout(node.Lower, size * 0.65, foreground, bold);
            if (node.Upper == null) upper.Tag = MarkdownHelper.NonSelectableTag;
            if (node.Lower == null) lower.Tag = MarkdownHelper.NonSelectableTag;
            Grid.SetColumn(upper, 1); Grid.SetColumn(lower, 1); Grid.SetRow(lower, 1);
            scripts.Children.Add(upper); scripts.Children.Add(lower);
            return scripts;
        }

        private static FrameworkElement LayoutEnvironment(Node node, double size, Brush foreground, bool bold)
        {
            int columns = 0;
            foreach (var row in node.Rows) columns = Math.Max(columns, row.Count);
            bool aligned = node.Text.StartsWith("align", StringComparison.Ordinal);
            var grid = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2) };
            for (int column = 0; column < columns; column++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int row = 0; row < node.Rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int column = 0; column < node.Rows[row].Count; column++)
                {
                    FrameworkElement cell = Layout(node.Rows[row][column], size, foreground, bold);
                    cell.HorizontalAlignment = node.Text == "cases" ? HorizontalAlignment.Left : aligned
                        ? (column % 2 == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left) : HorizontalAlignment.Center;
                    cell.Margin = new Thickness(aligned ? 1 : 6, 3, aligned ? 1 : 6, 3);
                    Grid.SetRow(cell, row); Grid.SetColumn(cell, column); grid.Children.Add(cell);
                }
            }
            string left = "", right = "";
            switch (node.Text)
            {
                case "pmatrix": left = "("; right = ")"; break;
                case "bmatrix": left = "["; right = "]"; break;
                case "Bmatrix": left = "{"; right = "}"; break;
                case "vmatrix": left = "|"; right = "|"; break;
                case "Vmatrix": left = "\u2016"; right = "\u2016"; break;
                case "cases": left = "{"; break;
            }
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            double delimiterSize = size * Math.Max(1.5, Math.Min(8, node.Rows.Count * 1.1));
            if (left.Length > 0) panel.Children.Add(Glyph(left, delimiterSize, foreground, true));
            panel.Children.Add(grid);
            if (right.Length > 0) panel.Children.Add(Glyph(right, delimiterSize, foreground, true));
            return panel;
        }

        internal static void AppendInlines(InlineCollection inlines, string formula)
        {
            formula = formula ?? string.Empty;
            var parser = new Parser(formula);
            Node parsed = formula.Length <= 16384 ? parser.ReadRow() : null;
            if (parsed == null || parser.Incomplete || parser.Unsupported) { AddRun(inlines, formula, FontVariants.Normal, true); return; }
            Append(inlines, parsed, FontVariants.Normal);
        }

        private static void AddRun(InlineCollection inlines, string text, FontVariants variant, bool roman = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            var run = new Run { Text = text, FontFamily = new FontFamily("Cambria Math"), FontStyle = roman ? FontStyle.Normal : FontStyle.Italic };
            Typography.SetVariants(run, variant);
            inlines.Add(run);
        }

        private static void Append(InlineCollection inlines, Node node, FontVariants variant)
        {
            if (node.Kind == "text" || node.Kind == "roman" || node.Kind == "operator") { AddRun(inlines, node.Text, variant, node.Kind != "text"); return; }
            if (node.Kind == "environment")
            {
                for (int row = 0; row < node.Rows.Count; row++)
                {
                    if (row > 0) AddRun(inlines, "; ", variant, true);
                    for (int column = 0; column < node.Rows[row].Count; column++)
                    {
                        if (column > 0) AddRun(inlines, "  ", variant, true);
                        Append(inlines, node.Rows[row][column], variant);
                    }
                }
                return;
            }
            if (node.Kind == "script")
            {
                Append(inlines, node.Children[0], variant);
                if (node.Lower != null) Append(inlines, node.Lower, FontVariants.Subscript);
                if (node.Upper != null) Append(inlines, node.Upper, FontVariants.Superscript);
                return;
            }
            if (node.Kind == "fraction")
            {
                Append(inlines, node.Children[0], FontVariants.Superscript);
                AddRun(inlines, "\u2044", variant);
                Append(inlines, node.Children[1], FontVariants.Subscript);
                return;
            }
            if (node.Kind == "root")
            {
                if (node.Upper != null) Append(inlines, node.Upper, FontVariants.Superscript);
                AddRun(inlines, "\u221a(", variant); Append(inlines, node.Children[0], variant); AddRun(inlines, ")", variant);
                return;
            }
            foreach (var child in node.Children) Append(inlines, child, variant);
        }
    }
}
