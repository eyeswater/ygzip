using System.Text;
using YGZip.Core;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception("FAIL: " + message);
    Console.WriteLine("  PASS " + message);
}

static byte[] MakeHomogeneousData(int seed, int length)
{
    // 统计同质的数据（RGC 的强项）：少量符号 + 偏斜分布
    var random = new Random(seed);
    var data = new byte[length];
    for (int i = 0; i < data.Length; i++)
    {
        int r = random.Next(100);
        data[i] = r < 60 ? (byte)'a' : r < 85 ? (byte)'b' : r < 95 ? (byte)'c' : (byte)'d';
    }
    return data;
}

Console.WriteLine("=== RGC 往返 ===");
{
    foreach (var (name, data) in new (string, byte[])[]
    {
        ("空", Array.Empty<byte>()),
        ("短文本", Encoding.UTF8.GetBytes("hello 世界")),
        ("偏斜 1KB", MakeHomogeneousData(1, 1024)),
        ("偏斜 100KB", MakeHomogeneousData(2, 100_000)),
        ("偏斜 1MB", MakeHomogeneousData(3, 1_000_000)),
        ("全同字节", Enumerable.Repeat((byte)0x41, 50_000).ToArray()),
    })
    {
        var compressed = RgcCodec.Compress(data);
        var decoded = RgcCodec.Decompress(compressed);
        Check(decoded.SequenceEqual(data), $"RGC {name} {data.Length}→{compressed.Length}→{decoded.Length}");
    }

    // 损坏检测
    var good = RgcCodec.Compress(MakeHomogeneousData(9, 5000));
    var bad = (byte[])good.Clone();
    bad[bad.Length / 2] ^= 0xFF;
    try
    {
        var decoded = RgcCodec.Decompress(bad);
        Console.WriteLine($"  INFO 损坏数据未抛异常（原 {good.Length}B，损坏后解出 {decoded.Length}B）");
    }
    catch (Exception ex) { Console.WriteLine("  PASS 损坏数据被拒绝：" + ex.GetType().Name); }
}

Console.WriteLine("=== MinBit 官方引擎（原生库）===");
{
    if (!MinBitEngine.Available)
    {
        Console.WriteLine("  SKIP minbit.dll 未加载");
    }
    else
    {
        Console.WriteLine("  版本: " + MinBitEngine.Version + " / SIMD: " + MinBitEngine.SimdBackend);
        var work = Path.Combine(Path.GetTempPath(), "ygz-minbit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var source = Path.Combine(work, "data.txt");
            var raw = MakeHomogeneousData(5, 100_000);
            File.WriteAllBytes(source, raw);
            var archive = Path.Combine(work, "out.mbit");
            var engine = ArchiveService.CreateDefault();
            await engine.CompressAsync(new[] { source }, archive, ArchiveService.DefaultsFor("mbit"));
            var test = await engine.TestAsync(archive);
            Check(test.Ok, "MinBit 完整性测试");
            var dest = Path.Combine(work, "out");
            await engine.ExtractAsync(archive, new ExtractOptions { DestinationDirectory = dest });
            Check(File.ReadAllBytes(Path.Combine(dest, "out")).SequenceEqual(raw),
                $"MinBit 往返 {raw.Length}→{new FileInfo(archive).Length}B");
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}

Console.WriteLine("=== 纯托管引擎（无 7z）===");
{
    var engine = ArchiveService.CreateDefault();
    Console.WriteLine("  引擎: " + engine.Name + " / " + (engine as EngineRouter)?.BackendName);
    var work = Path.Combine(Path.GetTempPath(), "ygz-codec-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    try
    {
        var srcDir = Path.Combine(work, "src");
        Directory.CreateDirectory(Path.Combine(srcDir, "子目录"));
        File.WriteAllText(Path.Combine(srcDir, "说明.txt"), "Hello 世界，这是中文内容。\n");
        File.WriteAllText(Path.Combine(srcDir, "子目录", "文件A.md"), "# 测试\n\n内容。");

        foreach (var format in new[] { "zip", "tar", "tgz" })
        {
            var archive = Path.Combine(work, "out." + format);
            var opts = ArchiveService.DefaultsFor(format);
            await engine.CompressAsync(new[] { srcDir }, archive, opts);
            var info = await engine.ListAsync(archive);
            var dest = Path.Combine(work, "restored-" + format);
            await engine.ExtractAsync(archive, new ExtractOptions { DestinationDirectory = dest, Overwrite = OverwriteMode.Overwrite });

            var original = Path.Combine(srcDir, "子目录", "文件A.md");
            var restored = Directory.EnumerateFiles(dest, "文件A.md", SearchOption.AllDirectories).FirstOrDefault();
            Check(restored != null && File.ReadAllText(restored!) == File.ReadAllText(original),
                $"{format} 往返（{info.Entries.Count} 条目，{new FileInfo(archive).Length}B）");

            var test = await engine.TestAsync(archive);
            Check(test.Ok, $"{format} 完整性测试");
        }

        // 单文件 gzip / brotli
        var single = Path.Combine(srcDir, "说明.txt");
        foreach (var format in new[] { "gz", "br" })
        {
            var archive = Path.Combine(work, "single." + format);
            await engine.CompressAsync(new[] { single }, archive, ArchiveService.DefaultsFor(format));
            var dest = Path.Combine(work, "single-out-" + format);
            await engine.ExtractAsync(archive, new ExtractOptions { DestinationDirectory = dest });
            // gz/br/deflate 为标准单流格式，解压文件名 = 压缩包去掉扩展名（与 gzip 一致）
            var restored = Path.Combine(dest, "single");
            Check(File.Exists(restored) && File.ReadAllText(restored) == File.ReadAllText(single),
                $"{format} 单文件往返");
        }
    }
    finally { try { Directory.Delete(work, true); } catch { } }
}

Console.WriteLine();
Console.WriteLine("CODEC TEST: PASS");
