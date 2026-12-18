using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using YGZip.Core;

namespace YGZip.Pro
{
    /// <summary>
    /// 列表行模型。必须是 public：WPF 的数据绑定走反射，绑定到 internal 类型的属性会
    /// 静默失败并回退成 ToString()，界面上就变成一排 "YGZip.Pro.ProRow"。
    /// </summary>
    public sealed class ProRow
    {
        public string Path { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string PackedText { get; set; } = "";
        public string TypeText { get; set; } = "";
        public string ModifiedText { get; set; } = "";
        /// <summary>行首图标用：文件夹与文件分开画，绑定靠 bool 走 DataTrigger。</summary>
        public bool IsDir { get; set; }
        public ArchiveEntry Entry { get; set; } = null!;
    }

    /// <summary>
    /// 一条任务行。必须是 public：WPF 绑定走反射，internal 类型的属性会静默失败。
    /// 每行自带进度与状态，完不完成都在自己身上体现，不需要全局那根进度条。
    /// </summary>
    public sealed class TaskItem : INotifyPropertyChanged
    {
        public string KindText { get; set; } = "压缩";
        public string Title { get; set; } = "";
        public Brush BadgeBackground { get; set; } = Brushes.Transparent;
        public Brush BadgeForeground { get; set; } = Brushes.Black;
        public bool IsRunning { get; set; }

        private double _percent;
        public double Percent { get => _percent; set { _percent = value; Raise(nameof(Percent)); } }

        private string _progressText = "0%";
        public string ProgressText { get => _progressText; set { _progressText = value; Raise(nameof(ProgressText)); } }

        private string _detail = "";
        public string Detail { get => _detail; set { _detail = value; Raise(nameof(Detail)); } }

        private string _statusText = "进行中";
        public string StatusText { get => _statusText; set { _statusText = value; Raise(nameof(StatusText)); } }

        private Brush _statusBrush = Brushes.Gray;
        public Brush StatusBrush { get => _statusBrush; set { _statusBrush = value; Raise(nameof(StatusBrush)); } }

        private Brush _barBrush = Brushes.Gray;
        public Brush BarBrush { get => _barBrush; set { _barBrush = value; Raise(nameof(BarBrush)); } }

        private Visibility _cancelVisibility = Visibility.Visible;
        public Visibility CancelVisibility { get => _cancelVisibility; set { _cancelVisibility = value; Raise(nameof(CancelVisibility)); } }

        private Visibility _openVisibility = Visibility.Collapsed;
        /// <summary>干完才出现「打开」按钮：省得用户自己到资源管理器里翻路径。</summary>
        public Visibility OpenVisibility { get => _openVisibility; set { _openVisibility = value; Raise(nameof(OpenVisibility)); } }

        /// <summary>完成后要定位的路径：压缩是生成的压缩包，解压是目标目录。</summary>
        public string OpenTarget { get; set; } = "";

        public CancellationTokenSource? Cts { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class MainWindow : Window
    {
        private readonly IArchiveEngine _engine = ArchiveService.CreateDefault();
        private readonly string[] _args;
        private readonly ObservableCollection<ProRow> _rows = new ObservableCollection<ProRow>();
        private readonly ObservableCollection<TaskItem> _tasks = new ObservableCollection<TaskItem>();
        private ArchiveInfo? _archive;
        private bool _busy;

        public MainWindow(string[] args)
        {
            InitializeComponent();
            _args = args ?? Array.Empty<string>();
            Entries.ItemsSource = _rows;
            TaskList.ItemsSource = _tasks;
            AboutVersion.Text = "专业版 · 版本 " + BuildInfo.Version;

            // 格式列表取自引擎的真实能力，不再写死。
            // 旧实现只塞了 7z/zip/tar/tgz/gz/bz2/xz，导致 rgc 和 mbit 在界面上根本选不到。
            foreach (var f in _engine.CompressFormats.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                Format.Items.Add(f);
            Format.SelectedItem = Format.Items.Contains(App.Settings.DefaultFormat)
                ? App.Settings.DefaultFormat
                : Format.Items.Count > 0 ? Format.Items[0] : null;
            FormatHint.Text = $"共 {_engine.CompressFormats.Count} 种可压缩格式 · rgc / mbit 为单文件格式，一次只处理一个文件。";

            Theme.SelectedIndex = App.Settings.Theme == "深色" ? 1 : App.Settings.Theme == "跟随系统" ? 2 : 0;
            Remember.IsChecked = App.Settings.RememberWindow;
            EnginePath.Text = EngineLocator.FindSevenZip() ?? "未找到（内置引擎仍可用）";
            ApplyEngineStatus();
            RefreshRecent();
            DwmInterop.TryApply(this);
        }

        /// <summary>未知大小（-1，比如某些单文件格式报不出原长）显示成破折号，别写 "-1 B"。</summary>
        private static string Size(long n) => n < 0 ? "—" : n >= 1 << 30 ? $"{n / (double)(1 << 30):0.00} GB" : n >= 1 << 20 ? $"{n / (double)(1 << 20):0.00} MB" : n >= 1024 ? $"{n / 1024.0:0.0} KB" : $"{n} B";

        /// <summary>
        /// 类型列显示成「PDF 文档」而不是「.pdf 文件」——后缀带点、又拖一个「文件」，
        /// 一行里读起来是重复信息。认得的后缀给人话，认不得的退回大写后缀。
        /// </summary>
        private static string TypeLabel(string path)
        {
            var ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return "文件";
            var key = ext.TrimStart('.').ToUpperInvariant();
            return key switch
            {
                "PDF" => "PDF 文档",
                "DOC" or "DOCX" or "RTF" => "Word 文档",
                "XLS" or "XLSX" or "CSV" => "电子表格",
                "PPT" or "PPTX" => "演示文稿",
                "PNG" or "JPG" or "JPEG" or "GIF" or "BMP" or "WEBP" or "SVG" => "图像",
                "MP4" or "MOV" or "AVI" or "MKV" => "影片",
                "MP3" or "WAV" or "FLAC" or "M4A" => "音频",
                "TXT" or "MD" or "LOG" or "INI" or "JSON" or "XML" or "YAML" => "文本",
                "ZIP" or "TAR" or "GZ" or "TGZ" or "BR" or "RGC" or "MBIT" or "7Z" or "RAR" => "压缩包",
                _ => key + " 文件"
            };
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var s = App.Settings;
            if (s.RememberWindow && !double.IsNaN(s.Left))
            {
                Left = s.Left; Top = s.Top; Width = s.Width; Height = s.Height;
                if (Left < SystemParameters.VirtualScreenLeft || Top < SystemParameters.VirtualScreenTop) { Left = 100; Top = 80; }
            }
            var a = _args.Where(x => !x.StartsWith("-", StringComparison.Ordinal)).ToArray();
            if (a.Length > 0)
            {
                // 资源管理器右键「解压到当前目录 / 解压到同名文件夹」：直接进解压，不弹选目录的框。
                if (_args.Any(x => x.Equals("--shell-extract-here", StringComparison.OrdinalIgnoreCase)))
                    _ = ShellExtractAsync(a[0], toSameNameFolder: false);
                else if (_args.Any(x => x.Equals("--shell-extract-to-folder", StringComparison.OrdinalIgnoreCase)))
                    _ = ShellExtractAsync(a[0], toSameNameFolder: true);
                else
                    _ = OpenArchive(a[0], _args.Any(x => x.Equals("--extract", StringComparison.OrdinalIgnoreCase)));
            }
            // 第一次打开（且不是从资源管理器拖文件进来）时给一页三步引导；关掉后不再打扰。
            else if (!s.GuideDismissed) ShowGuide();
        }

        /// <summary>
        /// 右键菜单进来的解压：目标目录已经定好（压缩包所在目录 / 同名文件夹），
        /// 撞名就先弹窗问清楚，再起任务。不再走控制台小工具——那条路会闪一个黑框然后什么都不说。
        /// </summary>
        private async Task ShellExtractAsync(string path, bool toSameNameFolder)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, "文件不存在：" + path, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            string dest;
            try
            {
                dest = toSameNameFolder
                    ? ArchiveService.SuggestExtractDirectory(path)
                    : (Path.GetDirectoryName(Path.GetFullPath(path)) ?? Environment.CurrentDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法确定解压位置：" + ex.Message, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            TitleHint.Text = Path.GetFileName(path);
            var overwrite = await ResolveOverwriteAsync(path, dest);
            if (overwrite == null)
            {
                Status.Text = "已取消解压：" + Path.GetFileName(path);
                return;
            }

            var opt = ArchiveService.DefaultsForExtract(path, dest);
            opt.Overwrite = overwrite.Value;
            var item = NewTask("解压", Path.GetFileName(path));
            NavigateTo("Tasks");
            _ = RunTask(item, (p, ct) => _engine.ExtractAsync(path, opt, p, ct), dest);
        }

        private void ShowGuide()
        {
            GuideNeverShow.IsChecked = true;
            GuideOverlay.Visibility = Visibility.Visible;
        }

        private void GuideClose_Click(object sender, RoutedEventArgs e)
        {
            if (GuideNeverShow.IsChecked == true)
            {
                App.Settings.GuideDismissed = true;
                App.Settings.Save();
            }
            GuideOverlay.Visibility = Visibility.Collapsed;
        }

        private void GuideOpen_Click(object sender, RoutedEventArgs e) => ShowGuide();

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // 关窗口时把还在跑的任务取消掉，别留下孤儿 7z.exe 子进程在后台继续写盘。
            foreach (var t in _tasks)
            {
                if (!t.IsRunning) continue;
                try { t.Cts?.Cancel(); } catch { }
            }
            var s = App.Settings;
            if (s.RememberWindow) { s.Left = Left; s.Top = Top; s.Width = Width; s.Height = Height; }
            s.Save();
        }

        /// <summary>把引擎真实状态显示在侧栏底部，让"内置引擎可用、7z 只是可选"这件事一眼可见。</summary>
        private void ApplyEngineStatus()
        {
            var router = _engine as EngineRouter;
            var backend = router?.BackendName ?? _engine.Name;
            EngineChip.Text = backend;
            EngineChip.ToolTip = router == null
                ? $"引擎：{backend}"
                : (router.HasSevenZipBackend
                    ? "内置引擎 + 7-Zip 后端均可用"
                    : "仅内置引擎（7z/rar/bz2/xz 等格式需要 7-Zip）");
            AboutEngine.Text =
                $"内核：{backend}\n" +
                $"可压缩 {_engine.CompressFormats.Count} 种格式 · 可解压 {_engine.ExtractFormats.Count} 种";
        }

        private void Nav_Click(object? sender, RoutedEventArgs e)
        {
            // 导航项是 RadioButton（IsChecked 表达选中态），不是 Button。
            string tag = (sender as FrameworkElement)?.Tag?.ToString() ?? "Archive";
            NavigateTo(tag);
        }

        /// <summary>切页并同步导航选中态。代码里主动跳页（例如任务开始后跳到任务页）也走这里。</summary>
        private void NavigateTo(string tag)
        {
            PageArchive.Visibility = tag == "Archive" ? Visibility.Visible : Visibility.Collapsed;
            PageRecent.Visibility = tag == "Recent" ? Visibility.Visible : Visibility.Collapsed;
            PageTasks.Visibility = tag == "Tasks" ? Visibility.Visible : Visibility.Collapsed;
            PageTools.Visibility = tag == "Tools" ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;
            PageAbout.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;

            NavArchive.IsChecked = tag == "Archive";
            NavRecent.IsChecked = tag == "Recent";
            NavTasks.IsChecked = tag == "Tasks";
            NavTools.IsChecked = tag == "Tools";
            NavSettings.IsChecked = tag == "Settings";
            NavAbout.IsChecked = tag == "About";
        }

        private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void RefreshRecent()
        {
            RecentList.Items.Clear();
            foreach (var p in App.Settings.Recent.Take(20)) RecentList.Items.Add(p);
        }

        private void RememberArchive(string path)
        {
            App.Settings.Recent.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
            App.Settings.Recent.Insert(0, path);
            if (App.Settings.Recent.Count > 20) App.Settings.Recent.RemoveRange(20, App.Settings.Recent.Count - 20);
            RefreshRecent();
        }

        private async Task OpenArchive(string path, bool extractImmediately)
        {
            if (_busy) return;
            if (!File.Exists(path)) { MessageBox.Show(this, "文件不存在：" + path, "YGZip"); return; }
            _busy = true;
            try
            {
                _archive = await _engine.ListAsync(path);
                _rows.Clear();
                foreach (var en in _archive.Entries)
                    _rows.Add(new ProRow
                    {
                        Path = en.Path, SizeText = en.IsDirectory ? "" : Size(en.Size),
                        PackedText = en.IsDirectory ? "" : Size(en.PackedSize),
                        IsDir = en.IsDirectory,
                        TypeText = en.IsDirectory ? "文件夹" : TypeLabel(en.Path),
                        ModifiedText = en.Modified?.ToString("yyyy-MM-dd HH:mm") ?? "", Entry = en
                    });
                TitleHint.Text = Path.GetFileName(path);
                EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                Status.Text = $"已打开 {path} · {_rows.Count} 条目 · {Size(_archive.PhysicalSize)}";
                RememberArchive(path);
                NavigateTo("Archive");
                if (extractImmediately) Extract_Click(null, new RoutedEventArgs());
            }
            catch (Exception ex) { MessageBox.Show(this, "打开失败：" + ex.Message, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally { _busy = false; }
        }

        /// <summary>
        /// 起一条任务并挂进列表。原来的实现只有一根全局进度条，
        /// 同时开两个活儿就互相覆盖；现在每个任务各占一行、各有一根条。
        /// </summary>
        private TaskItem NewTask(string kind, string title)
        {
            bool isCompress = kind == "压缩";
            var item = new TaskItem
            {
                KindText = kind,
                Title = title,
                IsRunning = true,
                Detail = isCompress ? "准备打包…" : "准备解压…",
                BadgeBackground = (Brush)FindResource(isCompress ? "PrimarySubtle" : "SurfaceInset"),
                BadgeForeground = (Brush)FindResource(isCompress ? "Primary" : "TextSubtle"),
                BarBrush = (Brush)FindResource("Solid"),
                StatusBrush = (Brush)FindResource("TextSubtle"),
                Cts = new CancellationTokenSource()
            };
            _tasks.Insert(0, item);
            UpdateTaskChrome();
            return item;
        }

        private async Task<bool> RunTask(TaskItem item, Func<IProgress<ProgressInfo>, CancellationToken, Task> action,
                                   string? openTarget = null)
        {
            bool ok = false;
            var sw = Stopwatch.StartNew();
            var progress = new Progress<ProgressInfo>(x =>
            {
                item.Percent = Math.Max(0, Math.Min(100, x.Percent));
                item.ProgressText = $"{item.Percent:0}%";
                if (!string.IsNullOrEmpty(x.CurrentFile)) item.Detail = ShortPath(x.CurrentFile);
                Status.Text = $"{item.KindText} · {item.Title} · {item.Percent:0}%";
            });

            try
            {
                await action(progress, item.Cts!.Token);
                item.Percent = 100;
                item.ProgressText = "100%";
                item.StatusText = "完成";
                item.StatusBrush = (Brush)FindResource("Success");
                item.BarBrush = (Brush)FindResource("Success");
                item.Detail = $"{item.Title} · 用时 {sw.Elapsed.TotalSeconds:0.0} 秒";
                // 干完了给个出口。路径不在了就不显示按钮，免得点了弹错。
                if (!string.IsNullOrEmpty(openTarget) && (File.Exists(openTarget) || Directory.Exists(openTarget)))
                {
                    item.OpenTarget = openTarget;
                    item.OpenVisibility = Visibility.Visible;
                }
                Status.Text = $"{item.KindText}完成：{item.Title}";
                ok = true;
            }
            catch (OperationCanceledException)
            {
                item.StatusText = "已取消";
                item.StatusBrush = (Brush)FindResource("Muted");
                item.BarBrush = (Brush)FindResource("Muted");
                Status.Text = $"{item.KindText}已取消：{item.Title}";
            }
            catch (Exception ex)
            {
                // 失败写在行里，不弹模态框：HIG feedback › Best practices 要求反馈留在界面内，
                // 弹框会打断正在看的列表。错误原文放进副标题，鼠标悬停能看全。
                item.StatusText = "失败";
                item.StatusBrush = (Brush)FindResource("Danger");
                item.BarBrush = (Brush)FindResource("Danger");
                item.Detail = ex.GetBaseException().Message;
                Status.Text = $"{item.KindText}失败：{item.Title}";
            }
            finally
            {
                item.IsRunning = false;
                item.CancelVisibility = Visibility.Collapsed;
                try { item.Cts?.Dispose(); } catch { }
                UpdateTaskChrome();
            }
            return ok;
        }

        private void UpdateTaskChrome()
        {
            TasksEmpty.Visibility = _tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            int running = _tasks.Count(t => t.IsRunning);
            TaskBadge.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
            TaskBadgeText.Text = running.ToString();
        }

        private void TaskCancel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TaskItem item || !item.IsRunning) return;
            item.StatusText = "正在取消…";
            try { item.Cts?.Cancel(); } catch { }
        }

        /// <summary>任务行上的「打开」：压缩完成就选中那个包，解压完成就进那个目录。</summary>
        private void TaskOpen_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not TaskItem item || string.IsNullOrEmpty(item.OpenTarget)) return;

            var path = item.OpenTarget;
            try
            {
                if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                else if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                else
                    MessageBox.Show(this, "这个位置已经不在了（可能被移动或删除）。", "YGZip");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打不开资源管理器：" + ex.GetBaseException().Message, "YGZip");
            }
        }

        private void ClearTasks_Click(object sender, RoutedEventArgs e)
        {
            foreach (var done in _tasks.Where(t => !t.IsRunning).ToList()) _tasks.Remove(done);
            UpdateTaskChrome();
        }

        /// <summary>进度里只显示"上级目录\文件名"，整条路径太长会把行挤爆。</summary>
        private static string ShortPath(string path)
        {
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name)) return path;
            var dir = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            return string.IsNullOrEmpty(dir) ? name : dir + "\\" + name;
        }

        /// <summary>
        /// 默认包名取"用户刚选的东西"：
        /// 单个文件 → 去掉后缀的文件名；单个文件夹 → 文件夹名；
        /// 多个 → 第一个的名字加「等 N 项」，主名仍能认出是哪一个。
        /// </summary>
        private static string SuggestName(IReadOnlyList<string> sources, string format)
        {
            string Stem(string p) => Directory.Exists(p)
                ? new DirectoryInfo(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Name
                : Path.GetFileNameWithoutExtension(p);

            string baseName;
            if (sources.Count == 0) baseName = "archive";
            else if (sources.Count == 1) baseName = Stem(sources[0]);
            else baseName = $"{Stem(sources[0])}等{sources.Count}项";

            if (string.IsNullOrWhiteSpace(baseName)) baseName = "archive";
            foreach (var c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
            // 单文件容器（gz/br/deflate/rgc/mbit）不保存原文件名，解压时是"去掉压缩包后缀"命名。
            // 所以默认名要把原文件名连同后缀一起保留：report.pdf → report.pdf.gz → 解出 report.pdf。
            if (sources.Count == 1 && File.Exists(sources[0]) && ArchiveService.IsSingleFileContainer(format))
            {
                var full = Path.GetFileName(sources[0]);
                foreach (var c in Path.GetInvalidFileNameChars()) full = full.Replace(c, '_');
                if (!string.IsNullOrWhiteSpace(full)) return full + "." + format;
            }
            return baseName + "." + format;
        }

        /// <summary>
        /// 保存对话框的起始目录，优先级：上次存的目录 → 源文件所在目录 → 文档。
        /// 上次的目录被删掉或者盘拔了就跳过，别把对话框停在不存在的地方。
        /// </summary>
        private static string ResolveOutputDir(IReadOnlyList<string> sources)
        {
            var candidates = new List<string>();
            candidates.Add(App.Settings.LastOutputDir);

            if (sources.Count > 0)
            {
                try
                {
                    candidates.Add(Directory.Exists(sources[0])
                        ? Path.GetDirectoryName(sources[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? ""
                        : Path.GetDirectoryName(sources[0]) ?? "");
                }
                catch { }
            }

            foreach (var c in candidates)
                if (!string.IsNullOrWhiteSpace(c) && Directory.Exists(c)) return c;

            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "打开压缩包",
                Filter = "全部支持的压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.tbz2;*.txz;*.cab;*.iso;*.wim;*.br;*.deflate;*.rgc;*.mbit"
                       + "|内置引擎可解|*.zip;*.tar;*.gz;*.tgz;*.br;*.deflate;*.rgc;*.mbit"
                       + "|所有文件|*.*"
            };
            if (dlg.ShowDialog(this) == true) _ = OpenArchive(dlg.FileName, false);
        }

        private void Recent_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (RecentList.SelectedItem is string p) _ = OpenArchive(p, false);
        }

        /// <summary>
        /// 面板选的是 7z、存成 .zip 时用：级别/固实/密码/分卷沿用，算法与固实默认值换成目标格式的。
        /// 固实只在 7z 有意义，换格式后强制关掉，免得传给 zip 引擎一个它不认识的开关。
        /// </summary>
        private static CompressOptions WithFormat(CompressOptions preset, string format)
        {
            var opt = ArchiveService.DefaultsFor(format);
            opt.Format = format;
            opt.Level = preset.Level;
            opt.Password = preset.Password;
            opt.EncryptHeaders = preset.EncryptHeaders;
            opt.VolumeSizeBytes = preset.VolumeSizeBytes;
            opt.Solid = preset.Solid && string.Equals(format, "7z", StringComparison.OrdinalIgnoreCase);
            return opt;
        }

        private void Compress_Click(object sender, RoutedEventArgs e)
        {
            // 文件和文件夹都能选，格式与级别就在这个窗口里定（1.2 起不再跑设置页）。
            var picker = new SourceWindow(App.Settings.DefaultFormat) { Owner = this };
            if (picker.ShowDialog() != true) return;
            StartCompress(picker.Sources, picker.Options);
        }

        /// <summary>拖放与「新建压缩包」共用这一段：源定了之后只剩命名、定格式、起任务。</summary>
        private void StartCompress(IReadOnlyList<string> sources, CompressOptions? preset = null)
        {
            if (sources.Count == 0) return;

            // 有 preset 就按窗口里选的来；拖放没有 preset，退回设置页的默认格式。
            string fmt = preset?.Format ?? (Format.SelectedItem?.ToString() ?? App.Settings.DefaultFormat);
            // 能力表里没有就回退到 zip（内置引擎一定有），不要回退 7z：没有 7z.exe 时那一步必炸。
            if (!_engine.CompressFormats.Contains(fmt, StringComparer.OrdinalIgnoreCase)) fmt = "zip";
            var save = new SaveFileDialog
            {
                Title = "保存为",
                Filter = $"{fmt.ToUpperInvariant()}|*.{fmt}|所有支持的格式|"
                       + string.Join(";", _engine.CompressFormats.Select(f => "*." + f)),
                DefaultExt = "." + fmt,
                // 默认名跟着刚选的内容走，不再固定叫 archive
                FileName = SuggestName(sources, fmt),
                // 呆瓜用户不想每次都从头点目录：接着上次存的地方开始
                InitialDirectory = ResolveOutputDir(sources)
            };
            if (save.ShowDialog(this) != true) return;
            string target = save.FileName;
            string format = ArchiveService.GuessFormat(target);
            // 用户填的后缀未必能压（比如 .rar、手滑打成 .zpi）。以前是默默把 zip 写进那个名字里，
            // 双击照样打不开。现在补上正确后缀并说一声。
            if (!ArchiveService.CanCompressTo(format))
            {
                format = "zip";
                target += ".zip";
            }
            try
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) { App.Settings.LastOutputDir = dir; App.Settings.Save(); }
            }
            catch { /* 记不住就算了，不影响压缩 */ }
            // 用户在面板里选的格式可能被后缀改掉（比如把 .7z 存成 .zip），
            // 那就以真实后缀为准，但级别/固实这些还是按他刚才选的走。
            var opt = preset == null ? ArchiveService.DefaultsFor(format) : WithFormat(preset, format);
            opt.Format = format;

            var item = NewTask("压缩", Path.GetFileName(target));
            NavigateTo("Tasks");
            _ = RunTask(item, async (p, ct) =>
            {
                await _engine.CompressAsync(sources, target, opt, p, ct);
                RememberArchive(target);
            }, target);
        }

        /// <summary>
        /// 解压前检查目标目录里有没有同名文件/文件夹；有就弹 ConflictDialog 让用户选
        /// 覆盖 / 保留两者（新文件改名）/ 跳过同名 / 取消。返回 null = 用户取消。
        /// 没有撞名（包括目标目录不存在、或者里面只是别的无关文件）就直接放行，不打扰。
        /// </summary>
        private async Task<OverwriteMode?> ResolveOverwriteAsync(string archivePath, string destination)
        {
            IReadOnlyList<string> conflicts;
            try { conflicts = await ArchiveService.FindExtractConflictsAsync(_engine, archivePath, destination); }
            catch { return OverwriteMode.Overwrite; }
            if (conflicts.Count == 0) return OverwriteMode.Overwrite;

            var dlg = new ConflictDialog(Path.GetFileName(archivePath), destination, conflicts) { Owner = this };
            dlg.ShowDialog();
            return dlg.Result;
        }

        /// <summary>临时工作目录：优先放在压缩包所在目录（同盘，移动快，也不往 C 盘塞东西）。</summary>
        private static string MakeWorkDir(string archivePath, string prefix)
        {
            string baseDir;
            try { baseDir = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Path.GetTempPath(); }
            catch { baseDir = Path.GetTempPath(); }
            string dir = Path.Combine(baseDir, prefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private async void Extract_Click(object? sender, RoutedEventArgs e)
        {
            if (_archive == null) { MessageBox.Show(this, "请先打开压缩包。", "YGZip"); return; }
            var folder = FolderPicker.Pick(this, "解压到", ArchiveService.SuggestExtractDirectory(_archive.ArchivePath));
            if (string.IsNullOrEmpty(folder)) return;

            string path = _archive.ArchivePath;
            var overwrite = await ResolveOverwriteAsync(path, folder);
            if (overwrite == null) return;
            var opt = ArchiveService.DefaultsForExtract(path, folder);
            opt.Overwrite = overwrite.Value;
            var item = NewTask("解压", Path.GetFileName(path));
            NavigateTo("Tasks");
            _ = RunTask(item, (p, ct) => _engine.ExtractAsync(path, opt, p, ct), folder);
        }

        /// <summary>
        /// 独立的解压入口：选包 → 选目录 → 直接开跑，不用先"打开"它浏览。
        /// 压缩和解压因此是两条互不相干的路，主页不必先加载再操作。
        /// </summary>
        private async void ExtractArchive_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择要解压的压缩包",
                Filter = "全部支持的压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.tbz2;*.txz;*.cab;*.iso;*.wim;*.br;*.deflate;*.rgc;*.mbit"
                       + "|所有文件|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;

            string dest = FolderPicker.Pick(this, "解压到", ArchiveService.SuggestExtractDirectory(dlg.FileName))
                          ?? ArchiveService.SuggestExtractDirectory(dlg.FileName);
            string path = dlg.FileName;
            var overwrite = await ResolveOverwriteAsync(path, dest);
            if (overwrite == null) return;

            var opt = ArchiveService.DefaultsForExtract(path, dest);
            opt.Overwrite = overwrite.Value;
            var item = NewTask("解压", Path.GetFileName(path));
            NavigateTo("Tasks");
            _ = RunTask(item, (p, ct) => _engine.ExtractAsync(path, opt, p, ct), dest);
        }

        private async void Test_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null) { MessageBox.Show(this, "请先打开压缩包。", "YGZip"); return; }
            try
            {
                var r = await _engine.TestAsync(_archive.ArchivePath);
                MessageBox.Show(this, r.Ok ? $"测试通过（{r.ElapsedMilliseconds} ms）" : "测试失败：\n" + string.Join("\n", r.Errors.Take(8)), "YGZip");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null || Entries.SelectedItem is not ProRow row) { MessageBox.Show(this, "请先选择条目。", "YGZip"); return; }
            string path = _archive.ArchivePath, format = _archive.Format;
            // 单文件容器只有一个条目，删了就没东西可打包了；加密包重打包会丢掉口令设置（甚至变明文）。
            if (ArchiveService.IsSingleFileContainer(ArchiveService.GuessFormat(path)) || _archive.Entries.Count <= 1)
            {
                MessageBox.Show(this, "这个压缩包只有一个文件/条目，删掉后就没内容可留了。要移除它，直接删压缩包本身即可。", "YGZip");
                return;
            }
            if (_archive.HasPassword)
            {
                MessageBox.Show(this, "加密压缩包暂时不支持删除条目（重打包会丢失加密设置）。", "YGZip");
                return;
            }
            if (MessageBox.Show(this, "删除条目需要重写整个压缩包，继续？", "YGZip", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string temp = MakeWorkDir(path, ".ygz-rebuild-");
            bool ok = false;
            try
            {
                var opt = ArchiveService.DefaultsForExtract(path, temp); opt.Overwrite = OverwriteMode.Overwrite;
                var job = NewTask("重建", Path.GetFileName(path));
                NavigateTo("Tasks");
                ok = await RunTask(job, async (p, ct) =>
                {
                    await _engine.ExtractAsync(path, opt, p, ct);
                    string full = Path.GetFullPath(Path.Combine(temp, row.Path.Replace('/', Path.DirectorySeparatorChar)));
                    string root = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("条目路径越界：" + row.Path);
                    if (File.Exists(full)) File.Delete(full); else if (Directory.Exists(full)) Directory.Delete(full, true);
                    var sources = Directory.EnumerateFileSystemEntries(temp).ToArray();
                    if (sources.Length == 0) throw new InvalidOperationException("删掉这个条目后压缩包就空了，已取消。");
                    var copt = ArchiveService.DefaultsFor(format);
                    copt.Format = format;
                    await _engine.CompressAsync(sources, path, copt, p, ct);
                });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally { try { Directory.Delete(temp, true); } catch { } }
            if (ok) await OpenArchive(path, false);
        }

        private async void View_Click(object sender, RoutedEventArgs e)
        {
            if (_archive == null || Entries.SelectedItem is not ProRow row || row.Entry.IsDirectory) return;
            string temp = MakeWorkDir(_archive.ArchivePath, ".ygz-view-");
            try
            {
                var opt = ArchiveService.DefaultsForExtract(_archive.ArchivePath, temp);
                opt.Overwrite = OverwriteMode.Overwrite; opt.IncludePatterns = new List<string> { row.Path };
                string archivePath = _archive.ArchivePath;
                var job = NewTask("提取", Path.GetFileName(row.Path));
                await RunTask(job, (p, ct) => _engine.ExtractAsync(archivePath, opt, p, ct));
                var f = Path.Combine(temp, row.Path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(f)) Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "YGZip", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void Entries_DoubleClick(object sender, MouseButtonEventArgs e) => View_Click(sender, e);

        private void BatchExtract_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "选择多个压缩包", Multiselect = true, Filter = "压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz|所有文件|*.*" };
            if (dlg.ShowDialog(this) != true) return;

            NavigateTo("Tasks");
            foreach (var f in dlg.FileNames)
            {
                var opt = ArchiveService.DefaultsForExtract(f);
                // 批量解压各解各的同名文件夹，万一撞名就自动改名，不覆盖也不打断整批。
                opt.Overwrite = OverwriteMode.Rename;
                opt.DestinationDirectory = ArchiveService.SuggestExtractDirectory(f);
                string path = f;
                var item = NewTask("解压", Path.GetFileName(path));
                _ = RunTask(item, (p, ct) => _engine.ExtractAsync(path, opt, p, ct), opt.DestinationDirectory);
            }
        }

        private async void Hash_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "选择文件计算校验值", Multiselect = false, Filter = "所有文件|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            string file = dlg.FileName;
            // 大文件算哈希可能要好几秒，以前在 UI 线程同步算，窗口直接卡死。现在丢后台。
            string sha256 = "", md5hex = "";
            ToolResult.Text = "正在计算 " + Path.GetFileName(file) + " …";
            try
            {
                (sha256, md5hex) = await Task.Run(() =>
                {
                    using var sha = SHA256.Create();
                    using var md5 = MD5.Create();
                    using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                    byte[] buffer = new byte[1 << 20];
                    int n;
                    while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        md5.TransformBlock(buffer, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    return (Convert.ToHexString(sha.Hash!), Convert.ToHexString(md5.Hash!));
                });
                ToolResult.Text = $"{file}\nSHA-256: {sha256}\nMD5:     {md5hex}";
            }
            catch (Exception ex)
            {
                ToolResult.Text = "计算失败：" + ex.GetBaseException().Message;
            }
        }

        private void Diagnose_Click(object sender, RoutedEventArgs e)
        {
            var router = _engine as EngineRouter;
            string exe = EngineLocator.FindSevenZip() ?? "未找到（可选后端，缺失不影响内置格式）";
            ToolResult.Text =
                $"引擎后端：{router?.BackendName ?? _engine.Name}\n" +
                $"7-Zip：  {exe}\n\n" +
                $"内置（无需 7z.exe）可压缩：{string.Join(", ", _engine.CompressFormats)}\n\n" +
                $"可解压：{string.Join(", ", _engine.ExtractFormats)}";
        }

        private void Redetect_Click(object sender, RoutedEventArgs e) => EnginePath.Text = EngineLocator.FindSevenZip() ?? "未找到";

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            var s = App.Settings;
            s.Theme = Theme.SelectedItem?.ToString() ?? "浅色";
            s.DefaultFormat = Format.SelectedItem?.ToString() ?? "7z";
            s.RememberWindow = Remember.IsChecked == true;
            if (s.Theme == "跟随系统")
            {
                try
                {
                    bool light = (int)(Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")?.GetValue("AppsUseLightTheme") ?? 1) == 1;
                    App.ApplyTheme(light ? "浅色" : "深色");
                }
                catch { App.ApplyTheme("浅色"); }
            }
            else App.ApplyTheme(s.Theme);
            s.Save();
            Status.Text = "设置已保存";
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>
        /// 拖放统一入口。DropZone_Drop 和 Window_Drop 以前各自处理又不设 Handled，
        /// 拖到虚线框里事件冒泡会跑两遍（弹两个保存框/排两个任务）。
        /// </summary>
        private void HandleDrop(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
            // 单个压缩包 = 想打开；其余（多文件、文件夹）直接进压缩流程，不再让用户重选一遍
            if (paths.Length == 1 && File.Exists(paths[0]) && ArchiveService.IsArchive(paths[0])) _ = OpenArchive(paths[0], false);
            else StartCompress(paths);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            HandleDrop(e);
        }
        private void DropZone_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            HandleDrop(e);
        }
    }
}
