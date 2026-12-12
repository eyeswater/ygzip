using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using YGZip.Core;

internal static class Program
{
    private static int _fail;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var root = Path.Combine(Path.GetTempPath(), "ygz-smoke-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(root);

        var src = Path.Combine(root, "src");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(Path.Combine(src, "子目录"));
        File.WriteAllText(Path.Combine(src, "中文 文件名.txt"), "hello 中文内容 YGZip");
        File.WriteAllText(Path.Combine(src, "子目录", "big.bin"), new string('x', 200_000));

        Console.WriteLine($"7z = {EngineLocator.FindSevenZip()}");
        var engine = ArchiveService.CreateDefault();
        Console.WriteLine($"engine = {engine.Name}");

        foreach (var format in new[] { "7z", "zip", "tar", "tgz" })
        {
            var archive = Path.Combine(root, "test." + format);
            try
            {
                var opts = ArchiveService.DefaultsFor(format);
                var sw = Stopwatch.StartNew();
                await engine.CompressAsync(new[] { src }, archive, opts, null);
                sw.Stop();
                var size = new FileInfo(archive).Length;
                Console.WriteLine($"[{format}] 压缩 OK {sw.ElapsedMilliseconds}ms {size} bytes");

                var info = await engine.ListAsync(archive);
                Console.WriteLine($"[{format}] 列表 格式={info.Format} 条目={info.Entries.Count} " +
                                  string.Join(" | ", info.Entries.Take(4).Select(e => $"{e.Path}({e.Size})")));

                var test = await engine.TestAsync(archive);
                Console.WriteLine($"[{format}] 测试 ok={test.Ok} {test.ElapsedMilliseconds}ms");

                var outDir = Path.Combine(root, "out-" + format);
                var ex = ArchiveService.DefaultsForExtract(archive, outDir);
                await engine.ExtractAsync(archive, ex, null);

                var f1 = Path.Combine(outDir, "src", "中文 文件名.txt");
                var f2 = Path.Combine(outDir, "src", "子目录", "big.bin");
                if (format == "7z" || format == "zip")
                {
                    Check(File.Exists(f1), $"{format}: 中文文件名还原存在");
                    Check(File.Exists(f2), $"{format}: 子目录文件还原存在");
                }
                else
                {
                    Check(Directory.Exists(outDir), $"{format}: 解压出内容");
                    Console.WriteLine($"[{format}] 解压产物: " + string.Join(", ", Directory.GetFileSystemEntries(outDir).Select(Path.GetFileName)));
                }
            }
            catch (Exception ex)
            {
                _fail++;
                Console.WriteLine($"[{format}] 失败: {ex.GetType().Name}: {ex.Message}");
                if (ex is ArchiveException ae) Console.WriteLine("  raw: " + ae.Output.Substring(0, Math.Min(1200, ae.Output.Length)));
            }
        }

        // 单文件格式 gz / bz2 / xz
        foreach (var format in new[] { "gz", "bz2", "xz" })
        {
            try
            {
                var single = Path.Combine(src, "中文 文件名.txt");
                var archive = Path.Combine(root, "single.txt." + format);
                var opts = ArchiveService.DefaultsFor(format);
                await engine.CompressAsync(new[] { single }, archive, opts, null);
                Console.WriteLine($"[{format}] 压缩 OK {new FileInfo(archive).Length} bytes");
                var outDir = Path.Combine(root, "out-single-" + format);
                PathUtil.EnsureDirectory(outDir);
                await engine.ExtractAsync(archive, ArchiveService.DefaultsForExtract(archive, outDir), null);
                Check(Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Length > 0, $"{format}: 解压出文件");
            }
            catch (Exception ex)
            {
                _fail++;
                Console.WriteLine($"[{format}] 失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 加密 7z + 错误口令
        try
        {
            var enc = Path.Combine(root, "enc.7z");
            var opts = ArchiveService.DefaultsFor("7z");
            opts.Password = "s3cret";
            opts.EncryptHeaders = true;
            await engine.CompressAsync(new[] { src }, enc, opts, null);
            var info = await engine.ListAsync(enc, "s3cret");
            Check(info.Entries.Count > 0, "加密包用正确口令可列出");
            var wrongPwdFailed = false;
            try { await engine.ListAsync(enc, "wrong"); } catch (ArchiveException) { wrongPwdFailed = true; }
            Check(wrongPwdFailed, "加密包头用错误口令报错");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("加密测试失败: " + ex.Message);
        }

        // 进度回调
        try
        {
            var counter = 0;
            var prog = new Progress<ProgressInfo>(p => { counter++; });
            var archive = Path.Combine(root, "prog.7z");
            await engine.CompressAsync(new[] { src }, archive, ArchiveService.DefaultsFor("7z"), prog);
            Console.WriteLine($"进度回调次数 = {counter}");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("进度测试失败: " + ex.Message);
        }

        Console.WriteLine(_fail == 0 ? "SMOKE: PASS" : $"SMOKE: FAIL ({_fail})");
        return _fail;
    }

    private static void Check(bool cond, string what)
    {
        if (!cond) _fail++;
        Console.WriteLine((cond ? "  OK   " : "  FAIL ") + what);
    }
}
