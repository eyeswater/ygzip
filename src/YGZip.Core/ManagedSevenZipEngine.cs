using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace YGZip.Core;

/// <summary>
/// 纯托管 7z 引擎 —— 不调用 7z.exe。
///
/// 读（列表 / 解压 / 完整性测试）由 SharpCompress（MIT，7z 的托管移植）完成；
/// 写（普通 solid LZMA 压缩）由内置 <see cref="SevenZipWriter"/> 完成，产出的 .7z
/// 可被官方 7-Zip、py7zr、SharpCompress 读取。
///
/// 加密 / 分卷 / 加密头 / LZMA2 等高级写入选项内置写入器不支持，
/// 这些场景由 EngineRouter 优先交给外部 7-Zip 后端；没有外部后端时给出明确报错。
/// </summary>
public sealed class ManagedSevenZipEngine : IArchiveEngine
{
    public string Name => "YGZip 内置 7z";

    public IReadOnlyCollection<string> CompressFormats { get; } = new[] { "7z" };
    public IReadOnlyCollection<string> ExtractFormats { get; } = new[] { "7z" };

    /// <summary>该格式是否由本引擎处理（7z 容器）。</summary>
    public static bool Handles(string? format)
    {
        var f = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        return f == "7z";
    }

    private static ReaderOptions Options(string? password) =>
        new() { Password = string.IsNullOrEmpty(password) ? null : password };

    // ──────────────────────────── 列表 ────────────────────────────

    public Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);

        var info = new ArchiveInfo
        {
            ArchivePath = archivePath,
            Format = "7z",
            PhysicalSize = new FileInfo(archivePath).Length
        };

        using var archive = ArchiveFactory.Open(archivePath, Options(password));
        var entries = new List<ArchiveEntry>();
        foreach (var e in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = ManagedEngine.NormalizeName(e.Key ?? string.Empty);
            entries.Add(new ArchiveEntry
            {
                Path = name,
                IsDirectory = e.IsDirectory,
                Size = e.Size,
                PackedSize = e.CompressedSize,
                Modified = e.LastModifiedTime,
                Crc = $"{e.Crc:X8}",
                Encrypted = e.IsEncrypted,
                Method = "7z"
            });
        }
        info.Entries = entries;
        info.HasPassword = !string.IsNullOrEmpty(password);
        return Task.FromResult(info);
    }

    // ──────────────────────────── 测试 ────────────────────────────

    public Task<TestResult> TestAsync(string archivePath, string? password = null,
        IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var errors = new List<string>();
        long total = 0, processed = 0;
        try
        {
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            using var archive = ArchiveFactory.Open(archivePath, Options(password));
            var entries = archive.Entries.Where(x => !x.IsDirectory).ToList();
            total = entries.Sum(x => Math.Max(0, x.Size));
            var buffer = new byte[81920];
            foreach (var e in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var input = e.OpenEntryStream();
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processed += n;
                    progress?.Report(new ProgressInfo
                    {
                        Phase = ProgressPhase.Testing,
                        Percent = total > 0 ? Math.Min(100, processed * 100.0 / total) : 0,
                        CurrentFile = e.Key,
                        ProcessedBytes = processed,
                        TotalBytes = total
                    });
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }
        sw.Stop();
        return Task.FromResult(new TestResult
        {
            Ok = errors.Count == 0,
            Output = errors.Count == 0 ? "OK" : string.Join("\n", errors),
            Errors = errors,
            ElapsedMilliseconds = sw.ElapsedMilliseconds
        });
    }

    // ──────────────────────────── 解压 ────────────────────────────

    public Task ExtractAsync(string archivePath, ExtractOptions options,
        IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
        var dest = string.IsNullOrWhiteSpace(options.DestinationDirectory)
            ? Path.GetDirectoryName(Path.GetFullPath(archivePath))!
            : options.DestinationDirectory;
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest);

        using var archive = ArchiveFactory.Open(archivePath, Options(options.Password));
        var entries = archive.Entries.ToList();
        var total = entries.Where(x => !x.IsDirectory).Sum(x => Math.Max(0, x.Size));
        long processed = 0;
        var buffer = new byte[81920];

        foreach (var e in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entryName = ManagedEngine.NormalizeName(e.Key ?? string.Empty);
            var target = ManagedEngine.ResolveTarget(root, entryName, options);

            if (e.IsDirectory || entryName.EndsWith("/", StringComparison.Ordinal))
            {
                if (target != null) Directory.CreateDirectory(target);
                continue;
            }
            if (target == null) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = e.OpenEntryStream())
            using (var output = File.Create(target))
            {
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    processed += n;
                    progress?.Report(new ProgressInfo
                    {
                        Phase = ProgressPhase.Extracting,
                        Percent = total > 0 ? Math.Min(100, processed * 100.0 / total) : 0,
                        CurrentFile = entryName,
                        ProcessedBytes = processed,
                        TotalBytes = total
                    });
                }
            }

            if (options.RestoreAttributes && e.LastModifiedTime.HasValue)
            {
                try { File.SetLastWriteTime(target, e.LastModifiedTime.Value); }
                catch { /* 时间戳恢复失败不影响解压结果 */ }
            }
        }

        progress?.Report(new ProgressInfo { Phase = ProgressPhase.Finalizing, Percent = 100, Message = "完成" });
        return Task.CompletedTask;
    }

    // ──────────────────────────── 压缩 ────────────────────────────

    public Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
        IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
    {
        if (sources == null || sources.Count == 0)
            throw new ArgumentException("至少需要一个要压缩的源文件或目录。", nameof(sources));
        foreach (var s in sources)
        {
            var p = s.TrimEnd('*');
            if (p.Length == 0) continue;
            if (!File.Exists(p) && !Directory.Exists(p))
                throw new FileNotFoundException("源路径不存在：" + s, s);
        }

        // 内置写入器只支持普通、无加密、单卷的 solid LZMA。高级选项交给外部 7z 后端。
        if (!string.IsNullOrEmpty(options.Password) || options.VolumeSizeBytes > 0 || options.EncryptHeaders)
            throw new ArchiveException(
                "内置 7z 引擎不支持加密、分卷或加密文件名；请安装 7-Zip 后端，或使用不带口令/分卷的普通 7z。",
                3, string.Empty);

        var dir = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 枚举文件（不含目录条目；空文件以 0 字节保留）。目录层级由文件相对路径在解压时重建。
        // 排除目标压缩包自身：存到源文件夹里时不能把（旧）压缩包也装进新包。
        string fullArchive;
        try { fullArchive = Path.GetFullPath(archivePath); } catch { fullArchive = archivePath; }
        var items = ManagedEngine.EnumerateTree(sources, fullArchive)
            .Where(i => !i.IsDirectory)
            .ToList();

        // 内置 7z 写入器是"全内存"实现：所有文件先 ReadAllBytes 进内存，再交给 LZMA 编码。
        // 超过几百 MB 会先卡死后 OOM，进程被系统直接杀掉 —— 用户看到的就是"压缩时崩溃"。
        // 与其让进程消失，不如提前拒绝并说清楚替代方案。
        long totalBytes = 0;
        foreach (var it in items)
        {
            try { totalBytes += new FileInfo(it.FullPath).Length; } catch { /* 读不到大小的跳过统计 */ }
        }
        const long MaxInlineBytes = 512L * 1024 * 1024;
        if (totalBytes > MaxInlineBytes)
            throw new ArchiveException(
                $"内置 7z 引擎必须把整个内容读进内存，当前约 {totalBytes / 1024 / 1024} MB，超过安全上限 512 MB。" +
                "请改用 zip（内置流式压缩，支持大文件），或安装 7-Zip 后端后重试。", 3, string.Empty);

        var files = new List<(string Name, byte[] Data)>(items.Count);
        long total = 0;
        int index = 0;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = ManagedEngine.NormalizeName(
                options.StoreFullPaths ? item.Relative : Path.GetFileName(item.FullPath));
            var data = File.ReadAllBytes(item.FullPath);
            files.Add((name, data));
            total += data.Length;
            index++;
            progress?.Report(new ProgressInfo
            {
                Phase = ProgressPhase.Compressing,
                Percent = total > 0 ? Math.Min(99, index * 100.0 / Math.Max(1, items.Count)) : 0,
                CurrentFile = name,
                ProcessedBytes = total,
                TotalBytes = total
            });
        }

        SevenZipWriter.Write(archivePath, files);

        progress?.Report(new ProgressInfo { Phase = ProgressPhase.Finalizing, Percent = 100, Message = "完成" });
        return Task.CompletedTask;
    }
}
