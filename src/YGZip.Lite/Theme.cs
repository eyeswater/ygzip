using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YGZip.Lite
{
    /// <summary>统一的视觉令牌：配色、字体（按 DPI 缩放并缓存）、圆角绘制与 DPI 度量。</summary>
    internal static class Theme
    {
        public const string Family = "Segoe UI";
        public const string SemiFamily = "Segoe UI Semibold";

        // 全部取值来自 assets/palette.json（构建期内嵌），Theme 只做语义命名。
        public static readonly Color Canvas = Palette.Get("bg");
        public static readonly Color Surface = Palette.Get("surface");
        public static readonly Color Accent = Palette.Get("primary");
        public static readonly Color AccentDeep = Palette.Get("primaryPressed");
        public static readonly Color AccentSoft = Palette.Get("accent");
        public static readonly Color Ink = Palette.Get("text");
        public static readonly Color Muted = Palette.Get("muted");
        public static readonly Color Faint = Palette.Get("mutedDark");
        public static readonly Color Line = Palette.Get("border");
        public static readonly Color LineSoft = Blend(Palette.Get("border"), Color.White, 0.55);
        public static readonly Color Tint = Blend(Color.White, Palette.Get("primary"), 0.10);
        public static readonly Color Success = Palette.Get("success");
        public static readonly Color Danger = Palette.Get("danger");
        /// <summary>禁用态颜色：浅灰，与 Muted 拉开层次。</summary>
        public static readonly Color Disabled = Palette.Get("disabled");

        private static readonly Dictionary<(string, int, FontStyle), Font> Cache =
            new Dictionary<(string, int, FontStyle), Font>();

        public static Color FromHex(string hex) => ColorTranslator.FromHtml(hex);

        public static int S(Control? c, int px) =>
            c == null ? px : (int)Math.Round(px * c.DeviceDpi / 96f);

        public static float SF(Control? c, float px) =>
            c == null ? px : px * c.DeviceDpi / 96f;

        public static Font Body(Control? c) => F(Family, 9.75f, FontStyle.Regular, c);

        public static Font BodyStrong(Control? c) => F(SemiFamily, 9.75f, FontStyle.Regular, c);

        public static Font Caption(Control? c) => F(Family, 8.75f, FontStyle.Regular, c);

        public static Font CaptionStrong(Control? c) => F(SemiFamily, 8.75f, FontStyle.Regular, c);

        public static Font Title(Control? c) => F(SemiFamily, 11f, FontStyle.Regular, c);

        public static Font Mono(Control? c) => F("Consolas", 8.75f, FontStyle.Regular, c);

        private static Font F(string family, float points, FontStyle style, Control? c)
        {
            var dpi = c?.DeviceDpi ?? 96;
            var quarters = (int)Math.Round(points * dpi / 96f * 4f);
            if (quarters < 4) quarters = 4;
            var key = (family + "|" + (int)style, quarters, style);
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
                var font = new Font(family, quarters / 4f, style, GraphicsUnit.Point);
                Cache[key] = font;
                return font;
            }
        }

        /// <summary>把 a 与 b 按 t (0..1) 混合，t=0 返回 a。</summary>
        public static Color Blend(Color a, Color b, double t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            int r = (int)Math.Round(a.R + (b.R - a.R) * t);
            int g = (int)Math.Round(a.G + (b.G - a.G) * t);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromArgb(a.A, Clamp(r), Clamp(g), Clamp(bl));
        }

        private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0.5f || r.Width <= 1 || r.Height <= 1)
            {
                path.AddRectangle(r);
                return path;
            }
            var d = radius * 2;
            d = Math.Min(d, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
        {
            using var path = RoundRect(r, radius);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        public static void StrokeRound(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            using var path = RoundRect(r, radius);
            using var pen = new Pen(color, Math.Max(1f, width));
            g.DrawPath(pen, path);
        }

        /// <summary>统一绘图质量：抗锯齿 + 高质量文字。</summary>
        public static void Prep(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        }

        public static readonly TextFormatFlags LeftText =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        public static readonly TextFormatFlags RightText =
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        public static readonly TextFormatFlags CenterText =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    }
}
