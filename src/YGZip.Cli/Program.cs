using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using YGZip.Core;

namespace YGZip.Cli;

internal static class Program
{
    // ── 控制台窗口开关（只有 shell-* / gui-add 这类资源管理器后台调用才用）──────────
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>把本进程的控制台窗口藏起来（SW_HIDE），右键菜单调用时不再闪黑框。</summary>
    private static void HideConsoleIfBackground(string[] args)
    {
        if (args.Length == 0) return;
        var cmd = args[0];
        if (!cmd.StartsWith("shell-", StringComparison.OrdinalIgnoreCase) &&
            !cmd.Equals("gui-add", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var h = GetConsoleWindow();
            if (h != IntPtr.Zero) ShowWindow(h, 0);
        }
        catch { /* 没有控制台（被重定向等）就算了 */ }
    }

    // ── 撞名询问框（Win32 MessageBox，不依赖界面版）─────────────────────────────
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    /// <summary>
    /// 命令行在解压前发现同名的文件/文件夹时问一句。
    /// 是 = 覆盖旧文件；否 = 保留两者（新文件改名）；取消 = 不折腾了（不执行解压）。
    /// 返回 null 表示用户取消。
    /// </summary>
    private static async Task<OverwriteMode?> AskShellConflictAsync(IArchiveEngine engine, string archive, string dest, CancellationToken ct)
    {
        IReadOnlyList<string> conflicts;
        try { conflicts = await ArchiveService.FindExtractConflictsAsync(engine, archive, dest, null, ct); }
        catch { return OverwriteMode.Skip; }
        if (conflicts.Count == 0) return OverwriteMode.Skip;

        var sb = new StringBuilder();
        sb.AppendLine($"检测到 {conflicts.Count} 个同名文件 / 文件夹：");
        foreach (var c in conflicts.Take(8)) sb.AppendLine("    " + c);
        if (conflicts.Count > 8) sb.AppendLine($"    ……还有 {conflicts.Count - 8} 个");
        sb.AppendLine();
        sb.AppendLine("要解压到：");
        sb.AppendLine(dest);
        sb.AppendLine();
        sb.AppendLine("点「是」：覆盖旧文件（旧文件被替换）");
        sb.AppendLine("点「否」：保留两者（新解出来的同名文件自动改名）");
        sb.AppendLine("点「取消」：不折腾了，什么都不解");

        const uint MB_YESNOCANCEL = 0x3, MB_ICONQUESTION = 0x20, MB_TOPMOST = 0x40000, MB_SETFOREGROUND = 0x10000;
        int r = MessageBoxW(IntPtr.Zero, sb.ToString(), "YGZip · 检测到同名文件",
            MB_YESNOCANCEL | MB_ICONQUESTION | MB_TOPMOST | MB_SETFOREGROUND);
        return r switch
        {
            6 => OverwriteMode.Overwrite, // IDYES
            7 => OverwriteMode.Rename,    // IDNO
            _ => null                     // IDCANCEL / 关窗口
        };
    }

    private static async Task<int> Main(string[] args)
    {
        HideConsoleIfBackground(args);
        try { Console.OutputEncoding = Encoding.UTF8; }
        catch { /* 老控制台不支持时保持原编码 */ }

        var parsed = CliParser.Parse(args);
        if (!string.IsNullOrEmpty(parsed.Error))
        {
            Console.Error.WriteLine("ERROR: " + parsed.Error);
            HelpText.PrintShortUsage();
            return 7;
        }
        var o = parsed.Options!;

        if (o.Help || o.Command == "help")
        {
            HelpText.Print();
            return 0;
        }
        if (!string.IsNullOrWhiteSpace(o.Cwd))
        {
            try { Directory.SetCurrentDirectory(o.Cwd); }
            catch (Exception ex) { Console.Error.WriteLine("ERROR: 无法切换工作目录：" + ex.Message); return 2; }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var ui = new Ui(o);
        var engine = ArchiveService.CreateDefault();

        try
        {
            return o.Command switch
            {
                "a" or "compress" => await Commands.RunCompressAsync(o, engine, ui, cts.Token),
                "x" or "extract" => await Commands.RunExtractAsync(o, engine, ui, cts.Token),
                "e" => await Commands.RunExtractFlatAsync(o, ui, cts.Token),
                "l" or "list" => await Commands.RunListAsync(o, engine, ui, cts.Token),
                "t" or "test" => await Commands.RunTestAsync(o, engine, ui, cts.Token),
                "d" or "delete" => await Commands.RunDeleteAsync(o, ui, cts.Token),
                "info" => Commands.RunInfo(o, ui),
                "shell-compress" => await ShellCompress(o, engine, ui, cts.Token),
                "shell-extract-here" => await ShellExtractHere(o, engine, ui, cts.Token),
                "shell-extract-to-folder" => await ShellExtractToFolder(o, engine, ui, cts.Token),
                "shell-extract-multi" => await ShellExtractMulti(o, engine, ui, cts.Token),
                "shell-add-to" => await ShellAddTo(o, engine, ui, cts.Token),
                "gui-add" => GuiAdd(o, ui),
                _ => Unknown(o.Command)
            };
        }
        catch (OperationCanceledException)
        {
            ui.Error("用户中断");
            return 255;
        }
        catch (CliException ex)
        {
            ui.Error(ex.Message, ex.Detail, ex.Code);
            return ex.Code;
        }
        catch (ArgumentException ex) { ui.Error(ex.Message); return 2; }
        catch (FileNotFoundException ex) { ui.Error(ex.Message); return 2; }
        catch (ArchiveException ex) { ui.Error(ex.Message, ex.Output); return 2; }
        catch (OutOfMemoryException) { ui.Error("内存不足"); return 8; }
        catch (Exception ex) { ui.Error(ex.Message, ex.ToString()); return 2; }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"ERROR: 未知命令：{command}");
        HelpText.PrintShortUsage();
        return 7;
    }

    private static void ShellLog(string verb, string args, Exception ex)
    {
        try { File.AppendAllText(AppPaths.LogFile("shell.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {verb} {args}\n  {ex.GetType().Name}: {ex.Message}\n"); }
        catch { }
    }

    private static string[] ShellPaths(CliOptions o)
    {
        if (o.Positionals.Count == 0) throw new CliException(7, $"{o.Command} 缺少路径参数");
        return o.Positionals.Select(Path.GetFullPath).ToArray();
    }

    private static async Task<int> ShellCompress(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        var paths = ShellPaths(o);
        try
        {
            var archive = PathUtil.UniquePath(ArchiveService.SuggestArchivePath(paths, "7z"));
            await engine.CompressAsync(paths, archive, ArchiveService.DefaultsFor("7z"), null, ct);
            ui.Result(archive);
            return 0;
        }
        catch (Exception ex) { ShellLog(o.Command, string.Join(" ", paths), ex); ui.Error(ex.Message); return 2; }
    }

    private static async Task<int> ShellExtractHere(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        var path = ShellPaths(o)[0];
        try
        {
            var opt = ArchiveService.DefaultsForExtract(path, Path.GetDirectoryName(path));
            var mode = await AskShellConflictAsync(engine, path, opt.DestinationDirectory, ct);
            if (mode == null) { ui.Result("已取消"); return 0; }
            opt.Overwrite = mode.Value;
            await engine.ExtractAsync(path, opt, null, ct);
            ui.Result(opt.DestinationDirectory);
            return 0;
        }
        catch (Exception ex) { ShellLog(o.Command, path, ex); ui.Error(ex.Message); return 2; }
    }

    private static async Task<int> ShellExtractToFolder(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        var path = ShellPaths(o)[0];
        try
        {
            var opt = ArchiveService.DefaultsForExtract(path);
            var mode = await AskShellConflictAsync(engine, path, opt.DestinationDirectory, ct);
            if (mode == null) { ui.Result("已取消"); return 0; }
            opt.Overwrite = mode.Value;
            await engine.ExtractAsync(path, opt, null, ct);
            ui.Result(opt.DestinationDirectory);
            return 0;
        }
        catch (Exception ex) { ShellLog(o.Command, path, ex); ui.Error(ex.Message); return 2; }
    }

    private static async Task<int> ShellExtractMulti(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        foreach (var path in ShellPaths(o))
        {
            int rc = await ShellExtractToFolder(o, engine, ui, ct);
            if (rc != 0) return rc;
        }
        return 0;
    }

    /// <summary>7z 的 a 语义：Core 没有原地追加，这里先解到临时目录再重建。</summary>
    private static async Task<int> ShellAddTo(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        var paths = ShellPaths(o);
        var archive = paths[0];
        try
        {
            if (!File.Exists(archive)) throw new FileNotFoundException("压缩包不存在：" + archive);
            string temp = Path.Combine(Path.GetTempPath(), "ygz-addto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var opt = ArchiveService.DefaultsForExtract(archive, temp);
                opt.Overwrite = OverwriteMode.Overwrite;
                await engine.ExtractAsync(archive, opt, null, ct);
                var sources = Directory.EnumerateFileSystemEntries(temp).Concat(paths.Skip(1)).ToArray();
                var copt = ArchiveService.DefaultsFor(ArchiveService.GuessFormat(archive));
                copt.Format = ArchiveService.GuessFormat(archive);
                await engine.CompressAsync(sources, archive, copt, null, ct);
                ui.Result(archive);
                return 0;
            }
            finally { try { Directory.Delete(temp, true); } catch { } }
        }
        catch (Exception ex) { ShellLog(o.Command, string.Join(" ", paths), ex); ui.Error(ex.Message); return 2; }
    }

    private static int GuiAdd(CliOptions o, Ui ui)
    {
        if (o.Positionals.Count == 0) throw new CliException(7, "gui-add 需要压缩包路径");
        string dir = AppPaths.BaseDirectory;
        foreach (var name in new[] { "ygz-lite.exe", "ygz-std.exe", "ygz-pro.exe", "YGZip.Lite.exe", "YGZip.Std.exe", "YGZip.Pro.exe" })
        {
            string candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(candidate)
                {
                    UseShellExecute = true,
                    Arguments = "\"" + Path.GetFullPath(o.Positionals[0]) + "\""
                });
                return 0;
            }
        }
        ui.Error("未找到图形界面可执行文件，无法添加到压缩包");
        return 2;
    }
}
