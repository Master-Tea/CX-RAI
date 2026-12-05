using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;

namespace NativeDiagramQa
{
    public sealed partial class App : Application
    {
        internal static void Stage(string text)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "stages.log"), System.DateTimeOffset.Now.ToString("HH:mm:ss.fff") + " " + text + "\n"); } catch { }
        }
        public App()
        {
            Stage("App ctor");
            UnhandledException += (sender, args) => Stage("Unhandled: " + args.Exception);
            InitializeComponent();
            Stage("App initialized");
        }
        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            Stage("OnLaunched");
            if (Window.Current.Content == null) Window.Current.Content = new MainPage();
            Window.Current.Activate();
            Stage("Activated");
        }
    }
}
