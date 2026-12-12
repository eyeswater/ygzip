using System.Text.RegularExpressions;

namespace YGZip.Shell;

internal static class Commands
{
    private static InstallPlan FullPlan(string cli = "(未指定)", string? gui = null)
    {
        var plan = new InstallPlan(cli, gui, appliesTo: true, eachVerb: true);
        plan.Build();
        return plan;
    }

    private static InstallPlan PlanFrom(Options o)
    {
        string cli = string.IsNullOrWhiteSpace(o.CliPath) ? "(未指定 ygz.exe)" : SafeFullPath(o.CliPath);
        string? gui = string.IsNullOrWhiteSpace(o.GuiPath) ? null : SafeFullPath(o.GuiPath);
        var plan = new InstallPlan(cli, gui, appliesTo: !o.NoAppliesTo, eachVerb: !o.NoEachVerb);
        plan.Build();
        return plan;
    }

    private static string SafeFullPath(string p)
    {
        try { return Path.GetFullPath(p.Trim().Trim('"')); }
        catch { return p; }
    }

    // ══ install ══════════════════════════════════════════════════════════════
    public static int Install(Options o)
    {
        if (string.IsNullOrWhiteSpace(o.CliPath))
        {
            Console.Error.WriteLine("错误：install 需要 --ygz <ygz.exe 的绝对路径>");
            Console.Error.WriteLine("     例：ygzsh install --ygz \"Q:\\YGZip\\dist\\cli\\ygz.exe\"");
            return 1;
        }

        var plan = PlanFrom(o);
        string cli = SafeFullPath(o.CliPath);
        string? gui = string.IsNullOrWhiteSpace(o.GuiPath) ? null : SafeFullPath(o.GuiPath);

        Console.WriteLine($"YGZip Shell 安装 · {plan.Keys.Count} 个注册表键（全部在 HKCU，不写 HKLM）");
        Console.WriteLine($"  ygz.exe  = {cli}   {(File.Exists(cli) ? "[存在]" : "[! 不存在，菜单点击后会失败]")}");
        if (gui != null)
            Console.WriteLine($"  GUI      = {gui}   {(File.Exists(gui) ? "[存在]" : "[! 不存在]")}");
        Console.WriteLine($"  级联过滤 AppliesTo = {(!o.NoAppliesTo ? "开（* 级联不重复出现在压缩包上）" : "关")}");
        Console.WriteLine($"  逐个压缩动词     = {(!o.NoEachVerb ? "开" : "关")}");
        Console.WriteLine();

        if (o.DryRun)
        {
            Console.WriteLine("[dry-run] 不写注册表、不建快捷方式。将要写入：");
            Registrar.PrintKeys(plan.Keys);
            Console.WriteLine();
            if (!o.NoSendTo)
                Console.WriteLine($"[dry-run] 将创建快捷方式 {Shortcut.LinkPath} → \"{cli}\" shell-compress");
            return 0;
        }

        string? backupDir = Registrar.Backup(plan.Roots);
        Registrar.Write(plan.Keys);
        Registrar.WriteMeta(cli, gui, backupDir);
        Console.WriteLine($"  已写入 {plan.Keys.Count} 个键，元数据 → HKCU\\{InstallPlan.MetaPath}");

        if (!o.NoSendTo) Shortcut.EnsureSendTo(cli, dryRun: false);

        Console.WriteLine();
        Console.WriteLine("安装完成。");
        Console.WriteLine("  · Win10：右键菜单里直接可见「YGZip」。");
        Console.WriteLine("  · Win11：新式菜单里大概率看不到，点「显示更多选项」（或 Shift+F10）即可看到经典菜单。");
        Console.WriteLine("  · 菜单没刷新：注销/重启，或执行 scripts\\install.ps1 -RestartExplorer（会闪一下桌面）。");
        if (backupDir != null) Console.WriteLine($"  · 回滚：reg import \"{backupDir}\\*.reg\"（备份在 {backupDir}）");
        return 0;
    }

    // ══ uninstall ════════════════════════════════════════════════════════════
    public static int Uninstall(Options o)
    {
        var plan = FullPlan();
        var paths = plan.Keys.Select(k => k.Path).ToList();

        Console.WriteLine($"YGZip Shell 卸载 · 将删除 {paths.Count} 个键（仅 HKCU，只删 ygzsh 自己写的）");

        if (o.DryRun)
        {
            Console.WriteLine("[dry-run] 不删除任何东西。将要删除：");
            foreach (var p in paths.OrderBy(p => p)) Console.WriteLine($"  HKCU\\{p}");
            Console.WriteLine($"  HKCU\\{InstallPlan.MetaPath}");
            Console.WriteLine($"  {Shortcut.LinkPath}");
            return 0;
        }

        Registrar.Backup(plan.Roots);
        int deleted = Registrar.DeleteAll(paths);
        Registrar.DeleteMeta();
        bool lnk = Shortcut.RemoveSendTo();

        Console.WriteLine($"  已删除 {deleted} 个键 + 元数据；发送到快捷方式{(lnk ? "已删除" : "不存在")}。");
        Console.WriteLine("  可回滚：最近一次备份在 " + Registrar.BackupRoot +
                          "（reg import <备份目录>\\*.reg 即可还原）。");
        Console.WriteLine("  若菜单仍在：注销/重启 explorer（Stop-Process -Name explorer 会自动重启）。");
        return 0;
    }

    // ══ status ════════════════════════════════════════════════════════════════
    public static int Status(Options o)
    {
        var plan = FullPlan();
        Console.WriteLine($"YGZip Shell 状态（HKCU）  ygzsh {Program.Version}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine(new string('-', 78));

        // 元数据
        bool meta = Registrar.KeyExists(InstallPlan.MetaPath);
        Console.WriteLine($"{(meta ? "[OK]  " : "[MISS]")} HKCU\\{InstallPlan.MetaPath}");
        string? cli = Registrar.ReadMeta("CliPath");
        string? gui = Registrar.ReadMeta("GuiPath");
        if (meta)
        {
            Console.WriteLine($"        CliPath     = {cli}");
            if (!string.IsNullOrEmpty(gui)) Console.WriteLine($"        GuiPath     = {gui}");
            Console.WriteLine($"        InstallDate = {Registrar.ReadMeta("InstallDate")}");
            string? bk = Registrar.ReadMeta("BackupDir");
            if (!string.IsNullOrEmpty(bk)) Console.WriteLine($"        BackupDir   = {bk}");
        }

        Console.WriteLine();
        int ok = 0, missing = 0;
        foreach (string root in plan.Roots)
        {
            bool exists = Registrar.KeyExists(root);
            if (exists) ok++; else missing++;
            string detail = "";
            if (exists)
            {
                string? verb = Registrar.ReadString(root, "MUIVerb");
                int subs = Registrar.SubKeyCount(root, "shell");
                string? applies = Registrar.ReadString(root, "AppliesTo");
                detail = $"MUIVerb={verb}" + (subs > 0 ? $"  子动词={subs}" : "  直接动作") +
                         (string.IsNullOrEmpty(applies) ? "" : "  AppliesTo=有");
            }
            Console.WriteLine($"{(exists ? "[OK]  " : "[MISS]")} HKCU\\{root}  {detail}".TrimEnd());
        }

        // 命令行目标有效性（去重）
        Console.WriteLine();
        var targets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, cmd) in plan.Commands())
        {
            string? t = TargetOf(cmd);
            if (t != null) targets.Add(t);
        }
        int valid = 0;
        foreach (string t in targets)
        {
            bool e = File.Exists(t);
            if (e) valid++;
            Console.WriteLine($"{(e ? "[OK]  " : "[BAD] ")} 命令目标 {t}");
        }

        Console.WriteLine(new string('-', 78));
        Console.WriteLine($"键：{ok}/{plan.Roots.Count} 个根存在，{missing} 个缺失；命令目标：{valid}/{targets.Count} 有效。");

        if (ok == 0) { Console.WriteLine("结论：未安装。"); return 2; }
        if (missing == 0 && valid == targets.Count && meta) { Console.WriteLine("结论：已完整安装。"); return 0; }
        Console.WriteLine("结论：部分安装/路径失效（重新 ygzsh install 可修复）。");
        return 3;
    }

    /// <summary>从 "C:\x\ygz.exe" shell-compress "%1" 里取出 exe 路径。</summary>
    public static string? TargetOf(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command[0] == '"')
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        var m = Regex.Match(command, @"^([^\s]+(?:\s[^\s]+)*)\.exe", RegexOptions.IgnoreCase);
        if (m.Success) return m.Value.Trim();
        int sp = command.IndexOf(' ');
        return sp > 0 ? command[..sp] : command;
    }

    // ══ keys / plan ══════════════════════════════════════════════════════════
    public static int PrintPlan(Options o)
    {
        var plan = PlanFrom(o);
        Console.WriteLine($"将写入 {plan.Keys.Count} 个 HKCU 键（{plan.Roots.Count} 个备份根）：");
        Registrar.PrintKeys(plan.Keys);
        return 0;
    }
}
