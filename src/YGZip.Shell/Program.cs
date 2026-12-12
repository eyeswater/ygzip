using System.Text;

namespace YGZip.Shell;

internal static class Program
{
    internal static readonly string Version = YGZip.Core.BuildInfo.Version;
    internal const string ProductName = "YGZip Shell";

    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* 控制台不支持 UTF-8 时保持默认 */ }

        Options opts;
        try { opts = Options.Parse(args); }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine("参数错误：" + ex.Message);
            PrintHelp();
            return 1;
        }

        if (opts.ShowHelp || opts.Command.Length == 0)
        {
            PrintHelp();
            return opts.ShowHelp ? 0 : 1;
        }

        try
        {
            return opts.Command switch
            {
                "install" => Commands.Install(opts),
                "uninstall" => Commands.Uninstall(opts),
                "status" => Commands.Status(opts),
                "self-test" or "selftest" or "smoke" => SelfTest.Run(opts),
                "keys" or "plan" => Commands.PrintPlan(opts),
                _ => Unknown(opts.Command),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("失败：" + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"未知命令：{cmd}");
        PrintHelp();
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
            {ProductName} {Version} · ygzsh.exe —— Windows 资源管理器右键菜单的注册/卸载器

            用法：
              ygzsh install --ygz <ygz.exe 路径> [--gui <ygz-lite.exe 路径>] [选项]
              ygzsh uninstall [--dry-run]
              ygzsh status
              ygzsh self-test [--keep-temp] [--timeout 180]
              ygzsh keys [--ygz <路径>]           打印将要写入的键（= install --dry-run 的键表）

            选项：
              --ygz <path>         ygz.exe 的绝对路径（写进注册表 command）
              --gui <path>         可选 GUI（ygz-lite.exe）；「添加到压缩包…」优先用它 -a "%1"，
                                   不给则退回 ygz.exe gui-add "%1"
              --dry-run, -n        只打印将要做的事，不写注册表、不建快捷方式
              --no-applies-to      不给 * 级联加 AppliesTo（压缩包上会出现两个 YGZip 级联）
              --no-each-verb       不注册「YGZip 逐个压缩」多选动词
              --no-sendto          不生成「发送到」快捷方式
              --keep-temp          self-test 结束后保留临时目录

            说明：
              · 只写 HKCU，绝不写 HKLM，不需要管理员权限。
              · 写入前会把受影响的既有键用 reg export 备份到
                %LOCALAPPDATA%\YGZip\backup\<时间戳>\*.reg
              · 全部操作幂等：重复 install 只是覆盖同样的值。
            """);
    }
}
