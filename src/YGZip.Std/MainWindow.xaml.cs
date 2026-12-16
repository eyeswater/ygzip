using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using YGZip.Core;
using YGZip.Std.Views;

namespace YGZip.Std
{
    internal sealed class StdSettings
    {
        public string DefaultFormat { get; set; } = "7z";
        public int DefaultOverwrite { get; set; } = 0;
        public bool RememberWindow { get; set; } = true;
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public double Width { get; set; } = 900;
        public double Height { get; set; } = 620;
        public string LastDirectory { get; set; } = "";
    }

    public sealed class EntryRow
    {
        public string Path { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string PackedText { get; set; } = "";
        public string ModifiedText { get; set; } = "";
        public string Crc { get; set; } = "";
        public string Method { get; set; } = "";
        public string EncryptedText { get; set; } = "";
        public ArchiveEntry Entry { get; set; } = null!;
    }

    public partial class MainWindow : Window
    {
        private readonly IArchiveEngine _engine = ArchiveService.CreateDefault();
        private readonly StdSettings _settings;
        private readonly string _settingsPath = AppPaths.ConfigFile("std.json");
        private readonly string[] _args;
        private ArchiveInfo? _archive;
        private string? _password;
        private readonly ObservableCollection<EntryRow> _rows = new ObservableCollection<EntryRow>();
        private string _treeFilter = "";
        private bool _busy;

        public MainWindow(string[] args)
        {
            InitializeComponent();
            _args = args ?? Array.Empty<string>();
            _password = null; // 预留：加密包口令输入；当前由引擎报错提示
            _settings = LoadSettings();
            Files.ItemsSource = _rows;
            _rows.CollectionChanged += (_, _) => UpdateStatus();
            // 把引擎真实后端显示在菜单栏右侧，代替写死的"7-Zip"字样
            var router = _engine as EngineRouter;
            EngineChip.Text = router?.BackendName ?? _engine.Name;
            MenuTheme.IsChecked = App.DarkMode;
        }

        private void MenuTheme_Click(object sender, RoutedEventArgs e)
        {
            App.SetDarkMode(MenuTheme.IsChecked);
        }

        private StdSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath)) return JsonSerializer.Deserialize<StdSettings>(File.ReadAllText(_settingsPath)) ?? new StdSettings();
            }
            catch { }
            return new StdSettings();
        }

        private void SaveSettings()
        {
            try
            {
                if (!_settings.RememberWindow) return;
                _settings.Left = Left; _settings.Top = Top; _settings.Width = Width; _settings.Height = Height;
                File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_settings.RememberWindow && !double.IsNaN(_settings.Left) && !double.IsNaN(_settings.Top))
            {
                Left = _settings.Left; Top = _settings.Top; Width = _settings.Width; Height = _settings.Height;
            }
            var a = _args.Where(x => !x.StartsWith("-", StringComparison.Ordinal)).ToArray();
            if (a.Length > 0)
                _ = OpenArchive(a[0], _args.Any(x => x.Equals("--extract", StringComparison.OrdinalIgnoreCase)));
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) => SaveSettings();

        private void UpdateStatus()
        {
            if (_archive == null) { StatusLeft.Text = "就绪 · 打开一个压缩包开始"; StatusRight.Text = ""; return; }
            int files = _archive.Entries.Count(x => !x.IsDirectory), dirs = _archive.Entries.Count(x => x.IsDirectory);
            long orig = _archive.Entries.Sum(x => x.IsDirectory ? 0 : x.Size);
            long packed = _archive.PhysicalSize;
            string rate = orig == 0 ? "0%" : $"{(1 - packed / (double)orig) * 100:0}%";
            StatusLeft.Text = $"已打开 {Path.GetFileName(_archive.ArchivePath)} · {files} 文件 · {dirs} 目录 · 省 {rate}";
            StatusRight.Text = $"{FormatSize(orig)} → {FormatSize(packed)}" + (_rows.Count != _archive.Entries.Count ? $" · 显示 {_rows.Count}" : "");
        }

        /// <summary>未知大小（-1）显示破折号，别写 "-1 B"。</summary>
        private static string FormatSize(long n) => n < 0 ? "—" : n >= 1 << 30 ? $"{n / (double)(1 << 30):0.00} GB" : n >= 1 << 20 ? $"{n / (double)(1 << 20):0.00} MB" : n >= 1024 ? $"{n / 1024.0:0.0} KB" : $"{n} B";

        private async Task OpenArchive(string path, bool extractImmediately)
        {
            if (_busy) return;
            if (!File.Exists(path)) { ShowError("文件不存在：" + path); return; }
            _busy = true;
            try
            {
                _archive = await _engine.ListAsync(path, _password);
                Title = $"YGZip 标准版 — {Path.GetFileName(path)}";
                FillList();
                BuildTree();
                // 用 BeginInvoke 等 _busy 复位后再弹解压对话框，否则 DoExtract 会被忙标志挡掉
                if (extractImmediately) _ = Dispatcher.BeginInvoke(new Action(() => MenuExtract_Click(this, new RoutedEventArgs())));
            }
            catch (Exception ex) { ShowError("打开压缩包失败", ex); }
            finally { _busy = false; }
        }

        private void FillList()
        {
            _rows.Clear();
            if (_archive == null) return;
            foreach (var en in _archive.Entries)
            {
                if (_treeFilter.Length > 0 && !en.Path.StartsWith(_treeFilter, StringComparison.OrdinalIgnoreCase)) continue;
                _rows.Add(new EntryRow
                {
                    Path = en.Path, SizeText = en.IsDirectory ? "" : FormatSize(en.Size),
                    PackedText = en.IsDirectory ? "" : FormatSize(en.PackedSize),
                    ModifiedText = en.Modified?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    Crc = en.Crc ?? "", Method = en.Method ?? "", EncryptedText = en.Encrypted ? "是" : "",
                    Entry = en
                });
            }
            UpdateStatus();
        }

        private void BuildTree()
        {
            Tree.Items.Clear();
            var all = new TreeViewItem { Header = $"全部 ({_archive?.Entries.Count ?? 0})", Tag = "" };
            all.IsSelected = true;
            Tree.Items.Add(all);
            if (_archive == null) return;
            foreach (var dir in _archive.Entries.Where(x => x.IsDirectory).OrderBy(x => x.Path))
            {
                var item = new TreeViewItem { Header = Path.GetFileName(dir.Path.TrimEnd('/', '\\')), Tag = dir.Path.TrimEnd('/', '\\') + "/" };
                all.Items.Add(item);
            }
        }

        private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is TreeViewItem item) { _treeFilter = item.Tag?.ToString() ?? ""; FillList(); }
        }

        private async Task RunProgress(string title, Func<IProgress<ProgressInfo>, CancellationToken, Task> action)
        {
            var dlg = new ProgressDialog(title) { Owner = this };
            dlg.Show();
            try
            {
                var progress = new Progress<ProgressInfo>(p => dlg.Report(p));
                await action(progress, dlg.Token);
            }
            finally { dlg.Close(); Progress.Value = 0; }
        }

        private void ShowError(string message, Exception? ex = null)
        {
            string detail = ex == null ? "" : $"\n\n{ex.GetType().Name}: {ex.Message}";
            MessageBox.Show(this, message + detail, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void MenuOpen_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "打开压缩包", Filter = "压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.cab;*.iso;*.wim|所有文件|*.*", InitialDirectory = string.IsNullOrEmpty(_settings.LastDirectory) ? null : _settings.LastDirectory };
            if (dlg.ShowDialog(this) == true) { _settings.LastDirectory = Path.GetDirectoryName(dlg.FileName) ?? ""; _ = OpenArchive(dlg.FileName, false); }
        }

        private void MenuNew_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CompressDialog { Owner = this };
            dlg.Format.SelectedItem = _settings.DefaultFormat;
            if (dlg.ShowDialog() == true) _ = DoCompress(dlg.Sources, dlg.ArchivePath, dlg.Options);
        }

        private async void MenuAdd_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) { MessageBox.Show(this, "请先打开一个压缩包。", "YGZip"); return; }
            string archivePath = _archive.ArchivePath;
            string format = ArchiveService.GuessFormat(archivePath);
            if (ArchiveService.IsSingleFileContainer(format))
            {
                MessageBox.Show(this, "单文件格式（gz/br/mbit 等）不能追加文件，请重新压缩。", "YGZip");
                return;
            }
            if (_archive.HasPassword)
            {
                MessageBox.Show(this, "加密压缩包暂不支持追加文件（重写会丢失加密设置）。", "YGZip");
                return;
            }
            var dlg = new CompressDialog { Owner = this };
            if (dlg.ShowDialog() != true) return;
            if (dlg.Sources.Count == 0) return;
            if (MessageBox.Show(this, "将把原包解开、加入新文件后重写整个压缩包。继续？", "YGZip", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            // 旧实现把原压缩包本身也当成源文件压进同一个包（自己压自己），还会把旧内容丢掉。
            // 正确做法：原包解到同目录临时文件夹 → 和新增内容一起打包 → 原子替换原包。
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Path.GetTempPath(),
                ".ygz-add-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(temp);
            try
            {
                var eopt = ArchiveService.DefaultsForExtract(archivePath, temp);
                eopt.Overwrite = OverwriteMode.Overwrite;
                await RunProgress("正在追加到压缩包", async (p, ct) =>
                {
                    await _engine.ExtractAsync(archivePath, eopt, p, ct);
                    var sources = Directory.EnumerateFileSystemEntries(temp).Concat(dlg.Sources).ToArray();
                    var copt = ArchiveService.DefaultsFor(format);
                    copt.Format = format;
                    await _engine.CompressAsync(sources, archivePath, copt, p, ct);
                });
                await OpenArchive(archivePath, false);
                MessageBox.Show(this, "已追加并重写压缩包。", "YGZip");
            }
            catch (Exception ex) { ShowError("追加失败", ex); }
            finally { try { Directory.Delete(temp, true); } catch { } }
        }

        private async Task DoCompress(IReadOnlyList<string> sources, string target, CompressOptions opt)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                await RunProgress("正在压缩", async (p, ct) => await _engine.CompressAsync(sources, target, opt, p, ct));
                MessageBox.Show(this, $"压缩完成：{target}", "YGZip");
            }
            catch (Exception ex) { ShowError("压缩失败", ex); }
            finally { _busy = false; }
        }

        private void MenuExtract_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) { MessageBox.Show(this, "请先打开一个压缩包。", "YGZip"); return; }
            string dest = ArchiveService.SuggestExtractDirectory(_archive.ArchivePath);
            var dlg = new ExtractDialog(dest, _archive.HeaderEncrypted ? "此压缩包加密了文件名，需要口令。" : "") { Owner = this };
            if (dlg.ShowDialog() == true) _ = DoExtract(dlg.Options);
        }

        private void MenuExtractSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) return;
            var paths = Files.SelectedItems.Cast<EntryRow>().Select(x => x.Path).ToArray();
            if (paths.Length == 0) { MessageBox.Show(this, "请先选择条目。", "YGZip"); return; }
            var dlg = new ExtractDialog(ArchiveService.SuggestExtractDirectory(_archive.ArchivePath), $"将解压选中的 {paths.Length} 个条目。") { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                var opt = dlg.Options;
                opt.IncludePatterns = paths.ToList();
                _ = DoExtract(opt);
            }
        }

        private async Task DoExtract(ExtractOptions opt)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                await RunProgress("正在解压", async (p, ct) => await _engine.ExtractAsync(_archive!.ArchivePath, opt, p, ct));
                MessageBox.Show(this, $"解压完成：{opt.DestinationDirectory}", "YGZip");
            }
            catch (Exception ex) { ShowError("解压失败", ex); }
            finally { _busy = false; }
        }

        private async void MenuTest_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) { MessageBox.Show(this, "请先打开一个压缩包。", "YGZip"); return; }
            try
            {
                var result = await _engine.TestAsync(_archive.ArchivePath, _password);
                if (result.Ok) MessageBox.Show(this, $"测试通过，用时 {result.ElapsedMilliseconds} ms。", "YGZip");
                else MessageBox.Show(this, "测试失败：\n" + string.Join("\n", result.Errors.Take(10)), "YGZip", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex) { ShowError("测试失败", ex); }
        }

        private async void MenuDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) return;
            var rows = Files.SelectedItems.Cast<EntryRow>().ToArray();
            if (rows.Length == 0) { MessageBox.Show(this, "请先选择要删除的条目。", "YGZip"); return; }
            if (MessageBox.Show(this, $"删除 {rows.Length} 个条目需要把整包解到临时目录再重建。继续？", "YGZip", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            string temp = Path.Combine(Path.GetTempPath(), "ygzip-std-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string archivePath = _archive.ArchivePath, format = _archive.Format;
            try
            {
                var opt = ArchiveService.DefaultsForExtract(archivePath, temp);
                opt.Overwrite = OverwriteMode.Overwrite; opt.Password = _password;
                await RunProgress("正在重建压缩包", async (p, ct) =>
                {
                    await _engine.ExtractAsync(archivePath, opt, p, ct);
                    foreach (var r in rows)
                    {
                        string full = Path.Combine(temp, r.Path.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(full)) File.Delete(full);
                        else if (Directory.Exists(full)) Directory.Delete(full, true);
                    }
                    await _engine.CompressAsync(Directory.EnumerateFileSystemEntries(temp).ToArray(), archivePath, ArchiveService.DefaultsFor(format), p, ct);
                });
                await OpenArchive(archivePath, false);
            }
            catch (Exception ex) { ShowError("删除失败", ex); }
            finally { try { Directory.Delete(temp, true); } catch { } }
        }

        private async void MenuView_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null || Files.SelectedItem is not EntryRow row || row.Entry.IsDirectory) return;
            string temp = Path.Combine(Path.GetTempPath(), "ygzip-view-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var opt = ArchiveService.DefaultsForExtract(_archive.ArchivePath, temp);
                opt.Overwrite = OverwriteMode.Overwrite; opt.Password = _password;
                opt.IncludePatterns = new List<string> { row.Path };
                await RunProgress("正在提取", async (p, ct) => await _engine.ExtractAsync(_archive.ArchivePath, opt, p, ct));
                var file = Path.Combine(temp, row.Path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowError("查看失败", ex); }
        }

        private void MenuRefresh_Click(object sender, RoutedEventArgs e) { if (_archive != null) _ = OpenArchive(_archive.ArchivePath, false); }
        private void MenuClose_Click(object sender, RoutedEventArgs e)
        {
            _archive = null; _rows.Clear(); Tree.Items.Clear(); Title = "YGZip 标准版"; UpdateStatus();
        }
        private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();
        private void MenuSelectAll_Click(object sender, RoutedEventArgs e) => Files.SelectAll();
        private void MenuOptions_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OptionsWindow(_settings.DefaultFormat, _settings.DefaultOverwrite, _settings.RememberWindow) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings.DefaultFormat = dlg.DefaultFormat;
                _settings.DefaultOverwrite = dlg.DefaultOverwrite;
                _settings.RememberWindow = dlg.RememberWindow;
                SaveSettings();
            }
        }
        private void MenuAbout_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

        private void Files_MouseDoubleClick(object sender, MouseButtonEventArgs e) => MenuView_Click(sender, e);

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths.Length == 1 && File.Exists(paths[0]) && ArchiveService.IsArchive(paths[0])) { _ = OpenArchive(paths[0], false); return; }
            var dlg = new CompressDialog(paths) { Owner = this };
            if (dlg.ShowDialog() == true) _ = DoCompress(dlg.Sources, dlg.ArchivePath, dlg.Options);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) MenuOpen_Click(this, new RoutedEventArgs());
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N) MenuNew_Click(this, new RoutedEventArgs());
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A) MenuSelectAll_Click(this, new RoutedEventArgs());
            else if (e.Key == Key.F5) MenuRefresh_Click(this, new RoutedEventArgs());
            else if (e.Key == Key.Delete) MenuDelete_Click(this, new RoutedEventArgs());
            base.OnKeyDown(e);
        }
    }
}
