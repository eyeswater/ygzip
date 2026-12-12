using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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

        /// <summary>是否为可识别的压缩包（含只读格式）。</summary>
        public static bool IsArchive(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            var ext = "." + GuessFormat(path);
            if (Compressible.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
            if (ReadOnly.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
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
            var name = Path.GetFileNameWithoutExtension(archivePath);
            var doubleExtGuarded = GuessFormat(archivePath) is "tgz" or "tbz2" or "txz" or "tzst"
                ? Path.GetFileNameWithoutExtension(name)
                : name;

            var baseDir = baseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory;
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
