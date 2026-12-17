using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace YGZip.Setup.Services;

/// <summary>
/// 安装计划里的一项：装不装。
/// </summary>
public sealed class Component
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>主 exe 名。载荷是扁平目录，靠 exe 名区分组件。</summary>
    public string ExeName { get; init; } = "";
    /// <summary>勾选状态。</summary>
    public bool Selected { get; set; } = true;
}

/// <summary>安装过程对外汇报的进度。</summary>
public sealed record InstallProgress(
    int Percent,
    string CurrentFile,
    long DoneBytes,
    long TotalBytes,
    string Phase);

/// <summary>安装结果。</summary>
public sealed record InstallResult(
    bool Ok,
    string Message,
    string InstallDir,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 真正的安装执行者。
///
/// 设计约束（来自阿水的红线）：
///   · 只写 HKCU，绝不写 HKLM —— 不需要管理员权限，也不动系统。
///   · 绝不注册开机自启。安装器里没有任何 Run/RunOnce 写入。
///   · 装完可以在「应用和功能」里正常卸载。
/// </summary>
public sealed class Installer
{
    public const string ProductName = "YGZip";
    public const string Publisher = "YG";
    // Setup 不引用 Core（安装器要能独立跑），所以读自己的程序集版本，值来自 csproj <Version>。
    public static readonly string Version =
        (typeof(Installer).Assembly.GetName().Version ?? new System.Version(0, 0, 0)).ToString(3);
    private const string PayloadResource = "YGZip.Setup.payload.zip";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\YGZip";

    public string InstallDir { get; set; } = "";
    public bool CreateDesktopShortcut { get; set; } = true;
    public bool CreateStartMenuShortcut { get; set; } = true;
    public bool RegisterShellMenu { get; set; } = true;
    public string DefaultGui { get; set; } = "pro";
    public List<Component> Components { get; } = new();

    public Installer()
    {
        InstallDir = DefaultInstallDir();
        Components.Add(new Component
        {
            Id = "pro",
            Name = "YGZip 专业版",
            Description = "完整功能：多页导航、批量操作、主题切换。推荐。",
            ExeName = "ygz-pro.exe"
        });
        Components.Add(new Component
        {
            Id = "std",
            Name = "YGZip 标准版",
            Description = "经典菜单栏布局，WinRAR 风格，键盘操作顺手。",
            ExeName = "ygz-std.exe"
        });
        Components.Add(new Component
        {
            Id = "lite",
            Name = "YGZip 轻量版",
            Description = "秒开、占用小，只做最常用的压缩与解压。",
            ExeName = "ygz-lite.exe"
        });
        Components.Add(new Component
        {
            Id = "cli",
            Name = "命令行工具 ygz",
            Description = "兼容 7-Zip 风格参数，可写脚本批量处理。",
            ExeName = "ygz.exe"
        });
        Components.Add(new Component
        {
            Id = "shell",
            Name = "资源管理器右键菜单",
            Description = "右键直接「压缩到…」与「解压到…」，含「发送到」。",
            ExeName = "ygzsh.exe"
        });
    }

    /// <summary>
    /// 默认安装位置。呆瓜用户不会去改路径，所以默认值必须「看得懂、不占 C 盘、换了机器也不崩」：
    ///   1. 已经装过 → 沿用上次的位置（升级不搬家，桌面快捷方式不会指向空气）；
    ///   2. 有非系统固定盘（D → E → F …）且空间够 → 装到第一个够用的盘根下；
    ///   3. 只有 C 盘、或别的盘空间不够 → 退回 %LOCALAPPDATA%\Programs（不需要管理员权限）。
    /// </summary>
    public static string DefaultInstallDir()
    {
        // 1) 升级：沿用注册表里的既有位置
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UninstallKey);
            if (key?.GetValue("InstallLocation") is string prev && !string.IsNullOrWhiteSpace(prev))
                return prev;
        }
        catch { /* 读不到就当没装过 */ }

        // 2) 非系统盘
        var root = PickDriveRoot();
        if (root != null) return Path.Combine(root, ProductName);

        // 3) 兜底：用户目录
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
        return Path.Combine(local, "Programs", ProductName);
    }

    /// <summary>装完之后大概占多少（解压后 146 MB，留一倍余量给日志/缓存）。</summary>
    private const long RequiredBytes = 320L * 1024 * 1024;

    /// <summary>
    /// 挑一个可用的非系统盘根目录，返回 "D:\" 这种形式；没有合适的就返回 null。
    ///
    /// 只认固定盘：U 盘、光驱、网络盘拔掉就没了，不能当默认安装位置。
    /// 系统盘按 Environment.SystemDirectory 判断，不写死 C。
    /// </summary>
    public static string? PickDriveRoot()
    {
        string systemRoot;
        try { systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"; }
        catch { systemRoot = "C:\\"; }

        DriveInfo[] drives;
        try
        {
            // GetDrives 的顺序不保证，按盘符排一下，保证每次装到同一块盘
            drives = DriveInfo.GetDrives()
                              .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                              .ToArray();
        }
        catch { return null; }

        foreach (var d in drives)
        {
            try
            {
                if (d.DriveType != DriveType.Fixed) continue;          // 移动盘/网络盘跳过
                if (!d.IsReady) continue;
                if (string.Equals(d.RootDirectory.FullName, systemRoot, StringComparison.OrdinalIgnoreCase))
                    continue;                                           // 不装系统盘
                if (d.AvailableFreeSpace < RequiredBytes) continue;     // 空间不够，换下一个
                return d.RootDirectory.FullName;                        // 已经是 "D:\"
            }
            catch { /* 单个盘读不到就跳过，别让一个坏盘搞挂安装器 */ }
        }
        return null;
    }

    /// <summary>
    /// 选中的组件要占的空间（解压后）。
    ///
    /// 不是简单相加：5 个应用都以自包含方式发布到同一个 payload，
    /// 运行时 DLL（.NET + WPF + WinForms，约 150MB）在 zip 里只存一份，
    /// 解压时同名文件互相覆盖。所以「第一个组件背全部运行时，之后每个只加自己那几 MB」。
    /// 早先按 5×50MB 估成 276MB，是把共享的部分重复算了。
    /// </summary>
    public long EstimatedBytes
    {
        get
        {
            long sum = 0;
            bool runtimeCounted = false;
            foreach (var c in Components)
            {
                if (!c.Selected) continue;
                // 各组件自身的 exe + Core.dll + 原生库
                sum += c.Id switch
                {
                    "pro" => 8L * 1024 * 1024,
                    "std" => 8L * 1024 * 1024,
                    "lite" => 6L * 1024 * 1024,
                    "cli" => 4L * 1024 * 1024,
                    "shell" => 4L * 1024 * 1024,
                    _ => 0
                };
                if (!runtimeCounted)
                {
                    sum += 150L * 1024 * 1024; // 共享运行时，只算一次
                    runtimeCounted = true;
                }
            }
            return sum;
        }
    }

    /// <summary>选中的组件里有没有任何一个需要运行时（其实全都自带，保留给将来）。</summary>
    public bool HasSelection => Components.Any(c => c.Selected);

    /// <summary>
    /// 目标目录能不能装：空、不存在、或是我们自己的旧安装，都算可以。
    /// 非空且不是 YGZip 的目录要拦下来 —— 不能往别人的文件夹里倒东西。
    /// </summary>
    public (bool Ok, string Reason) ValidateInstallDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return (false, "请选择安装位置。");

        string full;
        try { full = Path.GetFullPath(dir); }
        catch (Exception ex) { return (false, "路径不合法：" + ex.Message); }

        if (full.Length > 200) return (false, "路径太长了，换一个短一点的位置。");

        // 盘符根目录、Program Files、Windows 这类位置一律拒绝：
        // 要么需要提权，要么会把系统目录弄脏。
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar);
        if (trimmed.Length <= 3) return (false, "不能直接装在磁盘根目录。");
        foreach (var guard in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.System),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                 })
        {
            if (!string.IsNullOrEmpty(guard) &&
                string.Equals(trimmed, guard.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return (false, "这是系统目录，换一个位置。");
        }

        if (!Directory.Exists(full)) return (true, "");

        // 已存在：空的可以；含 YGZip 标记的可以（覆盖安装）；其它一律拒绝。
        var entries = Directory.GetFileSystemEntries(full);
        if (entries.Length == 0) return (true, "");
        if (File.Exists(Path.Combine(full, "ygz-pro.exe")) ||
            File.Exists(Path.Combine(full, "ygz-std.exe")) ||
            File.Exists(Path.Combine(full, "ygz-lite.exe")) ||
            File.Exists(Path.Combine(full, "unins.exe")))
            return (true, "");

        return (false, "这个文件夹里已有其它文件，换一个空目录或选原安装位置。");
    }

    /// <summary>目标盘剩余空间够不够。</summary>
    public (bool Ok, long FreeBytes) CheckFreeSpace()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(InstallDir));
            if (string.IsNullOrEmpty(root)) return (true, long.MaxValue);
            var drive = new DriveInfo(root);
            return (drive.AvailableFreeSpace >= EstimatedBytes, drive.AvailableFreeSpace);
        }
        catch { return (true, long.MaxValue); }
    }

    /// <summary>
    /// 执行安装。全部在后台线程跑，进度通过 IProgress 回传。
    /// </summary>
    public Task<InstallResult> InstallAsync(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        return Task.Run(() => Install(progress, ct), ct);
    }

    private InstallResult Install(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var warnings = new List<string>();
        var dir = Path.GetFullPath(InstallDir);

        try
        {
            progress.Report(new InstallProgress(0, "正在准备…", 0, 1, "准备"));
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var pr = new System.Security.Principal.WindowsPrincipal(id);
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "ygzip-setup-error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] BEGIN user={id.Name} admin={pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)} dir={dir} temp={Path.GetTempPath()}\r\n");
            }
            catch { }
            Directory.CreateDirectory(dir);

            // ── 1. 解包 ────────────────────────────────────────────
            // 先解到临时目录再整体搬过去：万一中途失败，不会留下半截安装。
            var stage = Path.Combine(Path.GetTempPath(), "ygzip-setup-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(stage);

            try
            {
                using var res = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream(PayloadResource)
                    ?? throw new InvalidOperationException("安装包损坏：找不到内置载荷。");

                // 载荷是扁平目录：所有 exe 都在根，共享运行时只有一份。
                // 「不装的组件」= 不放它的 exe（及它的 runtimeconfig/deps）。
                // 共享 DLL 无论如何都要放 —— 少一个就全都跑不起来。
                var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in Components.Where(c => !c.Selected))
                {
                    var b = Path.GetFileNameWithoutExtension(c.ExeName);
                    skip.Add(c.ExeName);
                    skip.Add(b + ".runtimeconfig.json");
                    skip.Add(b + ".deps.json");
                }
                // 选了 shell 组件才装注册器；没选就连 exe 一起跳过（它不共享任何东西）
                var wanted = Components.Where(c => c.Selected).Select(c => c.ExeName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                // 先扫一遍算总量，才能给出真实百分比。
                long total = 0;
                using (var scan = new ZipArchive(res, ZipArchiveMode.Read, leaveOpen: true))
                    foreach (var e in scan.Entries)
                        if (!e.FullName.EndsWith('/') && !skip.Contains(Path.GetFileName(e.FullName)))
                            total += e.Length;

                if (total == 0) total = 1;
                res.Position = 0;

                long done = 0;
                using (var zip = new ZipArchive(res, ZipArchiveMode.Read, leaveOpen: true))
                {
                    foreach (var entry in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (entry.FullName.EndsWith('/')) continue;
                        var name = Path.GetFileName(entry.FullName);
                        if (skip.Contains(name)) continue;
                        // 顶层就是安装目录本身，不建子目录
                        if (entry.FullName.Contains('/')) continue;

                        var target = Path.Combine(stage, name);

                        // 载荷里的路径不能逃出暂存目录（zip slip 防护）。
                        var full = Path.GetFullPath(target);
                        if (!full.StartsWith(Path.GetFullPath(stage) + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("安装包包含非法路径。");

                        entry.ExtractToFile(full, overwrite: true);

                        done += entry.Length;
                        var pct = (int)Math.Clamp(done * 80 / total, 0, 80);
                        progress.Report(new InstallProgress(pct, name, done, total, "正在安装文件"));
                    }
                }

                // ── 2. 搬进目标目录 ─────────────────────────────────
                progress.Report(new InstallProgress(82, "正在写入程序目录…", done, total, "正在安装文件"));

                // 升级安装先清掉上一版残留的 deps / runtimeconfig / 旧 exe。
                // 不清会出事：1.0.0 留下的 YGZip.Pro.deps.json 会被 1.1.0 的 apphost 优先读到，
                // 于是它按"框架依赖"去共享目录找 .NET，启动即弹「必须安装或更新 .NET」。
                // 2026-12-10 实测复现，覆盖安装时必现。
                var incoming = Directory.GetFiles(stage)
                    .Select(Path.GetFileName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                incoming.Add("unins.exe");
                foreach (var old in Directory.GetFiles(dir))
                {
                    var fn = Path.GetFileName(old);
                    if (incoming.Contains(fn)) continue;
                    var leftover =
                        fn.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                        (fn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                         (fn.StartsWith("YGZip.", StringComparison.OrdinalIgnoreCase) ||
                          fn.StartsWith("ygz", StringComparison.OrdinalIgnoreCase)));
                    if (leftover) { try { File.Delete(old); } catch { /* 删不掉不影响安装 */ } }
                }

                foreach (var file in Directory.GetFiles(stage))
                {
                    try { File.Move(file, Path.Combine(dir, Path.GetFileName(file)), overwrite: true); }
                    catch (Exception ex) { throw new IOException($"移动 {Path.GetFileName(file)} → {dir} 失败 (HRESULT=0x{ex.HResult:X8})：{ex.Message}", ex); }
                }
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
                catch { /* 临时目录清不掉不影响安装成功 */ }
            }

            // ── 3. 复制卸载器 ──────────────────────────────────────
            progress.Report(new InstallProgress(86, "正在写入卸载程序…", 0, 1, "正在配置"));
            try
            {
                var self = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(self) && File.Exists(self))
                    File.Copy(self, Path.Combine(dir, "unins.exe"), overwrite: true);
                else
                    warnings.Add("未能复制卸载程序，卸载需重新运行安装包。");
            }
            catch (Exception ex) { warnings.Add("复制卸载程序失败：" + ex.Message); }

            // ── 4. 快捷方式 ────────────────────────────────────────
            progress.Report(new InstallProgress(90, "正在创建快捷方式…", 0, 1, "正在配置"));
            var guiExe = ResolveGuiExe(dir);
            if (guiExe != null)
            {
                if (CreateDesktopShortcut)
                    TryShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        ProductName + ".lnk"), guiExe, dir, warnings);
                if (CreateStartMenuShortcut)
                {
                    var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ProductName);
                    Directory.CreateDirectory(startDir);
                    TryShortcut(Path.Combine(startDir, ProductName + ".lnk"), guiExe, dir, warnings);
                    TryShortcut(Path.Combine(startDir, "卸载 " + ProductName + ".lnk"),
                        Path.Combine(dir, "unins.exe"), dir, warnings);
                }
            }

            // ── 5. 右键菜单 ────────────────────────────────────────
            if (RegisterShellMenu && Components.Any(c => c.Id == "shell" && c.Selected))
            {
                progress.Report(new InstallProgress(94, "正在注册右键菜单…", 0, 1, "正在配置"));
                var cli = Path.Combine(dir, "ygz.exe");
                var shell = Path.Combine(dir, "ygzsh.exe");
                if (File.Exists(cli) && File.Exists(shell))
                {
                    var args = $"install --ygz \"{cli}\"";
                    if (guiExe != null) args += $" --gui \"{guiExe}\"";
                    if (!RunHidden(shell, args, out var err))
                        warnings.Add("右键菜单注册失败：" + err);
                }
                else warnings.Add("缺少命令行或注册器组件，右键菜单未注册。");
            }

            // ── 6. 卸载登记 ────────────────────────────────────────
            progress.Report(new InstallProgress(97, "正在写入卸载信息…", 0, 1, "正在配置"));
            WriteUninstallEntry(dir, warnings);

            progress.Report(new InstallProgress(100, "安装完成", 1, 1, "完成"));
            return new InstallResult(true, "安装成功", dir, warnings);
        }
        catch (OperationCanceledException)
        {
            return new InstallResult(false, "安装已取消。", dir, warnings);
        }
        catch (Exception ex)
        {
            // 失败时把完整异常写进 %TEMP%\ygzip-setup-error.log，方便排查
            // （只给用户看一句短消息，堆栈自己留底）。
            string logPath = "";
            try
            {
                logPath = Path.Combine(Path.GetTempPath(), "ygzip-setup-error.log");
                File.AppendAllText(logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] InstallDir={dir}\r\n{ex}\r\n\r\n");
            }
            catch { /* 写日志失败不影响错误提示 */ }
            var msg = "安装失败：" + ex.Message;
            if (logPath != "") msg += "\n\n详细信息已写入：" + logPath;
            return new InstallResult(false, msg, dir, warnings);
        }
    }

    private string? ResolveGuiExe(string dir)
    {
        // 按用户选的默认界面找；找不到就退到任何一个装了的。
        var order = new[] { DefaultGui, "pro", "std", "lite" };
        foreach (var id in order)
        {
            var c = Components.FirstOrDefault(x => x.Id == id && x.Selected);
            if (c == null) continue;
            var p = Path.Combine(dir, c.ExeName);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private void WriteUninstallEntry(string dir, List<string> warnings)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey);
            if (key == null) { warnings.Add("无法写入卸载信息。"); return; }

            var unins = Path.Combine(dir, "unins.exe");
            key.SetValue("DisplayName", ProductName);
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", Publisher);
            key.SetValue("InstallLocation", dir);
            key.SetValue("DisplayIcon", ResolveGuiExe(dir) ?? unins);
            key.SetValue("UninstallString", $"\"{unins}\" --uninstall");
            key.SetValue("QuietUninstallString", $"\"{unins}\" --uninstall --silent");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
            key.SetValue("EstimatedSize", (int)(EstimatedBytes / 1024));
            key.SetValue("URLInfoAbout", "https://example.invalid/ygzip");
        }
        catch (Exception ex) { warnings.Add("写入卸载信息失败：" + ex.Message); }
    }

    private static void TryShortcut(string lnkPath, string target, string workDir, List<string> warnings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
            // 用 WScript.Shell 建 .lnk：Windows 自带，不需要任何额外依赖。
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) { warnings.Add("系统不支持快捷方式创建。"); return; }
            dynamic? shell = Activator.CreateInstance(t);
            if (shell == null) { warnings.Add("系统不支持快捷方式创建。"); return; }
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = target;
            sc.WorkingDirectory = workDir;
            sc.IconLocation = target + ",0";
            sc.Description = ProductName;
            sc.Save();
        }
        catch (Exception ex) { warnings.Add($"快捷方式 {Path.GetFileName(lnkPath)} 创建失败：" + ex.Message); }
    }

    private static bool RunHidden(string exe, string args, out string error)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) { error = "无法启动 " + Path.GetFileName(exe); return false; }
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(60_000);
            error = p.ExitCode == 0 ? "" : stderr.Trim();
            return p.ExitCode == 0;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    // ═══════════════════════ 卸载 ═══════════════════════

    /// <summary>
    /// 卸载：先摘右键菜单，再删快捷方式和安装目录，最后删注册表项。
    /// 安装目录删不掉是常态（exe 正在跑），所以最后一步用「延迟删除」兜底。
    /// </summary>
    public static (bool Ok, string Message) Uninstall(bool silent)
    {
        var problems = new List<string>();
        // 先把自己的工作目录挪出安装目录：进程 cwd 停在目录里会让后面的删除全部失败。
        try { Directory.SetCurrentDirectory(Path.GetTempPath()); } catch { /* 挪不动就算了 */ }
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ygzip-uninstall.log"),
                  $"--- 卸载开始 {DateTime.Now:HH:mm:ss}\r\n"); } catch { }
        try
        {
            string? dir = null;
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UninstallKey))
                dir = key?.GetValue("InstallLocation") as string;

            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return (true, "没有找到已安装的 YGZip。");

            // 先把装在这个目录里的界面关掉，否则文件被占用、目录删不干净（2026-12-10 实测残留空目录）
            CloseRunningFrom(dir);

            var shell = Path.Combine(dir, "ygzsh.exe");
            if (File.Exists(shell) && !RunHidden(shell, "uninstall", out var err))
                problems.Add("右键菜单卸载失败：" + err);

            // 快捷方式：连 1.0 时代的旧名字一起清，否则升级过的机器会留下指向空气的快捷方式
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var startMenuDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            foreach (var p in new[]
                     {
                         Path.Combine(desktopDir, ProductName + ".lnk"),
                         Path.Combine(desktopDir, "YGZip Pro.lnk"),
                         Path.Combine(desktopDir, "YGZip Std.lnk"),
                         Path.Combine(desktopDir, "YGZip Lite.lnk"),
                         Path.Combine(startMenuDir, ProductName),
                         Path.Combine(startMenuDir, "YGZip Pro.lnk")
                     })
            {
                try
                {
                    if (File.Exists(p)) File.Delete(p);
                    else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                }
                catch (Exception ex) { problems.Add("删除 " + Path.GetFileName(p) + " 失败：" + ex.Message); }
            }

            // 安装目录：能删就删，删不掉（自己正在跑）就交给延迟删除。
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) { LogUninstall("目录直删失败：" + ex.Message); }

            // 不管直删有没有报错，只要目录还在就再挂一个延迟清理：
            // unins.exe 就住在这个目录里，本进程没退干净之前它必然删不掉。
            if (Directory.Exists(dir))
            {
                LogUninstall("目录仍存在，安排延迟清理：" + dir);
                if (!ScheduleDelete(dir)) problems.Add("部分文件未能删除，重启后可手动清理：" + dir);
            }

            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
                k?.DeleteSubKeyTree("YGZip", throwOnMissingSubKey: false);
            }
            catch (Exception ex) { problems.Add("删除卸载信息失败：" + ex.Message); }

            return (problems.Count == 0, problems.Count == 0 ? "已卸载 YGZip。" : string.Join("\n", problems));
        }
        catch (Exception ex) { return (false, "卸载失败：" + ex.Message); }
    }

    /// <summary>
    /// 卸载前把装在同一目录里的界面关掉。
    /// 只认路径落在本安装目录里的进程，别人机器上别处的 YGZip 不碰。
    /// 先请求正常关闭，关不掉再强杀 —— 卸载时用户已经表达了「不要了」。
    /// </summary>
    private static void CloseRunningFrom(string dir)
    {
        foreach (var name in new[] { "ygz-pro", "ygz-std", "ygz-lite" })
        {
            System.Diagnostics.Process[] list;
            try { list = System.Diagnostics.Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var p in list)
            {
                try
                {
                    string? path = null;
                    try { path = p.MainModule?.FileName; } catch { path = null; }
                    if (path == null || !path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!p.CloseMainWindow()) p.Kill(entireProcessTree: false);
                    p.WaitForExit(2000);
                }
                catch { /* 关不掉就算了，后面还有延迟删除兜底 */ }
                finally { p.Dispose(); }
            }
        }

        // 给文件系统一点时间释放句柄，否则紧接着的 Directory.Delete 会失败
        try { Thread.Sleep(600); } catch { }
    }

    /// <summary>
    /// 卸载诊断日志，写到 %TEMP%\ygzip-uninstall.log。
    /// 静默卸载时没有窗口可看，删不干净时靠这份日志说话。
    /// </summary>
    private static void LogUninstall(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "ygzip-uninstall.log"),
                $"[{DateTime.Now:HH:mm:ss}] {line}\r\n");
        }
        catch { /* 日志写不了不影响卸载 */ }
    }

    /// <summary>
    /// 让系统在几秒后删掉目录。卸载器自己就在这个目录里，
    /// 直接删必然失败（文件被占用），所以交给 cmd：等一会 → 删自己 → 删目录，
    /// 没删干净就再等再试，总共约 40 秒。这样即使卸载器退出得慢、
    /// 或者资源管理器正开着这个目录，最后也不会留下一个空壳文件夹。
    /// 只用 ASCII 参数，中文路径由引号包住传给 cmd，不经过脚本文件编码。
    /// </summary>
    private static bool ScheduleDelete(string dir)
    {
        try
        {
            var self = Path.Combine(dir, "unins.exe");
            // cmd 的工作目录必须挪出安装目录：只要某个进程的 cwd 还在 dir 里，
            // rd 就会因为「文件夹正在使用」而失败——这是上一版删不干净的真凶。
            var temp = Path.GetTempPath().TrimEnd('\\');
            var log = Path.Combine(temp, "ygzip-uninstall.log");
            var script =
                $"cd /d \"{temp}\" & " +
                $"for /L %i in (1,1,15) do @(ping 127.0.0.1 -n 2 >nul & " +
                $"del /f /q \"{self}\" >> \"{log}\" 2>&1 & " +
                $"rd /s /q \"{dir}\" >> \"{log}\" 2>&1 & " +
                $"if not exist \"{dir}\" exit)";
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + script)
            {
                // 走 ShellExecute：窗口程序自己没有控制台句柄，
                // 用 CreateProcess 直接拉 cmd 容易起不来（上一版就是这么静默失败的）。
                UseShellExecute = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                WorkingDirectory = temp
            };
            var proc = System.Diagnostics.Process.Start(psi);
            try
            {
                File.AppendAllText(log,
                    $"[{DateTime.Now:HH:mm:ss}] 已启动清理进程 pid={proc?.Id} dir={dir}\r\n");
            }
            catch { }
            return true;
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "ygzip-uninstall.log"),
                    $"[{DateTime.Now:HH:mm:ss}] 启动清理进程失败：{ex.GetType().Name} {ex.Message}\r\n");
            }
            catch { }
            return false;
        }
    }

    // ═══════════════════════ 许可文本 ═══════════════════════

    public static string ReadEmbeddedText(string logicalName)
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(logicalName);
            if (s == null) return "（未找到许可文本）";
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        catch { return "（许可文本读取失败）"; }
    }
}
