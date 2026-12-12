using System.Globalization;
using YGZip.Core;

namespace YGZip.Cli;

/// <summary>解析后的命令行选项。</summary>
internal sealed class CliOptions
{
    public string Command { get; set; } = string.Empty;
    public List<string> Positionals { get; } = new();

    public string? Format { get; set; }
    public int? Level { get; set; }
    public string? Password { get; set; }
    public bool PasswordStdin { get; set; }
    public bool PasswordPrompt { get; set; }
    public long? VolumeBytes { get; set; }
    public bool? Solid { get; set; }
    public bool EncryptHeaders { get; set; }
    public string? Method { get; set; }
    public int? Threads { get; set; }

    public List<string> Includes { get; } = new();
    public List<string> Excludes { get; } = new();
    public OverwriteMode? Overwrite { get; set; }

    public bool AssumeYes { get; set; }
    public bool? ShowProgress { get; set; }
    public string? Cwd { get; set; }
    public bool Quiet { get; set; }
    public bool Verbose { get; set; }
    public bool Json { get; set; }
    public bool Help { get; set; }
    public string? Output { get; set; }
    public string? To { get; set; }

    /// <summary>未识别但形如 7z 开关的参数，原样透传。</summary>
    public List<string> PassThrough { get; } = new();
}

/// <summary>解析结果：要么有 Options，要么有 Error。</summary>
internal sealed class ParseResult
{
    public CliOptions? Options { get; init; }
    public string? Error { get; init; }

    public static ParseResult Ok(CliOptions options) => new() { Options = options };
    public static ParseResult Fail(string error) => new() { Error = error };
}

/// <summary>手写参数解析器：支持 -o&lt;dir&gt;、--opt=value、-- 分隔符与 7z 风格短开关。</summary>
internal static class CliParser
{
    private sealed class ParseException : Exception
    {
        public ParseException(string message) : base(message) { }
    }

    private static readonly string[] KnownFormats = { "7z", "zip", "tar", "gz", "bz2", "xz", "tgz", "wim", "tbz2", "txz", "br", "deflate", "rgc", "mbit" };

    private static readonly string[] SingleDashLongNames =
    {
        "format", "level", "password", "password-stdin", "volume", "solid", "no-solid",
        "mhe", "method", "threads", "include", "exclude", "overwrite", "yes", "progress",
        "no-progress", "cwd", "quiet", "verbose", "json", "help", "to", "output"
    };

    public static ParseResult Parse(string[] args)
    {
        var o = new CliOptions();

        if (args.Length == 0)
        {
            o.Command = "help";
            return ParseResult.Ok(o);
        }

        var first = args[0];
        if (first is "--help" or "-h" or "-?" or "/?")
        {
            o.Command = "help";
            return ParseResult.Ok(o);
        }

        if (first.StartsWith("-", StringComparison.Ordinal))
            return ParseResult.Fail($"未知选项：{first}（命令必须放在最前面）");

        o.Command = first.ToLowerInvariant();

        try
        {
            var afterDoubleDash = false;
            for (var i = 1; i < args.Length; i++)
            {
                var token = args[i];

                if (afterDoubleDash)
                {
                    o.Positionals.Add(token);
                    continue;
                }

                if (token == "--")
                {
                    afterDoubleDash = true;
                    continue;
                }

                if (token.StartsWith("--", StringComparison.Ordinal))
                {
                    ParseLong(o, token, args, ref i);
                    continue;
                }

                if (token.Length > 1 && token[0] == '-')
                {
                    ParseShort(o, token, args, ref i);
                    continue;
                }

                o.Positionals.Add(token);
            }
        }
        catch (ParseException ex)
        {
            return ParseResult.Fail(ex.Message);
        }

        return ParseResult.Ok(o);
    }

    private static void ParseLong(CliOptions o, string token, string[] args, ref int i)
    {
        var body = token.Substring(2);
        var eq = body.IndexOf('=');
        var name = (eq >= 0 ? body.Substring(0, eq) : body).ToLowerInvariant();
        var inline = eq >= 0 ? body.Substring(eq + 1) : null;

        // 局部函数不能捕获 ref 参数，这里用 pos 做可移动游标，方法末尾再写回 i。
        var pos = i;
        string Value(string optionName)
        {
            if (inline != null) return inline;
            if (pos + 1 < args.Length) return args[++pos];
            throw new ParseException($"选项 --{optionName} 需要一个值");
        }

        switch (name)
        {
            case "format":
                o.Format = Value(name);
                break;
            case "level":
            case "mx":
                o.Level = ParseLevel(Value(name));
                break;
            case "password":
                if (inline == null && (pos + 1 >= args.Length || args[pos + 1].StartsWith("-", StringComparison.Ordinal)))
                {
                    o.PasswordPrompt = true;
                    break;
                }
                o.Password = Value(name);
                break;
            case "password-stdin":
                o.PasswordStdin = true;
                break;
            case "volume":
                o.VolumeBytes = ParseVolume(Value(name));
                break;
            case "solid":
                o.Solid = inline == null || ParseOnOff(inline, name);
                break;
            case "no-solid":
                o.Solid = false;
                break;
            case "mhe":
                o.EncryptHeaders = inline == null || ParseOnOff(inline, name);
                break;
            case "method":
                o.Method = Value(name);
                break;
            case "threads":
                o.Threads = ParseInt(Value(name), name, 0, 1024);
                break;
            case "include":
                o.Includes.Add(CleanPattern(Value(name)));
                break;
            case "exclude":
                o.Excludes.Add(CleanPattern(Value(name)));
                break;
            case "overwrite":
                o.Overwrite = ParseOverwrite(Value(name));
                break;
            case "yes":
                o.AssumeYes = true;
                break;
            case "progress":
                o.ShowProgress = true;
                break;
            case "no-progress":
                o.ShowProgress = false;
                break;
            case "cwd":
                o.Cwd = Value(name);
                break;
            case "quiet":
                o.Quiet = true;
                break;
            case "verbose":
                o.Verbose = true;
                break;
            case "json":
                o.Json = true;
                break;
            case "help":
                o.Help = true;
                break;
            case "to":
                o.To = Value(name);
                break;
            case "output":
                o.Output = Value(name);
                break;
            default:
                throw new ParseException($"未知选项：--{name}");
        }

        i = pos;
    }

    private static void ParseShort(CliOptions o, string token, string[] args, ref int i)
    {
        var body = token.Substring(1);
        if (body.Length == 0) throw new ParseException("无法识别的选项“-”");

        // 常见误写：单横线长选项，直接给出提示而不是被当成粘连参数。
        if (SingleDashLongNames.Contains(body, StringComparer.OrdinalIgnoreCase) || body.StartsWith("password", StringComparison.OrdinalIgnoreCase))
            throw new ParseException($"长选项请使用双横线：--{body}");

        // -yq 这类纯布尔短开关允许合并。
        if (body.Length > 1 && body.All(c => c is 'y' or 'q' or 'h'))
        {
            foreach (var c in body)
            {
                if (c == 'y') o.AssumeYes = true;
                else if (c == 'q') o.Quiet = true;
                else o.Help = true;
            }
            return;
        }

        if (body == "y") { o.AssumeYes = true; return; }
        if (body == "q") { o.Quiet = true; return; }
        if (body is "h" or "?") { o.Help = true; return; }

        if (body.StartsWith("o", StringComparison.Ordinal))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0) throw new ParseException("选项 -o 需要紧贴目录，例如 -o.\\输出");
            o.Output = v;
            return;
        }

        if (body.StartsWith("t", StringComparison.Ordinal) && !body.StartsWith("threads", StringComparison.OrdinalIgnoreCase))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length && KnownFormats.Contains(args[i + 1], StringComparer.OrdinalIgnoreCase))
                    v = args[++i];
                else
                    throw new ParseException("选项 -t 需要格式名，例如 -t7z");
            }
            o.Format = v;
            return;
        }

        if (body.StartsWith("mx", StringComparison.Ordinal))
        {
            var v = body.Substring(2);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -mx 需要 0-9 的等级");
            }
            o.Level = ParseLevel(v);
            return;
        }

        if (body.StartsWith("mmt", StringComparison.Ordinal))
        {
            var v = body.Substring(3);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -mmt 需要线程数");
            }
            o.Threads = ParseInt(v, "mmt", 0, 1024);
            return;
        }

        if (body.StartsWith("mm", StringComparison.Ordinal))
        {
            var v = body.Substring(2);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -mm 需要算法名");
            }
            o.Method = v;
            return;
        }

        if (body.StartsWith("m0", StringComparison.Ordinal))
        {
            var v = body.Substring(2);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0) throw new ParseException("选项 -m0 需要算法名");
            o.Method = v;
            return;
        }

        if (body.StartsWith("mhe", StringComparison.Ordinal))
        {
            var v = body.Substring(3);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            o.EncryptHeaders = v.Length == 0 || ParseOnOff(v, "mhe");
            return;
        }

        if (body.StartsWith("p", StringComparison.Ordinal))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                o.PasswordPrompt = true;
            }
            else
            {
                o.Password = v;
            }
            return;
        }

        if (body.StartsWith("v", StringComparison.Ordinal))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -v 需要分卷大小，例如 -v10m");
            }
            o.VolumeBytes = ParseVolume(v);
            return;
        }

        if (body.StartsWith("i", StringComparison.Ordinal))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -i 需要一个通配符");
            }
            o.Includes.Add(CleanPattern(v));
            return;
        }

        if (body.StartsWith("x", StringComparison.Ordinal))
        {
            var v = body.Substring(1);
            if (v.StartsWith("=", StringComparison.Ordinal)) v = v.Substring(1);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -x 需要一个通配符");
            }
            o.Excludes.Add(CleanPattern(v));
            return;
        }

        if (body.StartsWith("ao", StringComparison.Ordinal))
        {
            var v = body.Substring(2);
            if (v.Length == 0)
            {
                if (i + 1 < args.Length) v = args[++i];
                else throw new ParseException("选项 -ao 需要 a/s/u");
            }
            o.Overwrite = ParseOverwrite(v);
            return;
        }

        // 其余形如 7z 开关的参数原样透传给引擎（如 -r、-bd、-sccUTF-8）。
        o.PassThrough.Add(token);
    }

    private static int ParseLevel(string value)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) || level < 0 || level > 9)
            throw new ParseException($"压缩等级必须是 0-9：{value}");
        return level;
    }

    private static int ParseInt(string value, string option, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
            throw new ParseException($"选项 -{option} 的值必须是 {min}-{max} 的整数：{value}");
        return n;
    }

    private static bool ParseOnOff(string value, string option) => value.ToLowerInvariant() switch
    {
        "on" or "true" or "yes" or "1" => true,
        "off" or "false" or "no" or "0" => false,
        _ => throw new ParseException($"选项 --{option} 只接受 on/off：{value}")
    };

    private static OverwriteMode ParseOverwrite(string value) => value.ToLowerInvariant() switch
    {
        "a" or "o" or "overwrite" or "覆盖" => OverwriteMode.Overwrite,
        "s" or "skip" or "跳过" => OverwriteMode.Skip,
        "u" or "rename" or "改名" => OverwriteMode.Rename,
        _ => throw new ParseException($"--overwrite 只接受 a(覆盖) / s(跳过) / u(改名)：{value}")
    };

    private static string CleanPattern(string value) => value.TrimStart('!');

    internal static long ParseVolume(string value)
    {
        var s = value.Trim().ToLowerInvariant();
        if (s.Length == 0) throw new ParseException("分卷大小不能为空");

        long multiplier = 1;
        if (s.EndsWith("kb", StringComparison.Ordinal)) { multiplier = 1024; s = s.Substring(0, s.Length - 2); }
        else if (s.EndsWith("mb", StringComparison.Ordinal)) { multiplier = 1024 * 1024; s = s.Substring(0, s.Length - 2); }
        else if (s.EndsWith("gb", StringComparison.Ordinal)) { multiplier = 1024 * 1024 * 1024; s = s.Substring(0, s.Length - 2); }
        else if (s.EndsWith("k", StringComparison.Ordinal)) { multiplier = 1024; s = s.Substring(0, s.Length - 1); }
        else if (s.EndsWith("m", StringComparison.Ordinal)) { multiplier = 1024 * 1024; s = s.Substring(0, s.Length - 1); }
        else if (s.EndsWith("g", StringComparison.Ordinal)) { multiplier = 1024 * 1024 * 1024; s = s.Substring(0, s.Length - 1); }
        else if (s.EndsWith("b", StringComparison.Ordinal)) { s = s.Substring(0, s.Length - 1); }

        if (!decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) || number <= 0)
            throw new ParseException($"无法识别的分卷大小：{value}（示例：1m、10m、1g）");

        var bytes = (long)(number * multiplier);
        if (bytes <= 0) throw new ParseException($"分卷大小必须大于 0：{value}");
        return bytes;
    }
}
