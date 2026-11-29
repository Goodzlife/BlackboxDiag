using System.Windows;

namespace BlackboxDiag.App;

public partial class App : Application
{
    public static void ApplyTheme(bool isDark)
    {
        var dictionaries = Current.Resources.MergedDictionaries;
        if (dictionaries.Count == 0) return;

        var newThemeUri = new Uri(isDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        dictionaries[0] = new ResourceDictionary { Source = newThemeUri };
    }
}
