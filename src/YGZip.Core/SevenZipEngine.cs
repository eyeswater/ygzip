using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Core
{
    /// <summary>压缩内核抛出的错误（携带 7z 退出码与原始输出）。</summary>
    public sealed class ArchiveException : Exception
    {
        public int ExitCode { get; }
        public string Output { get; }

        public ArchiveException(string message, int exitCode, string output) : base(message)
        {
            ExitCode = exitCode;
            Output = output ?? string.Empty;
        }
    }

    /// <summary>基于 7-Zip 命令行引擎的完整实现（压缩 / 解压 / 列表 / 测试 / 分卷 / 加密 / 进度）。</summary>
    public sealed class SevenZipEngine : IArchiveEngine
    {
        private static readonly Regex PercentRegex = new Regex(@"(\d{1,3})%", RegexOptions.Compiled);

        private readonly string _exePath;

        public SevenZipEngine(string? exePath = null)
        {
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                // 显式传入的路径也要验存在。老代码是 exePath ?? FindSevenZip()，
                // 传进来的路径压根不检查：写错一个字母，后端照样被当成"可用"，
                // 界面显示"内置 + 7-Zip"，真去压的时候才炸在子进程启动失败上。
                if (!File.Exists(exePath))
                    throw new FileNotFoundException("指定的 7z.exe 不存在：" + exePath, exePath);
                _exePath = Path.GetFullPath(exePath);
            }
            else
            {
                _exePath = EngineLocator.FindSevenZip()
                    ?? throw new FileNotFoundException("未找到 7z.exe：请把 7z.exe 放到程序目录，或安装 7-Zip，或设置环境变量 YGZIP_7Z。");
            }
        }

        public string ExecutablePath => _exePath;
        public string Name => "7-Zip";

        public IReadOnlyCollection<string> CompressFormats { get; } = new[]
        {
            "7z", "zip", "tar", "gz", "bz2", "xz", "tgz", "wim"
        };

        public IReadOnlyCollection<string> ExtractFormats { get; } = new[]
        {
            "7z", "zip", "rar", "tar", "gz", "tgz", "bz2", "xz", "cab", "iso", "wim",
            "lzma", "z", "arj", "lzh", "cpio", "rpm", "deb", "nsis", "chm", "msi", "udf", "dmg", "hfs"
        };

        // ────────────────────────────────── 公共 API ──────────────────────────────────

        public async Task<ArchiveInfo> ListAsync(string archivePath, string? password = null,
            CancellationToken cancellationToken = default)
        {
            if (!File.Exists(archivePath))
                throw new FileNotFoundException("压缩包不存在", archivePath);

            var args = new List<string> { "l", "-slt", "-sccUTF-8" };
            if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
            args.Add("--");
            args.Add(PathUtil.WithLongPathPrefix(archivePath));

            var result = await RunAsync(args, ProgressPhase.Scanning, null, cancellationToken)
                .ConfigureAwait(false);

            if (result.ExitCode > 1)
            {
                throw new ArchiveException(
                    $"无法读取压缩包（退出码 {result.ExitCode}）：{FirstErrorLine(result.StdOut + result.StdErr)}",
                    result.ExitCode, result.StdOut + result.StdErr);
            }

            return ParseListOutput(archivePath, result.StdOut);
        }

        public async Task<TestResult> TestAsync(string archivePath, string? password = null,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(archivePath))
                throw new FileNotFoundException("压缩包不存在", archivePath);

            var args = new List<string> { "t", "-sccUTF-8", "-bsp1" };
            if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
            args.Add("--");
            args.Add(PathUtil.WithLongPathPrefix(archivePath));

            var sw = Stopwatch.StartNew();
            var result = await RunAsync(args, ProgressPhase.Testing, progress, cancellationToken)
                .ConfigureAwait(false);
            sw.Stop();

            var allLines = result.StdOut.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !IsProgressLine(l))
                .ToList();

            var errors = allLines
                .Where(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
                            || l.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("Can not", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("Cannot", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("CRC", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("Unsupported", StringComparison.OrdinalIgnoreCase)
                            || l.Contains("WARNING", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // 7z 常把原因打在 "System ERROR:" 的下一行，或被本地化/改写过 key 词；
            // 此时兜底取输出的最后几行，保证 Errors 不为空。
            if (errors.Count == 0 && result.ExitCode != 0)
            {
                errors = allLines
                    .Where(l => !l.EndsWith("%", StringComparison.Ordinal))
                    .TakeLast(4)
                    .ToList();
            }

            return new TestResult
            {
                Ok = result.ExitCode == 0,
                Output = result.StdOut + result.StdErr,
                Errors = errors,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            };
        }

        public async Task CompressAsync(IReadOnlyList<string> sources, string archivePath,
            CompressOptions options, IProgress<ProgressInfo>? progress = null,
            CancellationToken cancellationToken = default)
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

            var format = NormalizeFormat((options.Format ?? "7z").Trim().ToLowerInvariant());

            // 7z 的 zip 实现无法把非 ASCII 口令传给 zip 加密（会报 "System ERROR"）；
            // 7z 格式没有这个限制，所以直接给出可执行的建议而不是让子进程失败。
            if (format == "zip" && !string.IsNullOrEmpty(options.Password) && !IsAscii(options.Password))
                throw new ArgumentException(
                    "zip 格式的加密口令只能是 ASCII 字符（字母、数字、标点）；" +
                    "若要用中文或 emoji 口令，请改用 7z 格式。", nameof(options));

            // tar.gz 需要两步：先打 tar，再 gzip
            if (format == "tgz")
            {
                var tmpTar = Path.Combine(Path.GetTempPath(), "ygz-" + Guid.NewGuid().ToString("N") + ".tar");
                try
                {
                    var tarOptions = CloneWithFormat(options, "tar");
                    await CompressAsync(sources, tmpTar, tarOptions, progress, cancellationToken)
                        .ConfigureAwait(false);
                    var gzOptions = CloneWithFormat(options, "gz");
                    await CompressAsync(new[] { tmpTar }, archivePath, gzOptions, progress, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    try { if (File.Exists(tmpTar)) File.Delete(tmpTar); } catch { /* 临时文件清理失败可忽略 */ }
                }
                return;
            }

            // 单文件格式（gzip/bzip2/xz）不接受目录，且一次只能压一个文件
            if (format is "gzip" or "bzip2" or "xz")
            {
                var only = sources.Select(s => s.TrimEnd('*')).Where(p => p.Length > 0).ToList();
                if (only.Count != 1)
                    throw new ArgumentException($"{format} 只能压缩单个文件，当前给了 {only.Count} 个源。");
                if (Directory.Exists(only[0]))
                    throw new ArgumentException($"{format} 只能压缩单个文件，不能直接压缩文件夹。");
            }

            var args = new List<string> { "a", "-t" + format, "-mx" + Math.Clamp(options.Level, 0, 9) };

            if (options.Threads > 0)
                args.Add("-mmt=" + options.Threads.ToString(CultureInfo.InvariantCulture));

            if (format == "7z")
            {
                args.Add("-ms=" + (options.Solid ? "on" : "off"));
                if (!string.IsNullOrEmpty(options.Method))
                    args.Add("-m0=" + options.Method);
            }
            else if (format == "zip")
            {
                if (!string.IsNullOrEmpty(options.Method))
                    args.Add("-mm=" + options.Method);
                if (!string.IsNullOrEmpty(options.Password))
                    args.Add("-mem=AES256");
            }

            if (options.VolumeSizeBytes > 0)
                args.Add("-v" + FormatVolumeSize(options.VolumeSizeBytes));

            if (!string.IsNullOrEmpty(options.Password))
            {
                args.Add("-p" + options.Password);
                if (options.EncryptHeaders && format == "7z")
                    args.Add("-mhe=on");
            }

            args.AddRange(options.ExtraArgs.Select(NormalizeSwitch));
            args.Add("-y");
            args.Add("-sccUTF-8");
            args.Add("-bsp1");
            args.Add("-bso1");
            args.Add("-bse2");
            args.Add(PathUtil.WithLongPathPrefix(archivePath));

            foreach (var s in sources)
            {
                var normalized = PathUtil.NormalizeSource(s);
                args.Add(PathUtil.WithLongPathPrefix(normalized));
            }

            var dir = Path.GetDirectoryName(archivePath);
            if (!string.IsNullOrEmpty(dir)) PathUtil.EnsureDirectory(dir);

            var result = await RunAsync(args, ProgressPhase.Compressing, progress, cancellationToken)
                .ConfigureAwait(false);

            // 7z 退出码 1 = 有警告（典型：某个文件被占用/无权限被跳过）。以前只拦 >1，
            // 结果文件被跳过也显示"完成"，用户拿到的是缺文件的包。现在按失败上报，
            // 配合路由层的原子写入，原包不会被破坏、也不会留下半成品。
            if (result.ExitCode != 0)
            {
                var prefix = result.ExitCode == 1 ? "压缩未完成（有文件无法读取或被占用，退出码 1）" : $"压缩失败（退出码 {result.ExitCode}）";
                throw new ArchiveException(
                    $"{prefix}：{FailureSummary(result.StdOut + result.StdErr)}",
                    result.ExitCode == 1 ? 1 : result.ExitCode, result.StdOut + result.StdErr);
            }
        }

        public async Task ExtractAsync(string archivePath, ExtractOptions options,
            IProgress<ProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(archivePath))
                throw new FileNotFoundException("压缩包不存在", archivePath);

            var dest = string.IsNullOrWhiteSpace(options.DestinationDirectory)
                ? Path.GetDirectoryName(Path.GetFullPath(archivePath))!
                : options.DestinationDirectory;
            PathUtil.EnsureDirectory(dest);

            var args = new List<string> { "x", "-sccUTF-8", "-bsp1", "-o" + dest };

            if (!string.IsNullOrEmpty(options.Password)) args.Add("-p" + options.Password);

            args.Add(options.Overwrite switch
            {
                OverwriteMode.Overwrite => "-aoa",
                OverwriteMode.Rename => "-aou",
                _ => "-aos" // Ask 在无交互引擎里按"跳过"处理，UI 层先解析成明确策略
            });

            if (options.Threads > 0)
                args.Add("-mmt=" + options.Threads.ToString(CultureInfo.InvariantCulture));

            if (options.LegacyCodePage.HasValue)
                args.Add("-mcp=" + options.LegacyCodePage.Value.ToString(CultureInfo.InvariantCulture));

            args.AddRange(options.ExtraArgs.Select(NormalizeSwitch));
            args.Add("-y");
            args.Add("-bso1");
            args.Add("-bse2");
            args.Add("--");
            args.Add(PathUtil.WithLongPathPrefix(archivePath));

            if (options.IncludePatterns != null)
                args.AddRange(options.IncludePatterns);
            if (options.ExcludePatterns != null)
                args.AddRange(options.ExcludePatterns.Select(p => "-x!" + p));

            var result = await RunAsync(args, ProgressPhase.Extracting, progress, cancellationToken)
                .ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                var combined = result.StdOut + result.StdErr;

                // 加密包没给口令时，7z 会在标准输入上等口令（我们的 stdin 是关的），
                // 直接以 255 退出并且只打一行横幅。以前会显示成
                // "解压失败（退出码 255）：7-Zip 26.02 (x64) : Copyright ..."，用户完全看不懂。
                if (string.IsNullOrEmpty(options.Password) &&
                    (result.ExitCode == 255 || combined.IndexOf("Enter password", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    bool encrypted = false;
                    try
                    {
                        var info = await ListAsync(archivePath, null, cancellationToken).ConfigureAwait(false);
                        encrypted = info.HasPassword;
                    }
                    catch { /* 连列表都读不出就按一般失败处理 */ }
                    if (encrypted)
                        throw new ArchiveException("这个压缩包有密码保护，请填写口令后再解压。", 2, combined);
                    if (result.ExitCode == 255)
                        throw new ArchiveException("解压失败（7z 退出码 255）：压缩包可能需要口令，或解压过程被中断。", 2, combined);
                }

                var prefix = result.ExitCode == 1 ? "解压未完成（有文件未能写出，退出码 1）" : $"解压失败（退出码 {result.ExitCode}）";
                throw new ArchiveException(
                    $"{prefix}：{FailureSummary(combined)}",
                    result.ExitCode == 1 ? 1 : result.ExitCode, combined);
            }
        }

        // ────────────────────────────────── 内部实现 ──────────────────────────────────

        private sealed class RunResult
        {
            public int ExitCode { get; init; }
            public string StdOut { get; init; } = string.Empty;
            public string StdErr { get; init; } = string.Empty;
        }

        private async Task<RunResult> RunAsync(IEnumerable<string> args, ProgressPhase phase,
            IProgress<ProgressInfo>? progress, CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo(_exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppContext.BaseDirectory
            };

            foreach (var a in args) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            process.Start();

            var outTask = PumpAsync(process.StandardOutput, stdout, progress, phase, cancellationToken);
            var errTask = PumpAsync(process.StandardError, stderr, null, phase, cancellationToken);

            try
            {
                await Task.WhenAll(outTask, errTask, process.WaitForExitAsync(cancellationToken))
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }

            progress?.Report(new ProgressInfo
            {
                Phase = phase,
                Percent = 100,
                Message = "完成"
            });

            return new RunResult
            {
                ExitCode = process.ExitCode,
                StdOut = stdout.ToString(),
                StdErr = stderr.ToString()
            };
        }

        private static async Task PumpAsync(StreamReader reader, StringBuilder sink,
            IProgress<ProgressInfo>? progress, ProgressPhase phase, CancellationToken cancellationToken)
        {
            var chunk = new char[2048];
            var currentLine = new StringBuilder(256);
            var prevWasCr = false;

            void Terminate()
            {
                var text = currentLine.ToString();
                currentLine.Clear();
                sink.Append(text).Append('\n');
                if (text.Length > 0) Emit(text, progress, phase);
            }

            while (true)
            {
                var read = await reader.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0) break;

                for (var i = 0; i < read; i++)
                {
                    var c = chunk[i];

                    if (c == '\r')
                    {
                        // CRLF 只算一个换行；7z 的进度行用裸 \r 原地刷新，也按行处理
                        Terminate();
                        prevWasCr = true;
                        continue;
                    }

                    if (c == '\n')
                    {
                        if (!prevWasCr) Terminate();
                        prevWasCr = false;
                        continue;
                    }

                    prevWasCr = false;
                    currentLine.Append(c);
                }
            }

            if (currentLine.Length > 0) Terminate();
        }

        private static void Emit(string text, IProgress<ProgressInfo>? progress, ProgressPhase phase)
        {
            if (progress == null) return;

            var m = PercentRegex.Match(text);
            if (!m.Success) return;

            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
                return;

            // 7z 进度行形如 " 45% 12 - path\to\file" 或 "- - - 45%"
            var tail = text.Substring(m.Index + m.Length).Trim();
            tail = tail.TrimStart('-').Trim();
            var parts = tail.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);

            progress.Report(new ProgressInfo
            {
                Phase = phase,
                Percent = Math.Clamp(pct, 0, 100),
                CurrentFile = parts.Length > 1 ? parts[1].Trim() : null,
                Message = "处理中"
            });
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch { /* 进程可能已退出 */ }
        }

        private static string NormalizeSwitch(string arg) =>
            string.IsNullOrWhiteSpace(arg) ? arg : (arg.StartsWith("-") ? arg : "-" + arg);

        private static CompressOptions CloneWithFormat(CompressOptions source, string format)
        {
            var clone = new CompressOptions
            {
                Format = format,
                Level = source.Level,
                Method = format == "tar" ? null : source.Method,
                Solid = source.Solid && format == "7z",
                VolumeSizeBytes = 0,
                Password = format == "tar" ? null : source.Password,
                EncryptHeaders = source.EncryptHeaders && format == "7z",
                Threads = source.Threads,
                StoreFullPaths = source.StoreFullPaths
            };
            return clone;
        }

        /// <summary>格式 id → 7z 类型名（gz/bz2 是单文件格式的正规写法）。</summary>
        private static string NormalizeFormat(string format) => format switch
        {
            "gz" => "gzip",
            "bz2" => "bzip2",
            "tbz2" => "bzip2",
            "txz" => "xz",
            _ => format
        };

        private static string FormatVolumeSize(long bytes)
        {
            const long kb = 1024L;
            const long mb = 1024L * 1024;
            const long gb = 1024L * 1024 * 1024;

            if (bytes >= gb && bytes % gb == 0) return (bytes / gb) + "g";
            if (bytes >= mb && bytes % mb == 0) return (bytes / mb) + "m";
            if (bytes >= kb && bytes % kb == 0) return (bytes / kb) + "k";
            return bytes.ToString(CultureInfo.InvariantCulture) + "b";
        }

        private static bool IsAscii(string s)
        {
            foreach (var c in s)
                if (c > 0x7E || c < 0x20) return false;
            return true;
        }

        private static bool IsProgressLine(string line)
        {
            var t = line.Trim();
            return t.EndsWith("%", StringComparison.Ordinal) && t.IndexOf('%') is > 0 and < 6;
        }

        private static string FailureSummary(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return "(无输出)";
            if (output.IndexOf("Wrong password", StringComparison.OrdinalIgnoreCase) >= 0)
                return "口令不正确（请检查大小写或输入法）";
            if (output.IndexOf("Is not archive", StringComparison.OrdinalIgnoreCase) >= 0 ||
                output.IndexOf("Cannot open the file as", StringComparison.OrdinalIgnoreCase) >= 0 ||
                output.IndexOf("Can not open the file as", StringComparison.OrdinalIgnoreCase) >= 0)
                return "不是有效的压缩包（文件已损坏，或格式与扩展名不符）";
            var lines = output.Split('\n').Select(l => l.Trim())
                .Where(l => l.Length > 0 && !IsProgressLine(l)).ToList();
            var hit = lines.Where(l =>
                    l.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) ||
                    l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("cannot", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("Can not", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) ||
                    l.Contains("被占用", StringComparison.Ordinal))
                .Take(3)
                .Select(l => l.Length > 160 ? l.Substring(0, 160) + "…" : l)
                .ToList();
            return hit.Count > 0 ? string.Join("；", hit) : FirstErrorLine(output);
        }

        private static string FirstErrorLine(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return "(无输出)";
            var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

            // 7z 的"这不是个压缩包 / 口令不对"输出：翻成中文，别把整段英文丢给用户。
            if (lines.Any(l => l.Contains("Is not archive", StringComparison.OrdinalIgnoreCase) ||
                               l.Contains("Cannot open the file as", StringComparison.OrdinalIgnoreCase) ||
                               l.Contains("Can not open the file as", StringComparison.OrdinalIgnoreCase)))
                return "不是有效的压缩包（文件已损坏，或格式与扩展名不符）";
            if (lines.Any(l => l.Contains("Wrong password", StringComparison.OrdinalIgnoreCase)))
                return "口令不正确（或压缩包已损坏）";

            // 以前过滤条件只看"含冒号且不太长"，结果把横幅行
            // "7-Zip 26.02 (x64) : Copyright (c) 1999-2026 Igor Pavlov : 2026-06-25" 当成错误摘要返回。
            static bool IsNoise(string l) =>
                l.StartsWith("7-Zip ", StringComparison.Ordinal) ||
                l.StartsWith("Scanning the drive", StringComparison.Ordinal) ||
                l.StartsWith("Listing archive", StringComparison.Ordinal) ||
                l.StartsWith("Extracting archive", StringComparison.Ordinal) ||
                l.StartsWith("Testing archive", StringComparison.Ordinal) ||
                l.StartsWith("--", StringComparison.Ordinal) ||
                l == "ERRORS:";

            var err = lines.FirstOrDefault(l => !IsNoise(l) && l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase));
            if (err != null) return err.Length > 200 ? err.Substring(0, 200) + "…" : err;

            var line = lines.FirstOrDefault(l => !IsNoise(l) && l.Contains(':') && l.Length < 400) ?? lines[0];
            return (line ?? "(无输出)").Trim();
        }

        private static ArchiveInfo ParseListOutput(string archivePath, string output)
        {
            var info = new ArchiveInfo { ArchivePath = archivePath };
            var entries = new List<ArchiveEntry>();
            var records = new List<Dictionary<string, string>>();
            var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            void Flush()
            {
                if (current.Count > 0) records.Add(current);
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            // 7z -slt 的格式：标题行 → 压缩包属性块 → "----------" 分隔线 → 条目块（空行分隔）
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.TrimEnd('\r', ' ');
                var trimmed = line.Trim();
                if (trimmed.Length == 0) { Flush(); continue; }
                if (trimmed.StartsWith("----------", StringComparison.Ordinal)) { Flush(); continue; }

                var idx = trimmed.IndexOf(" = ", StringComparison.Ordinal);
                if (idx <= 0) continue;

                var key = trimmed.Substring(0, idx).Trim();
                var value = trimmed.Substring(idx + 3).Trim();
                if (key.Length == 0) continue;
                current[key] = value;
            }
            Flush();

            if (records.Count == 0) return info;

            var headerIndex = records.FindIndex(r => r.ContainsKey("Type"));
            var header = headerIndex >= 0 ? records[headerIndex] : records[0];

            info.Format = header.TryGetValue("Type", out var t) ? t : Path.GetExtension(archivePath).TrimStart('.');
            info.PhysicalSize = ParseLong(header, "Physical Size");
            info.HeadersSize = ParseLong(header, "Headers Size");
            info.Solid = IsTrue(header, "Solid");
            info.Method = header.TryGetValue("Method", out var mh) ? mh : null;
            info.Comment = header.TryGetValue("Comment", out var cmt) ? cmt : null;
            info.HasPassword = IsTrue(header, "Encrypted");

            var start = headerIndex >= 0 ? headerIndex + 1 : 0;
            for (var i = start; i < records.Count; i++)
            {
                var d = records[i];
                if (!d.TryGetValue("Path", out var path) || string.IsNullOrWhiteSpace(path)) continue;

                var entry = new ArchiveEntry
                {
                    Path = path,
                    IsDirectory = IsTrue(d, "Folder") || (d.TryGetValue("Attributes", out var attr) && attr.Contains('D')),
                    Size = ParseLong(d, "Size"),
                    PackedSize = ParseLong(d, "Packed Size"),
                    Modified = ParseDate(d, "Modified"),
                    Crc = d.TryGetValue("CRC", out var crc) ? crc : null,
                    Encrypted = IsTrue(d, "Encrypted"),
                    Attributes = d.TryGetValue("Attributes", out var a2) ? a2 : null,
                    Method = d.TryGetValue("Method", out var m2) ? m2 : null,
                    BlockIndex = d.TryGetValue("Block", out var b) && long.TryParse(b, out var bi) ? bi : null
                };

                if (entry.Encrypted) info.HasPassword = true;
                entries.Add(entry);
            }

            info.Entries = entries;
            return info;
        }

        /// <summary>7z -slt 对同一个条目可能重复输出 Path（多流），这里以最后一次为准而不是抛异常。</summary>
        private static Dictionary<string, string> ToDictionary(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in pairs) dict[pair.Key] = pair.Value;
            return dict;
        }

        private static long ParseLong(IReadOnlyDictionary<string, string> d, string key) =>
            d.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

        private static DateTime? ParseDate(IReadOnlyDictionary<string, string> d, string key)
        {
            if (!d.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v)) return null;
            v = v.Trim();
            if (DateTime.TryParseExact(v, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.fffffff", "yyyy-MM-dd HH:mm:ss.FFFFFFF" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return dt;
            if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
            return null;
        }

        private static bool IsTrue(IReadOnlyDictionary<string, string> d, string key) =>
            d.TryGetValue(key, out var v) && (v == "+" || string.Equals(v, "yes", StringComparison.OrdinalIgnoreCase)
                                               || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
    }
}
