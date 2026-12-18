using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using YGZip.Core;

namespace YGZip.Pro
{
    /// <summary>
    /// 解压前发现目标位置有同名文件时问一句：覆盖 / 保留两者 / 跳过 / 取消。
    /// 以前只有右下角进度条里一行小字，撞名了直接报错或静默跳过，用户根本不知道该干什么。
    /// </summary>
    public partial class ConflictDialog : Window
    {
        private const int MaxShown = 200;

        /// <summary>用户的选择；取消或直接关窗口为 null。</summary>
        public OverwriteMode? Result { get; private set; }

        public ConflictDialog(string archiveName, string destination, IReadOnlyList<string> conflicts)
        {
            InitializeComponent();
            int n = conflicts.Count;
            Heading.Text = $"检测到 {n} 个同名文件";
            Detail.Text = $"{archiveName} 要解压到：\n{destination}\n\n目标位置已经有下面这些同名文件 / 文件夹，你想怎么处理？";
            var shown = conflicts.Take(MaxShown).ToList();
            ConflictsList.ItemsSource = shown;
            if (n > shown.Count)
            {
                MoreText.Text = $"……还有 {n - shown.Count} 个同名项没有列出来。";
                MoreText.Visibility = Visibility.Visible;
            }
            else
            {
                MoreText.Visibility = Visibility.Collapsed;
            }
        }

        private void Finish(OverwriteMode? mode)
        {
            Result = mode;
            // 设置 DialogResult 本身就会关掉 ShowDialog 打开的窗口，不用再 Close()。
            DialogResult = mode != null;
        }

        private void Overwrite_Click(object sender, RoutedEventArgs e) => Finish(OverwriteMode.Overwrite);
        private void Rename_Click(object sender, RoutedEventArgs e) => Finish(OverwriteMode.Rename);
        private void Skip_Click(object sender, RoutedEventArgs e) => Finish(OverwriteMode.Skip);
        private void Cancel_Click(object sender, RoutedEventArgs e) => Finish(null);
    }
}