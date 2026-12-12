using YGZip.Core;

namespace YGZip.Shell;

/// <summary>
/// 日志路径：优先按 ygz.exe 所在目录判断便携版（ygzip.portable / YGZIP_PORTABLE=1），
/// 否则沿用 YGZip.Core.AppPaths 的安装版规则（%LOCALAPPDATA%\YGZip\logs\shell.log）。
/// 路径在 install 时算成绝对路径，写进元数据与（可选的）菜单命令行。
/// </summary>
internal static class ShellLog
{
    public static string Resolve(string? cliPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(cliPath))
            {
                string? dir = Path.GetDirectoryName(cliPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string? env = Environment.GetEnvironmentVariable("YGZIP_PORTABLE");
                    bool portable = !string.IsNullOrEmpty(env) && env != "0";
                    if (!portable) portable = File.Exists(Path.Combine(dir, "ygzip.portable"));
                    if (portable) return Path.Combine(dir, "config", "logs", "shell.log");
                }
            }
        }
        catch
        {
            // 判定失败就退回 AppPaths 的默认规则
        }

        return AppPaths.LogFile("shell.log");
    }

    public static void Append(string logPath, string message)
    {
        try
        {
            string? dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [ygzsh] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写不进去不影响安装/卸载
        }
    }
}
