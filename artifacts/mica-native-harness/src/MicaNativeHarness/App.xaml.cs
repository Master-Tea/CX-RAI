using System;
using MicaNativeHarness.Harness;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MicaNativeHarness
{
    public sealed partial class App : Application
    {
        public static string ActivationArguments = string.Empty;
        private Frame _rootFrame;

        public App()
        {
            HarnessLocalLog.Stage("App.ctor enter");
            UnhandledException += (sender, args) => HarnessLocalLog.Stage("UnhandledException " + args.Exception);
            HarnessLocalLog.Stage("App.InitializeComponent begin");
            InitializeComponent();
            HarnessLocalLog.Stage("App.InitializeComponent end");
            Suspending += OnSuspending;
            Resuming += (sender, args) => Lifecycle("Resuming");
            EnteredBackground += (sender, args) => Lifecycle("EnteredBackground");
            LeavingBackground += (sender, args) => Lifecycle("LeavingBackground");
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            HarnessLocalLog.Stage("App.OnLaunched enter");
            NativeAcceptance.LaunchCalls++;
            if (_rootFrame != null) { HarnessLocalLog.Stage("Duplicate launch ignored; existing single view retained"); return; }
            ActivationArguments = e.Arguments ?? string.Empty;
            _rootFrame = new Frame();
            _rootFrame.NavigationFailed += OnNavigationFailed;
            Window.Current.Content = _rootFrame;
            Window.Current.Activated += (sender, args) => {
                NativeAcceptance.ActivationEvents++;
                Lifecycle("Window.Activated=" + args.WindowActivationState);
            };
            Window.Current.VisibilityChanged += (sender, args) => Lifecycle("Window.Visible=" + args.Visible);
            Window.Current.Closed += (sender, args) => Lifecycle("Window.Closed");
            NativeAcceptance.ActivateCalls++;
            Window.Current.Activate();
            HarnessLocalLog.Stage("App.Navigate begin");
            bool navigated = _rootFrame.Navigate(typeof(MainPage), ActivationArguments);
            HarnessLocalLog.Stage("App.Navigate end success=" + navigated);
        }

        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            HarnessLocalLog.Stage("NavigationFailed " + e.Exception);
            throw new Exception("Failed to load harness page: " + e.SourcePageType.FullName);
        }

        private static void Lifecycle(string state)
        {
            NativeAcceptance.ObserveLifecycle(state);
            NativeExecutionLease.Current?.Lifecycle(state);
            HarnessLocalLog.Stage("LIFECYCLE " + state + ";running=" + StressRunLoop.IsRunning +
                ";sweep=" + StressRunLoop.CurrentSweep + ";phase=" + StressRunLoop.CurrentPhase);
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            Lifecycle("Suspending deadline=" + e.SuspendingOperation.Deadline.ToString("o"));
            var deferral = e.SuspendingOperation.GetDeferral();
            deferral.Complete();
        }
    }
}