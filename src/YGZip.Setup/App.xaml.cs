using System;
using System.Linq;
using System.Windows;
using WpfApp = System.Windows.Application;

namespace YGZip.Setup;

public partial class App : WpfApp
{
    internal static string[] LaunchArgs = Array.Empty<string>();

    protected override void OnStartup(StartupEventArgs e)
    {
        LaunchArgs = e.Args ?? Array.Empty<string>();

        // 静默卸载：不开窗口，做完直接退出。给「应用和功能」里的静默卸载用。
        if (LaunchArgs.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            var silent = LaunchArgs.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
            var (ok, msg) = Services.Installer.Uninstall(silent);
            if (!silent)
                MessageBox.Show(msg, "YGZip 卸载", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown(ok ? 0 : 1);
            return;
        }

        ApplyTheme(LaunchArgs.Any(a => a.Equals("--dark", StringComparison.OrdinalIgnoreCase)) ? "深色" : "浅色");
        base.OnStartup(e);
        var window = new SetupWindow(LaunchArgs);
        MainWindow = window;
        window.Show();
    }

    internal static void ApplyTheme(string theme)
    {
        var dicts = Current.Resources.MergedDictionaries;
        for (int i = dicts.Count - 1; i >= 0; i--)
        {
            var src = dicts[i].Source?.OriginalString ?? "";
            if (src.Contains("Dark") || src.Contains("Light"))
                dicts.RemoveAt(i);
        }
        string file = theme == "深色" ? "Themes/Dark.xaml" : "Themes/Light.xaml";
        // 色板必须插在 Setup.xaml 之前：Setup.xaml 里的样式用 DynamicResource 引色板，
        // 但它自己定义的东西不能被色板覆盖。
        var insertAt = dicts.Count;
        for (int i = 0; i < dicts.Count; i++)
            if ((dicts[i].Source?.OriginalString ?? "").Contains("Setup"))
            { insertAt = i; break; }
        dicts.Insert(insertAt, new ResourceDictionary { Source = new Uri(file, UriKind.Relative) });
    }
}
