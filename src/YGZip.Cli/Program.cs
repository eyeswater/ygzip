using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using YGZip.Core;

namespace YGZip.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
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
            opt.Overwrite = OverwriteMode.Skip;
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
            opt.Overwrite = OverwriteMode.Skip;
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
