using System;
using System.Windows.Forms;
using YGZip.Core;

namespace YGZip.Lite;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetCompatibleTextRenderingDefault(false);

        if (!SingleInstance.TryBecomePrimary())
        {
            // 已经有窗口在跑：把参数丢过去，然后自己安静退出。
            SingleInstance.ForwardToPrimary(args);
            return;
        }

        var settings = AppSettings.Load();
        var engine = ArchiveService.CreateDefault();
        var form = new MainForm(engine, settings, args);

        SingleInstance.ArgsReceived += forwarded =>
        {
            if (forwarded.Length == 0) return;
            try
            {
                form.BeginInvoke(new Action(async () =>
                {
                    if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
                    form.Activate();
                    await form.ConsumeArgumentsAsync(forwarded);
                }));
            }
            catch
            {
                // 窗口正在销毁时忽略即可。
            }
        };

        Application.ThreadException += (_, e) => Report(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject as Exception);
        Application.Run(form);
    }

    private static void Report(Exception? ex)
    {
        if (ex == null) return;
        MessageBox.Show(
            $"出了点意外：\r\n\r\n{ex.Message}\r\n\r\n（详细信息已写入日志：{AppPaths.LogFile("lite.log")}）",
            "YGZip Lite",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.LogDirectory);
            System.IO.File.AppendAllText(
                AppPaths.LogFile("lite.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n");
        }
        catch
        {
            // 日志写不进去也不该再抛。
        }
    }
}