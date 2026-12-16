using System.Diagnostics;
using System.Globalization;
using YGZip.Core;

namespace YGZip.Cli;

/// <summary>命令层错误：自带退出码与可选细节。</summary>
internal sealed class CliException : Exception
{
    public int Code { get; }
    public string? Detail { get; }

    public CliException(int code, string message, string? detail = null) : base(message)
    {
        Code = code;
        Detail = detail;
    }
}

/// <summary>压缩 / 解压 / 列表 / 测试 / 删除 / 信息等命令实现。</summary>
internal static class Commands
{
    /// <summary>可压缩格式不再写死：按本机是否真的有 7z / MinBit 动态算。</summary>
    private static string CompressibleFormatList =>
        string.Join(" ", ArchiveService.CompressibleFormats.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

    // ────────────────────────────────── 压缩 ──────────────────────────────────

    public static async Task<int> RunCompressAsync(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        var sevenStyle = o.Command == "a";
        string archive;
        List<string> rawSources;

        if (sevenStyle)
        {
            if (o.Positionals.Count < 2)
                throw new CliException(7, "a 需要 <archive> <src...>：至少一个压缩包路径和一个源。");
            if (!string.IsNullOrEmpty(o.Output))
                throw new CliException(7, "7z 风格 a 的压缩包请作为第一个参数，不支持 -o。");
            archive = o.Positionals[0];
            rawSources = o.Positionals.Skip(1).ToList();
        }
        else
        {
            rawSources = o.Positionals.ToList();
            if (rawSources.Count == 0)
                throw new CliException(7, "compress 需要至少一个源文件或目录。");

            var hintFormat = NormalizeFormat(o.Format) ?? "7z";
            archive = string.IsNullOrEmpty(o.Output)
                ? ArchiveService.SuggestArchivePath(rawSources, hintFormat)
                : ResolveArchiveOutput(o.Output, rawSources, hintFormat);
        }

        var format = ResolveCompressFormat(o.Format, archive);
        var sources = ExpandSources(rawSources);
        if (sources.Count == 0) throw new CliException(2, "没有找到可压缩的文件。");

        var options = BuildCompressOptions(o, format);
        // 7z 风格的 a 对已有压缩包保留"追加"语义；compress 命令始终整体替换（原子写入）。
        options.AppendToExisting = sevenStyle && File.Exists(archive);
        var useProgress = (o.ShowProgress ?? true) && (!o.Quiet || o.Json);

        ui.Info($"压缩: {sources.Count} 项 → {archive}  [{format}, mx{options.Level}]");
        if (o.Json)
        {
            var start = Ui.JsonEvent("start");
            start["command"] = "compress";
            start["archive"] = archive;
            start["format"] = format;
            start["level"] = options.Level;
            start["sources"] = sources;
            ui.JsonLine(start);
        }

        var total = useProgress ? SumBytes(sources) : 0;
        var renderer = useProgress ? new ProgressRenderer(ui, ProgressPhase.Compressing, total) : null;
        var started = Stopwatch.StartNew();

        try
        {
            await engine.CompressAsync(sources, archive, options, renderer, ct).ConfigureAwait(false);
        }
        finally
        {
            started.Stop();
            renderer?.Complete();
        }

        archive = ResolveActualArchivePath(archive, format, options.VolumeSizeBytes);
        var size = File.Exists(archive) ? new FileInfo(archive).Length : 0;

        if (o.Json)
        {
            var done = Ui.JsonEvent("done");
            done["command"] = "compress";
            done["exitCode"] = 0;
            done["archive"] = archive;
            done["format"] = format;
            done["size"] = size;
            done["elapsedMs"] = started.ElapsedMilliseconds;
            ui.JsonLine(done);
        }

        ui.Info($"完成: {archive}（{Ui.FormatSize(size)}，{started.Elapsed.TotalSeconds:F1} 秒）");
        return 0;
    }

    // ────────────────────────────────── 解压 ──────────────────────────────────

    public static async Task<int> RunExtractAsync(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        if (o.Positionals.Count == 0)
            throw new CliException(7, $"{o.Command} 需要压缩包路径。");

        var archive = FullPath(o.Positionals[0]);
        if (!File.Exists(archive))
            throw new CliException(2, $"压缩包不存在：{archive}");

        var friendly = o.Command == "extract";
        var dest = ResolveDestination(o, archive, friendly);
        var includes = o.Positionals.Skip(1).Select(CleanPattern).Concat(o.Includes).ToList();
        var password = EffectivePassword(o);

        var options = ArchiveService.DefaultsForExtract(archive, dest);
        options.Password = password;
        options.Overwrite = o.Overwrite ?? OverwriteMode.Ask;
        options.IncludePatterns = includes.Count > 0 ? includes : null;
        options.ExcludePatterns = o.Excludes.Count > 0 ? o.Excludes.ToList() : null;
        if (o.Threads.HasValue) options.Threads = o.Threads.Value;
        foreach (var arg in o.PassThrough) options.ExtraArgs.Add(arg);

        var useProgress = (o.ShowProgress ?? true) && (!o.Quiet || o.Json);
        var total = 0L;
        ArchiveInfo? listed = null;
        if (useProgress)
        {
            try
            {
                listed = await engine.ListAsync(archive, password, ct).ConfigureAwait(false);
                total = listed.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
            }
            catch (ArchiveException)
            {
                // 口令问题留给解压阶段给出明确错误。
            }
        }

        ui.Info($"解压: {archive} → {dest}");
        if (o.Json)
        {
            var start = Ui.JsonEvent("start");
            start["command"] = "extract";
            start["archive"] = archive;
            start["destination"] = dest;
            start["totalBytes"] = total > 0 ? total : null;
            ui.JsonLine(start);
        }

        var renderer = useProgress ? new ProgressRenderer(ui, ProgressPhase.Extracting, total) : null;
        var started = Stopwatch.StartNew();

        try
        {
            await engine.ExtractAsync(archive, options, renderer, ct).ConfigureAwait(false);
        }
        finally
        {
            started.Stop();
            renderer?.Complete();
        }

        var files = listed?.Entries.Count(e => !e.IsDirectory);

        if (o.Json)
        {
            var done = Ui.JsonEvent("done");
            done["command"] = "extract";
            done["exitCode"] = 0;
            done["archive"] = archive;
            done["destination"] = dest;
            done["files"] = files;
            done["elapsedMs"] = started.ElapsedMilliseconds;
            ui.JsonLine(done);
        }

        ui.Info(files.HasValue
            ? $"完成: 已解压 {files.Value} 个文件到 {dest}（{started.Elapsed.TotalSeconds:F1} 秒）"
            : $"完成: 已解压到 {dest}（{started.Elapsed.TotalSeconds:F1} 秒）");
        return 0;
    }

    public static async Task<int> RunExtractFlatAsync(CliOptions o, Ui ui, CancellationToken ct)
    {
        if (o.Positionals.Count == 0)
            throw new CliException(7, "e 需要压缩包路径。");

        var archive = FullPath(o.Positionals[0]);
        if (!File.Exists(archive))
            throw new CliException(2, $"压缩包不存在：{archive}");

        var dest = ResolveDestination(o, archive, friendly: false);
        PathUtil.EnsureDirectory(dest);

        var includes = o.Positionals.Skip(1).Select(CleanPattern).Concat(o.Includes).ToList();
        var password = EffectivePassword(o);
        var exe = EngineLocator.FindSevenZip()
                  ?? throw new FileNotFoundException("未找到 7z.exe：请把 7z.exe 放到程序目录，或安装 7-Zip，或设置环境变量 YGZIP_7Z。");

        var args = new List<string> { "e", "-sccUTF-8", "-bsp1", "-bso1", "-bse2", "-y", "-o" + dest };
        args.Add(OverwriteSwitch(o.Overwrite ?? OverwriteMode.Ask));
        if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
        args.AddRange(o.PassThrough);
        foreach (var exclude in o.Excludes) args.Add("-x!" + exclude);
        args.Add("--");
        args.Add(PathUtil.WithLongPathPrefix(archive));
        args.AddRange(includes);

        var useProgress = (o.ShowProgress ?? true) && (!o.Quiet || o.Json);
        var renderer = useProgress ? new ProgressRenderer(ui, ProgressPhase.Extracting, 0) : null;

        ui.Info($"解压（单层）: {archive} → {dest}");
        if (o.Json)
        {
            var start = Ui.JsonEvent("start");
            start["command"] = "e";
            start["archive"] = archive;
            start["destination"] = dest;
            ui.JsonLine(start);
        }

        var started = Stopwatch.StartNew();
        SevenZipForwarder.Result result;
        try
        {
            result = await SevenZipForwarder.RunAsync(exe, args, ProgressPhase.Extracting, renderer, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            started.Stop();
            renderer?.Complete();
        }

        if (result.ExitCode > 1)
            throw new ArchiveException(BuildFailureMessage("解压", result.ExitCode, result.Output), result.ExitCode, result.Output);

        if (o.Json)
        {
            var done = Ui.JsonEvent("done");
            done["command"] = "e";
            done["exitCode"] = result.ExitCode;
            done["archive"] = archive;
            done["destination"] = dest;
            done["elapsedMs"] = started.ElapsedMilliseconds;
            ui.JsonLine(done);
        }

        ui.Info($"完成: 已解压到 {dest}（{started.Elapsed.TotalSeconds:F1} 秒）");
        return result.ExitCode == 0 ? 0 : 1;
    }

    // ────────────────────────────────── 列表 ──────────────────────────────────

    public static async Task<int> RunListAsync(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        if (o.Positionals.Count != 1)
            throw new CliException(7, "l / list 需要且只需要一个压缩包路径。");

        var archive = FullPath(o.Positionals[0]);
        if (!File.Exists(archive))
            throw new CliException(2, $"压缩包不存在：{archive}");

        var info = await engine.ListAsync(archive, EffectivePassword(o), ct).ConfigureAwait(false);

        if (o.Json)
        {
            var payload = new Dictionary<string, object?>
            {
                ["command"] = "list",
                ["archive"] = info.ArchivePath,
                ["format"] = info.Format,
                ["physicalSize"] = info.PhysicalSize,
                ["headersSize"] = info.HeadersSize,
                ["solid"] = info.Solid,
                ["headerEncrypted"] = info.HeaderEncrypted,
                ["hasPassword"] = info.HasPassword,
                ["method"] = info.Method,
                ["comment"] = info.Comment,
                ["volumes"] = info.Volumes,
                ["entries"] = info.Entries.Select(e => new Dictionary<string, object?>
                {
                    ["path"] = e.Path,
                    ["isDirectory"] = e.IsDirectory,
                    ["size"] = e.Size,
                    ["packedSize"] = e.PackedSize,
                    ["modified"] = e.Modified?.ToString("yyyy-MM-dd HH:mm:ss"),
                    ["crc"] = e.Crc,
                    ["attributes"] = e.Attributes,
                    ["method"] = e.Method,
                    ["encrypted"] = e.Encrypted,
                    ["block"] = e.BlockIndex
                }).ToList()
            };
            ui.JsonLine(payload);
            return 0;
        }

        PrintList(info, ui);
        return 0;
    }

    private static void PrintList(ArchiveInfo info, Ui ui)
    {
        var files = info.Entries.Count(e => !e.IsDirectory);
        var dirs = info.Entries.Count(e => e.IsDirectory);
        var rawTotal = info.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
        var packedTotal = info.Entries.Where(e => !e.IsDirectory).Sum(e => e.PackedSize);

        var output = new System.Text.StringBuilder();
        output.AppendLine($"压缩包: {info.ArchivePath}");
        output.AppendLine($"格式: {info.Format}    物理大小: {info.PhysicalSize:N0} 字节 ({Ui.FormatSize(info.PhysicalSize)})" +
                          $"    固实: {(info.Solid ? "是" : "否")}    加密: {(info.HasPassword ? "是" : "否")}");
        if (!string.IsNullOrEmpty(info.Method)) output.AppendLine($"算法: {info.Method}");
        if (info.Volumes.Count > 1)
            output.AppendLine($"分卷: {info.Volumes.Count} 个，首个 {info.Volumes[0]}");

        output.AppendLine();
        output.AppendLine($"{"日期",-19}  {"属性",-6}  {"大小",14}  {"压缩后",14}  名称");
        output.AppendLine(new string('-', 78));

        foreach (var entry in info.Entries)
        {
            var date = entry.Modified?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-";
            var attr = string.IsNullOrEmpty(entry.Attributes) ? "-" : entry.Attributes;
            var size = entry.IsDirectory ? "-" : entry.Size.ToString("N0", CultureInfo.InvariantCulture);
            var packed = entry.IsDirectory ? "-" : entry.PackedSize.ToString("N0", CultureInfo.InvariantCulture);
            output.AppendLine($"{date,-19}  {attr,-6}  {size,14}  {packed,14}  {entry.Path}");
        }

        output.AppendLine(new string('-', 78));
        output.AppendLine($"合计: {files} 个文件, {dirs} 个目录, 原始 {rawTotal:N0} 字节 ({Ui.FormatSize(rawTotal)}), " +
                          $"压缩后 {packedTotal:N0} 字节 ({Ui.FormatSize(packedTotal)})");

        ui.Result(output.ToString().TrimEnd());
    }

    // ────────────────────────────────── 测试 ──────────────────────────────────

    public static async Task<int> RunTestAsync(CliOptions o, IArchiveEngine engine, Ui ui, CancellationToken ct)
    {
        if (o.Positionals.Count != 1)
            throw new CliException(7, "t / test 需要且只需要一个压缩包路径。");

        var archive = FullPath(o.Positionals[0]);
        if (!File.Exists(archive))
            throw new CliException(2, $"压缩包不存在：{archive}");

        var password = EffectivePassword(o);
        var useProgress = (o.ShowProgress ?? true) && (!o.Quiet || o.Json);

        var total = 0L;
        if (useProgress)
        {
            try
            {
                var info = await engine.ListAsync(archive, password, ct).ConfigureAwait(false);
                total = info.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
            }
            catch (ArchiveException)
            {
                // 测试阶段会给出准确错误。
            }
        }

        ui.Info($"测试: {archive}");
        if (o.Json)
        {
            var start = Ui.JsonEvent("start");
            start["command"] = "test";
            start["archive"] = archive;
            ui.JsonLine(start);
        }

        var renderer = useProgress ? new ProgressRenderer(ui, ProgressPhase.Testing, total) : null;
        TestResult result;
        try
        {
            result = await engine.TestAsync(archive, password, renderer, ct).ConfigureAwait(false);
        }
        finally
        {
            renderer?.Complete();
        }

        if (!result.Ok)
            throw new ArchiveException("测试失败：压缩包损坏或口令错误。", 2, result.Output);

        if (o.Json)
        {
            var done = Ui.JsonEvent("done");
            done["command"] = "test";
            done["exitCode"] = 0;
            done["archive"] = archive;
            done["ok"] = true;
            done["elapsedMs"] = result.ElapsedMilliseconds;
            ui.JsonLine(done);
        }

        ui.Info($"测试通过: {archive}（{result.ElapsedMilliseconds / 1000.0:F1} 秒）");
        return 0;
    }

    // ────────────────────────────────── 删除 ──────────────────────────────────

    public static async Task<int> RunDeleteAsync(CliOptions o, Ui ui, CancellationToken ct)
    {
        if (o.Positionals.Count < 2)
            throw new CliException(7, "d 需要 <archive> <条目...>：至少一个要删除的条目名或通配符。");

        var archive = FullPath(o.Positionals[0]);
        if (!File.Exists(archive))
            throw new CliException(2, $"压缩包不存在：{archive}");

        var exe = EngineLocator.FindSevenZip()
                  ?? throw new FileNotFoundException("未找到 7z.exe：请把 7z.exe 放到程序目录，或安装 7-Zip，或设置环境变量 YGZIP_7Z。");

        var args = new List<string> { "d", "-sccUTF-8", "-bso1", "-bse2", "-y" };
        var password = EffectivePassword(o);
        if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
        args.AddRange(o.PassThrough);
        args.Add("--");
        args.Add(PathUtil.WithLongPathPrefix(archive));
        args.AddRange(o.Positionals.Skip(1));

        ui.Info($"删除条目: {archive}");
        if (o.Json)
        {
            var start = Ui.JsonEvent("start");
            start["command"] = "d";
            start["archive"] = archive;
            start["entries"] = o.Positionals.Skip(1).ToList();
            ui.JsonLine(start);
        }

        var result = await SevenZipForwarder.RunAsync(exe, args, ProgressPhase.Finalizing, null, ct).ConfigureAwait(false);
        if (result.ExitCode > 1)
            throw new ArchiveException(BuildFailureMessage("删除条目", result.ExitCode, result.Output), result.ExitCode, result.Output);

        if (o.Json)
        {
            var done = Ui.JsonEvent("done");
            done["command"] = "d";
            done["exitCode"] = result.ExitCode;
            done["archive"] = archive;
            ui.JsonLine(done);
        }

        ui.Info(result.ExitCode == 0 ? "完成: 条目已删除。" : "完成（有警告）：部分条目未删除。");
        return result.ExitCode == 0 ? 0 : 1;
    }

    // ────────────────────────────────── 信息 ──────────────────────────────────

    public static int RunInfo(CliOptions o, Ui ui)
    {
        var exe = EngineLocator.FindSevenZip();
        var engine = ArchiveService.CreateDefault();
        var router = engine as EngineRouter;
        var compressFormats = engine.CompressFormats.ToArray();
        var extractFormats = engine.ExtractFormats.ToArray();
        var backend = router?.BackendName ?? engine.Name;

        string? version = null;
        if (exe != null)
        {
            try { version = FileVersionInfo.GetVersionInfo(exe).FileVersion; }
            catch { /* 版本读取失败不影响排障 */ }
        }

        if (o.Json)
        {
            ui.JsonLine(new Dictionary<string, object?>
            {
                ["command"] = "info",
                ["version"] = HelpText.Version,
                ["dotnet"] = Environment.Version.ToString(),
                ["engine"] = backend,
                ["managedEngine"] = true,
                ["sevenZipOptional"] = true,
                ["sevenZipPath"] = exe,
                ["sevenZipVersion"] = version,
                ["sevenZipEnv"] = Environment.GetEnvironmentVariable("YGZIP_7Z"),
                ["compressFormats"] = compressFormats,
                ["extractFormats"] = extractFormats,
                ["found"] = exe != null,
                ["algorithms"] = new[] { "Deflate", "Brotli", "RGC (Recursive Group Coding)", "MinBit 4.0.1 (Bitwise Context Mixing)" }
            });
            return 0;
        }

        ui.Result($"YGZip 命令行 ygz {HelpText.Version}");
        ui.Result($".NET: {Environment.Version}");
        ui.Result($"引擎: {backend}");
        ui.Result("内置引擎: 可用（zip/tar/tgz/gz/br/deflate 无需 7z.exe）");
        ui.Result(exe == null
            ? "7z 后端: 未找到（仅 7z/rar/bz2/xz 等格式需要；可放到程序目录、安装 7-Zip，或设置 YGZIP_7Z）"
            : $"7z 后端: {exe}" + (version != null ? $"（版本 {version}）" : string.Empty));

        var env = Environment.GetEnvironmentVariable("YGZIP_7Z");
        ui.Result($"YGZIP_7Z: {(string.IsNullOrWhiteSpace(env) ? "（未设置）" : env)}");
        ui.Result($"可压缩: {string.Join(" ", compressFormats)}");
        ui.Result($"可解压: {string.Join(" ", extractFormats)}");
        ui.Result("算法: Deflate, Brotli, RGC (递归分组编码), MinBit 4.0.1 (上下文混合，官方原生库)");

        if (exe == null && o.Verbose)
        {
            ui.Result("已检查的位置:");
            foreach (var candidate in EngineLocator.Candidates().Take(12))
                ui.Result("  " + candidate);
        }

        return 0;
    }

    // ────────────────────────────────── 公共辅助 ──────────────────────────────────

    public static string EffectivePassword(CliOptions o) => string.IsNullOrEmpty(o.Password) ? string.Empty : o.Password!;

    public static bool LooksLikePasswordError(string output)
    {
        if (string.IsNullOrEmpty(output)) return false;
        var o = output.ToLowerInvariant();
        return o.Contains("wrong password", StringComparison.Ordinal)
               || o.Contains("can not open encrypted archive", StringComparison.Ordinal)
               || o.Contains("data error in encrypted file", StringComparison.Ordinal)
               || o.Contains("encrypted archive", StringComparison.Ordinal) && o.Contains("password", StringComparison.Ordinal)
               || o.Contains("headers error", StringComparison.Ordinal) && o.Contains("password", StringComparison.Ordinal);
    }

    public static string FirstErrorLine(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return "(无输出)";
        var line = output.Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)
                                 && l.Contains(':', StringComparison.Ordinal) && l.Length < 400);
        return line ?? output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "(无输出)";
    }

    private static string BuildFailureMessage(string action, int exitCode, string output) =>
        $"{action}失败（退出码 {exitCode}）：{FirstErrorLine(output)}";

    private static string OverwriteSwitch(OverwriteMode mode) => mode switch
    {
        OverwriteMode.Overwrite => "-aoa",
        OverwriteMode.Rename => "-aou",
        _ => "-aos"
    };

    private static string FullPath(string path)
    {
        var normalized = PathUtil.NormalizeSource(path);
        return Path.GetFullPath(normalized);
    }

    private static string ResolveDestination(CliOptions o, string archive, bool friendly)
    {
        var destination = !string.IsNullOrEmpty(o.To) ? o.To : o.Output;
        if (!string.IsNullOrEmpty(destination))
            return Path.GetFullPath(destination);

        if (friendly)
            return Path.GetFullPath(ArchiveService.SuggestExtractDirectory(archive));

        // 7z 风格：与 Core 契约保持一致，默认解到压缩包所在目录。
        return Path.GetDirectoryName(Path.GetFullPath(archive)) ?? Environment.CurrentDirectory;
    }

    private static string ResolveArchiveOutput(string output, IReadOnlyList<string> rawSources, string hintFormat)
    {
        var full = Path.GetFullPath(output);
        if (output.EndsWith("\\", StringComparison.Ordinal) || output.EndsWith("/", StringComparison.Ordinal) || Directory.Exists(full))
        {
            PathUtil.EnsureDirectory(full);
            var suggested = ArchiveService.SuggestArchivePath(rawSources, hintFormat);
            return Path.Combine(full, Path.GetFileName(suggested));
        }

        if (string.IsNullOrEmpty(Path.GetExtension(full)))
            full += "." + hintFormat;

        return full;
    }

    private static string? NormalizeFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format)) return null;
        var f = format.Trim().TrimStart('.').ToLowerInvariant();
        return f switch
        {
            "gzip" => "gz",
            "bzip2" => "bz2",
            _ => f
        };
    }

    private static string ResolveCompressFormat(string? explicitFormat, string archive)
    {
        if (!string.IsNullOrWhiteSpace(explicitFormat))
        {
            var f = NormalizeFormat(explicitFormat)!;
            if (!ArchiveService.CanCompressTo(f))
                throw new CliException(7, $"不支持压缩为 {f}。本机可压缩格式: {CompressibleFormatList}");
            return f;
        }

        var guessed = ArchiveService.GuessFormat(archive);
        if (!string.IsNullOrEmpty(guessed) && ArchiveService.CanCompressTo(guessed))
            return guessed;

        if (guessed is "rar" or "cab" or "iso" or "msi" or "dmg")
            throw new CliException(7, $"不能创建 {guessed} 格式，只能解压；请改用 7z 或 zip。");

        return "7z";
    }

    private static CompressOptions BuildCompressOptions(CliOptions o, string format)
    {
        var options = ArchiveService.DefaultsFor(format);
        options.Format = format;
        if (o.Level.HasValue) options.Level = o.Level.Value;
        if (o.Solid.HasValue) options.Solid = o.Solid.Value;
        if (!string.IsNullOrEmpty(o.Method)) options.Method = o.Method;
        if (o.Threads.HasValue) options.Threads = o.Threads.Value;
        if (o.VolumeBytes.HasValue) options.VolumeSizeBytes = o.VolumeBytes.Value;
        options.Password = string.IsNullOrEmpty(o.Password) ? null : o.Password;
        options.EncryptHeaders = o.EncryptHeaders;

        foreach (var arg in o.PassThrough) options.ExtraArgs.Add(arg);
        foreach (var include in o.Includes) options.ExtraArgs.Add("-i!" + include);
        foreach (var exclude in o.Excludes) options.ExtraArgs.Add("-x!" + exclude);

        return options;
    }

    private static string CleanPattern(string pattern) => pattern.TrimStart('!');

    /// <summary>规范化源路径；对简单通配符（如 .\*.txt）先展开成具体文件，Core 只接受真实路径。</summary>
    private static List<string> ExpandSources(IReadOnlyList<string> rawSources)
    {
        var result = new List<string>();
        foreach (var raw in rawSources)
        {
            var normalized = PathUtil.NormalizeSource(raw);
            var trimmed = normalized.TrimEnd('*');

            if (trimmed.Contains('*') || trimmed.Contains('?'))
            {
                var dir = Path.GetDirectoryName(trimmed) ?? Environment.CurrentDirectory;
                var pattern = Path.GetFileName(trimmed);
                if (!Directory.Exists(dir))
                    throw new CliException(2, $"源目录不存在：{dir}");

                var matches = Directory.GetFiles(dir, pattern).Concat(Directory.GetDirectories(dir, pattern)).ToList();
                if (matches.Count == 0)
                    throw new CliException(2, $"没有匹配的文件：{raw}");
                result.AddRange(matches);
                continue;
            }

            if (File.Exists(trimmed) || Directory.Exists(trimmed))
            {
                result.Add(normalized.EndsWith("*", StringComparison.Ordinal) ? normalized : trimmed);
                continue;
            }

            throw new CliException(2, $"源不存在：{raw}");
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static long SumBytes(IEnumerable<string> sources)
    {
        long total = 0;
        foreach (var source in sources)
        {
            try
            {
                var path = source.TrimEnd('*');
                if (File.Exists(path))
                {
                    total += new FileInfo(path).Length;
                }
                else if (Directory.Exists(path))
                {
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        try { total += new FileInfo(file).Length; }
                        catch { /* 无法访问的文件忽略 */ }
                    }
                }
            }
            catch
            {
                // 统计失败不影响压缩本身
            }
        }
        return total;
    }

    private static string ResolveActualArchivePath(string archive, string format, long volumeBytes)
    {
        if (volumeBytes > 0)
            return archive;

        if (File.Exists(archive)) return archive;

        var extended = archive + "." + format;
        if (File.Exists(extended)) return extended;

        if (format == "tgz")
        {
            var tarGz = archive + ".tar.gz";
            if (File.Exists(tarGz)) return tarGz;
        }

        return archive;
    }
}
