using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using YGZip.Core;

/// <summary>
/// 核心引擎回归测试：只用内置引擎，不依赖 7z.exe。
/// 每一条都对应一个曾经真实存在的缺陷，改坏了会立刻红。
/// </summary>
internal static class Program
{
    private static int _fail;
    private static int _pass;
    private static string _root = null!;
    private static readonly IArchiveEngine Engine = ArchiveService.CreateDefault();

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        _root = Path.Combine(ResolveProjectRoot(), "artifacts", "qacore");
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        Directory.CreateDirectory(_root);
        Console.WriteLine($"工作目录: {_root}\n");

        await CaseZipEntryNamesUseForwardSlash();
        await CaseEmptyDirectoryKept();
        await CaseTarLongNameWrite();
        await CaseTarLongNameRead();
        CaseRgcBogusLength();
        await CasePasswordNotSilentlyDropped();
        await CaseRgcCrcIntegrity();        CaseCapabilitiesWithoutSevenZip();
        CaseUncPrefix();
        await CaseGzipReportsSize();
        await CaseZipCrcOnTest();
        await CaseZipCrcOnExtract();
        await CaseTarChecksum();
        await CaseExtractConflictDetection();

        Console.WriteLine();
        Console.WriteLine(_fail == 0
            ? $"CORE QA: PASS（{_pass} 项）"
            : $"CORE QA: FAIL（{_fail} 失败 / {_pass} 通过）");
        return _fail;
    }

    private static void Check(bool ok, string what)
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine((ok ? "  OK   " : "  FAIL ") + what);
    }

    private static string ResolveProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "YGZip.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Path.GetTempPath();
    }

    // ────────────────────────────── 用例 ──────────────────────────────

    /// <summary>
    /// zip 条目名必须是正斜杠（APPNOTE 4.4.17.1）。
    /// 老代码把 Path.GetRelativePath 的反斜杠原样写进去，7-Zip 看到的是"名字里带反斜杠"。
    /// </summary>
    private static async Task CaseZipEntryNamesUseForwardSlash()
    {
        Console.WriteLine("[case] zip 条目名用正斜杠");
        try
        {
            var src = Path.Combine(_root, "name-src");
            Directory.CreateDirectory(Path.Combine(src, "子目录"));
            await File.WriteAllTextAsync(Path.Combine(src, "子目录", "文件.txt"), "内容");

            var zip = Path.Combine(_root, "names.zip");
            await Engine.CompressAsync(new[] { src }, zip, ArchiveService.DefaultsFor("zip"));

            using var archive = ZipFile.OpenRead(zip);
            var names = archive.Entries.Select(e => e.FullName).ToList();
            Check(names.Any(n => n.Contains("子目录/文件.txt")), "条目名含正斜杠路径：" + string.Join(" | ", names));
            Check(names.All(n => !n.Contains('\\')), "没有任何条目名带反斜杠");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 空目录要能进包、也能还原。
    /// 老实现只 EnumerateFiles，空目录根本不会成为条目，解出来目录就没了。
    /// </summary>
    private static async Task CaseEmptyDirectoryKept()
    {
        Console.WriteLine("\n[case] 空目录保留（zip / tar）");
        try
        {
            var src = Path.Combine(_root, "empty-src");
            Directory.CreateDirectory(Path.Combine(src, "一层", "空目录"));
            await File.WriteAllTextAsync(Path.Combine(src, "一层", "有.txt"), "x");

            foreach (var (format, ext) in new[] { ("zip", "zip"), ("tar", "tar"), ("tgz", "tgz") })
            {
                var archivePath = Path.Combine(_root, "empty." + ext);
                await Engine.CompressAsync(new[] { src }, archivePath, ArchiveService.DefaultsFor(format));

                var info = await Engine.ListAsync(archivePath);
                var hasEmptyDir = info.Entries.Any(e => e.IsDirectory && e.Path.TrimEnd('/').EndsWith("空目录", StringComparison.Ordinal));
                Check(hasEmptyDir, $"{format}: 包里有「空目录」条目");

                var outDir = Path.Combine(_root, "empty-out-" + format);
                await Engine.ExtractAsync(archivePath, ArchiveService.DefaultsForExtract(archivePath, outDir));
                Check(Directory.Exists(Path.Combine(outDir, "empty-src", "一层", "空目录")),
                    $"{format}: 解压后「空目录」存在");
            }
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 超过 100 字节的路径要能原样写进 tar（GNU LongLink）。
    /// 老实现直接截断到 100 字节，中文路径 33 个字就被砍，包"能解开但名字是错的"。
    /// </summary>
    private static async Task CaseTarLongNameWrite()
    {
        Console.WriteLine("\n[case] tar 长路径（> 100 字节）写入");
        try
        {
            var src = Path.Combine(_root, "long-src");
            Directory.CreateDirectory(src);
            var longName = string.Concat(Enumerable.Repeat("很长的中文文件名", 10)) + ".txt";
            await File.WriteAllTextAsync(Path.Combine(src, longName), "长名字内容");

            var expectBytes = Encoding.UTF8.GetByteCount("long-src/" + longName);
            Check(expectBytes > 100, $"构造的路径 {expectBytes} 字节 > 100（前提成立）");

            var tar = Path.Combine(_root, "long.tar");
            await Engine.CompressAsync(new[] { src }, tar, ArchiveService.DefaultsFor("tar"));

            var info = await Engine.ListAsync(tar);
            var listed = info.Entries.FirstOrDefault(e => !e.IsDirectory && e.Path.EndsWith(".txt", StringComparison.Ordinal));
            Check(listed != null && listed.Path == "long-src/" + longName,
                "本引擎读回的名字与原始一致" + (listed == null ? "（没找到条目）" : ""));

            var outDir = Path.Combine(_root, "long-out");
            await Engine.ExtractAsync(tar, ArchiveService.DefaultsForExtract(tar, outDir));
            Check(File.Exists(Path.Combine(outDir, "long-src", longName)), "解压还原出完整文件名");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 别人（Python tarfile / GNU tar）生成的 LongLink 包，本引擎要读得懂。
    /// 老实现只读 name[0..100]，也不认 prefix，读外部包会得到被截断的名字。
    /// </summary>
    private static async Task CaseTarLongNameRead()
    {
        Console.WriteLine("\n[case] 读取外部生成的长路径 tar（GNU LongLink）");
        try
        {
            var external = Environment.GetEnvironmentVariable("QACORE_EXTERNAL_TAR");
            if (string.IsNullOrEmpty(external) || !File.Exists(external))
            {
                Console.WriteLine("  SKIP  未提供 QACORE_EXTERNAL_TAR（由 tests/qacore_prep.py 生成）");
                return;
            }
            var expected = File.ReadAllText(external + ".expect", Encoding.UTF8).Trim();

            var info = await Engine.ListAsync(external);
            var listed = info.Entries.FirstOrDefault(e => !e.IsDirectory);
            Check(listed != null && listed.Path == expected,
                $"外部包条目名一致（期望 {expected.Length} 字符 / 实际 {listed?.Path.Length ?? 0} 字符）");

            var outDir = Path.Combine(_root, "ext-tar-out");
            await Engine.ExtractAsync(external, ArchiveService.DefaultsForExtract(external, outDir));
            var target = Path.Combine(outDir, expected.Replace('/', Path.DirectorySeparatorChar));
            Check(File.Exists(target), "外部长路径包解压还原成功");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 伪造的 .rgc：包头声明 2GB 原长。必须抛 InvalidDataException，而不是把进程 OOM 掉。
    /// </summary>
    private static void CaseRgcBogusLength()
    {
        Console.WriteLine("\n[case] 畸形 .rgc 的原长上限");
        try
        {
            var path = Path.Combine(_root, "bogus.rgc");
            var bytes = new byte[16];
            Encoding.ASCII.GetBytes("YGRG").CopyTo(bytes, 0);
            bytes[4] = 1;
            BitConverter.GetBytes(0x7FFFFFF0).CopyTo(bytes, 8);   // 声称 2 GB
            File.WriteAllBytes(path, bytes);

            var threw = false;
            string message = "";
            try { RgcCodec.Decompress(bytes.AsSpan(8)); }
            catch (InvalidDataException ex) { threw = true; message = ex.Message; }
            catch (OutOfMemoryException) { threw = false; message = "OutOfMemory（正是要避免的）"; }
            Check(threw, "拒绝超长声明：" + message);

            // 顺带确认整条解压链路也是"报错"而不是"崩"
            var viaEngine = false;
            try
            {
                Engine.ExtractAsync(path, ArchiveService.DefaultsForExtract(path, Path.Combine(_root, "rgc-out")))
                    .GetAwaiter().GetResult();
            }
            catch (InvalidDataException) { viaEngine = true; }
            Check(viaEngine, "ExtractAsync 也抛 InvalidDataException");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// .rgc 必须能验出"解出来对不对"，而不只是"能不能解"。
    /// RGC 是纯熵编码，没有校验位；v2 容器加了原数据 CRC32，v1 老包仍然要能读。
    /// </summary>
    private static async Task CaseRgcCrcIntegrity()
    {
        Console.WriteLine("\n[case] .rgc v2 内容校验 / v1 向后兼容");
        try
        {
            var src = Path.Combine(_root, "rgc-src.bin");
            var payload = Enumerable.Range(0, 60000).Select(i => (byte)(i % 97)).ToArray();
            await File.WriteAllBytesAsync(src, payload);

            var rgc = Path.Combine(_root, "crc.rgc");
            await Engine.CompressAsync(new[] { src }, rgc, ArchiveService.DefaultsFor("rgc"));

            var header = new byte[12];
            using (var fs = File.OpenRead(rgc)) fs.Read(header, 0, 12);
            Check(header[4] == 2, $"容器版本 = {header[4]}（期望 2，带 CRC）");
            Check((await Engine.TestAsync(rgc)).Ok, "正常包测试通过");

            // 改坏 payload 中间一个字节：RGC 仍能解出一堆东西，只有 CRC 能发现
            var bytes = File.ReadAllBytes(rgc);
            bytes[12 + (bytes.Length - 12) / 2] ^= 0x5A;
            File.WriteAllBytes(rgc, bytes);

            var broken = await Engine.TestAsync(rgc);
            Check(!broken.Ok, "改坏一个字节后测试失败：" + string.Join(" / ", broken.Errors));
            Check(broken.Errors.Any(e => e.Contains("校验", StringComparison.OrdinalIgnoreCase)), "错误信息点名校验失败");

            var threw = false;
            try { await Engine.ExtractAsync(rgc, ArchiveService.DefaultsForExtract(rgc, Path.Combine(_root, "rgc-bad"))); }
            catch (ArchiveException) { threw = true; }
            Check(threw, "解压拒绝写出损坏数据");

            // v1 老容器（无 CRC）仍要能读
            var encoded = RgcCodec.Compress(payload);
            var v1File = new byte[8 + encoded.Length];
            Encoding.ASCII.GetBytes("YGRG").CopyTo(v1File, 0);
            v1File[4] = 1;
            Buffer.BlockCopy(encoded, 0, v1File, 8, encoded.Length);
            var v1Path = Path.Combine(_root, "legacy-v1.rgc");
            File.WriteAllBytes(v1Path, v1File);

            var v1Result = await Engine.TestAsync(v1Path);
            Check(v1Result.Ok, "v1 老容器仍可读（无校验，只验可解）");
            Check(v1Result.Errors.Any(e => e.Contains("v1", StringComparison.OrdinalIgnoreCase)),
                "并明确提示「这是 v1，没有内建校验」");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 口令不能被静默吞掉。
    /// 内置引擎没有加密实现，但路由以前把 zip 交给它，于是"设了口令"压出来的是明文包 ——
    /// 用户以为加密了，实际是裸的。现在要么走 7z，要么明确拒绝。
    /// </summary>
    private static async Task CasePasswordNotSilentlyDropped()
    {
        Console.WriteLine("\n[case] 口令不能被静默丢弃");
        try
        {
            var src = Path.Combine(_root, "pwd-src");
            Directory.CreateDirectory(src);
            await File.WriteAllTextAsync(Path.Combine(src, "secret.txt"), "明文不该这样落盘");

            // 没有 7z 后端时，加密 zip 必须直接拒绝，而不是产出明文包
            var router = new EngineRouter(Path.Combine(_root, "没有这个目录", "7z.exe"));
            var options = ArchiveService.DefaultsFor("zip");
            options.Password = "p@ss123";

            var rejected = false;
            string message = "";
            try
            {
                await router.CompressAsync(new[] { src }, Path.Combine(_root, "should-not-exist.zip"), options);
            }
            catch (ArchiveException ex) { rejected = true; message = ex.Message; }
            Check(rejected, "无 7z 时加密 zip 被拒绝：" + message);
            Check(!File.Exists(Path.Combine(_root, "should-not-exist.zip")), "没有留下明文包" );

            // tar / gz 这类格式本身没有加密能力，也必须明确拒绝
            var tarOptions = ArchiveService.DefaultsFor("tar");
            tarOptions.Password = "p@ss123";
            var tarRejected = false;
            try
            {
                await Engine.CompressAsync(new[] { src }, Path.Combine(_root, "should-not-exist.tar"), tarOptions);
            }
            catch (ArchiveException) { tarRejected = true; }
            Check(tarRejected, "tar + 口令被明确拒绝（而不是静默明文）");

            // 不设口令时照常工作
            var plain = Path.Combine(_root, "plain-ok.zip");
            await Engine.CompressAsync(new[] { src }, plain, ArchiveService.DefaultsFor("zip"));
            Check(File.Exists(plain) && new FileInfo(plain).Length > 0, "不设口令时正常生成");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 没有 7z.exe 时，能力列表不能再报 7z / rar / bz2 / xz / wim。
    /// 老代码无条件把这些塞进 CompressFormats，界面能选、点下去才报错。
    /// </summary>
    private static void CaseCapabilitiesWithoutSevenZip()
    {
        Console.WriteLine("\n[case] 无 7z 后端时的能力列表");
        try
        {
            var router = new EngineRouter(Path.Combine(_root, "不存在的目录", "7z.exe"));
            var compress = router.CompressFormats.ToList();
            Check(!compress.Contains("7z"), "CompressFormats 不含 7z：" + string.Join(" ", compress));
            Check(compress.Contains("zip") && compress.Contains("tar") && compress.Contains("tgz") && compress.Contains("br"),
                "内置格式仍在（zip/tar/tgz/br）");
            Check(!router.ExtractFormats.Contains("rar"), "ExtractFormats 不含 rar");
            Check(router.BackendName == "内置" || router.BackendName.StartsWith("内置", StringComparison.Ordinal),
                "BackendName 不谎称 7-Zip：" + router.BackendName);
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>UNC 路径不能拼成 \\?\\\server\...，必须是 \\?\UNC\...</summary>
    private static void CaseUncPrefix()
    {
        Console.WriteLine("\n[case] UNC 长路径前缀");
        try
        {
            var unc = @"\\server\share\很深的一层\文件.txt";
            var withPrefix = PathUtil.WithLongPathPrefix(unc);
            Check(withPrefix == @"\\?\UNC\server\share\很深的一层\文件.txt", "UNC: " + withPrefix);

            var local = Path.Combine(_root, "x.txt");
            var localPrefix = PathUtil.WithLongPathPrefix(local);
            Check(localPrefix.StartsWith(@"\\?\", StringComparison.Ordinal) &&
                  !localPrefix.StartsWith(@"\\?\UNC\", StringComparison.Ordinal), "本地盘: " + localPrefix);
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>gz 的原长写在尾部 4 字节，列表里不该再是 -1。</summary>
    private static async Task CaseGzipReportsSize()
    {
        Console.WriteLine("\n[case] gz 列表显示真实原长");
        try
        {
            var payload = Encoding.UTF8.GetBytes(new string('压', 5000) + "tail");
            var file = Path.Combine(_root, "size.txt");
            await File.WriteAllBytesAsync(file, payload);

            var gz = Path.Combine(_root, "size.txt.gz");
            await Engine.CompressAsync(new[] { file }, gz, ArchiveService.DefaultsFor("gz"));

            var info = await Engine.ListAsync(gz);
            var size = info.Entries[0].Size;
            Check(size == payload.Length, $"Size = {size}（期望 {payload.Length}）");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Store 模式（不压缩）破坏一个字节，CRC 对不上。
    /// 老实现 TestAsync 只把包解到临时目录，Deflate 流没坏就算"OK"，CRC 错根本发现不了。
    /// </summary>
    private static async Task CaseZipCrcOnTest()
    {
        Console.WriteLine("\n[case] zip CRC 损坏：测试必须失败");
        try
        {
            var (zip, marker) = await MakeStoredZipWithMarker();
            var bytes = File.ReadAllBytes(zip);
            var at = IndexOf(bytes, marker);
            Check(at > 0, "定位到测试标记位置");
            bytes[at + 2] ^= 0xFF;
            File.WriteAllBytes(zip, bytes);

            var result = await Engine.TestAsync(zip);
            Check(!result.Ok, "TestAsync 返回不通过");
            Check(result.Errors.Any(e => e.Contains("CRC", StringComparison.OrdinalIgnoreCase)),
                "错误信息点名 CRC：" + string.Join(" / ", result.Errors));
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>同上，但走解压路径：解出来是坏数据就必须说，而不是静默写盘。</summary>
    private static async Task CaseZipCrcOnExtract()
    {
        Console.WriteLine("\n[case] zip CRC 损坏：解压要报告");
        try
        {
            var (zip, marker) = await MakeStoredZipWithMarker();
            var bytes = File.ReadAllBytes(zip);
            var at = IndexOf(bytes, marker);
            bytes[at] ^= 0xFF;
            File.WriteAllBytes(zip, bytes);

            var threw = false;
            string message = "";
            try
            {
                await Engine.ExtractAsync(zip, ArchiveService.DefaultsForExtract(zip, Path.Combine(_root, "crc-out")));
            }
            catch (ArchiveException ex) { threw = true; message = ex.Message; }
            Check(threw && message.Contains("CRC", StringComparison.OrdinalIgnoreCase), "抛出 CRC 相关 ArchiveException：" + message);
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>tar 头被改一个字节，checksum 必须发现。</summary>
    private static async Task CaseTarChecksum()
    {
        Console.WriteLine("\n[case] tar 头 checksum 校验");
        try
        {
            var src = Path.Combine(_root, "ck-src");
            Directory.CreateDirectory(src);
            await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "abc");

            var tar = Path.Combine(_root, "ck.tar");
            await Engine.CompressAsync(new[] { src }, tar, ArchiveService.DefaultsFor("tar"));

            var healthy = await Engine.TestAsync(tar);
            Check(healthy.Ok, "未损坏的 tar 测试通过");

            var bytes = File.ReadAllBytes(tar);
            bytes[0] ^= 0xFF;   // 改第一个字节（文件名首字符）
            File.WriteAllBytes(tar, bytes);

            var broken = await Engine.TestAsync(tar);
            Check(!broken.Ok, "头被改坏后测试失败：" + string.Join(" / ", broken.Errors));

            var listFailed = false;
            try { await Engine.ListAsync(tar); }
            // 1.3.0 起校验错误统一包成 ArchiveException（信息里点名 tar 头校验和），这里两种都认。
            catch (Exception ex) when (ex is InvalidDataException or ArchiveException) { listFailed = true; }
            Check(listFailed, "列表时也拒绝损坏的 tar");
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // ────────────────────────────── 工具 ──────────────────────────────

    /// <summary>1.3.1：解压前检测同名冲突（目标目录里已有同名文件/文件夹）。</summary>
    private static async Task CaseExtractConflictDetection()
    {
        try
        {
            var src = Path.Combine(_root, "conflict-src");
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            await File.WriteAllTextAsync(Path.Combine(src, "a.txt"), "new-a");
            await File.WriteAllTextAsync(Path.Combine(src, "b.txt"), "new-b");
            await File.WriteAllTextAsync(Path.Combine(src, "sub", "c.txt"), "new-c");

            var zip = Path.Combine(_root, "conflict-src.zip");
            await Engine.CompressAsync(new[] { src }, zip, ArchiveService.DefaultsFor("zip"));

            // 目标目录不存在 → 没冲突
            var none = await ArchiveService.FindExtractConflictsAsync(Engine, zip, Path.Combine(_root, "conflict-dest-none"));
            Check(none.Count == 0, "目标目录不存在时无冲突");

            // 空目录 → 没冲突
            var emptyDest = Path.Combine(_root, "conflict-dest-empty");
            Directory.CreateDirectory(emptyDest);
            var empty = await ArchiveService.FindExtractConflictsAsync(Engine, zip, emptyDest);
            Check(empty.Count == 0, "目标目录为空时无冲突");

            // 压缩单个目录时，包内条目的根是目录名（conflict-src/...）。
            // 放一个同名文件 conflict-src\a.txt 和一个无关文件 → 只报它
            var dest = Path.Combine(_root, "conflict-dest");
            Directory.CreateDirectory(Path.Combine(dest, "conflict-src"));
            await File.WriteAllTextAsync(Path.Combine(dest, "conflict-src", "a.txt"), "old-a");
            await File.WriteAllTextAsync(Path.Combine(dest, "unrelated.txt"), "x");
            var one = await ArchiveService.FindExtractConflictsAsync(Engine, zip, dest);
            Check(one.Count == 1 && one[0].EndsWith("a.txt", StringComparison.OrdinalIgnoreCase) && !one[0].Contains("unrelated"),
                "只报出同名文件 a.txt：" + string.Join(", ", one));

            // 再放 conflict-src\sub\c.txt → 报 2 个
            Directory.CreateDirectory(Path.Combine(dest, "conflict-src", "sub"));
            await File.WriteAllTextAsync(Path.Combine(dest, "conflict-src", "sub", "c.txt"), "old-c");
            var two = await ArchiveService.FindExtractConflictsAsync(Engine, zip, dest);
            Check(two.Count == 2, "同名子目录文件也检出：" + string.Join(", ", two));

            // 用「保留两者」策略解压：旧文件不能被动，新文件另起名字存在
            var opt = ArchiveService.DefaultsForExtract(zip, dest);
            opt.Overwrite = OverwriteMode.Rename;
            await Engine.ExtractAsync(zip, opt);
            var outDir = Path.Combine(dest, "conflict-src");
            Check(await File.ReadAllTextAsync(Path.Combine(outDir, "a.txt")) == "old-a", "保留两者：旧 a.txt 内容未被覆盖");
            var renamed = Directory.GetFiles(outDir, "a*.txt").Length;
            Check(renamed >= 2, "保留两者：新解出的 a.txt 自动改名另存（a*.txt 共 " + renamed + " 个）");

            // 单文件容器 gz：解出来是去掉后缀的 conflict-gz
            var gz = Path.Combine(_root, "conflict-gz.gz");
            await Engine.CompressAsync(new[] { Path.Combine(src, "a.txt") }, gz, ArchiveService.DefaultsFor("gz"));
            var gzDest = Path.Combine(_root, "conflict-dest-gz");
            Directory.CreateDirectory(gzDest);
            await File.WriteAllTextAsync(Path.Combine(gzDest, "conflict-gz"), "old");
            var gzConflicts = await ArchiveService.FindExtractConflictsAsync(Engine, gz, gzDest);
            Check(gzConflicts.Count == 1 && gzConflicts[0].Equals("conflict-gz", StringComparison.OrdinalIgnoreCase),
                "单文件容器 .gz 按去后缀名判冲突：" + string.Join(", ", gzConflicts));
        }
        catch (Exception ex)
        {
            Check(false, "异常: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static async Task<(string Zip, byte[] Marker)> MakeStoredZipWithMarker()
    {
        var src = Path.Combine(_root, "crc-src");
        Directory.CreateDirectory(src);
        var marker = Encoding.ASCII.GetBytes("MARKER-0123456789-END");
        var payload = Enumerable.Repeat(marker, 400).SelectMany(x => x).ToArray();
        await File.WriteAllBytesAsync(Path.Combine(src, "raw.bin"), payload);

        var zip = Path.Combine(_root, "crc.zip");
        var options = ArchiveService.DefaultsFor("zip");
        options.Level = 0;   // 不压缩（Store），这样改一个字节不会破坏 Deflate 流，只破坏 CRC
        await Engine.CompressAsync(new[] { src }, zip, options);
        return (zip, marker);
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }
}
