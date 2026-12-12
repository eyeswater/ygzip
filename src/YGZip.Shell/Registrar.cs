using System.Diagnostics;
using Microsoft.Win32;

namespace YGZip.Shell;

/// <summary>注册表读写、备份（reg export）、卸载删除。</summary>
internal static class Registrar
{
    public static string BackupRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YGZip", "backup");

    // ── 读 ────────────────────────────────────────────────────────────────────
    public static bool KeyExists(string path)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path);
        return k != null;
    }

    public static string? ReadString(string path, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path);
        return k?.GetValue(name)?.ToString();
    }

    public static int SubKeyCount(string path, string sub)
    {
        using var k = Registry.CurrentUser.OpenSubKey(path + @"\" + sub);
        return k?.SubKeyCount ?? 0;
    }

    public static string? ReadMeta(string name) => ReadString(InstallPlan.MetaPath, name);

    // ── 写 ────────────────────────────────────────────────────────────────────
    public static void Write(IEnumerable<RegKeySpec> specs)
    {
        foreach (var spec in specs)
        {
            using var key = Registry.CurrentUser.CreateSubKey(spec.Path, true)
                            ?? throw new InvalidOperationException($"无法创建注册表键 HKCU\\{spec.Path}");
            foreach (var v in spec.Values) key.SetValue(v.Name, v.Data, v.Kind);
        }
    }

    public static void WriteMeta(string cli, string? gui, string? backupDir)
    {
        using var k = Registry.CurrentUser.CreateSubKey(InstallPlan.MetaPath, true)!;
        k.SetValue("Schema", "1", RegistryValueKind.String);
        k.SetValue("Version", Program.Version, RegistryValueKind.String);
        k.SetValue("CliPath", cli, RegistryValueKind.String);
        k.SetValue("GuiPath", gui ?? "", RegistryValueKind.String);
        k.SetValue("InstallDate", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), RegistryValueKind.String);
        k.SetValue("BackupDir", backupDir ?? "", RegistryValueKind.String);
    }

    // ── 删 ────────────────────────────────────────────────────────────────────
    /// <summary>由深到浅删除；不存在的键静默跳过。返回删除成功的键数。</summary>
    public static int DeleteAll(IEnumerable<string> paths)
    {
        int deleted = 0;
        foreach (var p in paths.OrderByDescending(p => p.Count(c => c == '\\')))
        {
            try
            {
                using var probe = Registry.CurrentUser.OpenSubKey(p);
                if (probe == null) continue;
            }
            catch
            {
                // 键名里有 * 等通配字符时 OpenSubKey 依然精确匹配，这里的异常只作兜底
            }

            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(p, throwOnMissingSubKey: false);
                deleted++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  ! 删除失败 HKCU\\{p}: {ex.Message}");
            }
        }
        return deleted;
    }

    public static void DeleteMeta()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(InstallPlan.MetaPath, false); } catch { }

        // 只在 HKCU\Software\YGZip 变为空时删掉它，避免误删别的组件写的设置
        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\YGZip", true);
            if (parent != null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\YGZip", false);
        }
        catch { }
    }

    // ── 备份（reg export 原始 .reg，卸载/回滚直接 reg import）────────────────────
    public static string? Backup(IReadOnlyList<string> roots)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string dir = Path.Combine(BackupRoot, stamp);
        int exported = 0;

        foreach (string root in roots)
        {
            if (!KeyExists(root)) continue; // 全新安装：没有既有键，无需备份
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, SafeName(root) + ".reg");
            int code = RegExport(root, file);
            if (code == 0) exported++;
            else Console.WriteLine($"  ! 备份失败（reg export 退出码 {code}）: HKCU\\{root}");
        }

        if (exported == 0) return null;

        File.WriteAllText(Path.Combine(dir, "_manifest.txt"),
            "由 ygzsh 在 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " 导出；回滚方式：reg import <文件>\r\n" +
            string.Join("\r\n", roots.Select(r => "HKCU\\" + r)));
        Console.WriteLine($"  已备份 {exported} 个既有键 → {dir}");
        return dir;
    }

    private static int RegExport(string path, string file)
    {
        var psi = new ProcessStartInfo("reg.exe", $"export \"HKCU\\{path}\" \"{file}\" /y")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi);
        if (p == null) return -1;
        if (!p.WaitForExit(20000))
        {
            try { p.Kill(true); } catch { }
            return -1;
        }
        return p.ExitCode;
    }

    private static string SafeName(string path) =>
        string.Concat(path.Select(c => c is '\\' or '*' or '?' or '/' or ':' or '"' ? '_' : c));

    // ── 打印 ──────────────────────────────────────────────────────────────────
    public static void PrintKeys(IEnumerable<RegKeySpec> specs)
    {
        foreach (var spec in specs)
        {
            Console.WriteLine($"HKCU\\{spec.Path}   （{spec.Purpose}）");
            foreach (var v in spec.Values)
                Console.WriteLine($"    {v.DisplayName,-22}= {v.DisplayData}");
        }
    }
}
