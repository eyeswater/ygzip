using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>
    /// 引擎路由器：按格式把请求分派给纯托管引擎或 7z 后端。
    ///
    /// - zip / tar / tgz / gz / gzip / br / deflate → 内置引擎（不需要 7z.exe）
    /// - 7z / rar / bz2 / xz / tbz2 / txz / cab / iso / wim ... → 7z 后端（需要 7z.exe）
    ///
    /// 这样 7z 从"硬依赖"变成"可选后端"：没有 7z.exe 时，常见格式照样可用。
    /// </summary>
    public sealed class EngineRouter : IArchiveEngine
    {
        private readonly ManagedEngine _managed = new ManagedEngine();
        private readonly ManagedSevenZipEngine _managed7z = new ManagedSevenZipEngine();
        private readonly CodecEngine _codec = new CodecEngine();
        private readonly MinBitEngine? _minbit = MinBitEngine.Available ? new MinBitEngine() : null;
        private readonly Lazy<IArchiveEngine?> _sevenZip;
        private readonly Lazy<string[]> _compressFormats;
        private readonly Lazy<string[]> _extractFormats;

        public string Name => "YGZip 自动";

        public IReadOnlyCollection<string> CompressFormats => _compressFormats.Value;

        public IReadOnlyCollection<string> ExtractFormats => _extractFormats.Value;

        public EngineRouter(string? sevenZipPath = null)
        {
            _sevenZip = new Lazy<IArchiveEngine?>(() =>
            {
                try { return new SevenZipEngine(sevenZipPath); }
                catch (FileNotFoundException) { return null; }
            });

            // 能力列表延迟到第一次访问时再算：构造本身不碰磁盘/不扫 PATH，
            // 窗口能更早显示出来。
            _compressFormats = new Lazy<string[]>(() => BuildFormats(compress: true));
            _extractFormats = new Lazy<string[]>(() => BuildFormats(compress: false));
        }

        private string[] BuildFormats(bool compress)
        {
            var set = new HashSet<string>(
                compress ? _managed.CompressFormats : _managed.ExtractFormats, StringComparer.OrdinalIgnoreCase);
            set.UnionWith(compress ? _codec.CompressFormats : _codec.ExtractFormats);
            if (_minbit != null)
                set.UnionWith(compress ? _minbit.CompressFormats : _minbit.ExtractFormats);

            // 内置 7z 引擎始终可用：没装 7z.exe 也能解压、列表、测试和普通压缩 .7z。
            set.UnionWith(compress ? _managed7z.CompressFormats : _managed7z.ExtractFormats);

            // 7z 后端的格式只在真的找到 7z.exe 时才对外声明。
            // 以前是无条件把 7z/rar/bz2/xz/wim 全塞进能力列表：界面上能选、点下去才报
            // "未找到 7z.exe"，等于 UI 在撒谎。现在能力列表按后端实际情况生成。
            var sevenZip = _sevenZip.Value;
            if (sevenZip != null)
                set.UnionWith(compress ? sevenZip.CompressFormats : sevenZip.ExtractFormats);

            return set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>当前 7z 后端是否可用。</summary>
        public bool HasSevenZipBackend => _sevenZip.Value != null;

        /// <summary>当前实际使用的后端名（用于 info 命令展示）。</summary>
        public string BackendName =>
            (HasSevenZipBackend ? "内置 + 7-Zip" : "内置") + (_minbit != null ? " + MinBit" : "");

        private IArchiveEngine Pick(string? format)
        {
            var f = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
            if (ManagedEngine.Handles(f)) return _managed;
            if (CodecEngine.Handles(f)) return _codec;
            if (_minbit != null && MinBitEngine.Handles(f)) return _minbit;
            // 7z：装了外部 7z.exe 就优先用它（算法/加密/分卷最全）；否则用内置托管引擎兜底。
            if (f == "7z") return _sevenZip.Value ?? (IArchiveEngine)_managed7z;
            return RequireSevenZip(f);
        }

        private IArchiveEngine PickByPath(string path)
        {
            var format = ArchiveService.GuessFormat(path).ToLowerInvariant();
            // 加密 zip 必须交给 7z：.NET 的 ZipArchive 读不了 AES 条目（方法 99），
            // 交给它只会抛一句"不支持的压缩方法"，用户看不出是加密包。
            if (format == "zip" && ZipLooksEncrypted(path)) return RequireSevenZip("加密 zip");
            if (ManagedEngine.Handles(format)) return _managed;
            if (CodecEngine.Handles(format)) return _codec;
            if (_minbit != null && MinBitEngine.Handles(format)) return _minbit;
            // .7z 扩展名：外部后端优先，缺失时走内置托管引擎（不再直接报"未找到 7z.exe"）。
            if (format == "7z") return _sevenZip.Value ?? (IArchiveEngine)_managed7z;
            // 按魔数兜底：无扩展名但确实是 zip / gzip / mbit
            try
            {
                using var fs = File.OpenRead(path);
                Span<byte> head = stackalloc byte[4];
                if (fs.Read(head) >= 4)
                {
                    if (head[0] == 0x50 && head[1] == 0x4B) return _managed; // PK
                    if (head[0] == 0x1F && head[1] == 0x8B) return _managed; // gzip
                    if (head[0] == (byte)'M' && head[1] == (byte)'B' &&
                        head[2] == (byte)'I' && head[3] == (byte)'T' && _minbit != null) return _minbit;
                    if (head[0] == 0x37 && head[1] == 0x7A) return _sevenZip.Value ?? (IArchiveEngine)_managed7z;
                    if (head[0] == 0x52 && head[1] == 0x61) return RequireSevenZip("rar");
                }
            }
            catch { }
            return RequireSevenZip(format);
        }

        /// <summary>
        /// 判断 zip 是否加密：走中央目录逐条看通用标志位 bit 0（APPNOTE 4.4.4）。
        ///
        /// 不能只看第一个本地文件头 —— 7-Zip 生成的 AES 包里，第一个条目往往是未加密的
        /// 目录项（flags=0x0000, method=0），真正加密的是后面的文件，一眼扫过去会漏掉，
        /// 于是加密包被交给内置引擎，最后报一句"不支持的压缩方法"，用户根本看不出是加密包。
        /// </summary>
        private static bool ZipLooksEncrypted(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                if (fs.Length < 22) return false;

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
                    {
                        eocd = i;
                        break;
                    }
                }
                if (eocd < 0) return false;

                var count = BitConverter.ToUInt16(tail, eocd + 10);
                var cdSize = BitConverter.ToUInt32(tail, eocd + 12);
                var cdOffset = BitConverter.ToUInt32(tail, eocd + 16);
                // ZIP64 或异常值：不猜，交给上层按普通 zip 处理
                if (cdOffset == 0xFFFFFFFF || count == 0xFFFF) return false;
                if ((long)cdOffset + cdSize > fs.Length || cdSize == 0) return false;

                var central = new byte[cdSize];
                fs.Seek(cdOffset, SeekOrigin.Begin);
                var read = 0;
                while (read < central.Length)
                {
                    var n = fs.Read(central, read, central.Length - read);
                    if (n <= 0) break;
                    read += n;
                }

                var p = 0;
                for (var i = 0; i < count && p + 46 <= read; i++)
                {
                    if (central[p] != 0x50 || central[p + 1] != 0x4B ||
                        central[p + 2] != 0x01 || central[p + 3] != 0x02) return false;
                    var flags = central[p + 8] | (central[p + 9] << 8);
                    if ((flags & 0x1) != 0) return true;
                    var nameLen = central[p + 28] | (central[p + 29] << 8);
                    var extraLen = central[p + 30] | (central[p + 31] << 8);
                    var commentLen = central[p + 32] | (central[p + 33] << 8);
                    p += 46 + nameLen + extraLen + commentLen;
                }
                return false;
            }
            catch { return false; }
        }

        private IArchiveEngine RequireSevenZip(string format)
        {            var engine = _sevenZip.Value;
            if (engine == null)
                throw new ArchiveException(
                    $"格式 {format} 需要 7-Zip 后端，但本机未找到 7z.exe。" +
                    "可把 7z.exe 放到程序目录或设置 YGZIP_7Z 环境变量；" +
                    "zip/tar/tgz/gz/br/deflate 无需 7z，可直接用。", 2, string.Empty);
            return engine;
        }

        // 下面四个转发方法一律走 Task.Run：
        // 内置引擎（ManagedEngine / CodecEngine / MinBitEngine / ManagedSevenZipEngine）的实现体
        // 是同步的，直接在 UI 线程跑会把窗口冻住（大文件时表现为"未响应/崩溃"）。
        // 在路由层统一挪到线程池，所有外壳（CLI / Lite / Std / Pro）都自动受益。
        public Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
            CancellationToken cancellationToken = default) =>
            Task.Run(() => PickByPath(archivePath).ListAsync(archivePath, password, cancellationToken), cancellationToken);

        public Task<TestResult> TestAsync(string archivePath, string? password = null,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default) =>
            Task.Run(() => PickByPath(archivePath).TestAsync(archivePath, password, progress, cancellationToken), cancellationToken);

        public Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default) =>
            Task.Run(() => CompressCoreAsync(sources, archivePath, options, progress, cancellationToken),
                CancellationToken.None);

        private async Task CompressCoreAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sources == null || sources.Count == 0)
                throw new ArchiveException("至少需要一个要压缩的源文件或文件夹。", 2, string.Empty);
            if (string.IsNullOrWhiteSpace(archivePath))
                throw new ArchiveException("没有指定压缩包保存路径。", 2, string.Empty);

            // 去重 + 存在性检查：拖拽/多选可能带进来重复路径；不存在的源要让用户看到明确的话。
            var clean = new List<string>();
            foreach (var s in sources)
            {
                var p = (s ?? string.Empty).Trim().Trim('"').TrimEnd('*');
                if (p.Length == 0) continue;
                string full;
                try { full = Path.GetFullPath(p); } catch { throw new ArchiveException("源路径不合法：" + s, 2, s ?? string.Empty); }
                if (!File.Exists(full) && !Directory.Exists(full))
                    throw new ArchiveException("源文件或文件夹不存在：" + full, 2, full);
                if (!clean.Contains(full, StringComparer.OrdinalIgnoreCase)) clean.Add(full);
            }
            if (clean.Count == 0)
                throw new ArchiveException("没有找到可压缩的文件或文件夹。", 2, string.Empty);

            var format = (options.Format ?? ArchiveService.GuessFormat(archivePath)).Trim().TrimStart('.').ToLowerInvariant();
            options.Format = format;

            if (!CompressFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
                throw new ArchiveException(
                    $"当前环境不能压缩为 {format} 格式。可用格式：{string.Join(" / ", CompressFormats)}。", 2, string.Empty);

            // 加密是路由层面的决策，不能交给内置引擎 —— 它压根没有加密实现，
            // 以前设了口令照样给一个明文包，用户以为加了密，其实是裸的。
            if (!string.IsNullOrEmpty(options.Password))
            {
                if (format == "zip")
                {
                    if (!HasSevenZipBackend)
                        throw new ArchiveException(
                            "加密 zip 需要 7-Zip 后端（内置引擎只会明文 Deflate）。" +
                            "请把 7z.exe 放到程序目录或设置 YGZIP_7Z；不需要加密时请留空口令。",
                            3, string.Empty);
                    // zip AES 由 7z 做（走下面的临时文件 + 原子换名流程），
                    // 7z 的 zip 实现只接受 ASCII 口令（它自己会给出明确报错）。
                    var zipEngine = _sevenZip.Value!;
                    var zipTarget = Path.GetFullPath(archivePath);
                    await CompressAtomicAsync(zipEngine, clean, zipTarget, options, progress, cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }
                if (ManagedEngine.Handles(format) || CodecEngine.Handles(format) ||
                    (MinBitEngine.Handles(format)))
                    throw new ArchiveException(
                        $"{format} 格式本身没有加密能力，口令会被丢掉，所以直接拒绝。" +
                        "需要加密请改用 7z 或加密 zip。", 3, string.Empty);
            }

            // 高级 7z 选项（口令 / 分卷 / 加密文件名）内置写入器做不了：
            // 有外部后端就交给它；没有就明确报错，绝不静默产出没加密、不分卷的包。
            if (format == "7z" && !HasSevenZipBackend &&
                (!string.IsNullOrEmpty(options.Password) || options.VolumeSizeBytes > 0 || options.EncryptHeaders))
            {
                throw new ArchiveException(
                    "加密、分卷或加密文件名的 7z 需要 7-Zip 后端；普通 7z 压缩与解压无需 7z.exe，可直接使用。",
                    3, string.Empty);
            }

            string target;
            try { target = Path.GetFullPath(archivePath); }
            catch (Exception ex) { throw new ArchiveException("保存路径不合法：" + archivePath, 2, ex.Message); }
            if (Directory.Exists(target))
                throw new ArchiveException("目标路径是一个文件夹，不能当压缩包保存：" + target, 2, target);
            foreach (var s in clean)
                if (File.Exists(s) && string.Equals(s, target, StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException(
                        $"不能把压缩包保存成源文件本身：{Path.GetFileName(target)}。请换一个文件名。", 2, target);

            var engine = Pick(format);

            // 追加模式（CLI 的 7z 风格 a / shell-add-to）保留原来的行为，直接写进已有包。
            if (options.AppendToExisting)
            {
                await AwaitEngine(engine, clean, target, options, progress, cancellationToken).ConfigureAwait(false);
                return;
            }

            await CompressAtomicAsync(engine, clean, target, options, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// 原子写入：引擎先写同目录临时文件，全部成功了才换名成正式文件。
        /// 失败/取消/磁盘满/目标被占用都不会毁掉原来的压缩包；
        /// 也不会出现 7z a 往旧包里混条目（以前目标已存在时会越压越大、内容越压越乱）。
        /// </summary>
        private static async Task CompressAtomicAsync(IArchiveEngine engine, IReadOnlyList<string> sources, string target,
            CompressOptions options, IProgress<ProgressInfo>? progress, CancellationToken cancellationToken)
        {
            if (Directory.Exists(target))
                throw new ArchiveException("目标路径是一个文件夹，不能当压缩包保存：" + target, 2, target);
            foreach (var s in sources)
                if (string.Equals(s, target, StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException(
                        $"不能把压缩包保存成源文件本身：{Path.GetFileName(target)}。请换一个文件名。", 2, target);

            var dir = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir)) dir = Environment.CurrentDirectory;
            Directory.CreateDirectory(dir);
            var stamp = Guid.NewGuid().ToString("N").Substring(0, 8);
            var temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + stamp + ".ygztmp");
            var hasVolumes = options.VolumeSizeBytes > 0;

            try
            {
                await AwaitEngine(engine, sources, temp, options, progress, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (hasVolumes)
                {
                    var parts = SafeGetFiles(dir, Path.GetFileName(temp) + ".*")
                        .Where(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"\.\d{3}$"))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                    if (parts.Count == 0)
                        throw new ArchiveException("分卷压缩没有产出任何分卷文件。", 2, string.Empty);

                    // 清掉旧版多出来的分卷（上次 5 卷这次 3 卷时，旧的第 4、5 卷不能留着）
                    foreach (var old in SafeGetFiles(dir, Path.GetFileName(target) + ".*")
                                 .Where(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"\.\d{3}$")))
                    {
                        try { File.Delete(old); } catch { }
                    }
                    foreach (var part in parts)
                    {
                        var suffix = part.Substring(temp.Length); // 形如 .001
                        File.Move(part, target + suffix, true);
                    }
                }
                else
                {
                    if (!File.Exists(temp))
                        throw new ArchiveException("压缩引擎没有生成压缩包文件。", 2, string.Empty);
                    File.Move(temp, target, true);
                }
            }
            catch (IOException ex)
            {
                throw new ArchiveException(
                    ex.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
                        ? $"有文件正被其他程序占用，无法读取。{ex.Message}"
                        : $"无法写入目标压缩包：{Path.GetFileName(target)}（可能正被其他程序占用，或磁盘空间不足）。{ex.Message}",
                    2, ex.ToString());
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new ArchiveException(
                    $"没有权限写入目标位置：{target}。{ex.Message}", 2, ex.ToString());
            }
            finally
            {
                // 成功时临时文件已经被 Move 走了；失败/取消时把残余清掉。
                TryDelete(temp);
                foreach (var leftover in SafeGetFiles(dir, Path.GetFileName(temp) + ".*"))
                    TryDelete(leftover);
            }
        }

        private static Task AwaitEngine(IArchiveEngine engine, IReadOnlyList<string> sources, string target,
            CompressOptions options, IProgress<ProgressInfo>? progress, CancellationToken ct) =>
            engine.CompressAsync(sources, target, options, progress, ct);

        private static string[] SafeGetFiles(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern); } catch { return Array.Empty<string>(); }
        }

        private static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        public Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default) =>
            Task.Run(() => PickByPath(archivePath).ExtractAsync(archivePath, options, progress, cancellationToken),
                cancellationToken);
    }
}
