using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace YGZip.Setup
{
    /// <summary>Win11 Mica / 圆角。失败时静默退回纯色背景，绝不让窗口变黑或崩溃。</summary>
    internal static class DwmInterop
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void TryApply(IntPtr hwnd)
        {
            try
            {
                int corner = 2; // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
                DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
                int mica = 2;  // DWMWA_SYSTEMBACKDROP_TYPE = MICA
                DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));
            }
            catch { }
        }

        public static void TryApply(Window window)
        {
            var helper = new WindowInteropHelper(window);
            helper.EnsureHandle();
            TryApply(helper.Handle);
            if (Environment.OSVersion.Version.Major < 10)
                window.Background = System.Windows.Media.Brushes.White;
        }
    }
}
