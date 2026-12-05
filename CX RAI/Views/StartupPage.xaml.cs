using Windows.UI.Xaml.Controls;
using CX_RAI.Services;

namespace CX_RAI.Views
{
    public sealed partial class StartupPage : Page
    {
        public StartupPage()
        {
            InitializeComponent();
            Mdl2Presentation.ApplyTextStyle(StartupTitle, "TitleTextBlockStyle");
        }
    }
}
