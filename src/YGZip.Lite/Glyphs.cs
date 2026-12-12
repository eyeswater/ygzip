using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace YGZip.Lite
{
    internal enum Glyph
    {
        OpenFolder,
        NewArchive,
        Extract,
        Test,
        Cancel,
        AddFile,
        AddFolder,
        Remove,
        Check,
        Alert,
        Info,
        Archive,
        ChevronDown,
        Folder
    }

    /// <summary>内嵌矢量图标：不依赖任何外部图标库，按目标矩形等比缩放绘制。</summary>
    internal static class Glyphs
    {
        public static void Draw(Graphics g, Glyph kind, RectangleF box, Color color)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var u = Math.Min(box.Width, box.Height) / 24f;
            var w = Math.Max(1f, 1.7f * u);

            float X(float v) => box.X + v * u;
            float Y(float v) => box.Y + v * u;

            using var pen = new Pen(color, w) { LineJoin = LineJoin.Round };

            switch (kind)
            {
                case Glyph.OpenFolder:
                case Glyph.Folder:
                    DrawFolder(g, pen, X, Y, u, kind == Glyph.OpenFolder);
                    break;

                case Glyph.Archive:
                    DrawArchiveBox(g, pen, X, Y, u);
                    break;

                case Glyph.NewArchive:
                    using (var body = Theme.RoundRect(new RectangleF(X(3.5f), Y(5.5f), 17f * u, 14f * u), 2.2f * u))
                        g.DrawPath(pen, body);
                    g.DrawLine(pen, X(8f), Y(12.5f), X(16f), Y(12.5f));
                    g.DrawLine(pen, X(12f), Y(8.5f), X(12f), Y(16.5f));
                    break;

                case Glyph.Extract:
                    g.DrawLine(pen, X(3.5f), Y(10f), X(3.5f), Y(20f));
                    g.DrawLine(pen, X(20.5f), Y(10f), X(20.5f), Y(20f));
                    g.DrawLine(pen, X(3.5f), Y(20f), X(20.5f), Y(20f));
                    g.DrawLine(pen, X(12f), Y(3f), X(12f), Y(13.5f));
                    g.DrawLine(pen, X(8.6f), Y(10.2f), X(12f), Y(13.6f));
                    g.DrawLine(pen, X(15.4f), Y(10.2f), X(12f), Y(13.6f));
                    break;

                case Glyph.Test:
                    g.DrawEllipse(pen, X(3f), Y(3f), 18f * u, 18f * u);
                    g.DrawLine(pen, X(7.8f), Y(12.2f), X(10.8f), Y(15.4f));
                    g.DrawLine(pen, X(10.8f), Y(15.4f), X(16.4f), Y(8.6f));
                    break;

                case Glyph.Cancel:
                    g.DrawLine(pen, X(7f), Y(7f), X(17f), Y(17f));
                    g.DrawLine(pen, X(17f), Y(7f), X(7f), Y(17f));
                    break;

                case Glyph.AddFile:
                    using (var page = new GraphicsPath())
                    {
                        page.AddLine(X(5f), Y(3f), X(15.5f), Y(3f));
                        page.AddLine(X(15.5f), Y(3f), X(19f), Y(6.8f));
                        page.AddLine(X(19f), Y(6.8f), X(19f), Y(21f));
                        page.AddLine(X(19f), Y(21f), X(5f), Y(21f));
                        page.AddLine(X(5f), Y(21f), X(5f), Y(3f));
                        g.DrawPath(pen, page);
                        g.DrawLine(pen, X(15.5f), Y(3f), X(15.5f), Y(6.8f));
                        g.DrawLine(pen, X(15.5f), Y(6.8f), X(19f), Y(6.8f));
                    }
                    g.DrawLine(pen, X(12f), Y(10.5f), X(12f), Y(16.5f));
                    g.DrawLine(pen, X(9f), Y(13.5f), X(15f), Y(13.5f));
                    break;

                case Glyph.AddFolder:
                    DrawFolder(g, pen, X, Y, u, true);
                    g.DrawLine(pen, X(12f), Y(11f), X(12f), Y(17f));
                    g.DrawLine(pen, X(9f), Y(14f), X(15f), Y(14f));
                    break;

                case Glyph.Remove:
                    g.DrawLine(pen, X(7f), Y(12f), X(17f), Y(12f));
                    break;

                case Glyph.Check:
                    g.DrawEllipse(pen, X(2.5f), Y(2.5f), 19f * u, 19f * u);
                    g.DrawLine(pen, X(7.2f), Y(12.2f), X(10.8f), Y(15.8f));
                    g.DrawLine(pen, X(10.8f), Y(15.8f), X(17f), Y(8f));
                    break;

                case Glyph.Alert:
                    using (var tri = new GraphicsPath())
                    {
                        tri.AddLine(X(12f), Y(3f), X(21.5f), Y(20f));
                        tri.AddLine(X(21.5f), Y(20f), X(2.5f), Y(20f));
                        tri.AddLine(X(2.5f), Y(20f), X(12f), Y(3f));
                        g.DrawPath(pen, tri);
                    }
                    g.DrawLine(pen, X(12f), Y(9f), X(12f), Y(14.6f));
                    using (var dot = new SolidBrush(color))
                        g.FillEllipse(dot, X(11.15f), Y(16.1f), 1.7f * u, 1.7f * u);
                    break;

                case Glyph.Info:
                    g.DrawEllipse(pen, X(2.5f), Y(2.5f), 19f * u, 19f * u);
                    g.DrawLine(pen, X(12f), Y(11f), X(12f), Y(17f));
                    using (var dot = new SolidBrush(color))
                        g.FillEllipse(dot, X(11.15f), Y(6.8f), 1.7f * u, 1.7f * u);
                    break;

                case Glyph.ChevronDown:
                    g.DrawLine(pen, X(8f), Y(9.5f), X(12f), Y(13.5f));
                    g.DrawLine(pen, X(12f), Y(13.5f), X(16f), Y(9.5f));
                    break;
            }

            g.SmoothingMode = mode;
        }

        private static void DrawFolder(Graphics g, Pen pen, Func<float, float> x, Func<float, float> y, float u, bool plusBadge)
        {
            // 圆角文件夹：主体 + 左上折角
            using var body = new GraphicsPath();
            var r = new RectangleF(x(3.2f), y(6.8f), 17.6f * u, 13.6f * u);
            using var rounded = Theme.RoundRect(r, 2f * u);
            body.AddPath(rounded, false);
            g.DrawPath(pen, body);

            g.DrawLine(pen, x(3.2f), y(9f), x(9.6f), y(9f));
            g.DrawLine(pen, x(9.6f), y(9f), x(11.4f), y(6.8f));
            _ = plusBadge;
        }

        private static void DrawArchiveBox(Graphics g, Pen pen, Func<float, float> x, Func<float, float> y, float u)
        {
            using var body = Theme.RoundRect(new RectangleF(x(3.5f), y(5f), 17f * u, 14.6f * u), 2.2f * u);
            g.DrawPath(pen, body);
            g.DrawLine(pen, x(12f), y(7f), x(12f), y(13f));
            g.DrawLine(pen, x(10.6f), y(9f), x(13.4f), y(9f));
            g.DrawLine(pen, x(10.6f), y(11f), x(13.4f), y(11f));
        }

        /// <summary>列表行首的类型徽标：浅色圆角底 + 同色线稿图标。</summary>
        public static void DrawFileBadge(Graphics g, RectangleF box, FileKind kind)
        {
            var color = ColorFor(kind);
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var inset = box;
            Theme.FillRound(g, inset, box.Width * 0.22f, Theme.Blend(Color.White, color, 0.12d));

            var glyphBox = RectangleF.Inflate(inset, -inset.Width * 0.18f, -inset.Height * 0.18f);
            var u = Math.Min(glyphBox.Width, glyphBox.Height) / 24f;
            using var pen = new Pen(color, Math.Max(1f, 1.6f * u)) { LineJoin = LineJoin.Round };

            float X(float v) => glyphBox.X + v * u;
            float Y(float v) => glyphBox.Y + v * u;

            switch (kind)
            {
                case FileKind.Folder:
                    DrawFolder(g, pen, X, Y, u, false);
                    break;
                case FileKind.Archive:
                    using (var body = Theme.RoundRect(new RectangleF(X(4f), Y(5f), 16f * u, 15f * u), 2f * u))
                        g.DrawPath(pen, body);
                    g.DrawLine(pen, X(12f), Y(7f), X(12f), Y(13f));
                    break;
                case FileKind.Image:
                    using (var frame = Theme.RoundRect(new RectangleF(X(3f), Y(5f), 18f * u, 15f * u), 2f * u))
                        g.DrawPath(pen, frame);
                    g.DrawLine(pen, X(4f), Y(17f), X(10f), Y(10f));
                    g.DrawLine(pen, X(10f), Y(10f), X(15.5f), Y(16.5f));
                    using (var dot = new SolidBrush(color))
                        g.FillEllipse(dot, X(14f), Y(7.5f), 3.2f * u, 3.2f * u);
                    break;
                case FileKind.Media:
                    using (var tri = new GraphicsPath())
                    {
                        tri.AddLine(X(8f), Y(6f), X(18f), Y(12f));
                        tri.AddLine(X(18f), Y(12f), X(8f), Y(18f));
                        tri.AddLine(X(8f), Y(18f), X(8f), Y(6f));
                        g.DrawPath(pen, tri);
                    }
                    break;
                case FileKind.Code:
                    g.DrawLine(pen, X(9f), Y(8f), X(4.5f), Y(12f));
                    g.DrawLine(pen, X(4.5f), Y(12f), X(9f), Y(16f));
                    g.DrawLine(pen, X(15f), Y(8f), X(19.5f), Y(12f));
                    g.DrawLine(pen, X(19.5f), Y(12f), X(15f), Y(16f));
                    g.DrawLine(pen, X(13.4f), Y(6.5f), X(10.6f), Y(17.5f));
                    break;
                case FileKind.Document:
                    using (var page = new GraphicsPath())
                    {
                        page.AddLine(X(6f), Y(4f), X(14f), Y(4f));
                        page.AddLine(X(14f), Y(4f), X(18f), Y(8f));
                        page.AddLine(X(18f), Y(8f), X(18f), Y(20f));
                        page.AddLine(X(18f), Y(20f), X(6f), Y(20f));
                        page.AddLine(X(6f), Y(20f), X(6f), Y(4f));
                        g.DrawPath(pen, page);
                        g.DrawLine(pen, X(14f), Y(4f), X(14f), Y(8f));
                        g.DrawLine(pen, X(14f), Y(8f), X(18f), Y(8f));
                    }
                    g.DrawLine(pen, X(8.5f), Y(12f), X(15.5f), Y(12f));
                    g.DrawLine(pen, X(8.5f), Y(16f), X(13.5f), Y(16f));
                    break;
                default:
                    using (var dot = new SolidBrush(color))
                    {
                        g.FillEllipse(dot, X(9f), Y(9f), 6f * u, 6f * u);
                    }
                    g.DrawEllipse(pen, X(4f), Y(4f), 16f * u, 16f * u);
                    break;
            }

            g.SmoothingMode = mode;
        }

        private static Color ColorFor(FileKind kind) => kind switch
        {
            FileKind.Folder => Theme.Accent,
            FileKind.Archive => Theme.FromHex("#2F6BFF"),
            FileKind.Image => Theme.FromHex("#C77B26"),
            FileKind.Media => Theme.FromHex("#B9528F"),
            FileKind.Code => Theme.FromHex("#6A5AE0"),
            FileKind.Document => Theme.FromHex("#3F7F6B"),
            _ => Theme.Faint
        };
    }
}
