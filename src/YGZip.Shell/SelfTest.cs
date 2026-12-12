using System.Diagnostics;
using System.Text;

namespace YGZip.Shell;

/// <summary>
/// 自检：不靠猜——把菜单里那条命令真的跑一遍（无 UI），看命令行契约是否对得上。
/// 用 .cmd 包一层把输出重定向到文件，避免在受限环境下依赖 piped stdio。
/// </summary>
internal static class SelfTest
{
    public static int Run(Options o)
    {
        var plan = new InstallPlan("(self-test)", null, true, true);
        plan.Build();

        Console.WriteLine($"YGZip Shell 自检  ygzsh {Program.Version}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine(new string('-', 78));

        int ok = 0, fail = 0, skip = 0;

        void Ok(string m) { ok++; Console.WriteLine($"[OK]   {m}"); }
        void Bad(string m) { fail++; Console.WriteLine($"[FAIL] {m}"); }
        void Skip(string m) { skip++; Console.WriteLine($"[SKIP] {m}"); }

        // ── 1. 注册表 ────────────────────────────────────────────────────────
        int present = plan.Roots.Count(Registrar.KeyExists);
        if (present == plan.Roots.Count) Ok($"注册表：{present}/{plan.Roots.Count} 个根键存在");
        else if (present == 0) Bad($"注册表：0/{plan.Roots.Count}（尚未安装，先跑 ygzsh install --ygz <path>）");
        else Bad($"注册表：只有 {present}/{plan.Roots.Count} 个根键（安装不完整）");

        // ── 2. 命令行目标 ────────────────────────────────────────────────────
        string? cli = Registrar.ReadMeta("CliPath");
        cli = string.IsNullOrEmpty(cli) ? null : cli;
        bool installedCli = cli != null && File.Exists(cli);

        if (installedCli) Ok($"ygz.exe：{cli}");
        else if (cli == null) Skip("ygz.exe：未安装，无法验证命令行契约（注册表已写好，等 cli 产出后重跑）");
        else Skip($"ygz.exe：{cli} 不存在（另一个任务尚未产出 dist\\cli\\ygz.exe）");

        if (!installedCli)
        {
            Console.WriteLine();
            Console.WriteLine("结论：只验证了注册表与脚本逻辑；命令行动作未执行（ygz.exe 缺失）。");
            Console.WriteLine($"      失败 {fail} / 跳过 {skip} / 通过 {ok}");
            return fail == 0 ? 0 : 1;
        }

        // ── 3. 真正跑一遍菜单动作 ─────────────────────────────────────────────
        var tmp = Path.Combine(Path.GetTempPath(), "YGZip-self-test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(tmp);
        string work = Path.Combine(tmp, "pack");
        Directory.CreateDirectory(work);

        try
        {
            Directory.CreateDirectory(work);
            string sampleDir = Path.Combine(tmp, "样例 文件夹");
            Directory.CreateDirectory(sampleDir);
            File.WriteAllText(Path.Combine(sampleDir, "a 1.txt"), "hello ygzip");
            File.WriteAllText(Path.Combine(sampleDir, "b.txt"), "second file");

            // 3.1 info：7z 是否可用
            var (code, output) = Exec(cli!, "info", tmp, o.TimeoutSeconds);
            if (code == 0) Ok($"ygz info 正常（退出码 0）\n{Indent(Tail(output, 6))}");
            else Bad($"ygz info 失败（退出码 {code}）\n{Indent(Tail(output, 12))}");

            // 3.2 shell-compress <dir>
            (code, output) = Exec(cli!, $"shell-compress \"{sampleDir}\"", tmp, o.TimeoutSeconds);
            string? archive = FindArchive(tmp);
            if (code == 0 && archive != null) Ok($"shell-compress 生成压缩包：{archive}");
            else Bad($"shell-compress 失败（退出码 {code}，未发现 .7z）\n{Indent(Tail(output, 12))}");

            if (archive != null)
            {
                // 3.3 shell-extract-here
                string hereDir = Path.Combine(tmp, "here");
                Directory.CreateDirectory(hereDir);
                string herePack = Path.Combine(hereDir, "pack.7z");
                File.Copy(archive, herePack, true);
                (code, output) = Exec(cli!, $"shell-extract-here \"{herePack}\"", hereDir, o.TimeoutSeconds);
                bool hereOk = code == 0 && Directory.EnumerateFiles(hereDir).Any(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
                if (hereOk) Ok("shell-extract-here：解压到压缩包所在目录");
                else Bad($"shell-extract-here 失败（退出码 {code}）\n{Indent(Tail(output, 12))}");

                // 3.4 shell-extract-to-folder
                string folderDir = Path.Combine(tmp, "tofolder");
                Directory.CreateDirectory(folderDir);
                string folderPack = Path.Combine(folderDir, "pack.7z");
                File.Copy(archive, folderPack, true);
                (code, output) = Exec(cli!, $"shell-extract-to-folder \"{folderPack}\"", folderDir, o.TimeoutSeconds);
                bool subCreated = Directory.Exists(folderDir) &&
                                  Directory.EnumerateDirectories(folderDir).Any(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories).Any());
                if (code == 0 && subCreated) Ok("shell-extract-to-folder：解压到同名文件夹");
                else Bad($"shell-extract-to-folder 失败（退出码 {code}）\n{Indent(Tail(output, 12))}");

                // 3.5 shell-add-to <archive> <file>
                File.WriteAllText(Path.Combine(tmp, "extra.txt"), "added by self-test");
                (code, output) = Exec(cli!, $"shell-add-to \"{archive}\" \"{Path.Combine(tmp, "extra.txt")}\"", tmp, o.TimeoutSeconds);
                if (code == 0) Ok("shell-add-to：追加文件进已有压缩包");
                else Bad($"shell-add-to 失败（退出码 {code}）\n{Indent(Tail(output, 12))}");
            }
        }
        finally
        {
            if (!o.KeepTemp)
            {
                try { Directory.Delete(tmp, true); } catch { }
            }
            else
            {
                Console.WriteLine($"临时目录保留在：{tmp}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"结果：通过 {ok} / 失败 {fail} / 跳过 {skip}");
        return fail == 0 ? 0 : 1;
    }

    private static string? FindArchive(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.7z", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }

    private static (int Code, string Output) Exec(string exePath, string args, string workDir, int timeoutSeconds)
    {
        string bat = Path.Combine(workDir, "__ygzsh_step.cmd");
        string log = Path.Combine(workDir, "__ygzsh_step.log");

        string body = "@echo off\r\nchcp 65001>nul\r\n" +
                      $"\"{exePath}\" {args} > \"{log}\" 2>&1\r\n" +
                      "exit /b %ERRORLEVEL%\r\n";
        File.WriteAllText(bat, body, new UTF8Encoding(false));

        var psi = new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
        };

        try
        {
            using var p = Process.Start(psi);
            if (p == null) return (-1, "无法启动 cmd.exe");
            if (!p.WaitForExit(Math.Max(5, timeoutSeconds) * 1000))
            {
                try { p.Kill(true); } catch { }
                return (-2, "超时被终止");
            }

            string text = File.Exists(log) ? File.ReadAllText(log, Encoding.UTF8) : "";
            try { File.Delete(bat); } catch { }
            try { File.Delete(log); } catch { }
            return (p.ExitCode, text);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string Tail(string text, int lines)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(无输出)";
        var arr = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(Environment.NewLine, arr.TakeLast(Math.Min(lines, arr.Length)));
    }

    private static string Indent(string text) =>
        string.Join(Environment.NewLine, text.Split('\n').Select(l => "       " + l.TrimEnd('\r')));
}
