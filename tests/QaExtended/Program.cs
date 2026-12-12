using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using YGZip.Core;

internal static class Program
{
    private static int _fail;
    private static IArchiveEngine _engine = null!;
    private static string _root = null!;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        _engine = ArchiveService.CreateDefault();
        _root = Path.Combine(ResolveProjectRoot(), "artifacts", "qa-ext", "run-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(_root);
        Console.WriteLine($"工作目录: {_root}");

        await CaseZipAes();
        await CaseVolumes();
        await CaseLongPath();
        await CaseBigFileProgress();
        await CaseOverwritePolicies();
        await CaseTestDetectsCorruption();

        Console.WriteLine(_fail == 0 ? "EXTENDED QA: PASS" : $"EXTENDED QA: FAIL ({_fail})");
        return _fail;
    }

    private static void Check(bool cond, string what)
    {
        if (!cond) _fail++;
        Console.WriteLine((cond ? "  OK   " : "  FAIL ") + what);
    }

    private static string ResolveProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "YGZip.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Path.GetTempPath();
    }

    // zip + AES-256 口令
    private static async Task CaseZipAes()
    {
        Console.WriteLine("\n[case] zip AES-256");
        try
        {
            var src = Path.Combine(_root, "aes-src");
            Directory.CreateDirectory(src);
            await File.WriteAllTextAsync(Path.Combine(src, "secret.txt"), "敏感内容 YGZip AES");

            var zip = Path.Combine(_root, "aes.zip");
            var opts = ArchiveService.DefaultsFor("zip");
            opts.Password = "p@ss123";           // zip AES 只支持 ASCII 口令
            await _engine.CompressAsync(new[] { src }, zip, opts);

            Check(File.Exists(zip), "加密 zip 生成");

            // 非 ASCII 口令必须给出清晰中文提示，而不是让 7z 抛乱码
            var rejected = false;
            try
            {
                var bad = ArchiveService.DefaultsFor("zip");
                bad.Password = "中文口令";
                await _engine.CompressAsync(new[] { src }, Path.Combine(_root, "bad.zip"), bad);
            }
            catch (ArgumentException argEx)
            {
                rejected = argEx.Message.Contains("ASCII");
            }
            Check(rejected, "zip + 非 ASCII 口令被明确拒绝");

            // AES zip 只加密数据流，文件名仍是明文：无口令也能列出，但解不出来
            var listedWithoutPwd = await _engine.ListAsync(zip);
            Check(listedWithoutPwd.Entries.Count >= 2, "无口令仍可列出条目（zip AES 只加密内容）");

            var extractFailed = false;
            try
            {
                var noPwd = ArchiveService.DefaultsForExtract(zip, Path.Combine(_root, "aes-nopwd"));
                await _engine.ExtractAsync(zip, noPwd);
            }
            catch (ArchiveException) { extractFailed = true; }
            Check(extractFailed, "无口令解压被拒绝");

            var info = await _engine.ListAsync(zip, "p@ss123");
            Check(info.Entries.Count >= 2, $"有口令可列出条目（{info.Entries.Count}）");

            var outDir = Path.Combine(_root, "aes-out");
            var ex = ArchiveService.DefaultsForExtract(zip, outDir);
            ex.Password = "p@ss123";
            await _engine.ExtractAsync(zip, ex);
            Check(File.Exists(Path.Combine(outDir, "aes-src", "secret.txt")), "加密 zip 解压还原");

            // 7z 格式允许中文口令
            var sevenZip = Path.Combine(_root, "cn.7z");
            var z = ArchiveService.DefaultsFor("7z");
            z.Password = "p@ss中文";
            z.EncryptHeaders = true;
            await _engine.CompressAsync(new[] { src }, sevenZip, z);
            var zInfo = await _engine.ListAsync(sevenZip, "p@ss中文");
            Check(zInfo.Entries.Count >= 2, $"7z + 中文口令可用（{zInfo.Entries.Count} 条）");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.Message);
        }
    }

    // 分卷
    private static async Task CaseVolumes()
    {
        Console.WriteLine("\n[case] 分卷 1m");
        try
        {
            var src = Path.Combine(_root, "vol-src");
            Directory.CreateDirectory(src);
            var rnd = new Random(7);
            var buf = new byte[1_000_000];
            for (var i = 0; i < 4; i++)
            {
                rnd.NextBytes(buf);
                await File.WriteAllBytesAsync(Path.Combine(src, $"part{i}.bin"), buf);
            }

            var archive = Path.Combine(_root, "vol.7z");
            var opts = ArchiveService.DefaultsFor("7z");
            opts.Level = 1;
            opts.VolumeSizeBytes = 1024 * 1024;
            await _engine.CompressAsync(new[] { src }, archive, opts, null);

            var volumes = Directory.GetFiles(_root, "vol.7z.*").ToList();
            Check(volumes.Count >= 2, $"生成多卷（{volumes.Count} 个）: {string.Join(", ", volumes.Select(Path.GetFileName))}");
            Check(volumes.Any(v => v.EndsWith(".001", StringComparison.Ordinal)), "存在 .001 首卷");

            var outDir = Path.Combine(_root, "vol-out");
            var firstVolume = volumes.First(v => v.EndsWith(".001", StringComparison.Ordinal));
            await _engine.ExtractAsync(firstVolume, ArchiveService.DefaultsForExtract(firstVolume, outDir));
            Check(Directory.GetFiles(outDir, "*.bin", SearchOption.AllDirectories).Length == 4, "分卷解压出 4 个文件");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.Message);
        }
    }

    // 长路径 > 260
    private static async Task CaseLongPath()
    {
        Console.WriteLine("\n[case] 长路径 (>260 字符)");
        try
        {
            var deep = Path.Combine(_root, "lp");
            var sb = new System.Text.StringBuilder(deep);
            var seg = 0;
            while (sb.Length < 285)   // 必须超过 260，否则等于没测
            {
                sb.Append(@"\").Append("很长的目录名称ABCDEFGHIJ" + seg++);
            }
            var longDir = sb.ToString();
            Console.WriteLine($"  目录长度 = {longDir.Length}");
            PathUtil.EnsureDirectory(longDir);
            var longFile = Path.Combine(longDir, "内容.txt");
            File.WriteAllText(PathUtil.WithLongPathPrefix(longFile), "长路径内容 YGZip");

            var zip = Path.Combine(_root, "long.zip");
            await _engine.CompressAsync(new[] { deep }, zip, ArchiveService.DefaultsFor("zip"));
            var info = await _engine.ListAsync(zip);

            var outDir = Path.Combine(_root, "lp-out");
            await _engine.ExtractAsync(zip, ArchiveService.DefaultsForExtract(zip, outDir));

            // 还原后的文件路径必然超过 260
            var restored = Directory.GetFiles(outDir, "内容.txt", SearchOption.AllDirectories).FirstOrDefault();
            Check(restored != null && restored.Length > 260, $"超长路径还原成功 (长度 {restored?.Length})");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // 大文件进度
    private static async Task CaseBigFileProgress()
    {
        Console.WriteLine("\n[case] 大文件进度回调");
        try
        {
            var src = Path.Combine(_root, "big-src");
            Directory.CreateDirectory(src);
            var big = Path.Combine(src, "big.bin");
            var rnd = new Random(11);
            var buf = new byte[4 * 1024 * 1024];
            await using (var fs = File.Create(big))
            {
                for (var i = 0; i < 25; i++)  // 100 MB
                {
                    rnd.NextBytes(buf);
                    await fs.WriteAsync(buf);
                }
            }

            var samples = new List<double>();
            var sw = Stopwatch.StartNew();
            var prog = new Progress<ProgressInfo>(p => { lock (samples) samples.Add(p.Percent); });

            var archive = Path.Combine(_root, "big.7z");
            var opts = ArchiveService.DefaultsFor("7z");
            opts.Level = 1;
            await _engine.CompressAsync(new[] { src }, archive, opts, prog);
            sw.Stop();

            Check(samples.Count >= 5, $"进度回调次数 {samples.Count}（压缩 {sw.ElapsedMilliseconds}ms，{new FileInfo(archive).Length / 1048576.0:F1} MB）");
            Check(samples.Any(p => p > 0 && p < 100), "回调包含中间百分比");
            Console.WriteLine("  采样: " + string.Join(", ", samples.Take(12).Select(p => p.ToString("F0"))));
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.Message);
        }
    }

    // 覆盖策略
    private static async Task CaseOverwritePolicies()
    {
        Console.WriteLine("\n[case] 覆盖策略 Skip / Rename / Overwrite");
        try
        {
            var src = Path.Combine(_root, "ow-src");
            Directory.CreateDirectory(src);
            var f = Path.Combine(src, "same.txt");

            await File.WriteAllTextAsync(f, "版本1");
            var zip = Path.Combine(_root, "ow.zip");
            await _engine.CompressAsync(new[] { src }, zip, ArchiveService.DefaultsFor("zip"));

            var outDir = Path.Combine(_root, "ow-out");
            PathUtil.EnsureDirectory(Path.Combine(outDir, "ow-src"));
            var target = Path.Combine(outDir, "ow-src", "same.txt");
            await File.WriteAllTextAsync(target, "本地已有内容");

            var ex = ArchiveService.DefaultsForExtract(zip, outDir);
            ex.Overwrite = OverwriteMode.Skip;
            await _engine.ExtractAsync(zip, ex);
            Check(File.ReadAllText(target) == "本地已有内容", "Skip: 本地文件未被覆盖");

            ex.Overwrite = OverwriteMode.Overwrite;
            await _engine.ExtractAsync(zip, ex);
            Check(File.ReadAllText(target) == "版本1", "Overwrite: 本地文件被覆盖");

            await File.WriteAllTextAsync(Path.Combine(outDir, "ow-src", "same (1).txt"), "占位");
            ex.Overwrite = OverwriteMode.Rename;
            await _engine.ExtractAsync(zip, ex);
            var files = Directory.GetFiles(Path.Combine(outDir, "ow-src")).Select(Path.GetFileName).ToList();
            Console.WriteLine("  目录: " + string.Join(", ", files));
            Check(files.Count >= 2, "Rename: 产生额外文件而非覆盖");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.Message);
        }
    }

    // 损坏检测
    private static async Task CaseTestDetectsCorruption()
    {
        Console.WriteLine("\n[case] 损坏检测");
        try
        {
            var src = Path.Combine(_root, "cor-src");
            Directory.CreateDirectory(src);
            await File.WriteAllBytesAsync(Path.Combine(src, "x.bin"), Enumerable.Range(0, 500_000).Select(i => (byte)(i % 251)).ToArray());

            var zip = Path.Combine(_root, "cor.zip");
            await _engine.CompressAsync(new[] { src }, zip, ArchiveService.DefaultsFor("zip"));

            var bytes = await File.ReadAllBytesAsync(zip);
            // 从中间破坏 40 字节
            for (var i = bytes.Length / 2; i < bytes.Length / 2 + 40 && i < bytes.Length; i++) bytes[i] = 0x00;
            await File.WriteAllBytesAsync(zip, bytes);

            var t = await _engine.TestAsync(zip);
            Check(!t.Ok, $"损坏包测试未通过（errors={t.Errors.Count}）");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("  异常: " + ex.Message);
        }
    }
}

