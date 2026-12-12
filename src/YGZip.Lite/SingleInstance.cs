using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;

namespace YGZip.Lite
{
    /// <summary>同名 Mutex 单实例：第二实例只把参数转发给主实例，然后退出。</summary>
    internal static class SingleInstance
    {
        private const string MutexName = @"Local\YGZip.Lite.SingleInstance";
        private const string PipeName = "YGZip.Lite.Arguments";
        private const char Separator = '\u0001';

        private static Mutex? _mutex;
        private static bool _primary;

        /// <summary>主实例收到第二实例转发的启动参数（在后台线程触发）。</summary>
        public static event Action<string[]>? ArgsReceived;

        public static bool TryBecomePrimary()
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out var created);
                _primary = created;
                if (created) StartServer();
                return created;
            }
            catch (Exception)
            {
                _primary = true; // 无法创建 Mutex 时退化为允许多开，不影响主流程
                return true;
            }
        }

        public static bool Primary => _primary;

        public static void ForwardToPrimary(string[] args)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(700);
                using var writer = new StreamWriter(client);
                writer.Write(string.Join(Separator, args));
                writer.Flush();
            }
            catch (Exception)
            {
                // 主实例未就绪/管道忙：静默放弃转发
            }
        }

        private static void StartServer()
        {
            var thread = new Thread(ServerLoop)
            {
                IsBackground = true,
                Name = "ygz-lite-ipc"
            };
            thread.Start();
        }

        private static void ServerLoop()
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server);
                    var line = reader.ReadLine();
                    if (!string.IsNullOrEmpty(line))
                    {
                        var parts = line.Split(Separator);
                        ArgsReceived?.Invoke(parts);
                    }
                }
                catch (Exception)
                {
                    Thread.Sleep(250);
                }
            }
        }
    }

    /// <summary>把已存在的主窗口拉到前台。</summary>
    internal static class WindowActivation
    {
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SwRestore = 9;

        public static void BringToFront(string processName)
        {
            try
            {
                var self = Process.GetCurrentProcess();
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        if (process.Id == self.Id) continue;
                        var handle = process.MainWindowHandle;
                        if (handle == IntPtr.Zero) continue;
                        ShowWindow(handle, SwRestore);
                        SetForegroundWindow(handle);
                        return;
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                // 拉前台失败不影响单实例约束本身
            }
        }
    }
}
