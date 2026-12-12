using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using YGZip.Core;

namespace YGZip.Lite
{
    /// <summary>
    /// 压缩包内容列表：Details 视图 + 自绘行（交替底色、强调色选中、按列排序）。
    /// 用 ListView 而不是自绘 Grid，是为了白拿虚拟滚动与键盘导航，体积与手感都划算。
    /// </summary>
    internal sealed class EntryListView : ListView
    {
        private readonly List<ArchiveEntry> _all = new();
        private string _filter = string.Empty;
        private int _sortColumn;
        private bool _sortAsc = true;
        private bool _suppressSelectionEvent;

        public EntryListView()
        {
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = true;
            OwnerDraw = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            Font = Theme.Body(this);
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            Columns.Add("名称", 300);
            Columns.Add("大小", 90, HorizontalAlignment.Right);
            Columns.Add("压缩后", 90, HorizontalAlignment.Right);
            Columns.Add("类型", 100);
            Columns.Add("修改时间", 150);
            Columns.Add("加密", 56);

            ColumnClick += (_, e) => SortBy(e.Column);
            Resize += (_, _) => LayoutColumns();
            DrawColumnHeader += OnDrawColumnHeader;
            DrawItem += OnDrawItem;
            DrawSubItem += OnDrawSubItem;
        }

        public event EventHandler? SelectionChangedEx;

        public int TotalCount => _all.Count;

        public long TotalSize { get; private set; }

        public long TotalPacked { get; private set; }

        public bool ShowsPlaceholder { get; private set; }

        public void SetEntries(IReadOnlyList<ArchiveEntry>? entries)
        {
            _suppressSelectionEvent = true;

            _all.Clear();
            if (entries != null) _all.AddRange(entries);

            TotalSize = _all.Where(e => !e.IsDirectory).Sum(e => e.Size);
            TotalPacked = _all.Where(e => !e.IsDirectory).Sum(e => e.PackedSize);

            ApplyFilter();
            _suppressSelectionEvent = false;
            SelectionChangedEx?.Invoke(this, EventArgs.Empty);
        }

        public void SetFilter(string text)
        {
            _filter = (text ?? string.Empty).Trim();
            ApplyFilter();
        }

        public new void Clear()
        {
            _all.Clear();
            ApplyFilter();
        }

        /// <summary>当前选中（过滤后列表里的真实条目）。</summary>
        public List<ArchiveEntry> SelectedEntries()
        {
            var list = new List<ArchiveEntry>();
            foreach (ListViewItem item in SelectedItems)
                if (item.Tag is ArchiveEntry entry) list.Add(entry);
            return list;
        }

        public void SelectAllItems()
        {
            if (Items.Count == 0) return;
            BeginUpdate();
            try
            {
                foreach (ListViewItem item in Items) item.Selected = item.Tag is ArchiveEntry;
            }
            finally
            {
                EndUpdate();
            }
            SelectionChangedEx?.Invoke(this, EventArgs.Empty);
        }

        public ArchiveEntry? FocusedEntry() => FocusedItem?.Tag as ArchiveEntry;

        private void ApplyFilter()
        {
            var view = string.IsNullOrEmpty(_filter)
                ? _all
                : _all.Where(e => e.Path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            view = Sort(view).ToList();

            _suppressSelectionEvent = true;
            BeginUpdate();
            try
            {
                Items.Clear();
                ShowsPlaceholder = false;
                foreach (var entry in view)
                {
                    var item = new ListViewItem(DisplayName(entry)) { Tag = entry };
                    // 自绘只用到 Tag 与文本，Size/Packed 等占位单元格留空即可。
                    item.SubItems.Add(string.Empty);
                    item.SubItems.Add(string.Empty);
                    item.SubItems.Add(string.Empty);
                    item.SubItems.Add(string.Empty);
                    item.SubItems.Add(string.Empty);
                    Items.Add(item);
                }

                if (view.Count == 0)
                {
                    ShowsPlaceholder = true;
                    var text = _all.Count == 0
                        ? "这里还没有内容 — 把文件拖进来，或点左上角「打开」"
                        : $"没有匹配「{_filter}」的条目";
                    var placeholder = new ListViewItem(text) { ForeColor = Theme.Muted };
                    placeholder.SubItems.Add(string.Empty);
                    placeholder.SubItems.Add(string.Empty);
                    placeholder.SubItems.Add(string.Empty);
                    placeholder.SubItems.Add(string.Empty);
                    placeholder.SubItems.Add(string.Empty);
                    Items.Add(placeholder);
                }
            }
            finally
            {
                EndUpdate();
                _suppressSelectionEvent = false;
            }

            LayoutColumns();
            SelectionChangedEx?.Invoke(this, EventArgs.Empty);
        }

        private static string DisplayName(ArchiveEntry entry)
        {
            if (entry.IsDirectory && !entry.Path.EndsWith("/", StringComparison.Ordinal))
                return entry.Path + "/";
            return entry.Path;
        }

        private IEnumerable<ArchiveEntry> Sort(IEnumerable<ArchiveEntry> source)
        {
            // 目录永远在前，符合资源管理器直觉。
            var ordered = _sortColumn switch
            {
                1 => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Size) : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => e.Size),
                2 => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.PackedSize) : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => e.PackedSize),
                3 => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => Human.KindOf(e.IsDirectory, e.Path)) : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => Human.KindOf(e.IsDirectory, e.Path)),
                4 => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Modified ?? DateTime.MinValue) : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => e.Modified ?? DateTime.MinValue),
                5 => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Encrypted ? 0 : 1) : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => e.Encrypted ? 0 : 1),
                _ => _sortAsc ? source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
                              : source.OrderBy(e => e.IsDirectory ? 0 : 1).ThenByDescending(e => e.Path, StringComparer.OrdinalIgnoreCase)
            };
            return ordered;
        }

        private void SortBy(int column)
        {
            if (column < 0) return;
            if (_sortColumn == column) _sortAsc = !_sortAsc;
            else { _sortColumn = column; _sortAsc = true; }
            ApplyFilter();
        }

        // 每列按"内容实际需要"给固定宽度，只有名称列吃剩余空间。
        // 旧算法把 42% 平摊给五个列，760px 窗口下每列只剩 60px 左右，
        // 大小和修改时间全被截成省略号，还会撑出横向滚动条。
        private const int ColSize = 88;
        private const int ColPacked = 88;
        private const int ColType = 102;
        private const int ColModified = 136;
        private const int ColEncrypted = 60;

        private void LayoutColumns()
        {
            if (Columns.Count < 6) return;
            var width = ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            if (width < 320) return;

            var fixedPart = ColSize + ColPacked + ColType + ColModified + ColEncrypted;
            var nameWidth = Math.Max(160, width - fixedPart);

            Columns[0].Width = nameWidth;
            Columns[1].Width = ColSize;
            Columns[2].Width = ColPacked;
            Columns[3].Width = ColType;
            Columns[4].Width = ColModified;
            Columns[5].Width = ColEncrypted;

            // 总和不超过可视宽度，避免出现横向滚动条
            var total = nameWidth + fixedPart;
            if (total > width)
                Columns[3].Width = Math.Max(56, ColType - (total - width));
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            if (!_suppressSelectionEvent) SelectionChangedEx?.Invoke(this, EventArgs.Empty);
        }

        private void OnDrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using var back = new SolidBrush(Theme.Canvas);
            e.Graphics.FillRectangle(back, e.Bounds);

            using var line = new Pen(Theme.Line);
            e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var text = e.Header?.Text ?? string.Empty;
            var active = e.ColumnIndex == _sortColumn;
            if (active)
            {
                text += _sortAsc ? "  ▲" : "  ▼";
            }

            var flags = e.ColumnIndex is 1 or 2 ? Theme.RightText : Theme.LeftText;
            var rect = Rectangle.Inflate(e.Bounds, -10, 0);
            TextRenderer.DrawText(e.Graphics, text, Theme.CaptionStrong(this), rect,
                active ? Theme.Ink : Theme.Muted, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void OnDrawItem(object? sender, DrawListViewItemEventArgs e)
        {
            // 全部交给 DrawSubItem 处理，避免默认风格渗出来。
            e.DrawDefault = false;
        }

        private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
        {
            var entry = e.Item?.Tag as ArchiveEntry;
            var bounds = e.Bounds;

            var selected = e.Item != null && e.Item.Selected;
            var hovered = e.Item != null && e.Item.Focused && !selected;

            Color back;
            if (selected) back = Theme.Tint;
            else if (hovered) back = Theme.Blend(Theme.Surface, Theme.Canvas, 0.7);
            else back = e.ItemIndex % 2 == 0 ? Theme.Surface : Theme.Blend(Theme.Surface, Theme.Canvas, 0.45);

            using (var brush = new SolidBrush(back))
                e.Graphics.FillRectangle(brush, bounds);

            if (selected && e.ColumnIndex == 0)
            {
                using var accent = new SolidBrush(Theme.Accent);
                e.Graphics.FillRectangle(accent, new Rectangle(bounds.Left, bounds.Top, 3, bounds.Height));
                using var underline = new Pen(Theme.Blend(Theme.Surface, Theme.Accent, 0.35));
                e.Graphics.DrawLine(underline, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
            }

            if (entry == null)
            {
                var placeholder = e.Item?.Text ?? string.Empty;
                var rect0 = Rectangle.Inflate(bounds, -10, 0);
                TextRenderer.DrawText(e.Graphics, placeholder, Theme.Body(this), rect0, Theme.Muted,
                    Theme.LeftText | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return;
            }

            string text;
            Color color = selected ? Theme.Ink : Theme.Ink;
            var flags = Theme.LeftText;

            switch (e.ColumnIndex)
            {
                case 0:
                    text = DisplayName(entry);
                    if (entry.IsDirectory) color = selected ? Theme.AccentDeep : Theme.AccentDeep;
                    break;
                case 1:
                    text = entry.IsDirectory ? "—" : Human.Size(entry.Size);
                    flags = Theme.RightText;
                    color = Theme.Muted;
                    break;
                case 2:
                    text = entry.IsDirectory ? "—" : Human.Size(entry.PackedSize);
                    flags = Theme.RightText;
                    color = Theme.Muted;
                    break;
                case 3:
                    text = Human.TypeLabel(entry.IsDirectory, entry.Path);
                    color = Theme.Muted;
                    break;
                case 4:
                    text = Human.Time(entry.Modified);
                    color = Theme.Muted;
                    break;
                case 5:
                    text = entry.Encrypted ? "加密" : string.Empty;
                    color = entry.Encrypted ? Theme.AccentDeep : Theme.Muted;
                    flags = Theme.CenterText;
                    break;
                default:
                    text = string.Empty;
                    break;
            }

            var rect = Rectangle.Inflate(bounds, -10, 0);

            if (e.ColumnIndex == 0)
            {
                // 名称列前面点一个小色块，代替图标：省体积也不掉档次。
                var kind = Human.KindOf(entry.IsDirectory, entry.Path);
                var dot = new Rectangle(rect.Left, bounds.Top + bounds.Height / 2 - 3, 6, 6);
                using var dotBrush = new SolidBrush(DotColor(kind));
                e.Graphics.FillEllipse(dotBrush, dot);
                rect = new Rectangle(rect.Left + 14, rect.Top, rect.Width - 14, rect.Height);
            }

            TextRenderer.DrawText(e.Graphics, text, Theme.Body(this), rect, color,
                flags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static Color DotColor(FileKind kind) => kind switch
        {
            FileKind.Folder => Theme.Accent,
            FileKind.Archive => Theme.AccentDeep,
            FileKind.Image => Theme.FromHex("#C46A1B"),
            FileKind.Media => Theme.FromHex("#7A4BD0"),
            FileKind.Code => Theme.FromHex("#1F7F55"),
            FileKind.Document => Theme.FromHex("#2A6FDB"),
            _ => Theme.Faint
        };
    }
}