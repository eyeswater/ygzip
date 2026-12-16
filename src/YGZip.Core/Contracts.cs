using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>覆盖策略：询问 / 全部覆盖 / 全部跳过 / 自动改名。</summary>
    public enum OverwriteMode
    {
        Ask = 0,
        Overwrite = 1,
        Skip = 2,
        Rename = 3
    }

    /// <summary>进度阶段。</summary>
    public enum ProgressPhase
    {
        Scanning,
        Compressing,
        Extracting,
        Testing,
        Finalizing
    }

    /// <summary>单个压缩包内条目。</summary>
    public sealed class ArchiveEntry
    {
        public string Path { get; set; } = string.Empty;
        public bool IsDirectory { get; set; }
        public long Size { get; set; }
        public long PackedSize { get; set; }
        public DateTime? Modified { get; set; }
        public string? Crc { get; set; }
        public bool Encrypted { get; set; }
        public string? Attributes { get; set; }
        public string? Method { get; set; }
        public long? BlockIndex { get; set; }
        public override string ToString() => $"{Path} ({Size})";
    }

    /// <summary>压缩包整体信息。</summary>
    public sealed class ArchiveInfo
    {
        public string ArchivePath { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public long PhysicalSize { get; set; }
        public long HeadersSize { get; set; }
        public bool Solid { get; set; }
        public bool HeaderEncrypted { get; set; }
        public bool HasPassword { get; set; }
        public string? Method { get; set; }
        public string? Comment { get; set; }
        public IReadOnlyList<string> Volumes { get; set; } = Array.Empty<string>();
        public IReadOnlyList<ArchiveEntry> Entries { get; set; } = Array.Empty<ArchiveEntry>();
    }

    /// <summary>进度回调载荷。</summary>
    public sealed class ProgressInfo
    {
        public ProgressPhase Phase { get; set; }
        public double Percent { get; set; }
        public string? CurrentFile { get; set; }
        public long ProcessedBytes { get; set; }
        public long TotalBytes { get; set; }
        public string? Message { get; set; }
        public override string ToString() => $"[{Phase}] {Percent:F0}% {CurrentFile}";
    }

    /// <summary>完整性测试结果。</summary>
    public sealed class TestResult
    {
        public bool Ok { get; set; }
        public string Output { get; set; } = string.Empty;
        public IReadOnlyList<string> Errors { get; set; } = Array.Empty<string>();
        public long ElapsedMilliseconds { get; set; }
    }

    /// <summary>压缩选项（与 UI 解耦的纯数据契约）。</summary>
    public sealed class CompressOptions
    {
        /// <summary>目标格式 id：7z / zip / tar / gz / bz2 / xz / tgz / wim。</summary>
        public string Format { get; set; } = "7z";
        /// <summary>压缩等级 0(仅存储) - 9(极限)。</summary>
        public int Level { get; set; } = 5;
        /// <summary>算法：7z→LZMA2 | zip→Deflate/Deflate64/BZip2/Copy。</summary>
        public string? Method { get; set; }
        /// <summary>固实压缩（7z 有效）。</summary>
        public bool Solid { get; set; } = true;
        /// <summary>分卷大小（字节），0 = 不分卷。</summary>
        public long VolumeSizeBytes { get; set; }
        /// <summary>口令，null = 不加密。</summary>
        public string? Password { get; set; }
        /// <summary>加密文件名（7z -mhe=on）。</summary>
        public bool EncryptHeaders { get; set; }
        /// <summary>线程数，0 = 自动。</summary>
        public int Threads { get; set; }
        /// <summary>是否按相对路径存储（保持目录结构）。</summary>
        public bool StoreFullPaths { get; set; } = true;
        /// <summary>附加参数直通（不含前导 '-' 也可）。</summary>
        public List<string> ExtraArgs { get; } = new List<string>();
        /// <summary>
        /// true 时允许在已有压缩包上追加（7-Zip 风格 `a` / shell-add-to）。
        /// false（默认）时目标已存在会被整体替换：引擎先写临时文件，成功后才原子换名，
        /// 失败或取消不会毁掉原包，也不会像 7z a 那样把旧条目混进新包里。
        /// </summary>
        public bool AppendToExisting { get; set; }
    }

    /// <summary>解压选项。</summary>
    public sealed class ExtractOptions
    {
        public string DestinationDirectory { get; set; } = string.Empty;
        public string? Password { get; set; }
        public OverwriteMode Overwrite { get; set; } = OverwriteMode.Ask;
        /// <summary>保留压缩包内目录结构。</summary>
        public bool KeepDirectoryStructure { get; set; } = true;
        /// <summary>恢复文件属性/时间戳。</summary>
        public bool RestoreAttributes { get; set; } = true;
        /// <summary>只解压这些条目（null = 全部）。</summary>
        public List<string>? IncludePatterns { get; set; }
        /// <summary>排除这些条目。</summary>
        public List<string>? ExcludePatterns { get; set; }
        /// <summary>旧版 zip 中文名代码页（如 936）；null = 交给 7z 自动判断。</summary>
        public int? LegacyCodePage { get; set; }
        public int Threads { get; set; }
        public List<string> ExtraArgs { get; } = new List<string>();
    }

    /// <summary>引擎能力描述。</summary>
    public interface IArchiveEngine
    {
        string Name { get; }
        /// <summary>可压缩的格式 id 集合。</summary>
        IReadOnlyCollection<string> CompressFormats { get; }
        /// <summary>可解压的格式 id 集合（含 rar 等只读格式）。</summary>
        IReadOnlyCollection<string> ExtractFormats { get; }

        Task<ArchiveInfo> ListAsync(string archivePath, string? password = null, CancellationToken cancellationToken = default);

        Task<TestResult> TestAsync(string archivePath, string? password = null,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default);

        Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default);

        Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default);
    }
}
