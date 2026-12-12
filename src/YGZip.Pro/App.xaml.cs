using System;
using System.Windows;

namespace YGZip.Pro
{
    public partial class App : Application
    {
        internal static string[] LaunchArgs = Array.Empty<string>();
        internal static ProSettings Settings = ProSettings.Load();

        protected override void OnStartup(StartupEventArgs e)
        {
            LaunchArgs = e.Args ?? Array.Empty<string>();
            ApplyTheme(Settings.Theme);
            base.OnStartup(e);
            var window = new MainWindow(LaunchArgs);
            MainWindow = window;
            window.Show();
        }

        internal static void ApplyTheme(string theme)
        {
            var dicts = Current.Resources.MergedDictionaries;
            for (int i = dicts.Count - 1; i >= 0; i--)
                if (dicts[i].Source?.OriginalString.Contains("Dark") == true || dicts[i].Source?.OriginalString.Contains("Light") == true)
                    dicts.RemoveAt(i);
            string file = theme == "深色" ? "Themes/Dark.xaml" : "Themes/Light.xaml";
            dicts.Add(new ResourceDictionary { Source = new Uri(file, UriKind.Relative) });
        }
    }
}
