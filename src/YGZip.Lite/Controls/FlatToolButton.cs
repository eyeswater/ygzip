using System;
using System.Drawing;
using System.Windows.Forms;

namespace YGZip.Lite
{
    internal enum ButtonTone
    {
        Ghost,
        Primary,
        Danger
    }

    /// <summary>工具栏按钮：扁平、圆角、hover 高亮，可带下拉雪佛龙。</summary>
    internal sealed class FlatToolButton : Control
    {
        private bool _hover;
        private bool _pressed;

        public Glyph Kind { get; set; } = Glyph.OpenFolder;
        public ButtonTone Tone { get; set; } = ButtonTone.Ghost;
        public bool ShowChevron { get; set; }

        /// <summary>有菜单时点击展开菜单，而不是触发 Click。</summary>
        public ContextMenuStrip? Menu { get; set; }

        public FlatToolButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body(this);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled)
            {
                _hover = false;
                _pressed = false;
            }
            Invalidate();
        }

        public Size MeasureSize()
        {
            var icon = Theme.S(this, 18);
            var pad = Theme.S(this, 11);
            var gap = Theme.S(this, 8);
            var chevron = ShowChevron ? Theme.S(this, 12) : 0;

            Size textSize = Size.Empty;
            if (!string.IsNullOrEmpty(Text))
            {
                textSize = TextRenderer.MeasureText(Text, Theme.Body(this),
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            var width = pad * 2 + icon + chevron;
            if (!string.IsNullOrEmpty(Text)) width += gap + textSize.Width;
            var height = Theme.S(this, 36);
            return new Size(Math.Max(width, Theme.S(this, 44)), height);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (Menu != null)
            {
                Menu.Show(this, new Point(0, Height + Theme.S(this, 2)));
                return;
            }
            base.OnClick(e);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prep(g);

            var bounds = new RectangleF(0, 0, Width, Height);
            var radius = Theme.SF(this, 6);
            var accent = Tone == ButtonTone.Danger ? Theme.Danger : Theme.Accent;

            Color fill = BackColor;
            Color foreground = Theme.Ink;

            if (Tone == ButtonTone.Primary)
            {
                fill = _pressed ? Theme.AccentDeep : _hover ? Theme.Blend(Theme.Accent, Color.White, 0.12) : Theme.Accent;
                foreground = Color.White;
            }
            else if (Tone == ButtonTone.Danger)
            {
                fill = _pressed ? Theme.Blend(Theme.Danger, Color.Black, 0.18)
                    : _hover ? Theme.Blend(Theme.Danger, Color.White, 0.10)
                    : Theme.Danger;
                foreground = Color.White;
            }
            else if (_pressed)
            {
                fill = Theme.Blend(Theme.Surface, accent, 0.16);
            }
            else if (_hover)
            {
                fill = Theme.Blend(Theme.Surface, accent, 0.09);
            }

            if (fill != BackColor)
            {
                Theme.FillRound(g, bounds, radius, fill);
            }

            if (!Enabled)
            {
                foreground = Theme.Blend(BackColor, Theme.Disabled, 0.85);
            }

            var icon = Theme.S(this, 18);
            var pad = Theme.S(this, 11);
            var gap = Theme.S(this, 8);

            Size textSize = Size.Empty;
            if (!string.IsNullOrEmpty(Text))
            {
                textSize = TextRenderer.MeasureText(Text, Theme.Body(this),
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            var chevron = ShowChevron ? Theme.S(this, 12) : 0;
            var contentWidth = icon + chevron + (string.IsNullOrEmpty(Text) ? 0 : gap + textSize.Width);
            var x = (Width - contentWidth) / 2f;
            if (x < pad) x = pad;

            Glyphs.Draw(g, Kind, new RectangleF(x, (Height - icon) / 2f, icon, icon), foreground);
            x += icon;

            if (!string.IsNullOrEmpty(Text))
            {
                x += gap;
                var textRect = new Rectangle((int)Math.Round(x), 0, textSize.Width + 2, Height);
                TextRenderer.DrawText(g, Text, Theme.Body(this), textRect, foreground,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                x += textSize.Width;
            }

            if (ShowChevron)
            {
                x += Theme.S(this, 2);
                Glyphs.Draw(g, Glyph.ChevronDown, new RectangleF(x, (Height - chevron) / 2f, chevron, chevron), foreground);
            }

            if (Focused && ShowFocusCues)
            {
                Theme.StrokeRound(g, RectangleF.Inflate(bounds, -1, -1), radius,
                    Theme.Blend(foreground, Color.Transparent, 0.5), 1f);
            }
        }
    }
}
