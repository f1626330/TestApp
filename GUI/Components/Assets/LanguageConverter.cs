namespace Assets;

public class LanguageConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string key = value as string;
        if (string.IsNullOrEmpty(key))
            return "";

        var resourceDict = Application.Current.Resources.MergedDictionaries[0]; // Assumes the correct dictionary is always at index 0
        if (resourceDict.Contains(key))
        {
            return resourceDict[key];
        }

        return $"[{key}]"; // Fallback if key is not found
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}