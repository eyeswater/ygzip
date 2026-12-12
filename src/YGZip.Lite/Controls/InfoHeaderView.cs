using System;
using System.Drawing;
using System.Windows.Forms;

namespace YGZip.Lite
{
    /// <summary>压缩包信息头：标题 + 路径 + 格式/加密/固实 徽标。</summary>
    internal sealed class InfoHeaderView : Control
    {
        private string _name = string.Empty;
        private string _path = string.Empty;
        private string _format = string.Empty;
        private string _sizeText = string.Empty;
        private int _count;
        private bool _encrypted;
        private bool _solid;

        public InfoHeaderView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Canvas;
        }

        public void SetArchive(string name, string path, string format, long physicalSize, int count, bool encrypted, bool solid)
        {
            _name = name;
            _path = path;
            _format = string.IsNullOrEmpty(format) ? "?" : format.ToUpperInvariant();
            _sizeText = Human.Size(physicalSize);
            _count = count;
            _encrypted = encrypted;
            _solid = solid;
            Visible = true;
            Invalidate();
        }

        public void Clear()
        {
            _name = string.Empty;
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prep(g);
            using (var brush = new SolidBrush(Theme.Canvas)) g.FillRectangle(brush, ClientRectangle);
            if (string.IsNullOrEmpty(_name)) return;

            var left = Theme.S(this, 20);
            var right = Theme.S(this, 20);

            var titleRect = new Rectangle(left, Theme.S(this, 12), Width - left - right, Theme.S(this, 24));
            TextRenderer.DrawText(g, _name, Theme.Title(this), titleRect, Theme.Ink, Theme.LeftText);

            var detail = _path + "   ·   " + _count + " 项   ·   " + _sizeText;
            var detailRect = new Rectangle(left, Theme.S(this, 36), Width - left - right, Theme.S(this, 20));
            TextRenderer.DrawText(g, detail, Theme.Caption(this), detailRect, Theme.Muted, Theme.LeftText);

            // 右侧徽标（从右往左排）
            var x = Width - right;
            x = DrawPill(g, x, Theme.S(this, 18), _format, Theme.Tint, Theme.Accent);
            if (_solid) x = DrawPill(g, x, Theme.S(this, 18), "固实", Theme.Blend(Theme.Surface, Theme.Muted, 0.12), Theme.Muted);
            if (_encrypted) x = DrawPill(g, x, Theme.S(this, 18), "已加密", Theme.Blend(Theme.Surface, Theme.Danger, 0.10), Theme.Danger);
        }

        private int DrawPill(Graphics g, int rightEdge, int top, string text, Color fill, Color ink)
        {
            var padX = Theme.S(this, 9);
            var textWidth = TextRenderer.MeasureText(g, text, Theme.CaptionStrong(this),
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            var height = Theme.S(this, 22);
            var width = textWidth + padX * 2;
            var rect = new RectangleF(rightEdge - width, top, width, height);
            Theme.FillRound(g, rect, height / 2f, fill);
            var textRect = new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
            TextRenderer.DrawText(g, text, Theme.CaptionStrong(this), textRect, ink, Theme.CenterText);
            return (int)rect.X - Theme.S(this, 8);
        }
    }
}
