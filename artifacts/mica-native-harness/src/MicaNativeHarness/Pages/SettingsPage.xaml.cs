using CX_RAI.Models;
using CX_RAI.Services;
using MicaNativeHarness.Stubs;
using Windows.UI.Xaml.Controls;
namespace MicaNativeHarness.Pages
{
    public sealed partial class SettingsPage : Page
    {
        public SettingsPage()
        {
            InitializeComponent();
            MicaNativeHarness.Harness.NativeAcceptance.Current?.ObservePage(this);
            SettingsToggle.IsOn = ServerConfig.GetWindows11MicaEffectEnabled();
            SettingsToggle.Toggled += (sender, args) => {
                ServerConfig.QaSetMicaEffectEnabled(SettingsToggle.IsOn);
                Windows11VisualStyleService.Refresh();
                MaterialAccessTelemetry.ToggleCalls++;
            };
        }
        internal void SetMica(bool enabled) { SettingsToggle.IsOn = enabled; }
    }
}
