using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YGZip.Core;

namespace YGZip.Std.Views
{
    public partial class CompressDialog : Window
    {
        public IReadOnlyList<string> Sources { get; private set; } = Array.Empty<string>();
        public string ArchivePath => Target.Text.Trim();
        public string FormatName => Format.SelectedItem?.ToString() ?? "7z";
        public CompressOptions Options
        {
            get
            {
                var pw = ShowPassword.IsChecked == true ? PasswordText.Text : Password.Password;
                var opt = ArchiveService.DefaultsFor(FormatName);
                opt.Format = FormatName;
                opt.Level = (int)Level.Value;
                opt.Password = string.IsNullOrEmpty(pw) ? null : pw;
                opt.EncryptHeaders = EncryptHeaders.IsChecked == true;
                opt.Solid = Solid.IsChecked == true;
                opt.Method = string.IsNullOrWhiteSpace(Method.Text) ? null : Method.Text.Trim();
                var item = Volume.SelectedItem as ComboBoxItem;
                opt.VolumeSizeBytes = item?.Tag is string s && long.TryParse(s, out var v) ? v : 0;
                opt.Threads = int.TryParse(Threads.Text, out var t) ? t : 0;
                return opt;
            }
        }

        public CompressDialog(IEnumerable<string>? sources = null)
        {
            InitializeComponent();
            // 格式列表来自引擎真实能力（含 rgc/mbit 等内置格式），不再写死 7 个。
            var order = new[] { "7z", "zip", "tar", "tgz", "gz", "br", "deflate", "bz2", "xz", "tbz2", "txz", "rgc", "mbit" };
            var avail = ArchiveService.CompressibleFormats.ToList();
            foreach (var f in order)
                if (avail.Contains(f, StringComparer.OrdinalIgnoreCase)) Format.Items.Add(f);
            foreach (var f in avail)
                if (!Format.Items.Contains(f)) Format.Items.Add(f);
            if (Format.Items.Count == 0) Format.Items.Add("zip");
            Format.SelectedItem = Format.Items.Contains("7z") ? "7z" : Format.Items[0];
            Format.SelectionChanged += (_, _) =>
            {
                EncryptHeaders.IsEnabled = FormatName == "7z";
                Solid.IsEnabled = FormatName == "7z";
                if (!string.IsNullOrWhiteSpace(Target.Text))
                    Target.Text = Path.ChangeExtension(Target.Text, "." + FormatName);
            };
            Volume.Items.Add("不分割");
            AddVolume("10 MB", 10L * 1024 * 1024);
            AddVolume("100 MB", 100L * 1024 * 1024);
            AddVolume("1 GB", 1024L * 1024 * 1024);
            Volume.SelectedIndex = 0;
            Level.ValueChanged += (_, _) => LevelText.Text = ((int)Level.Value).ToString();
            if (sources != null) SetSources(sources);
        }

        private void AddVolume(string label, long bytes) => Volume.Items.Add(new ComboBoxItem { Content = label, Tag = bytes.ToString() });

        public void SetSources(IEnumerable<string> paths)
        {
            Sources = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
            SourcesText.Text = Sources.Count == 0 ? "（尚未选择）" : string.Join("\n", Sources);
            if (Sources.Count > 0 && string.IsNullOrWhiteSpace(Target.Text))
            {
                try { Target.Text = ArchiveService.SuggestArchivePath(Sources.ToArray(), "7z"); }
                catch { Target.Text = Path.Combine(Path.GetDirectoryName(Sources.First()) ?? "C:\\", "archive.7z"); }
            }
        }

        // 源可以是文件，也可以是文件夹（整棵树）。两个入口分开，避免"只能选文件"的老毛病。
        private void PickFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Multiselect = true, Title = "选择要压缩的文件", Filter = "所有文件|*.*" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) AddSources(dlg.FileNames);
        }

        private void PickFolder_Click(object sender, RoutedEventArgs e)
        {
            string? dir = YGZip.Std.FolderPicker.Pick(Window.GetWindow(this), "选择要压缩的文件夹（整个目录会被打包）");
            if (!string.IsNullOrWhiteSpace(dir)) AddSources(new[] { dir });
        }

        /// <summary>追加而不是覆盖：可以多次点“添加文件/添加文件夹”拼出一个源列表。</summary>
        private void AddSources(IEnumerable<string> paths)
        {
            SetSources(Sources.Concat(paths));
        }

        private void PickTarget_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Title = "压缩包保存位置", Filter = "7z 压缩包|*.7z|ZIP 压缩包|*.zip|tar|*.tar|所有文件|*.*", FileName = Path.GetFileName(Target.Text) };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) Target.Text = dlg.FileName;
        }

        private void ShowPassword_Changed(object sender, RoutedEventArgs e)
        {
            bool plain = ShowPassword.IsChecked == true;
            PasswordText.Visibility = plain ? Visibility.Visible : Visibility.Collapsed;
            Password.Visibility = plain ? Visibility.Collapsed : Visibility.Visible;
            if (plain) PasswordText.Text = Password.Password;
            else Password.Password = PasswordText.Text;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (Sources.Count == 0) { System.Windows.MessageBox.Show("请先选择要压缩的文件或文件夹。", "YGZip"); return; }
            if (string.IsNullOrWhiteSpace(ArchivePath)) { System.Windows.MessageBox.Show("请填写目标压缩包路径。", "YGZip"); return; }
            DialogResult = true;
            Close();
        }
    }
}

