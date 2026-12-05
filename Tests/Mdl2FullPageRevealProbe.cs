using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using CX_RAI.Services;

namespace CX_RAI
{
    internal static class FullPageRevealProbe
    {
        internal static async Task RunAsync(Grid surface, Action<string> report)
        {
            var log = new StringBuilder();
            var fixture = new StackPanel { Width = 8, Height = 8, Opacity = 0.01, IsHitTestVisible = false };
            log.AppendLine("Reveal diagnostics " + DateTimeOffset.Now.ToString("o"));
            log.AppendLine("Effective MDL2=" + UiStyleService.IsMdl2 + "; RevealBrush API=" + ApiInformation.IsTypePresent("Windows.UI.Xaml.Media.RevealBrush"));
            surface.Children.Add(fixture);
            try
            {
                foreach (var sample in new[]
                {
                    new KeyValuePair<string, Control>("ButtonRevealStyle", new Button { Content = "Reveal button" }),
                    new KeyValuePair<string, Control>("AppBarButtonRevealStyle", new AppBarButton { Label = "Reveal command" }),
                    new KeyValuePair<string, Control>("ListViewItemRevealStyle", new ListViewItem { Content = "Reveal list item" })
                })
                {
                    string key = sample.Key;
                    Control control = sample.Value;
                    fixture.Children.Add(control);
                    object value;
                    log.AppendLine(key + "; control.Resources=" + control.Resources.TryGetValue(key, out value)
                        + "; Application.Resources=" + Application.Current.Resources.TryGetValue(key, out value));
                    try { log.AppendLine("production helper applied=" + Mdl2ControlStyles.TryApplyReveal(control, key)); }
                    catch (Exception error) { log.AppendLine("production helper exception=" + error); }
                    control.ApplyTemplate();
                    log.AppendLine("helper sample: " + Describe(control));
                    string type = control.GetType().Name;
                    try
                    {
                        var direct = (Control)XamlReader.Load("<" + type + " xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Style='{StaticResource " + key + "}'/>");
                        fixture.Children.Add(direct);
                        direct.ApplyTemplate();
                        log.AppendLine("direct native XAML resolved=true; " + Describe(direct));
                    }
                    catch (Exception error) { log.AppendLine("direct native XAML resolved=false; " + error); }
                }
                surface.UpdateLayout();
                await Task.Delay(120);
                log.AppendLine("FINAL LIVE CONTROL/TEMPLATE/BRUSH STATE");
                var pending = new Stack<DependencyObject>();
                pending.Push(Window.Current.Content);
                int count = 0;
                while (pending.Count > 0 && count < 80)
                {
                    DependencyObject node = pending.Pop();
                    if (node is Button || node is ToggleButton || node is ListViewItem || node is AppBarButton)
                    {
                        var control = (Control)node;
                        control.ApplyTemplate();
                        log.AppendLine(Describe(control));
                        count++;
                    }
                    if (node is Border border && border.Background != null && border.Background.GetType().Name.IndexOf("Reveal", StringComparison.OrdinalIgnoreCase) >= 0)
                        log.AppendLine("native reveal template brush=" + border.Background.GetType().FullName + "; border=" + border.Name);
                    for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                        pending.Push(VisualTreeHelper.GetChild(node, index));
                }
                log.AppendLine("LIMIT: reports actual resource/template/brush objects; pointer lighting and motion still require visual inspection.");
            }
            catch (Exception error) { log.AppendLine("DIAGNOSTIC FAILURE " + error); }
            finally { surface.Children.Remove(fixture); }
            var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-reveal-results.txt", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, log.ToString());
            report("Reveal diagnostics saved: " + file.Path);
        }

        private static string Describe(Control control)
        {
            return control.GetType().FullName + "; name=" + control.Name
                + "; Style=" + (control.Style == null ? "implicit/native" : control.Style.TargetType.FullName + "/setters=" + control.Style.Setters.Count)
                + "; Template=" + (control.Template?.GetType().FullName ?? "null")
                + "; Background=" + Brush(control.Background)
                + "; BorderBrush=" + Brush(control.BorderBrush)
                + "; BorderThickness=" + control.BorderThickness;
        }
        private static string Brush(Brush brush) => brush is SolidColorBrush solid ? "SolidColorBrush/" + solid.Color : brush?.GetType().FullName ?? "null";
    }
}
