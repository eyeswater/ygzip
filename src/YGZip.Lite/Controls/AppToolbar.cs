using System;
using System.Drawing;
using System.Windows.Forms;

namespace YGZip.Lite
{
    internal enum ToolCommand
    {
        None,
        Open,
        New,
        ExtractTo,
        ExtractHere,
        ExtractFolder,
        Test,
        Cancel
    }

    /// <summary>顶部工具栏：白底 + 细分割线，扁平图标按钮，忙碌时整体切换为「取消」。</summary>
    internal sealed class AppToolbar : Panel
    {
        private readonly FlatToolButton _open;
        private readonly FlatToolButton _new;
        private readonly FlatToolButton _extract;
        private readonly FlatToolButton _test;
        private readonly FlatToolButton _cancel;
        private readonly ContextMenuStrip _extractMenu;
        private string _engineText = string.Empty;
        private Color _engineColor = Theme.Muted;
        private bool _busy;

        public event EventHandler<ToolCommand>? Command;

        public AppToolbar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;

            _open = MakeButton(Glyph.OpenFolder, "打开", ToolCommand.Open);
            _new = MakeButton(Glyph.NewArchive, "新建", ToolCommand.New);
            _extract = MakeButton(Glyph.Extract, "解压", ToolCommand.ExtractTo, chevron: true);
            _test = MakeButton(Glyph.Test, "测试", ToolCommand.Test);
            _cancel = MakeButton(Glyph.Cancel, "取消", ToolCommand.Cancel, newer: true);
            _cancel.Tone = ButtonTone.Danger;
            _cancel.Visible = false;

            _extractMenu = new ContextMenuStrip { Font = Theme.Body(this), ShowImageMargin = false };
            _extractMenu.Items.Add("解压到…", null, (_, _) => Raise(ToolCommand.ExtractTo));
            _extractMenu.Items.Add("解压到当前目录", null, (_, _) => Raise(ToolCommand.ExtractHere));
            _extractMenu.Items.Add("解压到同名文件夹", null, (_, _) => Raise(ToolCommand.ExtractFolder));
            _extract.Menu = _extractMenu;

            foreach (var button in new[] { _open, _new, _extract, _test, _cancel }) Controls.Add(button);
        }

        private FlatToolButton MakeButton(Glyph glyph, string text, ToolCommand command, bool chevron = false, bool newer = false)
        {
            _ = newer;
            var button = new FlatToolButton { Kind = glyph, Text = text, ShowChevron = chevron };
            button.Click += (_, _) => Raise(command);
            return button;
        }

        private void Raise(ToolCommand command)
        {
            if (_busy && command != ToolCommand.Cancel) return;
            Command?.Invoke(this, command);
        }

        public void SetEngineStatus(bool found, string? path)
        {
            _engineText = found ? "7-Zip 引擎就绪" : "未找到 7z.exe";
            _engineColor = found ? Theme.Muted : Theme.Danger;
            Invalidate();
        }

        public void SetArchiveState(bool hasArchive)
        {
            _extract.Enabled = hasArchive;
            _test.Enabled = hasArchive;
        }

        public void SetBusy(bool busy)
        {
            _busy = busy;
            _cancel.Visible = busy;
            _open.Visible = !busy;
            _new.Visible = !busy;
            _extract.Visible = !busy;
            _test.Visible = !busy;
            PerformLayout();
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var pad = Theme.S(this, 12);
            var gap = Theme.S(this, 6);
            var y = (Height - Theme.S(this, 36)) / 2;
            var x = pad;

            foreach (var button in new[] { _open, _new, _extract, _test, _cancel })
            {
                if (!button.Visible) continue;
                var size = button.MeasureSize();
                button.SetBounds(x, y, size.Width, size.Height);
                x += size.Width + gap;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prep(g);
            using (var brush = new SolidBrush(Theme.Surface)) g.FillRectangle(brush, ClientRectangle);
            using (var pen = new Pen(Theme.Line))
                g.DrawLine(pen, 0, Height - 1, Width, Height - 1);

            if (string.IsNullOrEmpty(_engineText)) return;
            var rect = new Rectangle(Theme.S(this, 12), 0, Width - Theme.S(this, 24), Height);
            TextRenderer.DrawText(g, _engineText, Theme.Caption(this), rect, _engineColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}
