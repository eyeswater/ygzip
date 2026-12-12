using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace YGZip.Pro
{
    /// <summary>
    /// 「新建压缩包」的源选择：文件和文件夹都能加，可多轮追加。
    /// 专业版原先直接弹 OpenFileDialog，结构上选不到文件夹（只能选单个/多个文件）。
    /// </summary>
    public partial class SourceWindow : Window
    {
        private readonly List<string> _sources = new List<string>();

        public SourceWindow() => InitializeComponent();

        public IReadOnlyList<string> Sources => _sources;

        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择要压缩的文件（可多选）",
                Filter = "所有文件|*.*",
                Multiselect = true
            };
            if (dlg.ShowDialog(this) == true) Add(dlg.FileNames);
        }

        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择要压缩的文件夹（整个目录会被打包）",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                Add(new[] { dlg.SelectedPath });
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var picked = new List<string>();
            foreach (var item in List.SelectedItems)
                if (item is string s) picked.Add(s);
            foreach (var path in picked)
            {
                int index = _sources.FindIndex(s => string.Equals(s, path, StringComparison.OrdinalIgnoreCase));
                if (index < 0) continue;
                _sources.RemoveAt(index);
                List.Items.RemoveAt(index);
            }
        }

        private void Add(IEnumerable<string> paths)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string full = Path.GetFullPath(path);
                if (_sources.Exists(s => string.Equals(s, full, StringComparison.OrdinalIgnoreCase))) continue;
                _sources.Add(full);
                List.Items.Add(full);
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_sources.Count == 0)
            {
                MessageBox.Show(this, "请先添加要压缩的文件或文件夹。", "YGZip");
                return;
            }
            DialogResult = true;
            Close();
        }
    }
}
