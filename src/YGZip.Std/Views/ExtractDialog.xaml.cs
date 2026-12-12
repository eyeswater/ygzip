using System;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using YGZip.Core;

namespace YGZip.Std.Views
{
    public partial class ExtractDialog : Window
    {
        public string DestinationPath => Destination.Text.Trim();
        public string? PasswordValue => string.IsNullOrEmpty(Password.Password) ? null : Password.Password;

        public ExtractDialog(string suggestedDestination, string hint = "")
        {
            InitializeComponent();
            Destination.Text = suggestedDestination;
            Hint.Text = hint;
        }

        public OverwriteMode OverwriteMode => (Overwrite.SelectedIndex) switch
        {
            1 => OverwriteMode.Overwrite,
            2 => OverwriteMode.Skip,
            3 => OverwriteMode.Rename,
            _ => OverwriteMode.Ask
        };

        public ExtractOptions Options => new ExtractOptions
        {
            DestinationDirectory = DestinationPath,
            Password = PasswordValue,
            Overwrite = OverwriteMode == OverwriteMode.Ask ? OverwriteMode.Overwrite : OverwriteMode,
            KeepDirectoryStructure = KeepStructure.IsChecked == true
        };

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Destination.Text, Description = "选择解压目标文件夹" };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) Destination.Text = dlg.SelectedPath;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(DestinationPath)) { MessageBox.Show("请填写目标文件夹。", "YGZip"); return; }
            if (Directory.Exists(DestinationPath) && Directory.EnumerateFileSystemEntries(DestinationPath).Any())
                if (MessageBox.Show("目标文件夹非空，继续解压可能覆盖文件。继续？", "YGZip", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            DialogResult = true;
            Close();
        }
    }
}
