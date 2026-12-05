using System;
using Windows.UI.Xaml.Controls;
using CX_RAI.Views;

namespace CX_RAI.Services
{
    public class NavigationService
    {
        private static readonly Lazy<NavigationService> _instance = new Lazy<NavigationService>(() => new NavigationService());
        public static NavigationService Instance => _instance.Value;

        private Frame _frame;
        internal Func<Type, object, bool> SettingsNavigate { get; set; }

        public Frame Frame
        {
            get => _frame;
            set => _frame = value;
        }

        public bool CanGoBack => _frame?.CanGoBack ?? false;

        public void Navigate(Type pageType, object parameter = null)
        {
            if (SettingsPageNavigation.IsSettingsPage(pageType) && SettingsNavigate != null)
            {
                SettingsNavigate(pageType, parameter);
                return;
            }
            _frame?.Navigate(pageType, parameter);
        }

        public void GoBack()
        {
            if (_frame?.CanGoBack == true)
            {
                _frame.GoBack();
            }
        }
    }
}
