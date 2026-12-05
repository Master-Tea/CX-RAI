using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;

namespace CX_RAI.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is bool boolValue)
            {
                bool invert = parameter is string paramStr && paramStr == "Invert";
                return (boolValue ^ invert) ? Visibility.Visible : Visibility.Collapsed;
            }
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            if (value is Visibility visibility)
            {
                bool invert = parameter is string paramStr && paramStr == "Invert";
                return (visibility == Visibility.Visible) ^ invert;
            }
            return false;
        }
    }
}
