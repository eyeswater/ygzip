using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>对外统一入口：格式识别、默认选项、同名文件夹推断。</summary>
    public static class ArchiveService
    {
        private static readonly string[] Compressible =
        {
            ".7z", ".zip", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".wim",
            ".br", ".deflate", ".gzip", ".tbz2", ".txz", ".rgc", ".mbit"
        };

        private static readonly string[] ReadOnly =
        {
            ".rar", ".cab", ".iso", ".lzma", ".z", ".arj", ".lzh", ".cpio",
            ".rpm", ".deb", ".nsis", ".chm", ".msi", ".udf", ".dmg", ".hfs", ".001"
        };

        /// <summary>
        /// 创建默认引擎。优先使用纯托管的 YGZip 内置引擎（无需 7z.exe）；
        /// 只有内置引擎覆盖不了的格式（7z/rar/bz2/xz/cab/iso 等）才回退到 7z 后端。
        /// 显式传入 sevenZipPath 时强制使用 7z 后端。
        /// </summary>
        public static IArchiveEngine CreateDefault(string? sevenZipPath = null)
        {
            return new EngineRouter(sevenZipPath);
        }

        /// <summary>原行为：强制使用 7z 后端（需要 7z.exe）。</summary>
        public static IArchiveEngine CreateSevenZip(string? sevenZipPath = null) => new SevenZipEngine(sevenZipPath);

        /// <summary>按扩展名推断格式 id（如 .tar.gz → tgz）。</summary>
        public static string GuessFormat(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var name = Path.GetFileName(path).ToLowerInvariant();

            var doubleExt = new Dictionary<string, string>
            {
                { ".tar.gz", "tgz" }, { ".tar.bz2", "tbz2" }, { ".tar.xz", "txz" }, { ".tar.zst", "tzst" },
                { ".7z.001", "7z" }, { ".zip.001", "zip" },
                { ".tar.br", "tbr" }
            };

            foreach (var kv in doubleExt)
                if (name.EndsWith(kv.Key, StringComparison.Ordinal)) return kv.Value;

            var ext = Path.GetExtension(name);
            return ext.TrimStart('.');
        }

        /// <summary>单文件容器格式：一次只装一个文件，不带目录树（gz/br/deflate/rgc/mbit）。</summary>
        public static bool IsSingleFileContainer(string format) =>
            format is "gz" or "gzip" or "br" or "deflate" or "rgc" or "mbit";

        /// <summary>
        /// 这些扩展名底层也是 ZIP（PK 头），但它们是文档/安装包，不是压缩包。
        /// 拖一个 .docx 进来应当去压缩，而不是被当成压缩包展开成一堆 XML。
        /// </summary>
        private static readonly HashSet<string> ZipBasedNonArchives = new(StringComparer.OrdinalIgnoreCase)
        {
            ".docx", ".docm", ".xlsx", ".xlsm", ".xlsb", ".pptx", ".pptm",
            ".odt", ".ods", ".odp", ".ott", ".ots", ".otp",
            ".epub", ".apk", ".aab", ".jar", ".war", ".ear", ".aar",
            ".nupkg", ".vsix", ".msix", ".msixbundle", ".appx", ".appxbundle",
            ".xps", ".oxps", ".usdz", ".kmz", ".ipa", ".whl", ".egg",
            ".crx", ".xpi", ".fbx", ".sb3", ".sketch", ".fig"
        };

        /// <summary>是否为可识别的压缩包（含只读格式）。</summary>
        public static bool IsArchive(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            var fileExt = Path.GetExtension(path);
            if (ZipBasedNonArchives.Contains(fileExt)) return false;
            var ext = "." + GuessFormat(path);
            if (Compressible.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
            if (ReadOnly.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
            // 只有扩展名不认识时才看魔数；已知的普通文件（.txt/.jpg/...）不去嗅探。
            if (!string.IsNullOrEmpty(fileExt)) return false;
            return LooksLikeSevenZipHeader(path) || LooksLikeZipHeader(path);
        }

        public static bool CanCompressTo(string format) =>
            CapabilityProbe.Value.CompressFormats.Contains(
                (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);

        /// <summary>当前这台机器上真实可用的压缩格式（会算上 7z / MinBit 是否在场）。</summary>
        public static IReadOnlyCollection<string> CompressibleFormats => CapabilityProbe.Value.CompressFormats;

        /// <summary>
        /// 能力探测用的单例。以前 CanCompressTo 查的是一张写死的扩展名表，
        /// 于是"没有 7z 也能压 bz2/xz/wim"这种谎话一直没人发现。
        /// </summary>
        private static readonly Lazy<IArchiveEngine> CapabilityProbe = new(() => new EngineRouter());

        /// <summary>推断解压目标："同名文件夹"。stats.cs 里 D:\a\demo.zip → D:\a\demo\</summary>
        public static string SuggestExtractDirectory(string archivePath, string? baseDirectory = null)
        {
            var baseDir = baseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory;
            // 单文件容器（.gz/.br/.deflate/.rgc/.mbit）解出来就是一个文件，落在压缩包旁边即可，
            // 不该再套一层同名文件夹（以前会解出 x\x 这种套娃）。
            if (IsSingleFileContainer(GuessFormat(archivePath))) return baseDir;

            var name = Path.GetFileNameWithoutExtension(archivePath);
            var doubleExtGuarded = GuessFormat(archivePath) is "tgz" or "tbz2" or "txz" or "tzst"
                ? Path.GetFileNameWithoutExtension(name)
                : name;

            return Path.Combine(baseDir, doubleExtGuarded);
        }

        /// <summary>推断默认压缩包路径：D:\a\demo（目录）→ D:\a\demo.zip</summary>
        public static string SuggestArchivePath(IReadOnlyList<string> sources, string format = "zip")
        {
            if (sources == null || sources.Count == 0) return Path.Combine(Environment.CurrentDirectory, "archive." + format);

            var first = sources[0].TrimEnd('\\', '*');
            var dir = Path.GetDirectoryName(Path.GetFullPath(first)) ?? Environment.CurrentDirectory;
            var baseName = sources.Count > 1
                ? Path.GetFileName(dir.TrimEnd('\\')) is { Length: > 0 } n ? n : "archive"
                : Path.GetFileName(first);
            var ext = "." + format.TrimStart('.');
            // 单文件容器沿用原文件名：report.pdf → report.pdf.gz，解压时去掉 .gz 就能还原成 report.pdf。
            if (sources.Count == 1 && IsSingleFileContainer(format) && File.Exists(first))
                return Path.Combine(dir, Path.GetFileName(first) + ext);
            return Path.Combine(dir, baseName + ext);
        }

        public static CompressOptions DefaultsFor(string format)
        {
            var f = (format ?? "7z").Trim().ToLowerInvariant();
            return new CompressOptions
            {
                Format = f,
                Level = 5,
                Solid = f == "7z",
                Method = f switch
                {
                    "7z" => "LZMA2",
                    "zip" => "Deflate",
                    "tar" => null,
                    "gz" or "gzip" => null,
                    "tgz" => null,
                    "br" => "Brotli",
                    "deflate" => "Deflate",
                    "bz2" or "tbz2" => null,
                    "xz" or "txz" => null,
                    _ => null
                }
            };
        }

        public static ExtractOptions DefaultsForExtract(string archivePath, string? destination = null) =>
            new ExtractOptions
            {
                DestinationDirectory = destination ?? SuggestExtractDirectory(archivePath),
                Overwrite = OverwriteMode.Ask,
                RestoreAttributes = true,
                KeepDirectoryStructure = true
            };

        /// <summary>
        /// 列出解压后会和目标目录里已有东西"撞名"的条目（压缩包内的相对路径）。
        ///
        /// 判定规则：
        ///   - 文件条目：目标位置已有同名文件或同名文件夹 → 冲突；
        ///   - 文件夹条目：目标位置是一个同名"文件"（占着文件夹的位置）→ 冲突；
        ///     目标位置已经是文件夹不算冲突——往已有文件夹里合并是解压的常态。
        /// 单文件容器（gz/br/deflate/rgc/mbit）解出来是"去掉后缀"的一个文件，按这个规则单独判断。
        /// 目标目录不存在或为空时直接返回空列表；任何读取失败都当作"没冲突"，
        /// 让解压流程自己报出更准确的错，不在这里拦路。
        /// </summary>
        public static async Task<IReadOnlyList<string>> FindExtractConflictsAsync(
            IArchiveEngine engine, string archivePath, string destination,
            string? password = null, CancellationToken cancellationToken = default)
        {
            var conflicts = new List<string>();
            if (engine == null || string.IsNullOrWhiteSpace(destination) || !Directory.Exists(destination)) return conflicts;

            string root;
            try { root = Path.GetFullPath(destination); }
            catch { return conflicts; }
            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            var format = GuessFormat(archivePath).ToLowerInvariant();
            if (IsSingleFileContainer(format))
            {
                var name = Path.GetFileNameWithoutExtension(archivePath);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var target = Path.Combine(root, name);
                    if (File.Exists(target) || Directory.Exists(target)) conflicts.Add(name);
                }
                return conflicts;
            }

            ArchiveInfo info;
            try { info = await engine.ListAsync(archivePath, password, cancellationToken).ConfigureAwait(false); }
            catch { return conflicts; }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in info.Entries)
            {
                var rel = (entry.Path ?? string.Empty).Replace('\\', '/').TrimStart('/');
                if (rel.Length == 0) continue;
                // 退出到目标目录之外的条目（../x 或盘符路径）不参与判断，交给解压环节去拒绝。
                string target;
                try { target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))); }
                catch { continue; }
                if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                bool hit;
                if (entry.IsDirectory)
                {
                    hit = File.Exists(target);
                }
                else
                {
                    // 路径末尾带分隔符的条目在不同引擎里不一定标 IsDirectory，这里再兜一层。
                    hit = File.Exists(target) || Directory.Exists(target);
                    if (!hit && rel.EndsWith("/", StringComparison.Ordinal)) hit = File.Exists(target);
                }
                if (!hit) continue;
                var shown = rel.TrimEnd('/');
                if (shown.Length > 0 && seen.Add(shown)) conflicts.Add(shown);
            }
            return conflicts;
        }

        private static bool LooksLikeSevenZipHeader(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                Span<byte> head = stackalloc byte[8];
                var read = fs.Read(head);
                if (read < 6) return false;
                // 7z: 37 7A BC AF 27 1C
                return head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC &&
                       head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C;
            }
            catch { return false; }
        }

        private static bool LooksLikeZipHeader(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                Span<byte> head = stackalloc byte[4];
                return fs.Read(head) >= 4 && head[0] == 0x50 && head[1] == 0x4B &&
                       (head[2] == 0x03 || head[2] == 0x05 || head[2] == 0x07);
            }
            catch { return false; }
        }
    }
}
