using System;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace YGZip.Std
{
    public partial class App : Application
    {
        internal static string[] LaunchArgs = Array.Empty<string>();

        /// <summary>当前是否深色。标准版以前写死 Light.xaml，色板文件备着却从没被用过。</summary>
        internal static bool DarkMode { get; private set; }

        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YGZip", "std.json");

        protected override void OnStartup(StartupEventArgs e)
        {
            LaunchArgs = e.Args ?? Array.Empty<string>();
            DarkMode = LoadDarkMode();
            ApplyTheme(DarkMode);
            base.OnStartup(e);
            var window = new MainWindow(LaunchArgs);
            MainWindow = window;
            window.Show();
        }

        internal static void SetDarkMode(bool dark)
        {
            DarkMode = dark;
            ApplyTheme(dark);
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new StdSettings { DarkMode = dark }));
            }
            catch
            {
                // 存不下来只是下次启动回到浅色，不该影响当前使用
            }
        }

        /// <summary>换掉色板字典：先摘掉已有的 Light/Dark，再挂上目标那本。</summary>
        private static void ApplyTheme(bool dark)
        {
            var dicts = Current.Resources.MergedDictionaries;
            for (var i = dicts.Count - 1; i >= 0; i--)
            {
                var src = dicts[i].Source?.OriginalString;
                if (src != null && (src.Contains("Dark") || src.Contains("Light")))
                    dicts.RemoveAt(i);
            }
            var file = dark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
            dicts.Add(new ResourceDictionary { Source = new Uri(file, UriKind.Relative) });
        }

        private static bool LoadDarkMode()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return false;
                return JsonSerializer.Deserialize<StdSettings>(File.ReadAllText(SettingsPath))?.DarkMode ?? false;
            }
            catch { return false; }
        }

        private sealed class StdSettings
        {
            public bool DarkMode { get; set; }
        }
    }
}
