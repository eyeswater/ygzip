using System.Diagnostics;

namespace YGZip.Shell;

/// <summary>
/// 「发送到」快捷方式：SendTo 天然支持多选（Explorer 会把所有选中项作为参数追加），
/// 所以它是多选压缩的推荐路径：ygz.exe shell-compress &lt;file1&gt; &lt;file2&gt; ...
/// </summary>
internal static class Shortcut
{
    public static string SendToDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\SendTo");

    public static string LinkPath => Path.Combine(SendToDir, "YGZip 压缩.lnk");

    public static bool EnsureSendTo(string cliPath, bool dryRun)
    {
        if (dryRun)
        {
            Console.WriteLine($"[dry-run] 将创建快捷方式 {LinkPath} → \"{cliPath}\" shell-compress");
            return true;
        }

        try { Directory.CreateDirectory(SendToDir); }
        catch (Exception ex)
        {
            Console.WriteLine($"  ! 发送到目录不可用：{ex.Message}");
            return false;
        }

        if (TryCom(cliPath))
        {
            Console.WriteLine($"  已生成「发送到」快捷方式：{LinkPath}");
            return true;
        }

        Console.WriteLine("  ! WScript.Shell COM 不可用，改用 PowerShell 生成 .lnk");
        if (TryPowerShell(cliPath))
        {
            Console.WriteLine($"  已生成「发送到」快捷方式（PowerShell）：{LinkPath}");
            return true;
        }

        Console.WriteLine("  ! 快捷方式生成失败；多选压缩可改用「逐个压缩」动词或手动把 ygz.exe 拖进 SendTo 目录。");
        return false;
    }

    public static bool RemoveSendTo()
    {
        try
        {
            if (File.Exists(LinkPath))
            {
                File.Delete(LinkPath);
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ! 删除快捷方式失败：{ex.Message}");
        }
        return false;
    }

    private static bool TryCom(string cli)
    {
        try
        {
            Type? t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return false;

            dynamic shell = Activator.CreateInstance(t)!;
            dynamic lnk = shell.CreateShortcut(LinkPath);
            lnk.TargetPath = cli;
            lnk.Arguments = "shell-compress";
            lnk.WorkingDirectory = Path.GetDirectoryName(cli) ?? "";
            lnk.IconLocation = cli + ",0";
            lnk.Description = "YGZip：把选中的文件/文件夹压缩成 <名字>.7z";
            lnk.Save();
            return File.Exists(LinkPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ! COM 创建快捷方式失败：{ex.Message}");
            return false;
        }
    }

    private static bool TryPowerShell(string cli)
    {
        string dir = Path.GetDirectoryName(cli) ?? "";
        string script =
            "$s=(New-Object -ComObject WScript.Shell).CreateShortcut('" + Q(LinkPath) + "');" +
            "$s.TargetPath='" + Q(cli) + "';" +
            "$s.Arguments='shell-compress';" +
            "$s.WorkingDirectory='" + Q(dir) + "';" +
            "$s.IconLocation='" + Q(cli) + ",0';" +
            "$s.Description='YGZip 压缩';" +
            "$s.Save()";

        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = false,
                RedirectStandardOutput = false,
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(20000);
            return File.Exists(LinkPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ! PowerShell 生成快捷方式失败：{ex.Message}");
            return false;
        }
    }

    private static string Q(string s) => s.Replace("'", "''");
}
