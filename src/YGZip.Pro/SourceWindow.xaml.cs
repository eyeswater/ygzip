using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using YGZip.Core;

namespace YGZip.Pro
{
    /// <summary>
    /// 「新建压缩包」：选内容 + 当场定压缩参数。
    /// 1.1 只能选文件（结构上选不到目录），格式与级别还被塞在设置页里，
    /// 压一次要跑两趟界面。1.2 把源、格式、级别收进同一个窗口。
    /// </summary>
    public partial class SourceWindow : Window
    {
        private readonly List<string> _sources = new List<string>();

        /// <summary>下拉里真正给用户的档位：0-9 全列太碎，取六个常用档。</summary>
        private static readonly (int Level, string Label)[] Levels =
        {
            (0, "仅存储（不压缩）"),
            (1, "最快"),
            (3, "快速"),
            (5, "标准（推荐）"),
            (7, "较高"),
            (9, "极限")
        };

        /// <summary>展示顺序：日常用的排前面。表里没有的格式追加在后面。</summary>
        private static readonly string[] FormatOrder =
        {
            "zip", "7z", "tar", "tgz", "gz", "xz", "bz2", "tbz2", "txz", "br", "deflate", "wim", "rgc", "mbit"
        };

        private sealed class LevelItem
        {
            public readonly int Level;
            private readonly string _label;
            public LevelItem(int level, string label) { Level = level; _label = label; }
            public override string ToString() => _label;
        }

        public SourceWindow()
        {
            InitializeComponent();
            // 支持把文件/文件夹直接拖进这个窗口
            AllowDrop = true;
            DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (_, e) =>
            {
                e.Handled = true;
                if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                    Add(paths);
            };
        }

        public SourceWindow(string? defaultFormat) : this() => FillOptions(defaultFormat);

        public IReadOnlyList<string> Sources => _sources;

        /// <summary>窗口上选定的压缩参数，直接交给引擎，不再经过设置页。</summary>
        public CompressOptions Options
        {
            get
            {
                string format = (FormatBox.SelectedItem as string ?? "zip").ToLowerInvariant();
                var opt = ArchiveService.DefaultsFor(format);
                opt.Format = format;
                opt.Level = (LevelBox.SelectedItem as LevelItem)?.Level ?? 5;
                opt.Solid = format == "7z" && SolidBox.IsChecked == true;
                return opt;
            }
        }

        private void FillOptions(string? defaultFormat)
        {
            var available = ArchiveService.CompressibleFormats
                .Select(f => (f ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant())
                .Where(f => f.Length > 0)
                .Distinct()
                .ToList();

            foreach (var f in FormatOrder)
                if (available.Contains(f)) FormatBox.Items.Add(f);
            foreach (var f in available)
                if (!FormatBox.Items.Contains(f)) FormatBox.Items.Add(f);
            if (FormatBox.Items.Count == 0) FormatBox.Items.Add("zip");

            string pick = (defaultFormat ?? "zip").Trim().TrimStart('.').ToLowerInvariant();
            if (!FormatBox.Items.Contains(pick))
                pick = FormatBox.Items.Contains("zip") ? "zip" : FormatBox.Items[0] as string ?? "zip";
            FormatBox.SelectedItem = pick;

            foreach (var (level, label) in Levels) LevelBox.Items.Add(new LevelItem(level, label));
            int standard = Array.FindIndex(Levels, t => t.Level == 5);
            LevelBox.SelectedIndex = standard < 0 ? 0 : standard;

            UpdateFormatHint();
        }

        private void Format_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateFormatHint();

        /// <summary>固实只对 7z 有效；别的格式把勾选框灰掉并说明原因，避免用户以为压出来没生效。</summary>
        private void UpdateFormatHint()
        {
            if (SolidBox == null || OptionHint == null) return;
            string format = FormatBox.SelectedItem as string ?? "zip";
            bool is7z = string.Equals(format, "7z", StringComparison.OrdinalIgnoreCase);
            SolidBox.IsEnabled = is7z;
            if (is7z)
            {
                SolidBox.IsChecked = true;
                OptionHint.Text = "7z 压缩率最高，用随包附带的 7z.exe 处理。";
            }
            else if (string.Equals(format, "zip", StringComparison.OrdinalIgnoreCase))
            {
                OptionHint.Text = "zip 兼容性最好，Windows 双击就能打开；内置引擎处理，不依赖外部程序。";
            }
            else
            {
                OptionHint.Text = "固实压缩只对 7z 有效，当前格式会忽略该选项。";
            }
        }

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
            string? dir = FolderPicker.Pick(this, "选择要压缩的文件夹（整个目录会被打包）",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            if (!string.IsNullOrWhiteSpace(dir)) Add(new[] { dir });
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
