using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>
    /// RGC 算法引擎：把递归分组编码（Recursive Group Coding）作为单文件格式 .rgc。
    ///
    /// 适用于偏斜分布数据（日志、DCT 系数、枚举流）。纯 C# 实现，零外部依赖。
    /// MinBit 已改由 MinBitEngine 调用官方原生库，本引擎不再处理 .mb。
    /// </summary>
    public sealed class CodecEngine : IArchiveEngine
    {
        public string Name => "YGZip RGC";

        public IReadOnlyCollection<string> CompressFormats { get; } = new[] { "rgc" };
        public IReadOnlyCollection<string> ExtractFormats { get; } = new[] { "rgc" };

        public static bool Handles(string format)
            => (format ?? string.Empty).Trim().TrimStart('.').Equals("rgc", StringComparison.OrdinalIgnoreCase);

        // .rgc 容器：
        //   v1: 魔数4 + 版本1 + 保留3                         + RGC 数据
        //   v2: 魔数4 + 版本2 + 保留3 + CRC32(4，原数据校验)   + RGC 数据
        // RGC 本身是纯熵编码，没有校验位：包坏了一个字节，解出来只是一堆"看起来正常"的乱码，
        // 以前 TestAsync 也只能验"能不能解"，验不出"解出来对不对"。v2 补上 CRC32。
        private static readonly byte[] RgcMagicV1 = { (byte)'Y', (byte)'G', (byte)'R', (byte)'G', 1, 0, 0, 0 };
        private static readonly byte[] RgcMagicV2 = { (byte)'Y', (byte)'G', (byte)'R', (byte)'G', 2, 0, 0, 0 };

        /// <summary>容器头长度（不含 CRC）。</summary>
        private const int HeaderLength = 8;

        /// <summary>解出容器信息：版本、CRC（v1 为 null）、RGC 流起始偏移。</summary>
        private static (int Version, uint? Crc, int PayloadOffset) ReadContainer(byte[] bytes)
        {
            if (bytes.Length < HeaderLength) throw new InvalidDataException("RGC 数据太短。");
            for (var i = 0; i < 4; i++)
                if (bytes[i] != RgcMagicV1[i]) throw new InvalidDataException("不是有效的 RGC 文件。");

            var version = bytes[4];
            if (version == 1) return (1, null, HeaderLength);
            if (version == 2)
            {
                if (bytes.Length < HeaderLength + 4) throw new InvalidDataException("RGC v2 头部不完整。");
                return (2, BitConverter.ToUInt32(bytes, HeaderLength), HeaderLength + 4);
            }
            throw new InvalidDataException($"不支持的 RGC 版本：{version}");
        }

        public Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
            CancellationToken cancellationToken = default)
        {
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            var physical = new FileInfo(archivePath).Length;
            var info = new ArchiveInfo
            {
                ArchivePath = archivePath,
                Format = "rgc",
                PhysicalSize = physical,
                Method = "RGC"
            };
            string name = Path.GetFileNameWithoutExtension(archivePath);
            // 原长就在容器头后面 4 字节（v2 还要跳过 4 字节 CRC），
            // 没必要为了它把整个包读进内存。
            long originalSize = -1;
            try
            {
                using var fs = File.OpenRead(archivePath);
                var head = new byte[16];
                var read = fs.Read(head, 0, 16);
                if (read >= HeaderLength)
                {
                    var sizeAt = head[4] == 2 ? HeaderLength + 4 : HeaderLength;
                    if (read >= sizeAt + 4) originalSize = BitConverter.ToInt32(head, sizeAt);
                }
            }
            catch { }
            info.Entries = new[]
            {
                new ArchiveEntry { Path = name, Size = originalSize, PackedSize = physical, Method = info.Method }
            };
            return Task.FromResult(info);
        }

        public Task<TestResult> TestAsync(string archivePath, string? password = null,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var errors = new List<string>();
            bool ok = false;
            try
            {
                var bytes = File.ReadAllBytes(archivePath);
                var (version, crc, offset) = ReadContainer(bytes);
                var raw = RgcCodec.Decompress(bytes.AsSpan(offset));
                if (crc.HasValue)
                {
                    var actual = ComputeCrc(raw);
                    if (actual != crc.Value)
                        throw new InvalidDataException(
                            $"RGC 内容校验失败（包内 {crc.Value:X8}，实际 {actual:X8}），数据已损坏。");
                }
                else if (version == 1)
                {
                    errors.Add("这是 v1 容器，没有内建校验，只能确认「解得开」；重新压缩一次可获得 v2 校验。");
                }
                ok = true;
            }
            catch (Exception ex) { errors.Add(ex.Message); ok = errors.Count == 0; }
            sw.Stop();
            return Task.FromResult(new TestResult
            {
                Ok = ok,
                Output = errors.Count == 0 ? "OK" : string.Join("\n", errors),
                Errors = errors,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            });
        }

        public Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            if (sources == null || sources.Count != 1)
                throw new ArgumentException(".rgc 一次只能处理单个文件。");
            var source = sources[0].TrimEnd('*');
            if (Directory.Exists(source)) throw new ArgumentException(".rgc 不能直接压缩文件夹。");
            if (new FileInfo(source).Length > RgcCodec.MaxInputBytes)
                throw new ArgumentException(
                    $"RGC 单文件上限 {RgcCodec.MaxInputBytes / 1024 / 1024} MB，大文件请用 zip / tar。");

            var raw = File.ReadAllBytes(source);
            progress?.Report(new ProgressInfo { Phase = ProgressPhase.Scanning, Percent = 10, CurrentFile = source });
            var encoded = RgcCodec.Compress(raw);
            var output = new byte[RgcMagicV2.Length + 4 + encoded.Length];
            Buffer.BlockCopy(RgcMagicV2, 0, output, 0, RgcMagicV2.Length);
            BitConverter.GetBytes(ComputeCrc(raw)).CopyTo(output, RgcMagicV2.Length);
            Buffer.BlockCopy(encoded, 0, output, RgcMagicV2.Length + 4, encoded.Length);

            progress?.Report(new ProgressInfo { Phase = ProgressPhase.Compressing, Percent = 90, CurrentFile = source });
            var dir = Path.GetDirectoryName(archivePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(archivePath, output);
            progress?.Report(new ProgressInfo { Phase = ProgressPhase.Finalizing, Percent = 100, Message = "完成" });
            return Task.CompletedTask;
        }

        public Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            var bytes = File.ReadAllBytes(archivePath);
            var (_, crc, offset) = ReadContainer(bytes);
            var raw = RgcCodec.Decompress(bytes.AsSpan(offset));
            if (crc.HasValue && ComputeCrc(raw) != crc.Value)
                throw new ArchiveException("RGC 内容校验失败，数据已损坏，已放弃写出。", 2, string.Empty);

            var dest = string.IsNullOrWhiteSpace(options.DestinationDirectory)
                ? Path.GetDirectoryName(Path.GetFullPath(archivePath))!
                : options.DestinationDirectory;
            Directory.CreateDirectory(dest);
            var name = Path.GetFileNameWithoutExtension(archivePath);
            var target = Path.GetFullPath(Path.Combine(dest, name));
            if (!PathUtil.IsInside(Path.GetFullPath(dest), target))
                throw new ArchiveException("检测到路径越界，已阻止：" + name, 2, name);
            if (File.Exists(target))
            {
                target = options.Overwrite switch
                {
                    OverwriteMode.Skip => null!,
                    OverwriteMode.Rename => PathUtil.UniquePath(target),
                    _ => target
                };
            }
            if (target != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var part = target + ".ygzpart";
                try
                {
                    File.WriteAllBytes(part, raw);
                    File.Move(part, target, true);
                }
                finally { try { if (File.Exists(part)) File.Delete(part); } catch { } }
                if (options.RestoreAttributes) try { File.SetLastWriteTime(target, DateTime.Now); } catch { }
            }
            progress?.Report(new ProgressInfo { Phase = ProgressPhase.Extracting, Percent = 100, Message = "完成" });
            return Task.CompletedTask;
        }

        private static uint ComputeCrc(byte[] data)
        {
            var crc = new Crc32();
            crc.Append(data);
            return crc.Value;
        }
    }
}
