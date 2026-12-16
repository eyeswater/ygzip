using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>
    /// MinBit 引擎 —— 接入 NeiH4207/minbit v4.0.1 官方原生库（MIT）。
    ///
    /// MinBit 是基于 Bitwise Context Mixing 的通用无损压缩器，
    /// 与 RGC 类似面向字节流，但带算术编码、上下文混合、BCJ/WRT/Preflate 等前置变换。
    /// 通过随包发布的 minbit.dll 调用官方 C11 ABI，生成的 .mbit 文件与官方 CLI 完全互通。
    ///
    /// 原生库缺失时 Available == false，路由器会自动跳过，不影响其余格式。
    /// </summary>
    public sealed class MinBitEngine : IArchiveEngine
    {
        private const string DllName = "minbit.dll";

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeCompressOptions
        {
            public int level;
            public int threads;
            public uint block_size;
            public int auto_transform;
            public int allow_raw_fallback;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeDecompressOptions
        {
            public int threads;
            public ulong max_output_bytes;
            public int reject_trailing_bytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HeaderInfo
        {
            public uint format_version;
            public int level;
            public uint max_block_size;
            public ulong original_size_hint;
        }

        [DllImport(DllName, EntryPoint = "minbit_version_string", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeVersion();

        [DllImport(DllName, EntryPoint = "minbit_simd_backend", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeSimd();

        [DllImport(DllName, EntryPoint = "minbit_status_string", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeStatusString(int status);

        [DllImport(DllName, EntryPoint = "minbit_compress_options_init", CallingConvention = CallingConvention.Cdecl)]
        private static extern void NativeCompressOptionsInit(ref NativeCompressOptions opt);

        [DllImport(DllName, EntryPoint = "minbit_decompress_options_init", CallingConvention = CallingConvention.Cdecl)]
        private static extern void NativeDecompressOptionsInit(ref NativeDecompressOptions opt);

        [DllImport(DllName, EntryPoint = "minbit_inspect_header", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeInspectHeader(IntPtr data, nuint size, out HeaderInfo info);

        [DllImport(DllName, EntryPoint = "minbit_compress_alloc", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeCompressAlloc(IntPtr src, nuint srcSize, out IntPtr outBuf,
            out nuint outSize, ref NativeCompressOptions opt);

        [DllImport(DllName, EntryPoint = "minbit_decompress_alloc", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeDecompressAlloc(IntPtr src, nuint srcSize, out IntPtr outBuf,
            out nuint outSize, ref NativeDecompressOptions opt);

        [DllImport(DllName, EntryPoint = "minbit_free", CallingConvention = CallingConvention.Cdecl)]
        private static extern void NativeFree(IntPtr ptr);

        private static readonly Lazy<bool> AvailableLazy = new(() =>
        {
            try { return NativeVersion() != IntPtr.Zero; }
            catch { return false; }
        });

        /// <summary>随包的 minbit.dll 是否可加载。</summary>
        public static bool Available => AvailableLazy.Value;

        /// <summary>原生库版本字符串，例如 "4.0.1"；不可用返回 null。</summary>
        public static string? Version => Available ? Marshal.PtrToStringAnsi(NativeVersion()) : null;

        /// <summary>运行时 SIMD 后端，例如 "x86-SSSE3 (runtime)"。</summary>
        public static string? SimdBackend => Available ? Marshal.PtrToStringAnsi(NativeSimd()) : null;

        public string Name => "MinBit " + (Version ?? "(未加载)");

        public IReadOnlyCollection<string> CompressFormats { get; } = new[] { "mbit" };
        public IReadOnlyCollection<string> ExtractFormats { get; } = new[] { "mbit" };

        public static bool Handles(string format)
            => (format ?? string.Empty).Trim().TrimStart('.').Equals("mbit", StringComparison.OrdinalIgnoreCase);

        private static string StatusText(int status)
        {
            try
            {
                var p = NativeStatusString(status);
                return p == IntPtr.Zero ? status.ToString() : Marshal.PtrToStringAnsi(p) ?? status.ToString();
            }
            catch { return status.ToString(); }
        }

        private static void EnsureAvailable()
        {
            if (!Available)
                throw new ArchiveException("未找到 minbit.dll：请勿单独移动 ygz.exe，保持与原生库同目录。", 3, string.Empty);
        }

        private static NativeCompressOptions MakeCompressOptions()
        {
            var opt = default(NativeCompressOptions);
            NativeCompressOptionsInit(ref opt);
            return opt;
        }

        /// <summary>
        /// 解压选项：顺手把「输出上限」和「拒绝尾部垃圾」配上。
        /// 老代码用库的默认值，max_output_bytes = 0（不限），
        /// 于是一个伪造了原长的 .mbit 可以让解码器一直要内存；
        /// 而 TestAsync 又没开 reject_trailing_bytes，往包里追加垃圾照样判"OK"。
        /// </summary>
        private static NativeDecompressOptions MakeDecompressOptions(string path, bool strict)
        {
            var dopt = default(NativeDecompressOptions);
            NativeDecompressOptionsInit(ref dopt);

            if (dopt.max_output_bytes == 0 && TryInspect(path, out var h) && h.original_size_hint > 0)
            {
                // 头里的原长由压缩方写入，可能不准或被伪造：留一倍余量，再套自己的硬上限。
                var hint = (double)h.original_size_hint;
                dopt.max_output_bytes = (ulong)Math.Min(hint * 2 + (1 << 20), MaxInMemoryBytes);
            }
            else if (dopt.max_output_bytes == 0)
            {
                dopt.max_output_bytes = (ulong)MaxInMemoryBytes;
            }

            if (strict) dopt.reject_trailing_bytes = 1;
            return dopt;
        }

        /// <summary>
        /// 读文件头做 inspect。头只有 16 字节，以前 ListAsync 为了看一眼版本号
        /// 把整个包 ReadAllBytes 进来（一个 4 GB 的 .mbit 直接把进程读死）。
        /// </summary>
        private static bool TryInspect(string path, out HeaderInfo info)
        {
            info = default;
            try
            {
                using var fs = File.OpenRead(path);
                var take = (int)Math.Min(4096, fs.Length);
                if (take < 16) return false;
                var head = new byte[take];
                var total = 0;
                while (total < take)
                {
                    var n = fs.Read(head, total, take - total);
                    if (n <= 0) break;
                    total += n;
                }
                var pin = GCHandle.Alloc(head, GCHandleType.Pinned);
                try
                {
                    return NativeInspectHeader(pin.AddrOfPinnedObject(), (nuint)total, out info) == 0;
                }
                finally { pin.Free(); }
            }
            catch { return false; }
        }

        /// <summary>单次调用会整包进内存，超了大文件请换流式格式。</summary>
        private const long MaxInMemoryBytes = 1_500_000_000;

        private static void EnsureMemoryFits(long bytes, string what)
        {
            if (bytes > MaxInMemoryBytes)
                throw new ArgumentException(
                    $"{what} 需要把整个文件读进内存，上限 {MaxInMemoryBytes / 1024 / 1024 / 1024} GB" +
                    $"（当前 {bytes / 1024 / 1024 / 1024.0:F1} GB）。这种体积请改用 zip / tar / tgz。");
        }

        public Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
            CancellationToken cancellationToken = default)
        {
            EnsureAvailable();
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            var physical = new FileInfo(archivePath).Length;
            var info = new ArchiveInfo
            {
                ArchivePath = archivePath,
                Format = "mbit",
                PhysicalSize = physical,
                Method = "MinBit Context Mixing"
            };

            long declared = -1;
            if (TryInspect(archivePath, out var h))
            {
                info.Method = $"MinBit v{h.format_version} level {h.level}";
                if (h.original_size_hint > 0) declared = (long)h.original_size_hint;
            }

            info.Entries = new[]
            {
                new ArchiveEntry
                {
                    Path = Path.GetFileNameWithoutExtension(archivePath),
                    Size = declared,
                    PackedSize = physical,
                    Method = info.Method
                }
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
                EnsureAvailable();
                EnsureMemoryFits(new FileInfo(archivePath).Length, ".mbit 完整性测试");
                var bytes = File.ReadAllBytes(archivePath);
                var dopt = MakeDecompressOptions(archivePath, strict: true);
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                IntPtr outBuf = IntPtr.Zero;
                try
                {
                    var st = NativeDecompressAlloc(pin.AddrOfPinnedObject(), (nuint)bytes.Length,
                        out outBuf, out _, ref dopt);
                    if (st != 0) throw new ArchiveException("MinBit 校验失败：" + StatusText(st), 1, string.Empty);
                    ok = true;
                }
                finally
                {
                    if (outBuf != IntPtr.Zero) NativeFree(outBuf);
                    pin.Free();
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); }
            sw.Stop();
            return Task.FromResult(new TestResult
            {
                Ok = ok,
                Output = ok ? "OK" : string.Join("\n", errors),
                Errors = errors,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            });
        }

        public Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            EnsureAvailable();
            if (sources == null || sources.Count != 1)
                throw new ArgumentException(".mbit 一次只能处理单个文件。");
            var source = sources[0].TrimEnd('*');
            if (Directory.Exists(source)) throw new ArgumentException(".mbit 不能直接压缩文件夹。");

            progress?.Report(new ProgressInfo { Phase = ProgressPhase.Scanning, Percent = 10, CurrentFile = source });
            EnsureMemoryFits(new FileInfo(source).Length, ".mbit 压缩");
            var raw = File.ReadAllBytes(source);
            var opt = MakeCompressOptions();

            var pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
            IntPtr outBuf = IntPtr.Zero;
            try
            {
                var st = NativeCompressAlloc(pin.AddrOfPinnedObject(), (nuint)raw.Length,
                    out outBuf, out var outSize, ref opt);
                if (st != 0) throw new ArchiveException("MinBit 压缩失败：" + StatusText(st), 1, string.Empty);

                var packed = new byte[(int)outSize];
                Marshal.Copy(outBuf, packed, 0, packed.Length);

                progress?.Report(new ProgressInfo { Phase = ProgressPhase.Compressing, Percent = 90, CurrentFile = source });
                var dir = Path.GetDirectoryName(archivePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(archivePath, packed);
                progress?.Report(new ProgressInfo { Phase = ProgressPhase.Finalizing, Percent = 100, Message = "完成" });
            }
            finally
            {
                if (outBuf != IntPtr.Zero) NativeFree(outBuf);
                pin.Free();
            }
            return Task.CompletedTask;
        }

        public Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            EnsureAvailable();
            if (!File.Exists(archivePath)) throw new FileNotFoundException("压缩包不存在", archivePath);
            EnsureMemoryFits(new FileInfo(archivePath).Length, ".mbit 解压");
            var bytes = File.ReadAllBytes(archivePath);
            var dopt = MakeDecompressOptions(archivePath, strict: false);

            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            IntPtr outBuf = IntPtr.Zero;
            byte[] raw;
            try
            {
                var st = NativeDecompressAlloc(pin.AddrOfPinnedObject(), (nuint)bytes.Length,
                    out outBuf, out var outSize, ref dopt);
                if (st != 0) throw new ArchiveException("MinBit 解压失败：" + StatusText(st), 1, string.Empty);
                raw = new byte[(int)outSize];
                Marshal.Copy(outBuf, raw, 0, raw.Length);
            }
            finally
            {
                if (outBuf != IntPtr.Zero) NativeFree(outBuf);
                pin.Free();
            }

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
                // 先写临时文件再换名：中途失败不会留下半截文件或毁掉旧文件。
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
    }
}
