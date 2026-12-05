using System;
using System.IO;
using CX_RAI.Services;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
namespace CX_RAI.Models
{
    internal static class ServerConfig { internal static bool Enabled = true; internal static bool GetPointerLightEnabled() => Enabled; }
}
namespace CX_RAI.Services
{
    internal static class DiagnosticLog
    {
        internal static Action<string> Report;
        public static void Write(string area, string name, long value = 0, long error = 0)
        {
            string text = area + ": " + name + " HRESULT=" + error;
            File.AppendAllText(Path.Combine(ApplicationData.Current.LocalFolder.Path, "results.log"), DateTimeOffset.Now.ToString("o") + " " + text + "\n");
            Report?.Invoke(text);
        }
    }
}
namespace PointerLightQa
{
    public sealed partial class App : Application
    {
        public App() { InitializeComponent(); UnhandledException += (sender, args) => DiagnosticLog.Write("unhandled", args.Exception.ToString()); }
        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            ApplicationView.PreferredLaunchViewSize = new Size(780, 560);
            ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.PreferredLaunchViewSize;
            ApplicationView.GetForCurrentView().Title = "CX RAI Edge Reveal offline QA";
            var frame = new Frame();
            Window.Current.Content = frame;
            frame.Content = new EdgePage();
            PointerLightService.InitializeWindow(frame);
            Window.Current.Activate();
            DiagnosticLog.Write("stage", "edge-mask-qa-active");
        }
    }
    public sealed class EdgePage : Page
    {
        public EdgePage()
        {
            var status = new TextBlock { Text = "Native: move near the thin border. Empty background and button interior must show no light spot.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Bottom };
            DiagnosticLog.Report = text => status.Text = text;
            var grid = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 28, 32, 40)) };
            var instructions = new TextBlock { Text = "A hovered edge lights within 60px. Move just outside the control: its outline must disappear.", Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Top };
            var controls = new StackPanel { Margin = new Thickness(20, 80, 20, 0), Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var target = new Button { Content = "EDGE REVEAL TARGET\nInterior stays unlit", Width = 320, Height = 160, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(255, 28, 32, 40)), Foreground = new SolidColorBrush(Colors.White) };
            target.Template = (ControlTemplate)XamlReader.Load("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Grid Background='{TemplateBinding Background}'><Border BorderThickness='1' BorderBrush='#18FFFFFF'/><ContentPresenter Content='{TemplateBinding Content}' HorizontalAlignment='Center' VerticalAlignment='Center'/></Grid></ControlTemplate>");
            foreach (string mode in new[] { "Native PointLight", "Software fallback", "Disabled" })
            {
                string selected = mode;
                var button = new Button { Content = mode, Margin = new Thickness(0, 0, 12, 0) };
                button.Click += (sender, e) =>
                {
                    CX_RAI.Models.ServerConfig.Enabled = selected != "Disabled";
                    PointerLightService.RefreshCurrentWindow();
                    var previous = ElementCompositionPreview.GetElementChildVisual(target);
                    if (previous != null) { ElementCompositionPreview.SetElementChildVisual(target, null); previous.Dispose(); }
                    if (selected == "Software fallback")
                        ElementCompositionPreview.SetElementChildVisual(target, Window.Current.Compositor.CreateContainerVisual());
                    status.Text = selected + ": observe only the target's hollow border; empty background remains unlit.";
                };
                controls.Children.Add(button);
            }
            grid.Children.Add(instructions); grid.Children.Add(controls); grid.Children.Add(target); grid.Children.Add(status);
            Content = grid;
        }
    }
}
