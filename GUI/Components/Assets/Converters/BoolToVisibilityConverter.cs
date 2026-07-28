using System.Globalization;
using System.Windows.Data;

namespace Findy.Assets.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool.TryParse(value?.ToString(), out bool status);
            return status ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public class BooleanToVisibilityConverter : IValueConverter
    {
        public bool IsReversed { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not bool booleanValue)
                return DependencyProperty.UnsetValue;

            // If `IsReversed` is set to true, invert the logic
            if (IsReversed)
                booleanValue = !booleanValue;

            return booleanValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not Visibility visibility)
                return DependencyProperty.UnsetValue;

            bool result = visibility == Visibility.Visible;

            // If `IsReversed` is set to true, invert the logic
            return IsReversed ? !result : result;
        }
    }

}