using System;
using System.Threading;
using System.Windows;
using YGZip.Core;

namespace YGZip.Std.Views
{
    public partial class ProgressDialog : Window
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        public CancellationToken Token => _cts.Token;
        public bool Cancelled { get; private set; }

        public ProgressDialog(string title)
        {
            InitializeComponent();
            Title = title;
            Phase.Text = title;
        }

        public void Report(ProgressInfo p)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => Report(p)); return; }
            Bar.Value = Math.Max(0, Math.Min(100, p.Percent));
            Phase.Text = p.Phase switch
            {
                ProgressPhase.Scanning => "正在扫描…",
                ProgressPhase.Compressing => "正在压缩…",
                ProgressPhase.Extracting => "正在解压…",
                ProgressPhase.Testing => "正在测试…",
                ProgressPhase.Finalizing => "正在完成…",
                _ => "正在处理…"
            };
            Detail.Text = string.IsNullOrEmpty(p.CurrentFile) ? $"{p.Percent:0}%" : $"{p.Percent:0}% · {p.CurrentFile}";
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Cancelled = true;
            CancelButton.IsEnabled = false;
            Phase.Text = "正在取消…";
            _cts.Cancel();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_cts.IsCancellationRequested) { e.Cancel = true; Cancel_Click(this, new RoutedEventArgs()); }
        }
    }
}
