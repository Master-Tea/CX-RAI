using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CX_RAI.Helpers;
using CX_RAI.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace CX_RAI.Views
{
    public sealed partial class ChatPage
    {
        private FrameworkElement CreateDecisionCard(DecisionVisual visual)
        {
            JObject spec = visual.State;
            string type = (string)spec["type"];
            var content = new StackPanel { Padding = new Thickness(12) };
            AddDecisionRow(content, DecisionText((string)spec["title"], true));
            if (visual.Block.AdjustedSliderDefaults)
                AddDecisionRow(content, DecisionText(UiText.Get("部分滑块的原始默认值不可选，已调整到最近的可选值。请核对后再确认。", "Some slider defaults were not selectable. Review the adjusted values before confirming.", "部分滑桿的原始預設值不可選，已調整到最近的可選值。請核對後再確認。")));
            var synchronize = new List<Action>();
            var valid = new List<Func<bool>>();
            var status = DecisionText("");
            void Apply(string action)
            {
                if (_isNavigatedAway || !_decisionVisuals.Contains(visual)) return;
                foreach (var update in synchronize) update();
                if (valid.Any(check => !check()) || InteractiveVisualPolicy.Snapshot(new[] { spec }).Count != 1)
                {
                    status.Text = UiText.Get("请检查必填项或数值范围。", "Check required fields and numeric ranges.", "請檢查必填項或數值範圍。");
                    return;
                }
                if (InteractiveVisualPolicy.ChoiceFields(spec).Any())
                {
                    RememberDecisionChoices(visual, status);
                    status.Text = UiText.Get("已选好，下一条提问会带上这些条件。", "Your next question will include these choices.", "已選好，下一則提問會帶上這些條件。");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(InputTextBox.Text)) InputTextBox.Text = action;
                    InputTextBox.SelectionStart = InputTextBox.Text.Length;
                    InputTextBox.Focus(FocusState.Programmatic);
                }
            }

            if (type == "form")
            {
                foreach (JObject control in (JArray)spec["controls"])
                    AddDecisionRow(content, CreateDecisionControl(control, Apply, synchronize, valid));
            }
            else if (type == "checklist")
            {
                var progress = DecisionText("");
                var items = (JArray)spec["items"];
                void Update() => progress.Text = items.Count(item => (bool)item["checked"]) + " / " + items.Count;
                AddDecisionRow(content, progress);
                foreach (JObject item in items)
                    AddDecisionRow(content, DecisionCheck((string)item["label"], (bool)item["checked"], value => { item["checked"] = value; Update(); }));
                Update();
            }
            else if (type == "budget")
            {
                string unit = (string)spec["unit"];
                var totalLabel = DecisionText("");
                void Update()
                {
                    decimal total = spec["items"].Sum(item => (decimal)item["value"]);
                    decimal balance = (decimal)spec["budget"] - total;
                    totalLabel.Text = UiText.Get("合计", "Total", "合計") + $" {total:0.##} {unit}  ·  " +
                        (balance < 0 ? UiText.Get("超支", "Over budget", "超支") : UiText.Get("余额", "Remaining", "餘額")) + $" {Math.Abs(balance):0.##} {unit}";
                }
                AddDecisionRow(content, totalLabel);
                AddDecisionRow(content, DecisionNumber(UiText.Get("总预算", "Budget", "總預算"), (decimal)spec["budget"], 0, 1000000000, 0.01m,
                    value => { spec["budget"] = value; Update(); }, synchronize, valid));
                foreach (JObject item in (JArray)spec["items"])
                    AddDecisionRow(content, DecisionNumber((string)item["label"], (decimal)item["value"], 0, 1000000000, 0.01m,
                        value => { item["value"] = value; Update(); }, synchronize, valid));
                Update();
            }
            else
            {
                string unit = (string)spec["unit"];
                var items = (JArray)spec["items"];
                double scale = Math.Max(items.Max(item => Math.Abs((double)item["value"])), 0.000001);
                foreach (JObject item in items)
                {
                    string label = (string)item["label"] + $" · {(decimal)item["value"]:0.######} {unit}";
                    var row = new StackPanel();
                    AddDecisionRow(row, DecisionText(label));
                    var bar = new ProgressBar { Maximum = 100, Value = 100 * Math.Abs((double)item["value"]) / scale };
                    AutomationProperties.SetName(bar, label);
                    AddDecisionRow(row, bar);
                    AddDecisionRow(row, DecisionButton(UiText.Get("围绕此项继续", "Ask about this", "圍繞此項繼續"), () => Apply(label)));
                    AddDecisionRow(content, row);
                }
            }

            string submit = (string)spec["submitLabel"] ?? UiText.Get("按这个条件继续", "Continue with these values", "按這個條件繼續");
            AddDecisionRow(content, DecisionButton(submit, () => Apply(submit)));
            AddDecisionRow(content, status);
            foreach (var field in InteractiveVisualPolicy.ChoiceFields(spec))
                ((JObject)field.Parent).PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == field.Name) RememberDecisionChoices(visual, status);
                };
            return Mdl2ThemeResources.Apply(new Border
            {
                Child = content, Tag = MarkdownHelper.NonSelectableTag, Margin = new Thickness(0, 4, 0, 4),
                BorderThickness = new Thickness(1), CornerRadius = MessageCorner(8),
                BorderBrush = GetThemeBrush("SystemControlForegroundBaseLowBrush", Windows.UI.Colors.Gray)
            }, "BorderBrush", "SystemControlForegroundBaseLowBrush");
        }

        private FrameworkElement CreateDecisionControl(JObject control, Action<string> apply, List<Action> synchronize, List<Func<bool>> valid)
        {
            string label = (string)control["label"];
            switch ((string)control["kind"])
            {
                case "button": return DecisionButton(label, () => apply(label));
                case "checkbox": return DecisionCheck(label, (bool)control["checked"], value => control["checked"] = value);
                case "pressable":
                    var toggle = new ToggleButton { Content = DecisionText(label + "\n" + (string)control["text"]), IsChecked = (bool)control["selected"], HorizontalAlignment = HorizontalAlignment.Stretch };
                    AutomationProperties.SetName(toggle, label);
                    toggle.Click += (sender, args) => control["selected"] = toggle.IsChecked == true;
                    return toggle;
                case "select":
                    var select = new ComboBox { Header = DecisionText(label), HorizontalAlignment = HorizontalAlignment.Stretch };
                    foreach (JObject option in (JArray)control["options"])
                    {
                        var entry = new ComboBoxItem { Content = DecisionText((string)option["label"]), Tag = (string)option["value"] };
                        select.Items.Add(entry);
                        if (Equals(entry.Tag, (string)control["value"])) select.SelectedItem = entry;
                    }
                    select.SelectionChanged += (sender, args) => { if (select.SelectedItem is ComboBoxItem entry) control["value"] = (string)entry.Tag; };
                    return select;
                case "radio":
                case "segmented":
                    return DecisionChoice(control, label);
                case "slider":
                    return DecisionNumber(label + " " + (string)control["unit"], (decimal)control["value"], (decimal)control["min"], (decimal)control["max"],
                        (decimal)control["step"], value => control["value"] = value, synchronize, valid);
                case "input":
                case "textarea":
                    bool multiline = (string)control["kind"] == "textarea";
                    var field = new TextBox { Header = DecisionText(label), Text = (string)control["value"], PlaceholderText = (string)control["placeholder"],
                        TextWrapping = TextWrapping.Wrap, AcceptsReturn = multiline, MaxLength = 1200, MinHeight = multiline ? 84 : 0 };
                    field.TextChanged += (sender, args) => { if (InteractiveVisualPolicy.FreeText(new JValue(field.Text))) control["value"] = field.Text; };
                    valid.Add(() => InteractiveVisualPolicy.FreeText(new JValue(field.Text)) && (!(bool)control["required"] || !string.IsNullOrWhiteSpace(field.Text)));
                    return field;
                case "date":
                    var date = new CalendarDatePicker { Header = DecisionText(label), MinDate = new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero),
                        MaxDate = new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero), HorizontalAlignment = HorizontalAlignment.Stretch };
                    if (DateTimeOffset.TryParseExact((string)control["value"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var selected)) date.Date = selected;
                    date.DateChanged += (sender, args) => control["value"] = args.NewDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
                    return date;
                case "popover":
                case "badge":
                    var detail = new Button { Content = DecisionText(label), MaxWidth = 420, HorizontalContentAlignment = HorizontalAlignment.Left };
                    detail.Flyout = new Flyout { Content = DecisionText((string)control["text"]) };
                    if ((string)control["kind"] == "badge") ToolTipService.SetToolTip(detail, DecisionText((string)control["text"]));
                    return detail;
                case "carousel":
                    var slides = (JArray)control["items"];
                    var panel = new StackPanel();
                    var slideTitle = DecisionText("", true);
                    var slideBody = DecisionText("");
                    int index = 0;
                    void Move(int direction)
                    {
                        index = (index + direction + slides.Count) % slides.Count;
                        slideTitle.Text = (string)slides[index]["title"] + $" · {index + 1}/{slides.Count}";
                        slideBody.Text = (string)slides[index]["text"];
                    }
                    AddDecisionRow(panel, DecisionText(label, true));
                    AddDecisionRow(panel, slideTitle);
                    AddDecisionRow(panel, slideBody);
                    var navigation = new StackPanel { Orientation = Orientation.Horizontal };
                    navigation.Children.Add(DecisionIcon("\uE76B", UiText.Get("上一项", "Previous", "上一項"), () => Move(-1)));
                    navigation.Children.Add(DecisionIcon("\uE76C", UiText.Get("下一项", "Next", "下一項"), () => Move(1)));
                    AddDecisionRow(panel, navigation);
                    Move(0);
                    return panel;
                default: throw new InvalidOperationException("Unexpected validated control kind.");
            }
        }

        private FrameworkElement DecisionChoice(JObject control, string label)
        {
            var container = new StackPanel();
            AddDecisionRow(container, DecisionText(label));
            bool segmented = (string)control["kind"] == "segmented";
            var layout = new Grid();
            if (segmented)
            {
                layout.ColumnDefinitions.Add(new ColumnDefinition());
                layout.ColumnDefinitions.Add(new ColumnDefinition());
                AddDecisionRow(container, layout);
            }
            string group = Guid.NewGuid().ToString("N");
            var buttons = new List<ToggleButton>();
            foreach (JObject option in (JArray)control["options"])
            {
                string value = (string)option["value"];
                string title = (string)option["label"];
                ToggleButton button = segmented ? new ToggleButton
                {
                    MinWidth = 0, MinHeight = 32, Margin = new Thickness(0, 0, 4, 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
                } : (ToggleButton)new RadioButton { GroupName = group };
                button.Content = DecisionText(title);
                AutomationProperties.SetName(button, title);
                button.IsChecked = value == (string)control["value"];
                button.Click += (sender, args) =>
                {
                    control["value"] = value;
                    foreach (var choice in buttons) choice.IsChecked = ReferenceEquals(choice, button);
                };
                if (segmented)
                {
                    int index = buttons.Count;
                    if (index % 2 == 0) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetRow(button, index / 2);
                    Grid.SetColumn(button, index % 2);
                    layout.Children.Add(button);
                }
                else AddDecisionRow(container, button);
                buttons.Add(button);
            }
            return container;
        }

        private FrameworkElement DecisionNumber(string label, decimal value, decimal min, decimal max, decimal step,
            Action<decimal> change, List<Action> synchronize, List<Func<bool>> valid)
        {
            decimal sliderMaximum = min + decimal.Floor((max - min) / step) * step;
            var slider = new Slider { Minimum = (double)min, Maximum = (double)sliderMaximum, StepFrequency = (double)step,
                SnapsTo = SliderSnapsTo.StepValues, Value = (double)value, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(slider, label);
            var field = new TextBox { Header = DecisionText(label), Text = value.ToString(CultureInfo.CurrentCulture), MaxLength = 32,
                InputScope = new Windows.UI.Xaml.Input.InputScope { Names = { new Windows.UI.Xaml.Input.InputScopeName(Windows.UI.Xaml.Input.InputScopeNameValue.Number) } } };
            bool updating = false;
            bool TryRead(out decimal number) => decimal.TryParse(field.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out number) &&
                InteractiveVisualPolicy.SliderValue(min, max, step, number);
            slider.ValueChanged += (sender, args) =>
            {
                if (updating) return;
                updating = true;
                var next = Math.Min(sliderMaximum, Math.Max(min, min + Math.Round(((decimal)args.NewValue - min) / step) * step));
                field.Text = next.ToString(CultureInfo.CurrentCulture);
                change(next);
                updating = false;
            };
            void Commit()
            {
                if (updating || !TryRead(out var next)) return;
                updating = true;
                slider.Value = (double)next;
                change(next);
                updating = false;
            }
            field.TextChanged += (sender, args) => Commit();
            synchronize.Add(Commit);
            valid.Add(() => TryRead(out _));
            var row = new StackPanel();
            AddDecisionRow(row, field);
            AddDecisionRow(row, slider);
            return row;
        }

        private static CheckBox DecisionCheck(string label, bool value, Action<bool> changed)
        {
            var toggle = new CheckBox { Content = DecisionText(label), IsChecked = value, MinWidth = 0 };
            AutomationProperties.SetName(toggle, label);
            toggle.Checked += (sender, args) => changed(true);
            toggle.Unchecked += (sender, args) => changed(false);
            return toggle;
        }

        private static TextBlock DecisionText(string text, bool title = false) => new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = title ? 15 : 13,
            FontWeight = title ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal
        };

        private static void AddDecisionRow(Panel panel, FrameworkElement element)
        {
            if (panel.Children.Count > 0) element.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(element);
        }

        private static Button DecisionButton(string label, Action clicked)
        {
            var button = new Button { Content = DecisionText(label), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, label);
            button.Click += (sender, args) => clicked();
            return button;
        }

        private static Button DecisionIcon(string glyph, string label, Action clicked)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16, FontFamily = new Windows.UI.Xaml.Media.FontFamily("Segoe MDL2 Assets") },
                Width = 36, Height = 34, Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Transparent), Padding = new Thickness(0) };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            button.Click += (sender, args) => clicked();
            return button;
        }
    }
}
