using System.Windows;
using YGZip.Core;

namespace YGZip.Std.Views
{
    public partial class OptionsWindow : Window
    {
        public string DefaultFormat => Format.SelectedItem?.ToString() ?? "7z";
        public int DefaultOverwrite => Overwrite.SelectedIndex;
        public bool RememberWindow => Remember.IsChecked == true;

        public OptionsWindow(string format, int overwrite, bool remember)
        {
            InitializeComponent();
            foreach (var f in new[] { "7z", "zip", "tar", "tgz", "gz", "bz2", "xz" }) Format.Items.Add(f);
            Format.SelectedItem = format;
            Overwrite.SelectedIndex = overwrite;
            Remember.IsChecked = remember;
            Engine.Text = EngineLocator.FindSevenZip() ?? "未找到（请安装 7-Zip 或随包携带 7z.exe）";
        }

        private void Redetect_Click(object sender, RoutedEventArgs e) => Engine.Text = EngineLocator.FindSevenZip() ?? "未找到";
        private void Save_Click(object sender, RoutedEventArgs e) { DialogResult = true; Close(); }
    }
}
