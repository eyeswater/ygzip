using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>
    /// 纯托管压缩引擎 —— 不调用 7z.exe，只依赖 .NET 运行时自带的 System.IO.Compression。
    ///
    /// 支持：zip（Store/Deflate）、gzip、deflate、brotli、tar、tgz（tar + gzip）。
    /// tar 读写自实现（USTAR 512 字节头 + GNU ././@LongLink 长名扩展），不加任何 NuGet 包。
    /// 不支持：7z 容器、rar、bz2、xz、cab、iso、wim —— 这些交给 SevenZipEngine（可选后端）。
    ///
    /// 设计目标：让最常见的 zip / tar / tar.gz 彻底摆脱对 7z 本体的依赖，
    /// 并且产出的包要能被 7-Zip / bsdtar / Python zipfile 原样读回去。
    /// </summary>
    public sealed class ManagedEngine : IArchiveEngine
    {
        public string Name => "YGZip 内置";

        public IReadOnlyCollection<string> CompressFormats { get; } = new[]
        {
            "zip", "tar", "gz", "gzip", "tgz", "br", "deflate"
        };

        public IReadOnlyCollection<string> ExtractFormats { get; } = new[]
        {
            "zip", "tar", "gz", "gzip", "tgz", "br", "deflate"
        };

        /// <summary>该格式是否完全由本引擎处理（无需 7z）。</summary>
        public static bool Handles(string format)
        {
            var f = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
            return f is "zip" or "tar" or "gz" or "gzip" or "tgz" or "br" or "deflate";
        }

        // ──────────────────────────── 列表 ────────────────────────────

        private static bool _codePagesRegistered;
        private static void EnsureCodePages()
        {
            if (_codePagesRegistered) return;
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
            _codePagesRegistered = true;
        }

        /// <summary>
        /// 打开 zip；旧式中文包（Windows 资源管理器 / 老 WinRAR 压的 GBK 文件名）自动识别。
        /// .NET 默认把所有没打 UTF-8 标志位的名字按 UTF-8 解，GBK 字节就成了「ĵ」。
        /// 这里扫一遍中央目录：只要有一个非 UTF-8 标志位的名字不是合法 UTF-8，就按 GB18030 解。
        /// 用户显式指定 LegacyCodePage 时优先用它。
        /// </summary>
        internal static ZipArchive OpenZip(string archivePath, int? legacyCodePage = null)
        {
            Encoding? enc = null;
            try
            {
                int? cp = legacyCodePage ?? DetectLegacyCodePage(archivePath);
                if (cp.HasValue && cp.Value > 0)
                {
                    EnsureCodePages();
                    enc = Encoding.GetEncoding(cp.Value);
                }
            }
            catch { enc = null; }
            return enc == null
                ? ZipFile.OpenRead(archivePath)
                : ZipFile.Open(archivePath, ZipArchiveMode.Read, enc);
        }

        private static int? DetectLegacyCodePage(string archivePath)
        {
            try
            {
                using var fs = File.OpenRead(archivePath);
                if (fs.Length < 22) return null;
                var tailLen = (int)Math.Min(65557, fs.Length);
                var tail = new byte[tailLen];
                fs.Seek(-tailLen, SeekOrigin.End);
                var got = 0;
                while (got < tailLen)
                {
                    var n = fs.Read(tail, got, tailLen - got);
                    if (n <= 0) break;
                    got += n;
                }
                var eocd = -1;
                for (var i = got - 22; i >= 0; i--)
                {
                    if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                    { eocd = i; break; }
                }
                if (eocd < 0) return null;

                long count = BitConverter.ToUInt16(tail, eocd + 10);
                long cdSize = BitConverter.ToUInt32(tail, eocd + 12);
                long cdOffset = BitConverter.ToUInt32(tail, eocd + 16);
                if (count == 0xFFFF || cdOffset == 0xFFFFFFFF || cdSize == 0xFFFFFFFF) return null; // ZIP64：不猜
                // 自解压包会在前面附加数据，真实偏移 = eocd 位置 - cdSize
                var actualOffset = (long)got - 22 - cdSize >= 0 && eocd + 22 == got ? got - 22 - cdSize : cdOffset;
                if (actualOffset < 0 || actualOffset + cdSize > fs.Length) return null;

                fs.Seek(actualOffset, SeekOrigin.Begin);
                var central = new byte[cdSize];
                var read = 0;
                while (read < central.Length)
                {
                    var n = fs.Read(central, read, central.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                var strict = new UTF8Encoding(false, true);
                var p = 0;
                for (var i = 0; i < count && p + 46 <= read; i++)
                {
                    if (central[p] != 0x50 || central[p + 1] != 0x4B || central[p + 2] != 0x01 || central[p + 3] != 0x02)
                        return null;
                    var flags = central[p + 8] | (central[p + 9] << 8);
                    var nameLen = central[p + 28] | (central[p + 29] << 8);
                    var extraLen = central[p + 30] | (central[p + 31] << 8);
                    var commentLen = central[p + 32] | (central[p + 33] << 8);
                    if (p + 46 + nameLen > read) return null;
                    if ((flags & 0x800) == 0 && nameLen > 0)
                    {
                        try { strict.GetString(central, p + 46, nameLen); }
                        catch (DecoderFallbackException) { return 54936; } // GB18030（GBK 超集）
                    }
                    p += 46 + nameLen + extraLen + commentLen;
                }
                return null;
            }
            catch { return null; }
        }

        public Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
            CancellationToken cancellationToken = default)
        {
            try { return ListAsyncCore(archivePath, password, cancellationToken); }
            catch (Exception ex) when (IsFriendlyError(ex))
            {
                throw new ArchiveException(
                    FriendlyMessage(ex, ArchiveService.GuessFormat(archivePath).ToLowerInvariant()), 2, ex.Message);
            }
        }

        private Task<ArchiveInfo> ListAsyncCore(string archivePath, string? password,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);

            var format = ArchiveService.GuessFormat(archivePath).ToLowerInvariant();
            var info = new ArchiveInfo
            {
                ArchivePath = archivePath,
                Format = format,
                PhysicalSize = new FileInfo(archivePath).Length
            };

            if (format == "zip")
            {
                using var zip = OpenZip(archivePath);
                var entries = new List<ArchiveEntry>();
                foreach (var e in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = NormalizeName(e.FullName);
                    entries.Add(new ArchiveEntry
                    {
                        Path = name,
                        IsDirectory = name.EndsWith("/", StringComparison.Ordinal),
                        Size = e.Length,
                        PackedSize = e.CompressedLength,
                        Modified = e.LastWriteTime.DateTime,
                        Crc = e.Crc32.ToString("X8", CultureInfo.InvariantCulture),
                        // ZipArchive 不暴露压缩方法，用"压缩后是否等于原大小"做启发式：
                        // 只有 Store 条目两者严格相等，比之前一律硬编码 "Deflate" 更接近真相。
                        Method = e.CompressedLength == e.Length ? "Store" : "Deflate"
                    });
                }
                info.Entries = entries;
                info.HasPassword = false;
                return Task.FromResult(info);
            }

            if (format is "tar" or "tgz")
            {
                var entries = new List<ArchiveEntry>();
                using var stream = File.OpenRead(archivePath);
                using var decoded = format == "tgz"
                    ? (Stream)new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false)
                    : stream;
                var reader = new TarReader(decoded, cancellationToken);
                while (reader.MoveNext())
                {
                    var h = reader.Current;
                    reader.Skip();
                    if (h.IsSkipped) continue;
                    entries.Add(new ArchiveEntry
                    {
                        Path = h.Name,
                        IsDirectory = h.IsDirectory,
                        Size = h.Length,
                        Modified = h.ModificationTime.DateTime,
                        Method = format == "tar" ? "Copy" : "GZip"
                    });
                }
                if (!reader.SawEndMarker)
                    throw new InvalidDataException("tar 压缩包不完整（缺少结束块，可能被截断）。");
                info.Entries = entries;
                return Task.FromResult(info);
            }

            var singleName = Path.GetFileNameWithoutExtension(archivePath);
            // 以前不校验 gzip 文件头：随便什么 400 字节的垃圾改个 .gz 扩展名，
            // 列表都会把尾部 4 字节当原始长度，显示成 "1.75 GB"。
            if (format is "gz" or "gzip") RequireGzipHeader(archivePath);
            // gzip 尾部 4 字节是 ISIZE（原长 mod 2^32），小于 4GB 时是准的。
            // 以前一律填 -1，界面上就显示成 "-1 B"。
            var isize = format is "gz" or "gzip" ? GzipIsize(archivePath) : -1;
            info.Entries = new[]
            {
                new ArchiveEntry
                {
                    Path = singleName, Size = isize,
                    PackedSize = info.PhysicalSize, Method = format.ToUpperInvariant()
                }
            };
            return Task.FromResult(info);
        }

        // ──────────────────────────── 测试 ────────────────────────────

        /// <summary>
        /// 完整性测试。全部流式校验、不落盘。
        ///
        /// 以前是把整包解到临时目录再删：10GB 的包要双倍磁盘，而且把"能解开"当成"数据正确"。
        /// 现在 zip 逐条对 CRC32、tar 逐块校验头 checksum、tgz 靠 GZipStream 自带的尾部 CRC，
        /// gzip 再对一次 ISIZE。
        /// </summary>
        public Task<TestResult> TestAsync(string archivePath, string? password = null,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var errors = new List<string>();
            var testFormat = ArchiveService.GuessFormat(archivePath).ToLowerInvariant();
            bool ok;
            try
            {
                if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
                var format = testFormat;
                var buffer = new byte[81920];

                if (format == "zip")
                {
                    using var zip = OpenZip(archivePath);
                    var total = zip.Entries.Sum(x => Math.Max(0, x.Length));
                    long processed = 0;
                    foreach (var e in zip.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (NormalizeName(e.FullName).EndsWith("/", StringComparison.Ordinal)) continue;
                        if (e.Length == 0) continue;
                        using var input = e.Open();
                        var crc = new Crc32();
                        processed += Drain(input, buffer, crc, processed, total, progress, e.FullName, cancellationToken);
                        if (crc.Value != e.Crc32)
                            errors.Add($"{e.FullName}: CRC 不符（包内 {e.Crc32:X8}，实际 {crc.Value:X8}）");
                    }
                }
                else if (format is "tar" or "tgz")
                {
                    var total = new FileInfo(archivePath).Length;
                    using var file = File.OpenRead(archivePath);
                    using var decoded = format == "tgz"
                        ? (Stream)new GZipStream(file, CompressionMode.Decompress, leaveOpen: false)
                        : file;
                    var reader = new TarReader(decoded, cancellationToken);
                    while (reader.MoveNext())
                    {
                        reader.Skip();
                        progress?.Report(new ProgressInfo
                        {
                            Phase = ProgressPhase.Testing,
                            Percent = total > 0 ? Math.Min(100, file.Position * 100.0 / total) : 0,
                            CurrentFile = reader.Current.Name
                        });
                    }
                    if (!reader.SawEndMarker)
                        throw new InvalidDataException("tar 压缩包不完整（缺少结束块，可能被截断）。");
                    // GZipStream 只在读到流尾才校验 CRC32 + ISIZE，这里补一次读到底。
                    if (format == "tgz") Drain(decoded, buffer, null, 0, 0, progress, null, cancellationToken);
                }
                else
                {
                    var physical = new FileInfo(archivePath).Length;
                    using var input = File.OpenRead(archivePath);
                    using Stream decoder = format switch
                    {
                        "gz" or "gzip" => new GZipStream(input, CompressionMode.Decompress, leaveOpen: false),
                        "br" => new BrotliStream(input, CompressionMode.Decompress, leaveOpen: false),
                        "deflate" => new DeflateStream(input, CompressionMode.Decompress, leaveOpen: false),
                        _ => (Stream)input
                    };
                    var produced = Drain(decoder, buffer, null, 0, physical, progress, null, cancellationToken);
                    if (format is "gz" or "gzip")
                    {
                        var isize = GzipIsize(archivePath);
                        if (isize >= 0 && produced < uint.MaxValue && isize != produced)
                            errors.Add($"gzip 长度不符（尾部记录 {isize}，实际解出 {produced}）");
                    }
                }

                ok = errors.Count == 0;
            }
            catch (Exception ex)
            {
                errors.Add(IsFriendlyError(ex) ? FriendlyMessage(ex, testFormat) : ex.Message);
                ok = false;
            }
            sw.Stop();
            return Task.FromResult(new TestResult
            {
                Ok = ok,
                Output = ok ? "OK" : string.Join("\n", errors),
                Errors = errors,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            });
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

            // 内置引擎的实现体是同步的。如果直接在调用线程（GUI 里就是 UI 线程）跑，
            // 压缩稍大一点的文件就会把窗口整段冻住，Windows 标"未响应"，用户只能强杀。
            // 统一挪到线程池执行，调用方 await 即可。
            return Task.Run(() =>
            {
                var format = (options.Format ?? "zip").Trim().TrimStart('.').ToLowerInvariant();
                var dir = Path.GetDirectoryName(archivePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                switch (format)
                {
                    case "zip": CompressZip(sources, archivePath, options, progress, cancellationToken); break;
                    case "tar": CompressTar(sources, archivePath, false, options, progress, cancellationToken); break;
                    case "tgz": CompressTar(sources, archivePath, true, options, progress, cancellationToken); break;
                    case "gz":
                    case "gzip":
                    case "br":
                    case "deflate":
                        if (sources.Count != 1) throw new ArgumentException($"{format} 只能压缩单个文件。");
                        if (Directory.Exists(sources[0].TrimEnd('*'))) throw new ArgumentException($"{format} 不能直接压缩文件夹。");
                        CompressSingle(sources, archivePath, format, options, progress, cancellationToken);
                        break;
                    default:
                        throw new ArgumentException($"内置引擎不支持压缩格式：{format}（请用 7z 后端）");
                }

                progress?.Report(new ProgressInfo { Phase = ProgressPhase.Finalizing, Percent = 100, Message = "完成" });
            }, cancellationToken);
        }

        private static void CompressZip(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress, CancellationToken ct)
        {
            var level = options.Level <= 0 ? CompressionLevel.NoCompression
                : options.Level <= 2 ? CompressionLevel.Fastest
                : options.Level >= 7 ? CompressionLevel.SmallestSize
                : CompressionLevel.Optimal;

            // 先扫一遍清单，再建输出文件：目标就在源文件夹里面时，输出文件/临时文件不能被扫进去
            // （以前 ZipArchive 自己读自己，直接抛"being used by another process"，还留下一个坏包）。
            string fullArchive;
            try { fullArchive = Path.GetFullPath(archivePath); } catch { fullArchive = archivePath; }
            var all = EnumerateTree(sources, fullArchive).ToList();
            var files = all.Where(x => !x.IsDirectory).ToList();
            int fileIndex = 0, fileTotal = files.Count;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using var file = File.Create(archivePath);
            using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);

            foreach (var item in all)
            {
                ct.ThrowIfCancellationRequested();
                // zip 规范（APPNOTE 4.4.17.1）要求条目名用正斜杠。
                var relative = NormalizeName(options.StoreFullPaths ? item.Relative : Path.GetFileName(item.FullPath));
                if (item.IsDirectory)
                {
                    if (relative.Length == 0) continue;
                    var dirName = UniqueEntryName(used, relative.TrimEnd('/'));
                    zip.CreateEntry(dirName + "/", level);
                    continue;
                }
                relative = UniqueEntryName(used, relative);
                var entry = zip.CreateEntry(relative, level);
                // ZIP 的 DOS 时间只能表示 1980–2107；老照片/老资料的时间戳早于 1980 时
                // 以前直接抛 ArgumentOutOfRangeException 把整个压缩打断。
                entry.LastWriteTime = ClampZipTime(SafeLastWriteTime(item.FullPath));
                using var input = File.OpenRead(item.FullPath);
                using var output = entry.Open();
                CopyWithProgress(input, output, progress, ProgressPhase.Compressing,
                    fileIndex++, fileTotal, item.FullPath, input.Length, ct);
            }
        }

        /// <summary>同名条目去重：两个不同目录里的 same.txt 同时拖进来时，后一个叫 same (2).txt。</summary>
        private static string UniqueEntryName(HashSet<string> used, string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (used.Add(name)) return name;
            var slash = name.LastIndexOf('/');
            var dir = slash >= 0 ? name.Substring(0, slash + 1) : "";
            var leaf = slash >= 0 ? name.Substring(slash + 1) : name;
            var ext = Path.GetExtension(leaf);
            var stem = ext.Length > 0 ? leaf.Substring(0, leaf.Length - ext.Length) : leaf;
            for (var i = 2; i < 100000; i++)
            {
                var candidate = dir + stem + " (" + i + ")" + ext;
                if (used.Add(candidate)) return candidate;
            }
            var fallback = dir + leaf + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
            used.Add(fallback);
            return fallback;
        }

        private static DateTime SafeLastWriteTime(string path)
        {
            try { return File.GetLastWriteTime(path); }
            catch { return DateTime.Now; }
        }

        private static DateTimeOffset ClampZipTime(DateTime local)
        {
            if (local.Year < 1980) local = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local);
            else if (local.Year > 2107) local = new DateTime(2107, 12, 31, 23, 59, 58, DateTimeKind.Local);
            return new DateTimeOffset(local);
        }

        /// <summary>USTAR 的长度字段只有 11 位八进制，单文件上限 8 GB 减 1。</summary>
        private const long MaxTarFileSize = 0x1FFFFFFFFL;

        private static void CompressTar(IReadOnlyList<string> sources, string archivePath, bool gzip,
            CompressOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct)
        {
            string fullArchive;
            try { fullArchive = Path.GetFullPath(archivePath); } catch { fullArchive = archivePath; }
            var all = EnumerateTree(sources, fullArchive).ToList();
            // 先扫一遍体积再动文件：超过 USTAR 上限的应当在"开始之前"就拒绝，
            // 而不是写到一半才发现，留下一个半截的 .tar。
            foreach (var item in all)
            {
                if (item.IsDirectory) continue;
                if (new FileInfo(item.FullPath).Length > MaxTarFileSize)
                    throw new ArgumentException(
                        $"文件「{Path.GetFileName(item.FullPath)}」超过 8 GB，USTAR 头放不下这个长度。" +
                        "请改用 zip（自动 ZIP64）或 7z。");
            }

            var fileTotal = all.Count(x => !x.IsDirectory);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var file = File.Create(archivePath);
            using var outer = gzip
                ? (Stream)new GZipStream(file, gzipLevel(options), leaveOpen: false)
                : file;
            int index = 0;
            foreach (var item in all)
            {
                ct.ThrowIfCancellationRequested();
                var name = NormalizeName(options.StoreFullPaths ? item.Relative : Path.GetFileName(item.FullPath));
                if (item.IsDirectory)
                {
                    if (name.Length == 0) continue;
                    WriteTarHeader(outer, UniqueEntryName(used, name.TrimEnd('/')) + "/", true, 0,
                        Directory.GetLastWriteTimeUtc(item.FullPath));
                    continue;
                }
                name = UniqueEntryName(used, name);
                long length = new FileInfo(item.FullPath).Length;
                WriteTarHeader(outer, name, false, length, File.GetLastWriteTimeUtc(item.FullPath));
                using var input = File.OpenRead(item.FullPath);
                CopyWithProgress(input, outer, progress, ProgressPhase.Compressing,
                    index++, fileTotal, item.FullPath, length, ct);
                long pad = (512 - (length % 512)) % 512;
                if (pad > 0)
                {
                    var zeros = new byte[pad];
                    outer.Write(zeros, 0, zeros.Length);
                }
            }
            outer.Write(new byte[1024], 0, 1024); // tar 结束块
            outer.Flush();
        }

        private static CompressionLevel gzipLevel(CompressOptions options) =>
            options.Level <= 0 ? CompressionLevel.NoCompression
            : options.Level <= 2 ? CompressionLevel.Fastest
            : options.Level >= 7 ? CompressionLevel.SmallestSize
            : CompressionLevel.Optimal;

        private static void CompressSingle(IReadOnlyList<string> sources, string archivePath, string format,
            CompressOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct)
        {
            if (sources.Count != 1) throw new ArgumentException($"{format} 只能压缩单个文件。");
            var source = sources[0].TrimEnd('*');
            if (Directory.Exists(source)) throw new ArgumentException($"{format} 不能直接压缩文件夹。");

            using var input = File.OpenRead(source);
            using var output = File.Create(archivePath);
            var lvl = gzipLevel(options);
            using Stream compressor = format switch
            {
                "gz" or "gzip" => new GZipStream(output, lvl, leaveOpen: false),
                // Brotli 质量 0–11：按用户选的级别走（以前固定 Optimal，级别下拉对它没作用）。
                "br" => new BrotliStream(output, options.Level <= 2 ? CompressionLevel.Fastest : options.Level >= 7 ? CompressionLevel.SmallestSize : CompressionLevel.Optimal, leaveOpen: false),
                "deflate" => new DeflateStream(output, lvl, leaveOpen: false),
                _ => throw new ArgumentException("不支持的单文件格式：" + format)
            };
            CopyWithProgress(input, compressor, progress, ProgressPhase.Compressing, 0, 1, source, input.Length, ct);
        }

        // ──────────────────────────── 解压 ────────────────────────────

        public Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            try { return ExtractAsyncCore(archivePath, options, progress, cancellationToken); }
            catch (Exception ex) when (IsFriendlyError(ex))
            {
                throw new ArchiveException(
                    FriendlyMessage(ex, ArchiveService.GuessFormat(archivePath).ToLowerInvariant()), 2, ex.Message);
            }
        }

        private Task ExtractAsyncCore(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress, CancellationToken cancellationToken)
        {
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            var format = ArchiveService.GuessFormat(archivePath).ToLowerInvariant();
            var dest = string.IsNullOrWhiteSpace(options.DestinationDirectory)
                ? Path.GetDirectoryName(Path.GetFullPath(archivePath))!
                : options.DestinationDirectory;
            Directory.CreateDirectory(dest);
            var root = Path.GetFullPath(dest);

            if (format == "zip")
            {
                var crcErrors = new List<string>();
                try
                {
                    using var zip = OpenZip(archivePath, options.LegacyCodePage);
                    foreach (var e in zip.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entryName = NormalizeName(e.FullName);
                        var target = ResolveTarget(root, entryName, options);

                        if (entryName.EndsWith("/", StringComparison.Ordinal))
                        {
                            // 以前目录条目直接 continue，于是空目录永远建不出来。
                            if (target != null) Directory.CreateDirectory(target);
                            continue;
                        }
                        if (target == null) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        // 先写 .ygzpart 临时文件，CRC 通过后再换名：中途取消/出错不会留下半截文件，
                        // 也不会把原来已有的同名文件毁掉。
                        var part = target + ".ygzpart";
                        try
                        {
                            var crc = new Crc32();
                            using (var input = e.Open())
                            using (var output = File.Create(part))
                            {
                                CopyWithProgress(input, output, progress, ProgressPhase.Extracting,
                                    0, 1, entryName, e.Length, cancellationToken, crc);
                            }
                            if (e.Length > 0 && crc.Value != e.Crc32)
                            {
                                crcErrors.Add($"{entryName}（包内 {e.Crc32:X8}，实际 {crc.Value:X8}）");
                                continue;
                            }
                            File.Move(part, target, true);
                            if (options.RestoreAttributes)
                            {
                                try { File.SetLastWriteTime(target, e.LastWriteTime.DateTime); } catch { }
                            }
                        }
                        finally
                        {
                            try { if (File.Exists(part)) File.Delete(part); } catch { }
                        }
                    }
                }
                catch (InvalidDataException ex) when (
                    ex.Message.Contains("unsupported compression method", StringComparison.OrdinalIgnoreCase))
                {
                    // .NET 只会说"不支持的压缩方法"，实际八成是 AES 加密条目。
                    throw new ArchiveException(
                        "这个 zip 里有内置引擎解不了的条目（通常是 AES 加密）。" +
                        "安装 7-Zip 后端后会自动交给它处理；或者换用能解该格式的工具。", 2, ex.Message);
                }

                if (crcErrors.Count > 0)
                    throw new ArchiveException(
                        $"解压完成，但 {crcErrors.Count} 个条目 CRC 校验失败，内容可能已损坏：" +
                        string.Join("；", crcErrors.Take(5)), 2, string.Join("\n", crcErrors));
                return Task.CompletedTask;
            }

            if (format is "tar" or "tgz")
            {
                using var file = File.OpenRead(archivePath);
                using var decoded = format == "tgz"
                    ? (Stream)new GZipStream(file, CompressionMode.Decompress, leaveOpen: false)
                    : file;
                var reader = new TarReader(decoded, cancellationToken);
                while (reader.MoveNext())
                {
                    var h = reader.Current;
                    if (h.IsSkipped) { reader.Skip(); continue; }

                    var target = ResolveTarget(root, h.Name, options);
                    if (h.IsDirectory)
                    {
                        if (target != null) Directory.CreateDirectory(target);
                        reader.Skip();
                        continue;
                    }
                    if (target == null) { reader.Skip(); continue; }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var part = target + ".ygzpart";
                    try
                    {
                        using (var output = File.Create(part))
                            reader.CopyTo(output);
                        File.Move(part, target, true);
                        if (options.RestoreAttributes)
                        {
                            try { File.SetLastWriteTimeUtc(target, h.ModificationTime.UtcDateTime); } catch { }
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                    }
                }
                if (!reader.SawEndMarker)
                    throw new InvalidDataException("tar 压缩包不完整（缺少结束块，可能被截断）。");
                if (format == "tgz")
                {
                    // 读到底让 GZipStream 校验 CRC/ISIZE（截断的 gzip 尾部会在这里抛出来）
                    var buf = new byte[8192];
                    while (decoded.Read(buf, 0, buf.Length) > 0) { }
                }
                return Task.CompletedTask;
            }

            // 单文件：gz / br / deflate
            var baseName = Path.GetFileNameWithoutExtension(archivePath);
            var singleTarget = ResolveTarget(root, baseName, options) ?? Path.Combine(root, baseName);
            Directory.CreateDirectory(Path.GetDirectoryName(singleTarget)!);
            var singlePart = singleTarget + ".ygzpart";
            try
            {
                using (var input = File.OpenRead(archivePath))
                using (Stream decoder = format switch
                {
                    "gz" or "gzip" => new GZipStream(input, CompressionMode.Decompress, leaveOpen: false),
                    "br" => new BrotliStream(input, CompressionMode.Decompress, leaveOpen: false),
                    "deflate" => new DeflateStream(input, CompressionMode.Decompress, leaveOpen: false),
                    _ => throw new ArgumentException("不支持的单文件格式：" + format)
                })
                using (var output = File.Create(singlePart))
                    CopyWithProgress(decoder, output, progress, ProgressPhase.Extracting,
                        0, 1, baseName, -1, cancellationToken);
                File.Move(singlePart, singleTarget, true);
            }
            finally
            {
                try { if (File.Exists(singlePart)) File.Delete(singlePart); } catch { }
            }
            return Task.CompletedTask;
        }

        internal static string? ResolveTarget(string root, string entryName, ExtractOptions options)
        {
            if (string.IsNullOrWhiteSpace(entryName)) return null;
            var normalized = NormalizeName(entryName);
            if (options.IncludePatterns?.Count > 0 &&
                !options.IncludePatterns.Any(p => GlobMatch(normalized, p))) return null;
            if (options.ExcludePatterns?.Any(p => GlobMatch(normalized, p)) == true) return null;

            var flattened = normalized.TrimEnd('/');
            if (flattened.Length == 0) return null;

            var relative = options.KeepDirectoryStructure
                ? flattened.Replace('/', Path.DirectorySeparatorChar)
                : Path.GetFileName(flattened.Replace('/', Path.DirectorySeparatorChar));
            if (relative.Length == 0) return null;

            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!PathUtil.IsInside(root, target))
                throw new ArchiveException("检测到 Zip Slip 攻击，已阻止：" + entryName, 2, entryName);

            switch (options.Overwrite)
            {
                case OverwriteMode.Skip when File.Exists(target) || Directory.Exists(target): return null;
                case OverwriteMode.Rename when File.Exists(target): return PathUtil.UniquePath(target);
                default: return target;
            }
        }

        private static bool GlobMatch(string name, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern.EndsWith("/*", StringComparison.Ordinal))
                return name.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase);
            return name.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(pattern.TrimStart('*'), StringComparison.OrdinalIgnoreCase);
        }

        // ──────────────────────────── USTAR tar ────────────────────────────

        private sealed class TarHeader
        {
            public string Name = string.Empty;
            public bool IsDirectory;
            /// <summary>硬链接(1)/符号链接(2)/字符设备(3)/块设备(4)/FIFO(6)：不落地，只跳过。
            /// 老实现把它们当普通文件解，于是解出一堆 0 字节的假文件。</summary>
            public bool IsSkipped;
            public long Length;
            public DateTimeOffset ModificationTime = DateTimeOffset.UtcNow;
        }

        /// <summary>
        /// 写一个 tar 头。名字超过 100 字节（UTF-8）时先写一个 GNU ././@LongLink 伪条目，
        /// 再写截断到 100 字节的真头 —— 这是 7-Zip / bsdtar / Python tarfile 都认的标准做法。
        /// 老代码直接截断 100 字节就完事，中文路径 33 个字就被砍，包"能解开但名字是错的"。
        /// </summary>
        private static void WriteTarHeader(Stream stream, string name, bool isDir, long length, DateTimeOffset mtime)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            if (nameBytes.Length > 100)
            {
                var linkName = Encoding.UTF8.GetBytes("././@LongLink");
                var payload = new byte[nameBytes.Length + 1];
                Buffer.BlockCopy(nameBytes, 0, payload, 0, nameBytes.Length);
                EmitHeaderBlock(stream, linkName, (byte)'L', 0, payload.Length, DateTimeOffset.UtcNow);
                stream.Write(payload, 0, payload.Length);
                var pad = (512 - (payload.Length % 512)) % 512;
                if (pad > 0) stream.Write(new byte[pad], 0, pad);
                nameBytes = new byte[100];
                Buffer.BlockCopy(Encoding.UTF8.GetBytes(name), 0, nameBytes, 0, 100);
            }

            EmitHeaderBlock(stream, nameBytes, isDir ? (byte)'5' : (byte)'0', isDir ? 40755 : 100644, length, mtime);
        }

        private static void EmitHeaderBlock(Stream stream, byte[] nameBytes, byte typeFlag, int mode,
            long length, DateTimeOffset mtime)
        {
            var block = new byte[512];
            Buffer.BlockCopy(nameBytes, 0, block, 0, Math.Min(100, nameBytes.Length));

            void PutOctal(long value, int offset, int max)
            {
                var text = Convert.ToString(value, 8).PadLeft(max - 1, '0') + "\0";
                var bytes = Encoding.ASCII.GetBytes(text);
                Buffer.BlockCopy(bytes, 0, block, offset, Math.Min(max, bytes.Length));
            }

            PutOctal(mode, 100, 8);            // mode
            PutOctal(0, 108, 8);               // uid
            PutOctal(0, 116, 8);               // gid
            if (length > MaxTarFileSize)
                throw new ArgumentException("单个文件超过 8 GB，USTAR 头装不下（需要 PAX 扩展，当前未实现）。");
            PutOctal(length, 124, 12);
            PutOctal(mtime.ToUnixTimeSeconds(), 136, 12);
            for (var i = 148; i < 156; i++) block[i] = 0x20;   // checksum 字段按规范填空格再求和
            block[156] = typeFlag;
            Encoding.ASCII.GetBytes("ustar\0").CopyTo(block, 257);
            Encoding.ASCII.GetBytes("00").CopyTo(block, 263);

            long sum = 0;
            foreach (var b in block) sum += b;
            var check = Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ";
            Encoding.ASCII.GetBytes(check).CopyTo(block, 148);

            stream.Write(block, 0, 512);
        }

        /// <summary>
        /// 逐条读 tar：处理 ustar prefix 字段与 GNU LongLink，并校验头 checksum。
        ///
        /// 老实现的三处硬伤：只读 name[0..100]（不拼 prefix、不认 LongLink，长路径进来就截断）、
        /// List 与 Extract 各写一份几乎一样的解析器（改一处忘一处、还留了个没人调用的死方法）、
        /// 完全不看 checksum（头被破坏也照样按垃圾长度乱解，解出满目录垃圾）。
        /// </summary>
        private sealed class TarReader
        {
            private readonly Stream _stream;
            private readonly CancellationToken _ct;
            private readonly byte[] _block = new byte[512];
            private long _remainingData;
            private long _pendingPadding;

            public TarReader(Stream stream, CancellationToken ct)
            {
                _stream = stream;
                _ct = ct;
            }

            public TarHeader Current { get; private set; } = new();

            /// <summary>是否读到了规范要求的全零结束块。没读到就被 EOF 打断 = 包被截断。</summary>
            public bool SawEndMarker { get; private set; }

            public bool MoveNext()
            {
                Skip();
                string? longName = null;

                while (true)
                {
                    _ct.ThrowIfCancellationRequested();
                    if (!ReadBlock()) return false;
                    if (IsAllZero(_block)) { SawEndMarker = true; return false; }

                    VerifyChecksum();

                    var name = Field(0, 100);
                    var prefix = Field(345, 155);
                    var type = (char)_block[156];
                    long size = Octal(124, 12);
                    var mtime = DateTimeOffset.FromUnixTimeSeconds(Octal(136, 12));

                    _remainingData = size;
                    _pendingPadding = (512 - (size % 512)) % 512;

                    if (type == 'L')   // GNU 长文件名
                    {
                        longName = ReadString(size);
                        continue;
                    }
                    if (type == 'K')   // GNU 长链接名，解压时用不到
                    {
                        Skip();
                        continue;
                    }

                    var full = longName ?? (string.IsNullOrEmpty(prefix) ? name : prefix + "/" + name);
                    Current = new TarHeader
                    {
                        Name = full,
                        Length = size,
                        ModificationTime = mtime,
                        IsDirectory = type == '5' || full.EndsWith("/", StringComparison.Ordinal),
                        IsSkipped = type is '1' or '2' or '3' or '4' or '6'
                    };
                    return true;
                }
            }

            /// <summary>把当前条目数据写到目标流，长度以头里声明的为准（不信流里的多余字节）。</summary>
            public void CopyTo(Stream destination)
            {
                var buffer = new byte[81920];
                while (_remainingData > 0)
                {
                    _ct.ThrowIfCancellationRequested();
                    var want = (int)Math.Min(buffer.Length, _remainingData);
                    var got = _stream.Read(buffer, 0, want);
                    if (got <= 0) throw new InvalidDataException("tar 数据区提前结束，文件被截断。");
                    destination.Write(buffer, 0, got);
                    _remainingData -= got;
                }
            }

            public void Skip()
            {
                var count = _remainingData + _pendingPadding;
                _remainingData = 0;
                _pendingPadding = 0;
                if (count <= 0) return;
                var buffer = new byte[81920];
                while (count > 0)
                {
                    var got = _stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                    // 以前读到 EOF 直接 return：截断的 tar 会被当成"后面没东西了"，
                    // 校验显示通过、解压少文件也不报错。现在必须明确报截断。
                    if (got <= 0) throw new InvalidDataException("tar 数据区提前结束，压缩包被截断。");
                    count -= got;
                }
            }

            // ── 内部 ──

            private bool ReadBlock()
            {
                var total = 0;
                while (total < 512)
                {
                    var n = _stream.Read(_block, total, 512 - total);
                    if (n <= 0) break;
                    total += n;
                }
                if (total == 0) return false;
                if (total < 512) throw new InvalidDataException("tar 头不完整，压缩包被截断。");
                return true;
            }

            private void VerifyChecksum()
            {
                long stored = 0;
                var s = Field(148, 8).Trim();
                if (s.Length > 0)
                {
                    try { stored = Convert.ToInt64(s, 8); }
                    catch (Exception) { throw new InvalidDataException("tar 头校验和字段无法解析，包已损坏。"); }
                }

                long unsignedSum = 0, signedSum = 0, zeroedSum = 0;
                for (var i = 0; i < 512; i++)
                {
                    var b = (i >= 148 && i < 156) ? 0x20 : _block[i];
                    unsignedSum += b;
                    signedSum += (sbyte)b;
                    zeroedSum += (i >= 148 && i < 156) ? 0 : _block[i];
                }
                // zeroedSum 是兼容口子：本引擎 2026-12 之前的版本写 checksum 时把字段清零再求和，
                // 那批老包按规范算会差 8×0x20，不该因为修了新包就把老包判成损坏。
                if (stored != unsignedSum && stored != signedSum && stored != zeroedSum)
                    throw new InvalidDataException($"tar 头校验和不符（记录 {stored}，实际 {unsignedSum}），包已损坏。");
            }

            private string ReadString(long size)
            {
                if (size <= 0 || size > 1 << 20) throw new InvalidDataException("tar 长名字区长度异常，包已损坏。");
                var buffer = new byte[size];
                var total = 0;
                while (total < size)
                {
                    var n = _stream.Read(buffer, total, (int)(size - total));
                    if (n <= 0) throw new InvalidDataException("tar 长名字区被截断。");
                    total += n;
                }
                _remainingData = 0;
                Skip();
                var end = buffer.Length;
                while (end > 0 && buffer[end - 1] == 0) end--;
                return Encoding.UTF8.GetString(buffer, 0, end);
            }

            private string Field(int offset, int length)
            {
                var end = offset;
                while (end < offset + length && _block[end] != 0) end++;
                return Encoding.UTF8.GetString(_block, offset, end - offset);
            }

            private long Octal(int offset, int length)
            {
                var s = Field(offset, length).Trim();
                if (s.Length == 0) return 0;
                long value = 0;
                foreach (var c in s)
                {
                    if (c < '0' || c > '7') throw new InvalidDataException("tar 数值字段不是八进制，包已损坏。");
                    value = value * 8 + (c - '0');
                }
                return value;
            }

            private static bool IsAllZero(byte[] block)
            {
                foreach (var b in block) if (b != 0) return false;
                return true;
            }
        }

        // ──────────────────────────── 工具 ────────────────────────────

        internal sealed record Item(string FullPath, string Relative, bool IsDirectory);

        /// <summary>
        /// 枚举要写进包的条目 —— 目录也算条目。
        /// 老实现只走 Directory.EnumerateFiles，于是空目录、以及只有空目录的层级压根不进包，
        /// 解出来自然就缺这些目录。
        /// </summary>
        internal static IEnumerable<Item> EnumerateTree(IReadOnlyList<string> sources, string? excludeFile = null)
        {
            // 不跟随重解析点（junction / 符号链接目录），否则自引用目录会无限递归把程序拖死；
            // IgnoreInaccessible 让没有权限的目录跳过而不是中途抛异常导致整个任务失败。
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                var trimmed = source.TrimEnd('*');
                if (File.Exists(trimmed))
                {
                    var full = Path.GetFullPath(trimmed);
                    if (excludeFile != null && string.Equals(full, excludeFile, StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(full)) yield return new Item(full, Path.GetFileName(full), false);
                    continue;
                }
                if (!Directory.Exists(trimmed)) continue;

                var root = Path.GetFullPath(trimmed)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var parent = Path.GetDirectoryName(root);
                if (string.IsNullOrEmpty(parent)) parent = root;

                if (seen.Add(root)) yield return new Item(root, Path.GetFileName(root), true);
                var dirs = new List<string>();
                var files = new List<string>();
                try { dirs.AddRange(Directory.EnumerateDirectories(root, "*", enumOptions)); } catch { }
                try { files.AddRange(Directory.EnumerateFiles(root, "*", enumOptions)); } catch { }
                foreach (var d in dirs)
                    if (seen.Add(d)) yield return new Item(d, Relative(parent, d), true);
                foreach (var f in files)
                {
                    if (excludeFile != null && string.Equals(f, excludeFile, StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(f)) yield return new Item(f, Relative(parent, f), false);
                }
            }
        }

        private static string Relative(string parent, string full) =>
            Path.GetRelativePath(parent, full).Replace('\\', '/');

        /// <summary>条目名统一成正斜杠：zip 规范要求，tar 也按惯例这么写。</summary>
        internal static string NormalizeName(string name) => (name ?? string.Empty).Replace('\\', '/');

        private static bool IsFriendlyError(Exception ex) =>
            ex is InvalidDataException or NotSupportedException or EndOfStreamException;

        /// <summary>
        /// 把 .NET 类库抛出的英文异常（如 "End of Central Directory record could not be found."、
        /// "The archive entry was compressed using an unsupported compression method."）翻成中文。
        /// 自己 throw 的中文消息（含汉字）原样返回。
        /// </summary>
        internal static string FriendlyMessage(Exception ex, string format)
        {
            var msg = (ex.Message ?? string.Empty).Trim();
            foreach (var ch in msg)
                if (ch >= 0x4E00 && ch <= 0x9FFF) return msg;
            return ex switch
            {
                NotSupportedException => $"暂不支持这种 {format} 压缩包的压缩方式（可能用了加密或不常见的算法）。",
                _ => $"不是有效的 {format} 压缩包：文件已损坏，或格式与扩展名不符。"
            };
        }

        /// <summary>gzip 文件必须以 1F 8B 开头，否则后面读到的 ISIZE/CRC 都是垃圾数据。</summary>
        private static void RequireGzipHeader(string path)
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 18)
                throw new InvalidDataException("不是有效的 gz 压缩包：文件太短，缺少 gzip 文件头。");
            Span<byte> head = stackalloc byte[2];
            if (fs.Read(head) < 2 || head[0] != 0x1F || head[1] != 0x8B)
                throw new InvalidDataException("不是有效的 gz 压缩包：缺少 gzip 文件头（可能是别的格式改了扩展名）。");
        }

        private static long GzipIsize(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                if (fs.Length < 18) return -1;
                fs.Seek(-4, SeekOrigin.End);
                var b = new byte[4];
                if (fs.Read(b, 0, 4) < 4) return -1;
                return BitConverter.ToUInt32(b, 0);
            }
            catch { return -1; }
        }

        /// <summary>读流到结尾，可选同步算 CRC，返回本次读出的字节数。</summary>
        private static long Drain(Stream input, byte[] buffer, Crc32? crc,
            long processedBase, long total, IProgress<ProgressInfo>? progress,
            string? name, CancellationToken ct)
        {
            long produced = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                crc?.Append(buffer.AsSpan(0, n));
                produced += n;
                if (progress != null && total > 0)
                    progress.Report(new ProgressInfo
                    {
                        Phase = ProgressPhase.Testing,
                        Percent = Math.Min(100, (processedBase + produced) * 100.0 / total),
                        CurrentFile = name,
                        ProcessedBytes = produced
                    });
            }
            return produced;
        }

        private static void CopyWithProgress(Stream input, Stream output,
            IProgress<ProgressInfo>? progress, ProgressPhase phase, int index, int total,
            string name, long knownLength, CancellationToken ct, Crc32? crc = null)
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                crc?.Append(buffer.AsSpan(0, n));
                output.Write(buffer, 0, n);
                read += n;
                if (progress != null && knownLength > 0)
                {
                    var filePercent = (double)read / knownLength * 100;
                    var overall = total > 1 ? ((index + filePercent / 100) / total) * 100 : filePercent;
                    progress.Report(new ProgressInfo
                    {
                        Phase = phase,
                        Percent = Math.Min(100, overall),
                        CurrentFile = name,
                        ProcessedBytes = read,
                        TotalBytes = knownLength
                    });
                }
            }
        }
    }

    /// <summary>CRC32（多项式 0xEDB88320）。.NET 没有公开实现，zip / gzip 校验都得用它。</summary>
    internal sealed class Crc32
    {
        private static readonly uint[] Table = BuildTable();
        private uint _value = 0xFFFFFFFFu;

        public uint Value => _value ^ 0xFFFFFFFFu;

        public void Append(ReadOnlySpan<byte> data)
        {
            var v = _value;
            foreach (var b in data)
                v = Table[(v ^ b) & 0xFF] ^ (v >> 8);
            _value = v;
        }

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var c = i;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }
    }
}
