namespace YGZip.Shell;

/// <summary>ygzsh 的命令行参数。</summary>
internal sealed class Options
{
    public string Command = "";
    public string? CliPath;
    public string? GuiPath;
    public bool DryRun;
    public bool NoAppliesTo;
    public bool NoEachVerb;
    public bool NoSendTo;
    public bool KeepTemp;
    public int TimeoutSeconds = 180;
    public bool ShowHelp;

    private static string Next(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"{flag} 需要一个值");
        return args[++i];
    }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "-h":
                case "--help":
                case "/?":
                case "help":
                    o.ShowHelp = true;
                    break;
                case "--ygz":
                    o.CliPath = Next(args, ref i, "--ygz");
                    break;
                case "--gui":
                    o.GuiPath = Next(args, ref i, "--gui");
                    break;
                case "--dry-run":
                case "--whatif":
                case "-n":
                    o.DryRun = true;
                    break;
                case "--no-applies-to":
                    o.NoAppliesTo = true;
                    break;
                case "--no-each-verb":
                    o.NoEachVerb = true;
                    break;
                case "--no-sendto":
                    o.NoSendTo = true;
                    break;
                case "--keep-temp":
                    o.KeepTemp = true;
                    break;
                case "--timeout":
                    o.TimeoutSeconds = int.TryParse(Next(args, ref i, "--timeout"), out var t) ? t : 180;
                    break;
                default:
                    if (a.StartsWith("--ygz=", StringComparison.OrdinalIgnoreCase)) o.CliPath = a[6..];
                    else if (a.StartsWith("--gui=", StringComparison.OrdinalIgnoreCase)) o.GuiPath = a[6..];
                    else if (a.StartsWith("--timeout=", StringComparison.OrdinalIgnoreCase)) o.TimeoutSeconds = int.TryParse(a[10..], out var t2) ? t2 : 180;
                    else if (a.StartsWith("-", StringComparison.Ordinal)) throw new ArgumentException($"未知参数: {a}");
                    else if (o.Command.Length == 0) o.Command = a.ToLowerInvariant();
                    else throw new ArgumentException($"多余的参数: {a}（一个命令行只接受一个命令）");
                    break;
            }
        }
        return o;
    }
}
