using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace CX_RAI.Views
{
    public sealed partial class LoginRegisterPage : Page
    {
        public LoginRegisterPage()
        {
            InitializeComponent();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
            else
                Frame.Navigate(typeof(LoginPage));
        }
    }
}
