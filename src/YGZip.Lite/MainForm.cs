using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YGZip.Core;

namespace YGZip.Lite
{
    /// <summary>
    /// Lite 的主窗口。全部自绘标题栏 + 工具栏 + 列表 + 底部进度条，
    /// 目标：窗口拉起一秒内可用，托盘化前内存 30 MB 出头。
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int WM_NCHITTEST = 0x84;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly IArchiveEngine _engine;
        private readonly AppSettings _settings;
        private readonly AppToolbar _toolbar;
        private readonly InfoHeaderView _header;
        private readonly EntryListView _list;
        private readonly TextBox _filter;
        private readonly Panel _status;
        private readonly ProgressStrip _progress;
        private readonly Label _statusLeft;
        private readonly Label _statusRight;
        private readonly TitleBar _title;
        private readonly Panel _emptyHint;

        private ArchiveInfo? _archive;
        private CancellationTokenSource? _cancellation;
        private bool _busy;
        private string _statusMessage = "就绪";

        public MainForm(IArchiveEngine engine, AppSettings settings, string[]? startupArgs)
        {
            _engine = engine;
            _settings = settings;

            Text = "YGZip";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Canvas;
            Font = Theme.Body(this);
            MinimumSize = new Size(Theme.S(null, 640), Theme.S(null, 460));
            ClientSize = new Size(
                Math.Max(_settings.WindowWidth, 760),
                Math.Max(_settings.WindowHeight, 520));
            Padding = new Padding(1);
            KeyPreview = true;
            AllowDrop = true;
            DoubleBuffered = true;

            _title = new TitleBar { Dock = DockStyle.Top, Height = 40 };
            _title.Minimise += (_, _) => WindowState = FormWindowState.Minimized;
            _title.Maximise += (_, _) =>
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            _title.CloseRequested += (_, _) => Close();

            _toolbar = new AppToolbar { Dock = DockStyle.Top };
            _toolbar.Command += async (_, command) => await HandleCommandAsync(command);

            _header = new InfoHeaderView { Dock = DockStyle.Top };

            _filter = new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Body(this),
                PlaceholderText = "过滤文件名…",
                Width = Theme.S(this, 200),
                Visible = false
            };
            _filter!.TextChanged += (_, _) => _list!.SetFilter(_filter!.Text);

            var filterHost = new Panel { Dock = DockStyle.Top, Height = Theme.S(this, 38), BackColor = Theme.Surface };
            var filterLabel = new Label
            {
                Text = "过滤",
                AutoSize = false,
                Size = new Size(Theme.S(this, 40), Theme.S(this, 20)),
                ForeColor = Theme.Muted,
                Font = Theme.Caption(this),
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(Theme.S(this, 16), Theme.S(this, 10))
            };
            _filter.Location = new Point(filterLabel.Right + Theme.S(this, 4), Theme.S(this, 6));
            _filter.Width = Theme.S(this, 240);
            filterHost.Controls.Add(filterLabel);
            filterHost.Controls.Add(_filter);
            filterHost.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Line);
                e.Graphics.DrawLine(pen, 0, filterHost.Height - 1, filterHost.Width, filterHost.Height - 1);
            };

            _list = new EntryListView { Dock = DockStyle.Fill };
            _list.SelectionChangedEx += (_, _) => UpdateStatus();
            _list.DoubleClick += async (_, _) => await OpenFocusedEntryAsync();
            _list.KeyDown += async (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    await OpenFocusedEntryAsync();
                }
            };

            _emptyHint = BuildEmptyHint();

            _progress = new ProgressStrip { Dock = DockStyle.Bottom, Visible = false };
            _progress.CancelRequested += (_, _) => CancelWork();

            _status = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(this, 30), BackColor = Theme.Surface };
            _statusLeft = new Label
            {
                AutoSize = false,
                ForeColor = Theme.Muted,
                Font = Theme.Caption(this),
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(Theme.S(this, 16), 0),
                Height = _status.Height
            };
            _statusRight = new Label
            {
                AutoSize = false,
                ForeColor = Theme.Muted,
                Font = Theme.Caption(this),
                TextAlign = ContentAlignment.MiddleRight,
                Height = _status.Height
            };
            _status.Controls.Add(_statusLeft);
            _status.Controls.Add(_statusRight);
            _status.Resize += (_, _) => LayoutStatus();
            _status.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Line);
                e.Graphics.DrawLine(pen, 0, 0, _status.Width, 0);
            };

            var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            content.Controls.Add(_list);
            content.Controls.Add(_emptyHint);

            Controls.Add(content);
            Controls.Add(_status);
            Controls.Add(_progress);
            Controls.Add(filterHost);
            Controls.Add(_header);
            Controls.Add(_toolbar);
            Controls.Add(_title);
            // Dock 布局按子控件索引【倒序】处理：索引最大的那个先占边，显示在最外侧。
            // 之前用 BringToFront 调整（它把控件移到索引 0）方向正好相反，
            // 结果标题栏被压到工具栏下面。这里直接指定索引，不再依赖 Add 的先后。
            Controls.SetChildIndex(_title, 6);      // 最上：标题栏
            Controls.SetChildIndex(_toolbar, 5);    // 工具栏
            Controls.SetChildIndex(_header, 4);     // 压缩包信息
            Controls.SetChildIndex(filterHost, 3);  // 过滤栏
            Controls.SetChildIndex(_progress, 2);   // 底部进度
            Controls.SetChildIndex(_status, 1);     // 底部状态栏
            Controls.SetChildIndex(content, 0);     // 其余空间

            _filter.Visible = true;
            UpdateEmptyHint();

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            KeyDown += OnKeyDown;
            FormClosing += OnFormClosing;
            Resize += (_, _) => LayoutStatus();

            _toolbar.SetEngineStatus(true, (_engine as SevenZipEngine)?.ExecutablePath);
            _toolbar.SetArchiveState(false);
            ApplyWindowGeometry();
            UpdateStatus();

            if (startupArgs != null && startupArgs.Length > 0)
                Shown += async (_, _) => await ConsumeArgumentsAsync(startupArgs);
        }


        /// <summary>空状态水印只在列表真的空着时显示，并保证它/列表的前后层级正确。</summary>
        private void UpdateEmptyHint()
        {
            var empty = _list.Items.Count == 0;
            _emptyHint.Visible = empty;
            if (empty) _emptyHint.BringToFront();
            else _list.BringToFront();
        }

        private Panel BuildEmptyHint()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
            var icon = new Label
            {
                Text = "＋",
                Font = new Font(Theme.Family, 40f),
                ForeColor = Theme.Line,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(120, 70)
            };
            var title = new Label
            {
                Text = "把文件拖进来开始",
                Font = new Font(Theme.SemiFamily, 15f),
                ForeColor = Theme.Ink,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(420, 34)
            };
            var sub = new Label
            {
                Text = "拖压缩包 → 打开查看　·　拖普通文件/文件夹 → 打包",
                Font = Theme.Body(this),
                ForeColor = Theme.Muted,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(460, 24)
            };
            panel.Controls.Add(icon);
            panel.Controls.Add(title);
            panel.Controls.Add(sub);
            panel.Layout += (_, _) =>
            {
                var cy = panel.Height / 2;
                icon.Location = new Point((panel.Width - icon.Width) / 2, cy - 100);
                title.Location = new Point((panel.Width - title.Width) / 2, cy - 22);
                sub.Location = new Point((panel.Width - sub.Width) / 2, cy + 18);
            };
            return panel;
        }

        private void LayoutStatus()
        {
            _statusRight.Width = Theme.S(this, 320);
            _statusRight.Left = _status.Width - _statusRight.Width - Theme.S(this, 16);
            _statusLeft.Width = Math.Max(120, _statusRight.Left - _statusLeft.Left - Theme.S(this, 12));
        }

        // ── 窗口外观 ────────────────────────────────────────────────────────────
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);
                var pos = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (m.LParam.ToInt32() >> 16) & 0xFFFF));
                const int grip = 6;
                var left = pos.X <= grip;
                var right = pos.X >= ClientSize.Width - grip;
                var top = pos.Y <= grip;
                var bottom = pos.Y >= ClientSize.Height - grip;

                if (top && left) m.Result = (IntPtr)HTTOPLEFT;
                else if (top && right) m.Result = (IntPtr)HTTOPRIGHT;
                else if (bottom && left) m.Result = (IntPtr)HTBOTTOMLEFT;
                else if (bottom && right) m.Result = (IntPtr)HTBOTTOMRIGHT;
                else if (left) m.Result = (IntPtr)HTLEFT;
                else if (right) m.Result = (IntPtr)HTRIGHT;
                else if (top) m.Result = (IntPtr)HTTOP;
                else if (bottom) m.Result = (IntPtr)HTBOTTOM;
                return;
            }
            base.WndProc(ref m);
        }

        private void ApplyWindowGeometry()
        {
            if (_settings.WindowX == 0 && _settings.WindowY == 0) return;

            var screen = Screen.FromPoint(new Point(_settings.WindowX, _settings.WindowY)).WorkingArea;
            var x = Math.Clamp(_settings.WindowX, screen.Left, Math.Max(screen.Left, screen.Right - Width));
            var y = Math.Clamp(_settings.WindowY, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
            Location = new Point(x, y);
            if (_settings.Maximized) WindowState = FormWindowState.Maximized;
        }

        private void OnFormClosing(object? sender, FormClosingEventArgs e)
        {
            _cancellation?.Cancel();
            try
            {
                _settings.Maximized = WindowState == FormWindowState.Maximized;
                if (WindowState == FormWindowState.Normal)
                {
                    _settings.WindowWidth = Width;
                    _settings.WindowHeight = Height;
                    _settings.WindowX = Location.X;
                    _settings.WindowY = Location.Y;
                }
                _settings.Save();
            }
            catch
            {
                // 设置存不下来不该拦住退出。
            }
        }

        // ── 命令分发 ────────────────────────────────────────────────────────────
        private async Task HandleCommandAsync(ToolCommand command)
        {
            switch (command)
            {
                case ToolCommand.Open:
                    OpenArchiveDialog();
                    break;
                case ToolCommand.New:
                    await NewArchiveAsync(null);
                    break;
                case ToolCommand.ExtractTo:
                    await ExtractAsync(ExtractMode.Choose);
                    break;
                case ToolCommand.ExtractHere:
                    await ExtractAsync(ExtractMode.Here);
                    break;
                case ToolCommand.ExtractFolder:
                    await ExtractAsync(ExtractMode.SameNameFolder);
                    break;
                case ToolCommand.Test:
                    await TestArchiveAsync();
                    break;
                case ToolCommand.Cancel:
                    CancelWork();
                    break;
            }
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (_busy && e.KeyCode == Keys.Escape)
            {
                CancelWork();
                e.Handled = true;
                return;
            }

            if (e.Control && e.KeyCode == Keys.O) OpenArchiveDialog();
            else if (e.Control && e.KeyCode == Keys.N) _ = NewArchiveAsync(null);
            else if (e.KeyCode == Keys.F5) _ = ReloadAsync();
            else if (e.Control && e.KeyCode == Keys.A && _list.Focused) _list.SelectAllItems();
            else if (e.Control && e.KeyCode == Keys.F) { _filter.Focus(); _filter.SelectAll(); }
        }

        // ── 打  ────────────────────────────────────────────────────────────────
        private void OpenArchiveDialog()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "打开压缩包",
                Filter = "所有支持的压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.tar.gz;*.001;*.iso;*.cab|所有文件|*.*",
                InitialDirectory = Directory.Exists(_settings.LastDirectory) ? _settings.LastDirectory : Environment.CurrentDirectory
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                _ = OpenArchiveAsync(dialog.FileName);
        }

        public async Task OpenArchiveAsync(string path)
        {
            if (!File.Exists(path))
            {
                ShowError("找不到这个文件", path);
                return;
            }

            _settings.LastDirectory = Path.GetDirectoryName(path) ?? _settings.LastDirectory;
            _title.Subtitle = Path.GetFileName(path);
            _statusMessage = "正在读取压缩包…";
            UpdateStatus();

            string? password = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var info = await RunBusyAsync(ProgressPhase.Scanning, "读取目录", token =>
                        _engine.ListAsync(path, password, token)).ConfigureAwait(true);

                    _archive = info;
                    _list.SetEntries(info.Entries);
                    _header.SetArchive(
                        Path.GetFileName(path), path, info.Format, info.PhysicalSize,
                        info.Entries.Count(e => !e.IsDirectory), info.HasPassword, info.Solid);
                    _toolbar.SetArchiveState(true);
                    UpdateEmptyHint();
                    _statusMessage = $"已打开 {Path.GetFileName(path)}";
                    SetWindowTitle($"YGZip — {Path.GetFileName(path)}");
                    UpdateStatus();
                    return;
                }
                catch (ArchiveException ex) when (LooksLikePasswordProblem(ex.Output))
                {
                    var entered = AskPassword(Path.GetFileName(path));
                    if (entered == null) break;
                    password = entered;
                }
                catch (Exception ex)
                {
                    _archive = null;
                    _list.Clear();
                    _toolbar.SetArchiveState(false);
                    UpdateEmptyHint();
                    _statusMessage = "打开失败";
                    UpdateStatus();
                    ShowError("打不开这个压缩包", ex.Message);
                    return;
                }
            }

            _statusMessage = "已取消";
            UpdateStatus();
        }

        private static bool LooksLikePasswordProblem(string output)
        {
            foreach (var line in output.Split('\n'))
            {
                var text = line.ToLowerInvariant();
                if (text.Contains("password") || text.Contains("encrypted") || text.Contains("口令") || text.Contains("密码"))
                    return true;
            }
            return false;
        }

        private string? AskPassword(string archiveName)
        {
            using var sheet = new PasswordSheet(archiveName);
            return sheet.ShowDialog(this) == DialogResult.OK ? sheet.Password : null;
        }

        private async Task ReloadAsync()
        {
            if (_archive == null) return;
            await OpenArchiveAsync(_archive.ArchivePath);
        }

        // ── 压缩 ────────────────────────────────────────────────────────────────
        private async Task NewArchiveAsync(string[]? sources)
        {
            sources ??= PickSources();
            if (sources == null || sources.Length == 0) return;

            var format = string.IsNullOrEmpty(_settings.LastFormat) ? "7z" : _settings.LastFormat;
            var suggested = ArchiveService.SuggestArchivePath(sources, format);
            var hint = sources.Length == 1
                ? $"要压缩：{Path.GetFileName(sources[0].TrimEnd('\\'))}"
                : $"要压缩：{sources.Length} 个条目";

            using var sheet = new CompressSheet(suggested, format, _settings.LastLevel, hint);
            if (sheet.ShowDialog(this) != DialogResult.OK) return;

            var options = sheet.BuildOptions();
            var target = sheet.ArchivePath;
            if (string.IsNullOrWhiteSpace(target))
            {
                ShowError("请填写压缩包位置", "不指定文件名没法开始。");
                return;
            }

            _settings.LastFormat = options.Format;
            _settings.LastLevel = options.Level;

            try
            {
                await RunBusyAsync(ProgressPhase.Compressing, "压缩", token =>
                    _engine.CompressAsync(sources, target, options, ProgressBridge(), token)).ConfigureAwait(true);
                _statusMessage = $"已生成 {Path.GetFileName(target)}";
                UpdateStatus();
                await OpenArchiveAsync(target);
            }
            catch (OperationCanceledException)
            {
                _statusMessage = "已取消压缩";
                UpdateStatus();
            }
            catch (Exception ex)
            {
                _statusMessage = "压缩失败";
                UpdateStatus();
                ShowError("压缩没成功", ex.Message);
            }
        }

        private string[]? PickSources()
        {
            // 文件和文件夹都能加（老版本只弹 OpenFileDialog，选不到目录）。
            using var sheet = new SourceSheet(_settings.LastDirectory);
            if (sheet.ShowDialog(this) != DialogResult.OK || sheet.Sources.Count == 0) return null;
            return sheet.Sources.ToArray();
        }

        // ── 解压 ────────────────────────────────────────────────────────────────
        private enum ExtractMode { Choose, Here, SameNameFolder }

        private async Task ExtractAsync(ExtractMode mode)
        {
            var archivePath = _archive?.ArchivePath;
            if (string.IsNullOrEmpty(archivePath))
            {
                OpenArchiveDialog();
                return;
            }

            var destination = mode switch
            {
                ExtractMode.Here => Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory,
                _ => ArchiveService.SuggestExtractDirectory(archivePath)
            };

            ExtractOptions options;
            var openAfter = true;

            if (mode == ExtractMode.Choose)
            {
                using var sheet = new ExtractSheet(destination, _archive?.HasPassword == true);
                if (sheet.ShowDialog(this) != DialogResult.OK) return;
                options = sheet.BuildOptions(archivePath);
                openAfter = sheet.OpenAfter;
            }
            else
            {
                options = ArchiveService.DefaultsForExtract(archivePath, destination);
                options.Overwrite = OverwriteMode.Rename;
            }

            try
            {
                await RunBusyAsync(ProgressPhase.Extracting, "解压", token =>
                    _engine.ExtractAsync(archivePath, options, ProgressBridge(), token)).ConfigureAwait(true);

                _statusMessage = $"已解压到 {options.DestinationDirectory}";
                UpdateStatus();
                if (openAfter) RevealInExplorer(options.DestinationDirectory);
            }
            catch (OperationCanceledException)
            {
                _statusMessage = "已取消解压";
                UpdateStatus();
            }
            catch (ArchiveException ex) when (LooksLikePasswordProblem(ex.Output) && mode != ExtractMode.Choose)
            {
                var entered = AskPassword(Path.GetFileName(archivePath));
                if (entered != null)
                {
                    options.Password = entered;
                    try
                    {
                        await RunBusyAsync(ProgressPhase.Extracting, "解压", token =>
                            _engine.ExtractAsync(archivePath, options, ProgressBridge(), token)).ConfigureAwait(true);
                        _statusMessage = $"已解压到 {options.DestinationDirectory}";
                        UpdateStatus();
                        RevealInExplorer(options.DestinationDirectory);
                        return;
                    }
                    catch (Exception inner)
                    {
                        ShowError("解压没成功", inner.Message);
                        return;
                    }
                }
                _statusMessage = "已取消";
                UpdateStatus();
            }
            catch (Exception ex)
            {
                _statusMessage = "解压失败";
                UpdateStatus();
                ShowError("解压没成功", ex.Message);
            }
        }

        private async Task OpenFocusedEntryAsync()
        {
            var entry = _list.FocusedEntry();
            if (entry == null || _archive == null) return;

            if (entry.IsDirectory)
            {
                _filter.Text = entry.Path;
                return;
            }

            var temp = Path.Combine(Path.GetTempPath(), "ygzip-preview", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var options = ArchiveService.DefaultsForExtract(_archive.ArchivePath, temp);
            options.Overwrite = OverwriteMode.Overwrite;
            options.IncludePatterns = new List<string> { entry.Path };

            try
            {
                await RunBusyAsync(ProgressPhase.Extracting, "打开", token =>
                    _engine.ExtractAsync(_archive.ArchivePath, options, ProgressBridge(), token)).ConfigureAwait(true);

                var file = Path.Combine(temp, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                else ShowError("没能取出这个文件", entry.Path);
            }
            catch (Exception ex)
            {
                ShowError("打开失败", ex.Message);
            }
        }

        // ── 测试 ────────────────────────────────────────────────────────────────
        private async Task TestArchiveAsync()
        {
            var archivePath = _archive?.ArchivePath;
            if (string.IsNullOrEmpty(archivePath))
            {
                OpenArchiveDialog();
                return;
            }

            try
            {
                var result = await RunBusyAsync(ProgressPhase.Testing, "测试", token =>
                    _engine.TestAsync(archivePath, null, ProgressBridge(), token)).ConfigureAwait(true);

                if (result.Ok)
                {
                    _statusMessage = $"完整性测试通过（{result.ElapsedMilliseconds} ms）";
                    UpdateStatus();
                    MessageBox.Show(this, $"这个压缩包是好的。\r\n\r\n耗时 {result.ElapsedMilliseconds} ms", "测试通过",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    _statusMessage = "测试发现问题";
                    UpdateStatus();
                    var detail = result.Errors.Count > 0 ? string.Join("\r\n", result.Errors.Take(12)) : result.Output;
                    MessageBox.Show(this, "发现这些问题：\r\n\r\n" + Trim(detail), "测试未通过",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowError("测试失败", ex.Message);
            }
        }

        // ── 拖放 ────────────────────────────────────────────────────────────────
        private void OnDragEnter(object? sender, DragEventArgs e)
        {
            if (_busy) return;
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        }

        private async void OnDragDrop(object? sender, DragEventArgs e)
        {
            if (_busy || e.Data == null) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

            if (paths.Length == 1 && File.Exists(paths[0]) && ArchiveService.IsArchive(paths[0]))
                await OpenArchiveAsync(paths[0]);
            else
                await NewArchiveAsync(paths);
        }

        // ── 参数 ────────────────────────────────────────────────────────────────
        public async Task ConsumeArgumentsAsync(string[] args)
        {
            var parsed = CommandLine.Parse(args);
            var path = parsed.ArchivePath;
            if (string.IsNullOrEmpty(path)) return;

            if (parsed.ExtractOnly)
            {
                await OpenArchiveAsync(path);
                await ExtractAsync(ExtractMode.SameNameFolder);
                return;
            }

            await OpenArchiveAsync(path);
        }

        // ── 忙碌/进度 ───────────────────────────────────────────────────────────
        private IProgress<ProgressInfo> ProgressBridge() =>
            new Progress<ProgressInfo>(info =>
            {
                _progress.Report(info);
                if (!string.IsNullOrEmpty(info.CurrentFile)) _statusMessage = info.Message ?? info.CurrentFile!;
                UpdateStatus(skipRight: true);
            });

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _toolbar.SetBusy(busy);
            _progress.Visible = busy;
            if (!busy) _progress.Reset();
            UseWaitCursor = busy;
        }

        private async Task<T> RunBusyAsync<T>(ProgressPhase phase, string label, Func<CancellationToken, Task<T>> work)
        {
            using var cts = new CancellationTokenSource();
            _cancellation = cts;
            _progress.Begin(label, phase);
            SetBusy(true);
            try
            {
                return await work(cts.Token).ConfigureAwait(true);
            }
            finally
            {
                SetBusy(false);
                _cancellation = null;
                cts.Dispose();
            }
        }

        private async Task RunBusyAsync(ProgressPhase phase, string label, Func<CancellationToken, Task> work)
        {
            using var cts = new CancellationTokenSource();
            _cancellation = cts;
            _progress.Begin(label, phase);
            SetBusy(true);
            try
            {
                await work(cts.Token).ConfigureAwait(true);
            }
            finally
            {
                SetBusy(false);
                _cancellation = null;
                cts.Dispose();
            }
        }

        private void CancelWork()
        {
            _cancellation?.Cancel();
            _statusMessage = "正在取消…";
            UpdateStatus();
        }

        // ── 杂项 ────────────────────────────────────────────────────────────────
        private void UpdateStatus(bool skipRight = false)
        {
            _statusLeft.Text = _statusMessage;
            if (skipRight || _statusRight == null) return;

            if (_archive == null)
            {
                _statusRight.Text = "未打开压缩包";
                return;
            }

            var files = _archive.Entries.Count(e => !e.IsDirectory);
            var folders = _archive.Entries.Count(e => e.IsDirectory);
            var shown = _list.TotalCount;
            var ratio = _list.TotalSize > 0
                ? (1.0 - Math.Min(1.0, (double)_list.TotalPacked / _list.TotalSize)) * 100
                : 0;
            _statusRight.Text = $"{files} 文件 · {folders} 目录 · 省 {ratio:F0}%   (列表 {shown})";
        }

        private void SetWindowTitle(string title)
        {
            Text = title;
            _title.Title = "YGZip";
        }

        private void ShowError(string caption, string detail)
        {
            MessageBox.Show(this, Trim(detail), caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static string Trim(string text) =>
            text.Length <= 1800 ? text : text.Substring(0, 1800) + "\r\n…（内容过长，已截断）";

        private void RevealInExplorer(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
            }
            catch
            {
                // 打开资源管理器失败不是致命错误。
            }
        }

        /// <summary>自绘标题行：图标 + 名称 + 拖动 + 三个按钮。</summary>
        private sealed class TitleBar : Control
        {
            private int _hot = -1;

            public TitleBar()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                Height = 40;
            }

            public string Title { get; set; } = "YGZip";

            public string Subtitle { get; set; } = string.Empty;

            public event EventHandler? Minimise;

            public event EventHandler? Maximise;

            public event EventHandler? CloseRequested;

            private Rectangle ButtonBox(int index)
            {
                var size = 46;
                return new Rectangle(Width - size * (3 - index), 0, size, Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using (var back = new SolidBrush(Theme.Surface))
                    e.Graphics.FillRectangle(back, ClientRectangle);

                using (var line = new Pen(Theme.Line))
                    e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);

                var iconRect = new Rectangle(14, Height / 2 - 8, 16, 16);
                using (var icon = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(icon, iconRect);
                using (var inner = new SolidBrush(Color.White))
                {
                    var cx = iconRect.Left + 4;
                    var cy = iconRect.Top + 4;
                    e.Graphics.FillRectangle(inner, cx, cy, 8, 2);
                    e.Graphics.FillRectangle(inner, cx + 3, cy + 2, 5, 2);
                    e.Graphics.FillRectangle(inner, cx, cy + 4, 8, 2);
                    e.Graphics.FillRectangle(inner, cx, cy + 6, 8, 2);
                }

                var textLeft = iconRect.Right + 10;
                var titleSize = TextRenderer.MeasureText(Title, Theme.BodyStrong(this));
                var titleRect = new Rectangle(textLeft, 0, titleSize.Width + 4, Height);
                TextRenderer.DrawText(e.Graphics, Title, Theme.BodyStrong(this), titleRect, Theme.Ink,
                    Theme.LeftText | TextFormatFlags.VerticalCenter);

                if (!string.IsNullOrEmpty(Subtitle))
                {
                    var subRect = new Rectangle(titleRect.Right + 8, 0, Math.Max(0, Width - titleRect.Right - 8 - 150), Height);
                    TextRenderer.DrawText(e.Graphics, "·  " + Subtitle, Theme.Caption(this), subRect, Theme.Muted,
                        Theme.LeftText | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }

                for (var i = 0; i < 3; i++)
                {
                    var box = ButtonBox(i);
                    var hot = i == _hot;
                    Color hover = i == 2 ? Theme.Danger : Theme.Canvas;
                    if (hot)
                    {
                        using var brush = new SolidBrush(hover);
                        e.Graphics.FillRectangle(brush, box);
                    }

                    var color = hot && i == 2 ? Color.White : Theme.Muted;
                    var cx = box.Left + box.Width / 2;
                    var cy = box.Top + box.Height / 2;

                    using var pen = new Pen(color, 1.4f);
                    if (i == 0)
                    {
                        e.Graphics.DrawLine(pen, cx - 5, cy + 3, cx + 5, cy + 3);
                    }
                    else if (i == 1)
                    {
                        e.Graphics.DrawRectangle(pen, cx - 5, cy - 5, 10, 10);
                    }
                    else
                    {
                        e.Graphics.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                        e.Graphics.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                    }
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                var hot = -1;
                for (var i = 0; i < 3; i++) if (ButtonBox(i).Contains(e.Location)) hot = i;
                if (hot != _hot)
                {
                    _hot = hot;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _hot = -1;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;

                for (var i = 0; i < 3; i++)
                {
                    if (!ButtonBox(i).Contains(e.Location)) continue;
                    if (i == 0) Minimise?.Invoke(this, EventArgs.Empty);
                    else if (i == 1) Maximise?.Invoke(this, EventArgs.Empty);
                    else CloseRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }

                ReleaseCapture();
                SendMessage(FindForm()?.Handle ?? IntPtr.Zero, 0xA1, (IntPtr)0x2, IntPtr.Zero);
            }

            protected override void OnMouseDoubleClick(MouseEventArgs e)
            {
                base.OnMouseDoubleClick(e);
                if (e.Y < Height && e.X < Width - 138) Maximise?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>底部进度条：一条强调色进度、当前文件名、速率与取消按钮。</summary>
        private sealed class ProgressStrip : Panel
        {
            private readonly Label _caption;
            private readonly Button _cancel;
            private double _percent;
            private string _current = string.Empty;
            private DateTime _started = DateTime.UtcNow;
            private ProgressPhase _phase;

            public ProgressStrip()
            {
                Height = 64;
                BackColor = Theme.Surface;
                DoubleBuffered = true;

                _caption = new Label
                {
                    AutoSize = false,
                    Font = Theme.Caption(this),
                    ForeColor = Theme.Muted,
                    Location = new Point(16, 10),
                    Height = 18
                };
                _cancel = new Button
                {
                    Text = "取消",
                    FlatStyle = FlatStyle.Flat,
                    Font = Theme.Caption(this),
                    Size = new Size(64, 26),
                    ForeColor = Theme.Danger,
                    BackColor = Theme.Surface,
                    Cursor = Cursors.Hand
                };
                _cancel.FlatAppearance.BorderColor = Theme.Line;
                _cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);

                Controls.Add(_caption);
                Controls.Add(_cancel);

                Resize += (_, _) =>
                {
                    _cancel.Location = new Point(Width - _cancel.Width - 16, 8);
                    _caption.Width = Math.Max(80, _cancel.Left - 24);
                };
                Paint += OnPaintBar;
            }

            public event EventHandler? CancelRequested;

            public void Begin(string label, ProgressPhase phase)
            {
                _percent = 0;
                _current = string.Empty;
                _phase = phase;
                _started = DateTime.UtcNow;
                _caption.Text = label;
                Invalidate();
            }

            public void Report(ProgressInfo info)
            {
                if (info.Percent > 0) _percent = Math.Min(100, info.Percent);
                if (!string.IsNullOrEmpty(info.CurrentFile)) _current = info.CurrentFile!;
                var elapsed = (DateTime.UtcNow - _started).TotalSeconds;
                var speed = elapsed > 0.2 && info.ProcessedBytes > 0
                    ? $" · {Human.Size((long)(info.ProcessedBytes / elapsed))}/s"
                    : string.Empty;
                _caption.Text = $"{PhaseLabel(_phase)} {_percent:F0}%{speed}   {Shorten(_current, 70)}";
                Invalidate();
            }

            public void Reset()
            {
                _percent = 0;
                _current = string.Empty;
                _caption.Text = string.Empty;
                Invalidate();
            }

            private static string PhaseLabel(ProgressPhase phase) => phase switch
            {
                ProgressPhase.Compressing => "压缩中",
                ProgressPhase.Extracting => "解压中",
                ProgressPhase.Testing => "测试中",
                ProgressPhase.Scanning => "读取中",
                _ => "处理中"
            };

            private static string Shorten(string text, int max) =>
                string.IsNullOrEmpty(text) || text.Length <= max ? text : "…" + text.Substring(text.Length - max);

            private void OnPaintBar(object? sender, PaintEventArgs e)
            {
                using var top = new Pen(Theme.Line);
                e.Graphics.DrawLine(top, 0, 0, Width, 0);

                var track = new Rectangle(16, Height - 26, Width - 32, 6);
                if (track.Width <= 0) return;

                using (var back = new SolidBrush(Theme.Canvas))
                    Theme.FillRound(e.Graphics, track, 3, Theme.Canvas);

                var filled = (int)(track.Width * (_percent / 100.0));
                if (filled > 0)
                {
                    var bar = new Rectangle(track.Left, track.Top, Math.Max(4, filled), track.Height);
                    Theme.FillRound(e.Graphics, bar, 3, Theme.Accent);
                }
            }
        }
    }
}