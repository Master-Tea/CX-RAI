using Windows.UI.Xaml.Controls;

namespace MicaNativeHarness.Pages
{
    public sealed partial class DashboardPage : Page
    {
        public DashboardPage()
        {
            InitializeComponent();
            MicaNativeHarness.Harness.NativeAcceptance.Current?.ObservePage(this);
        }
    }
}