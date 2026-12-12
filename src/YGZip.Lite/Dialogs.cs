using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using YGZip.Core;

namespace YGZip.Lite
{
    /// <summary>
    /// 所有弹窗的公共外壳：无系统边框、自绘标题行、右下角按钮区。
    /// 这样 Lite 里没有一个控件长得像 1995 年的 WinForms。
    /// </summary>
    internal abstract class SheetForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private Point _dragAnchor;
        private bool _dragging;

        protected readonly Panel Body;
        protected readonly Panel Footer;
        private readonly string _caption;

        protected SheetForm(string caption, int width, int height)
        {
            _caption = caption;
            Text = caption;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Theme.Surface;
            Font = Theme.Body(this);
            ClientSize = new Size(width, height);
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(1);

            Footer = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(this, 58), BackColor = Theme.Surface };
            Body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(Theme.S(this, 22), Theme.S(this, 14), Theme.S(this, 22), Theme.S(this, 6)) };

            Controls.Add(Body);
            Controls.Add(Footer);
            Footer.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Line);
                e.Graphics.DrawLine(pen, 0, 0, Footer.Width, 0);
            };
        }

        protected void AddFooterButton(string text, bool primary, DialogResult result)
        {
            var button = new Button
            {
                Text = text,
                DialogResult = result,
                FlatStyle = FlatStyle.Flat,
                Font = primary ? Theme.BodyStrong(this) : Theme.Body(this),
                ForeColor = primary ? Color.White : Theme.Ink,
                BackColor = primary ? Theme.Accent : Theme.Surface,
                Size = new Size(Theme.S(this, 92), Theme.S(this, 32)),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Line;
            button.FlatAppearance.MouseOverBackColor = primary ? Theme.AccentDeep : Theme.Canvas;
            button.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            Footer.Controls.Add(button);
            // 从右往左排。
            button.Location = new Point(Footer.Width - button.Width - Theme.S(this, 18), Theme.S(this, 13));
            button.BringToFront();
            foreach (Control other in Footer.Controls)
                if (!ReferenceEquals(other, button))
                    other.Location = new Point(other.Left - button.Width - Theme.S(this, 8), other.Top);
        }

        protected Label MakeLabel(string text, int x, int y, int width)
        {
            return new Label
            {
                Text = text,
                ForeColor = Theme.Muted,
                Font = Theme.Caption(this),
                AutoSize = false,
                Location = new Point(x, y),
                Size = new Size(width, Theme.S(this, 18)),
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            using var border = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

            var header = new Rectangle(0, 0, Width, Theme.S(this, 46));
            using var back = new SolidBrush(Theme.Surface);
            e.Graphics.FillRectangle(back, header);

            using var accent = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(accent, new Rectangle(0, 0, Theme.S(this, 3), header.Height));

            var titleRect = new Rectangle(Theme.S(this, 18), 0, Width - Theme.S(this, 60), header.Height);
            TextRenderer.DrawText(e.Graphics, _caption, Theme.Title(this), titleRect, Theme.Ink,
                Theme.LeftText | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            using var line = new Pen(Theme.Line);
            e.Graphics.DrawLine(line, 0, header.Bottom - 1, Width, header.Bottom - 1);

            var close = CloseBox;
            var hovered = close.Contains(PointToClient(Cursor.Position));
            if (hovered)
            {
                using var hover = new SolidBrush(Theme.Canvas);
                e.Graphics.FillRectangle(hover, close);
            }
            var glyph = new Rectangle(close.X + close.Width / 2 - 5, close.Y + close.Height / 2 - 5, 10, 10);
            using var pen = new Pen(hovered ? Theme.Ink : Theme.Muted, 1.4f);
            e.Graphics.DrawLine(pen, glyph.Left, glyph.Top, glyph.Right, glyph.Bottom);
            e.Graphics.DrawLine(pen, glyph.Right, glyph.Top, glyph.Left, glyph.Bottom);
        }

        private Rectangle CloseBox => new(Width - Theme.S(this, 46), 0, Theme.S(this, 46), Theme.S(this, 46));

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < Theme.S(this, 46))
            {
                if (CloseBox.Contains(e.Location))
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                _dragging = true;
                _dragAnchor = e.Location;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Left += e.X - _dragAnchor.X;
                Top += e.Y - _dragAnchor.Y;
                return;
            }
            Cursor = e.Y < Theme.S(this, 46) ? Cursors.Default : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Y < Theme.S(this, 46))
            {
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                // Win11 圆角（DWMWA_WINDOW_CORNER_PREFERENCE = 33，DWMWCP_ROUND = 2）
                var pref = 2;
                DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            }
            catch
            {
                // 老系统没有这个属性，忽略即可。
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    /// <summary>压缩设置面板。</summary>
    internal sealed class CompressSheet : SheetForm
    {
        private readonly TextBox _path;
        private readonly ComboBox _format;
        private readonly ComboBox _level;
        private readonly TextBox _password;
        private readonly ComboBox _volume;
        private readonly CheckBox _encryptNames;
        private readonly CheckBox _solid;
        private readonly Label _hint;
        private bool _syncing;

        private static readonly (string Id, string Label)[] Formats =
        {
            ("7z", "7z — 体积最小，功能最全"),
            ("zip", "zip — 到处都能打开"),
            ("tar", "tar — 纯打包不压缩"),
            ("gz", "gz — 单文件压缩"),
            ("tgz", "tar.gz — Linux 常见"),
            ("bz2", "bz2 — 单文件压缩"),
            ("xz", "xz — 高压缩比单文件")
        };

        private static readonly (long Size, string Label)[] Volumes =
        {
            (0, "不分卷"),
            (10L << 20, "10 MB"),
            (100L << 20, "100 MB"),
            (500L << 20, "500 MB"),
            (1L << 30, "1 GB"),
            (2L << 30, "2 GB"),
            (4L << 30, "4 GB")
        };

        public CompressSheet(string suggestedPath, string format, int level, string sourceHint)
            : base("新建压缩包", 560, 470)
        {
            var x = Theme.S(this, 22);
            var y = Theme.S(this, 58);
            var w = ClientSize.Width - x * 2;

            Body.Controls.Add(MakeLabel("压缩包位置", x, y, w));
            _path = new TextBox
            {
                Location = new Point(x, y + Theme.S(this, 20)),
                Size = new Size(w - Theme.S(this, 76), Theme.S(this, 30)),
                Font = Theme.Body(this),
                BorderStyle = BorderStyle.FixedSingle,
                Text = suggestedPath
            };
            Body.Controls.Add(_path);

            var browse = new Button
            {
                Text = "浏览…",
                Location = new Point(x + w - Theme.S(this, 68), y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 68), Theme.S(this, 30)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Surface,
                ForeColor = Theme.Ink,
                Font = Theme.Body(this),
                Cursor = Cursors.Hand
            };
            browse.FlatAppearance.BorderColor = Theme.Line;
            browse.Click += (_, _) => BrowseSave();
            Body.Controls.Add(browse);

            y += Theme.S(this, 62);
            Body.Controls.Add(MakeLabel("格式", x, y, Theme.S(this, 120)));
            Body.Controls.Add(MakeLabel("压缩等级", x + Theme.S(this, 240), y, Theme.S(this, 140)));

            _format = new ComboBox
            {
                Location = new Point(x, y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 220), Theme.S(this, 28)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Body(this),
                FlatStyle = FlatStyle.Flat
            };
            foreach (var (id, label) in Formats) _format.Items.Add(new FormatItem(id, label));
            _format.SelectedIndex = Math.Max(0, Array.FindIndex(Formats, f => f.Id == NormalizeFormat(format)));
            _format.SelectedIndexChanged += (_, _) => SyncExtensions();
            Body.Controls.Add(_format);

            _level = new ComboBox
            {
                Location = new Point(x + Theme.S(this, 240), y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 150), Theme.S(this, 28)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Body(this),
                FlatStyle = FlatStyle.Flat
            };
            foreach (var label in new[] { "0 — 仅存储", "1 — 最快", "3 — 快速", "5 — 标准", "7 — 较好", "9 — 极限" })
                _level.Items.Add(label);
            var levelIndex = level switch
            {
                0 => 0, 1 => 1, <= 3 => 2, <= 5 => 3, <= 7 => 4, _ => 5
            };
            _level.SelectedIndex = levelIndex;
            Body.Controls.Add(_level);

            y += Theme.S(this, 60);
            Body.Controls.Add(MakeLabel("口令（留空不加密）", x, y, Theme.S(this, 220)));
            _password = new TextBox
            {
                Location = new Point(x, y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 220), Theme.S(this, 30)),
                Font = Theme.Body(this),
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true
            };
            _password.TextChanged += (_, _) => UpdateHint();
            Body.Controls.Add(_password);

            _encryptNames = new CheckBox
            {
                Text = "同时加密文件名（仅 7z）",
                Location = new Point(x, y + Theme.S(this, 56)),
                Size = new Size(Theme.S(this, 220), Theme.S(this, 22)),
                Font = Theme.Caption(this),
                ForeColor = Theme.Muted,
                FlatStyle = FlatStyle.Flat
            };
            Body.Controls.Add(_encryptNames);

            Body.Controls.Add(MakeLabel("分卷大小", x + Theme.S(this, 240), y, Theme.S(this, 160)));
            _volume = new ComboBox
            {
                Location = new Point(x + Theme.S(this, 240), y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 150), Theme.S(this, 28)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Body(this),
                FlatStyle = FlatStyle.Flat
            };
            foreach (var (_, label) in Volumes) _volume.Items.Add(label);
            _volume.SelectedIndex = 0;
            Body.Controls.Add(_volume);

            _solid = new CheckBox
            {
                Text = "固实压缩（更小，但改一个文件要重压）",
                Location = new Point(x + Theme.S(this, 240), y + Theme.S(this, 56)),
                Size = new Size(Theme.S(this, 290), Theme.S(this, 22)),
                Font = Theme.Caption(this),
                ForeColor = Theme.Muted,
                FlatStyle = FlatStyle.Flat,
                Checked = NormalizeFormat(format) == "7z"
            };
            Body.Controls.Add(_solid);

            y += Theme.S(this, 92);
            _hint = new Label
            {
                Location = new Point(x, y),
                Size = new Size(w, Theme.S(this, 40)),
                Font = Theme.Caption(this),
                ForeColor = Theme.Muted,
                Text = sourceHint
            };
            Body.Controls.Add(_hint);

            AddFooterButton("开始压缩", primary: true, DialogResult.OK);
            AddFooterButton("取消", primary: false, DialogResult.Cancel);
            UpdateHint();
        }

        private static string NormalizeFormat(string format) =>
            string.IsNullOrEmpty(format) ? "7z" : format.TrimStart('.').ToLowerInvariant();

        private string CurrentFormat() => (_format.SelectedItem as FormatItem)?.Id ?? "7z";

        private void SyncExtensions()
        {
            if (_syncing) return;
            _syncing = true;
            try
            {
                var target = Path.ChangeExtension(_path.Text, "." + CurrentFormat());
                if (CurrentFormat() == "tgz") target = Path.ChangeExtension(Path.ChangeExtension(_path.Text, null), ".tgz");
                if (!string.IsNullOrWhiteSpace(target)) _path.Text = target;
            }
            finally
            {
                _syncing = false;
            }
            _encryptNames.Enabled = CurrentFormat() == "7z";
            _solid.Enabled = CurrentFormat() == "7z";
            UpdateHint();
        }

        private void UpdateHint()
        {
            var format = CurrentFormat();
            if (format == "zip" && !string.IsNullOrEmpty(_password.Text) && !IsAscii(_password.Text))
            {
                _hint.ForeColor = Theme.Danger;
                _hint.Text = "zip 的加密口令只能用英文数字；想用中文口令请改选 7z。";
                return;
            }
            _hint.ForeColor = Theme.Muted;
            _hint.Text = string.IsNullOrEmpty(_password.Text)
                ? "不设口令就只压缩不加密。"
                : format == "7z"
                    ? "AES-256，口令可以是中文。"
                    : "口令只能是 ASCII 字符（7z 的 zip 加密限制）。";
        }

        private static bool IsAscii(string text)
        {
            foreach (var c in text) if (c < 0x20 || c > 0x7E) return false;
            return true;
        }

        private void BrowseSave()
        {
            using var dialog = new SaveFileDialog
            {
                Title = "压缩包保存到",
                Filter = "7z 压缩包|*.7z|zip 压缩包|*.zip|tar 包|*.tar|所有文件|*.*",
                FileName = Path.GetFileName(_path.Text),
                InitialDirectory = SafeDirectory(_path.Text)
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) _path.Text = dialog.FileName;
        }

        private static string SafeDirectory(string path)
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                return Directory.Exists(dir) ? dir! : Environment.CurrentDirectory;
            }
            catch
            {
                return Environment.CurrentDirectory;
            }
        }

        public string ArchivePath => _path.Text.Trim();

        public CompressOptions BuildOptions()
        {
            var format = CurrentFormat();
            var options = ArchiveService.DefaultsFor(format);
            options.Level = _level.SelectedIndex switch
            {
                0 => 0, 1 => 1, 2 => 3, 3 => 5, 4 => 7, _ => 9
            };
            options.Solid = _solid.Checked && format == "7z";
            options.Password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text;
            options.EncryptHeaders = options.Password != null && _encryptNames.Checked && format == "7z";
            options.VolumeSizeBytes = Volumes[Math.Max(0, _volume.SelectedIndex)].Size;
            return options;
        }

        private sealed class FormatItem
        {
            public FormatItem(string id, string label)
            {
                Id = id;
                Label = label;
            }

            public string Id { get; }

            public string Label { get; }

            public override string ToString() => Label;
        }
    }

    /// <summary>解压设置面板。</summary>
    internal sealed class ExtractSheet : SheetForm
    {
        private readonly TextBox _directory;
        private readonly ComboBox _overwrite;
        private readonly TextBox _password;
        private readonly CheckBox _openAfter;

        public ExtractSheet(string suggestedDirectory, bool needsPassword)
            : base("解压到…", 540, needsPassword ? 350 : 300)
        {
            var x = Theme.S(this, 22);
            var y = Theme.S(this, 58);
            var w = ClientSize.Width - x * 2;

            Body.Controls.Add(MakeLabel("目标文件夹", x, y, w));
            _directory = new TextBox
            {
                Location = new Point(x, y + Theme.S(this, 20)),
                Size = new Size(w - Theme.S(this, 76), Theme.S(this, 30)),
                Font = Theme.Body(this),
                BorderStyle = BorderStyle.FixedSingle,
                Text = suggestedDirectory
            };
            Body.Controls.Add(_directory);

            var browse = new Button
            {
                Text = "浏览…",
                Location = new Point(x + w - Theme.S(this, 68), y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 68), Theme.S(this, 30)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Surface,
                ForeColor = Theme.Ink,
                Font = Theme.Body(this),
                Cursor = Cursors.Hand
            };
            browse.FlatAppearance.BorderColor = Theme.Line;
            browse.Click += (_, _) => BrowseFolder();
            Body.Controls.Add(browse);

            y += Theme.S(this, 62);
            Body.Controls.Add(MakeLabel("遇到同名文件", x, y, Theme.S(this, 220)));
            _overwrite = new ComboBox
            {
                Location = new Point(x, y + Theme.S(this, 20)),
                Size = new Size(Theme.S(this, 220), Theme.S(this, 28)),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Body(this),
                FlatStyle = FlatStyle.Flat
            };
            _overwrite.Items.AddRange(new object[] { "每次问我", "直接覆盖", "跳过已有", "保留两个（自动改名）" });
            _overwrite.SelectedIndex = 0;
            Body.Controls.Add(_overwrite);

            if (needsPassword)
            {
                Body.Controls.Add(MakeLabel("口令", x + Theme.S(this, 240), y, Theme.S(this, 160)));
                _password = new TextBox
                {
                    Location = new Point(x + Theme.S(this, 240), y + Theme.S(this, 20)),
                    Size = new Size(Theme.S(this, 200), Theme.S(this, 30)),
                    Font = Theme.Body(this),
                    BorderStyle = BorderStyle.FixedSingle,
                    UseSystemPasswordChar = true
                };
                Body.Controls.Add(_password);
            }
            else
            {
                _password = new TextBox { Visible = false };
            }

            y += Theme.S(this, 62);
            _openAfter = new CheckBox
            {
                Text = "解压完成后打开文件夹",
                Location = new Point(x, y),
                Size = new Size(Theme.S(this, 260), Theme.S(this, 22)),
                Font = Theme.Caption(this),
                ForeColor = Theme.Muted,
                FlatStyle = FlatStyle.Flat,
                Checked = true
            };
            Body.Controls.Add(_openAfter);

            AddFooterButton("开始解压", primary: true, DialogResult.OK);
            AddFooterButton("取消", primary: false, DialogResult.Cancel);
        }

        private void BrowseFolder()
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "解压到哪里？",
                UseDescriptionForTitle = true,
                SelectedPath = System.IO.Directory.Exists(_directory.Text) ? _directory.Text : Environment.CurrentDirectory
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) _directory.Text = dialog.SelectedPath;
        }

        public string Directory => _directory.Text.Trim();

        public bool OpenAfter => _openAfter.Checked;

        public ExtractOptions BuildOptions(string archivePath)
        {
            var options = ArchiveService.DefaultsForExtract(archivePath, Directory);
            options.Overwrite = _overwrite.SelectedIndex switch
            {
                1 => OverwriteMode.Overwrite,
                2 => OverwriteMode.Skip,
                3 => OverwriteMode.Rename,
                _ => OverwriteMode.Ask
            };
            options.Password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text;
            return options;
        }
    }

    /// <summary>要口令的时候才弹这个。</summary>
    internal sealed class PasswordSheet : SheetForm
    {
        private readonly TextBox _password;

        public PasswordSheet(string archiveName)
            : base("这个压缩包需要口令", 460, 220)
        {
            var x = Theme.S(this, 22);
            var w = ClientSize.Width - x * 2;

            Body.Controls.Add(new Label
            {
                Text = archiveName,
                Location = new Point(x, Theme.S(this, 56)),
                Size = new Size(w, Theme.S(this, 20)),
                Font = Theme.CaptionStrong(this),
                ForeColor = Theme.Ink,
                AutoEllipsis = true
            });

            Body.Controls.Add(MakeLabel("口令", x, Theme.S(this, 84), w));
            _password = new TextBox
            {
                Location = new Point(x, Theme.S(this, 104)),
                Size = new Size(w, Theme.S(this, 30)),
                Font = Theme.Body(this),
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true
            };
            Body.Controls.Add(_password);
            ActiveControl = _password;

            AddFooterButton("确定", primary: true, DialogResult.OK);
            AddFooterButton("取消", primary: false, DialogResult.Cancel);
        }

        public string Password => _password.Text;
    }

    /// <summary>关于窗口。</summary>
    internal sealed class AboutSheet : SheetForm
    {
        public AboutSheet(string version, string engine)
            : base("关于 YGZip Lite", 470, 320)
        {
            var x = Theme.S(this, 22);
            var w = ClientSize.Width - x * 2;

            Body.Controls.Add(new Label
            {
                Text = "YGZip",
                Location = new Point(x, Theme.S(this, 58)),
                Size = new Size(w, Theme.S(this, 34)),
                Font = new Font(Theme.SemiFamily, 20f, FontStyle.Regular),
                ForeColor = Theme.Ink
            });

            Body.Controls.Add(MakeLabel($"轻量版 {version} · 引擎：{engine}", x, Theme.S(this, 96), w));

            Body.Controls.Add(new Label
            {
                Text = "小、快、够用。内置引擎负责 zip / tar / tgz / gz 等常用格式，\r\n" +
                       "加密、分卷与 rar 解压复用 7-Zip（LGPL）；界面与外壳为 YG 自研。\r\n\r\n" +
                       "支持 7z / zip / tar / gz / bz2 / xz / tgz / rgc / mbit 压缩，\r\n" +
                       "rar / iso / cab / msi 等格式只读解压。",
                Location = new Point(x, Theme.S(this, 128)),
                Size = new Size(w, Theme.S(this, 110)),
                Font = Theme.Body(this),
                ForeColor = Theme.Muted
            });

            AddFooterButton("好", primary: true, DialogResult.OK);
        }
    }

    /// <summary>
    /// 「新建压缩包」的源选择：文件和文件夹都能加，可以多轮追加。
    /// 老版本只弹 OpenFileDialog，结构上根本选不到文件夹 —— 这就是"只能选单个文件"的根因。
    /// </summary>
    internal sealed class SourceSheet : SheetForm
    {
        private readonly ListBox _list;
        private readonly List<string> _sources = new List<string>();

        public SourceSheet(string initialDirectory) : base("新建压缩包 · 选择内容", 560, 400)
        {
            int x = Theme.S(this, 22), y = Theme.S(this, 52), w = ClientSize.Width - x * 2;

            var addFiles = MakeButton("添加文件…", x, y, 110);
            addFiles.Click += (_, _) => AddFiles(initialDirectory);
            Body.Controls.Add(addFiles);

            var addFolder = MakeButton("添加文件夹…", x + Theme.S(this, 116), y, 120);
            addFolder.Click += (_, _) => AddFolder(initialDirectory);
            Body.Controls.Add(addFolder);

            var remove = MakeButton("移除选中", x + Theme.S(this, 242), y, 100);
            remove.Click += (_, _) => RemoveSelected();
            Body.Controls.Add(remove);

            _list = new ListBox
            {
                Location = new Point(x, y + Theme.S(this, 44)),
                Size = new Size(w, Body.Height - y - Theme.S(this, 54)),
                Font = Theme.Body(this),
                ForeColor = Theme.Ink,
                BackColor = Theme.Surface,
                BorderStyle = BorderStyle.FixedSingle,
                IntegralHeight = false,
                SelectionMode = SelectionMode.MultiExtended
            };
            Body.Controls.Add(_list);

            AddFooterButton("下一步", primary: true, DialogResult.OK);
            AddFooterButton("取消", primary: false, DialogResult.Cancel);
        }

        private Button MakeButton(string text, int x, int y, int width)
        {
            var button = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(Theme.S(this, width), Theme.S(this, 32)),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Surface,
                ForeColor = Theme.Ink,
                Font = Theme.Body(this),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = Theme.Line;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = Theme.Canvas;
            return button;
        }

        private void AddFiles(string initialDirectory)
        {
            using var dialog = new OpenFileDialog
            {
                Title = "选择要压缩的文件（可多选）",
                Multiselect = true,
                Filter = "所有文件|*.*",
                InitialDirectory = System.IO.Directory.Exists(initialDirectory) ? initialDirectory : Environment.CurrentDirectory
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) Add(dialog.FileNames);
        }

        private void AddFolder(string initialDirectory)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "选择要压缩的文件夹（整个目录会被打包）",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false,
                SelectedPath = System.IO.Directory.Exists(initialDirectory) ? initialDirectory : Environment.CurrentDirectory
            };
            if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                Add(new[] { dialog.SelectedPath });
        }

        private void Add(IEnumerable<string> paths)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                var full = Path.GetFullPath(path);
                if (_sources.Contains(full, StringComparer.OrdinalIgnoreCase)) continue;
                _sources.Add(full);
                _list.Items.Add(System.IO.Directory.Exists(full) ? full + "   [文件夹]" : full);
            }
        }

        private void RemoveSelected()
        {
            var indexes = _list.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToArray();
            foreach (var index in indexes)
            {
                _sources.RemoveAt(index);
                _list.Items.RemoveAt(index);
            }
        }

        public IReadOnlyList<string> Sources => _sources;
    }
}