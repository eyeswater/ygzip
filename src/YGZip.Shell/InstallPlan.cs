using Microsoft.Win32;

namespace YGZip.Shell;

/// <summary>一条要写入的注册表值。</summary>
internal readonly record struct RegValue(string Name, object Data, RegistryValueKind Kind)
{
    public static RegValue Str(string name, string data) => new(name, data, RegistryValueKind.String);
    public static RegValue Dword(string name, int data) => new(name, data, RegistryValueKind.DWord);

    /// <summary>默认值（键的 (Default) 项）显示成 "(默认)"。</summary>
    public string DisplayName => Name.Length == 0 ? "(默认)" : Name;

    public string DisplayData => Data switch
    {
        string s => s.Length == 0 ? "\"\"" : s,
        _ => Data.ToString() ?? "",
    };
}

/// <summary>一个要创建/覆盖的注册表键（含其值），Path 相对 HKCU。</summary>
internal sealed class RegKeySpec
{
    public RegKeySpec(string path, string purpose)
    {
        Path = path;
        Purpose = purpose;
    }

    public string Path { get; }
    public string Purpose { get; }

    public List<RegValue> Values { get; } = new();

    public int Depth => Path.Count(c => c == '\\');

    public bool IsCommandKey => Path.EndsWith(@"\command", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 右键菜单注册表布局。全部写在 HKCU\Software\Classes 下，不碰 HKLM，不需要管理员权限。
///
/// 经典动词（轨道一）：
///   HKCU\Software\Classes\*\shell\YGZip                                所有文件（含多选）
///   HKCU\Software\Classes\Directory\shell\YGZip                        文件夹
///   HKCU\Software\Classes\Directory\Background\shell\YGZip             文件夹空白处
///   HKCU\Software\Classes\SystemFileAssociations\&lt;ext&gt;\shell\YGZip    压缩包（按扩展名区分动词）
/// 每个级联父项都用 SubCommands=""（空字符串）+ 子键 shell\&lt;id&gt; 组成子菜单。
/// </summary>
internal sealed class InstallPlan
{
    public const string ClassesRoot = @"Software\Classes";
    public const string MetaPath = @"Software\YGZip\Shell";
    public const string MarkerName = "YGZipShell";
    public const string MarkerValue = "1";

    /// <summary>压缩包扩展名：这些类型额外获得「解压到当前目录 / 解压到同名文件夹」。</summary>
    public static readonly string[] ArchiveExtensions =
    {
        ".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".wim",
        ".tar.gz", ".tar.bz2", ".tar.xz", ".001",
    };

    /// <summary>
    /// 用于 *\shell\YGZip 的 AppliesTo 排除列表：复合扩展名（.tar.gz）在 AQS 的
    /// System.FileExtension 里只会匹配最后一段（.gz），所以这里只列单段扩展名。
    /// </summary>
    private static readonly string[] SimpleArchiveExtensions =
    {
        ".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".wim", ".001",
    };

    private readonly string _cli;
    private readonly string? _gui;
    private readonly bool _appliesTo;
    private readonly bool _eachVerb;
    private readonly string? _logArg;
    private readonly string? _logPath;

    public InstallPlan(string cliPath, string? guiPath, bool appliesTo, bool eachVerb,
                       string? logArg = null, string? logPath = null)
    {
        _cli = cliPath;
        _gui = string.IsNullOrWhiteSpace(guiPath) ? null : guiPath;
        _appliesTo = appliesTo;
        _eachVerb = eachVerb;
        _logArg = string.IsNullOrWhiteSpace(logArg) ? null : logArg;
        _logPath = string.IsNullOrWhiteSpace(logPath) ? null : logPath;
    }

    public List<RegKeySpec> Keys { get; } = new();

    /// <summary>备份根：这些键（含子树）在被覆盖前会用 reg export 导出。</summary>
    public List<string> Roots { get; } = new();

    public string IconValue => $"\"{_cli}\",0";

    /// <summary>
    /// 可选：把日志开关追加到每条命令行。cli 明确支持 --log 之前默认不开，
    /// 以免给它传不认识的开关（契约里没有 --log）。
    /// </summary>
    private string WithLog(string command) =>
        _logArg != null && _logPath != null ? command + $" {_logArg} \"{_logPath}\"" : command;

    /// <summary>AppliesTo：把压缩包扩展名从 * 级联里排除，避免和 SystemFileAssociations 级联重复。</summary>
    public static string AppliesToQuery() =>
        string.Join(" AND ", SimpleArchiveExtensions.Select(e => $"NOT System.FileExtension:=\"{e}\""));

    public void Build()
    {
        BuildStar();
        BuildEachFileVerb();
        BuildDirectory();
        BuildBackground();
        BuildArchiveExtensions();
    }

    // ── 文件（所有类型）─────────────────────────────────────────────────────────
    private void BuildStar()
    {
        string parent = $@"{ClassesRoot}\*\shell\YGZip";
        Roots.Add(parent);

        var parentKey = Add(parent, "所有文件（含多选）的 YGZip 级联父项");
        parentKey.Values.Add(RegValue.Str("MUIVerb", "YGZip"));
        parentKey.Values.Add(RegValue.Str("Icon", IconValue));
        parentKey.Values.Add(RegValue.Str("MultiSelectModel", "Player"));
        parentKey.Values.Add(RegValue.Str("SubCommands", "")); // 空字符串 = 级联父项
        parentKey.Values.Add(RegValue.Str(MarkerName, MarkerValue));
        if (_appliesTo) parentKey.Values.Add(RegValue.Str("AppliesTo", AppliesToQuery()));

        AddVerb(parent, "01compress", "压缩到当前目录（<名字>.7z）",
            WithLog(Cmd(_cli, "shell-compress", "\"%1\"")),
            "文件：在同目录生成 <名字>.7z（重名由 ygz 自动改名）");
        AddVerb(parent, "02addto", "添加到压缩包…",
            WithLog(AddToCommand("\"%1\"")),
            "文件：追加进已存在的压缩包 / 打开选择框");
    }

    // ── 多选逐个压缩（MultiSelectModel=Document：每个文件各调一次）────────────────
    private void BuildEachFileVerb()
    {
        if (!_eachVerb) return;

        string path = $@"{ClassesRoot}\*\shell\YGZipEachFile";
        Roots.Add(path);

        var key = Add(path, "多选时逐个压缩：Explorer 对每个选中文件各调用一次（Document 模式）");
        key.Values.Add(RegValue.Str("MUIVerb", "YGZip 逐个压缩"));
        key.Values.Add(RegValue.Str("Icon", IconValue));
        key.Values.Add(RegValue.Str("MultiSelectModel", "Document"));
        key.Values.Add(RegValue.Str(MarkerName, MarkerValue));
        if (_appliesTo) key.Values.Add(RegValue.Str("AppliesTo", AppliesToQuery()));

        var cmd = Add($@"{path}\command", "逐个压缩：每个文件一次 shell-compress");
        cmd.Values.Add(RegValue.Str("", WithLog(Cmd(_cli, "shell-compress", "\"%1\""))));
    }

    // ── 文件夹 ────────────────────────────────────────────────────────────────
    private void BuildDirectory()
    {
        string parent = $@"{ClassesRoot}\Directory\shell\YGZip";
        Roots.Add(parent);

        var key = Add(parent, "文件夹（含多选）的 YGZip 级联父项");
        key.Values.Add(RegValue.Str("MUIVerb", "YGZip"));
        key.Values.Add(RegValue.Str("Icon", IconValue));
        key.Values.Add(RegValue.Str("MultiSelectModel", "Player"));
        key.Values.Add(RegValue.Str("SubCommands", ""));
        key.Values.Add(RegValue.Str(MarkerName, MarkerValue));

        // 「压缩到当前目录」与「压缩到 <名字>.7z」对文件夹是同一动作（包落在文件夹同级），
        // 合并成一个动词，标签同时给出两种说法，避免菜单里出现两条一模一样的项。
        AddVerb(parent, "01compress", "压缩到当前目录（<名字>.7z）",
            WithLog(Cmd(_cli, "shell-compress", "\"%1\"")),
            "文件夹：在文件夹同级生成 <名字>.7z");
        AddVerb(parent, "02addto", "添加到压缩包…",
            WithLog(AddToCommand("\"%1\"")),
            "文件夹：把整个文件夹追加进已有压缩包");
    }

    // ── 文件夹空白处 ───────────────────────────────────────────────────────────
    private void BuildBackground()
    {
        string path = $@"{ClassesRoot}\Directory\Background\shell\YGZip";
        Roots.Add(path);

        // 只有一条动作，不做级联（少一次点击）；%V = 当前所在目录。
        var key = Add(path, "文件夹空白处：压缩当前所在文件夹（%V）");
        key.Values.Add(RegValue.Str("MUIVerb", "压缩当前文件夹（<名字>.7z）"));
        key.Values.Add(RegValue.Str("Icon", IconValue));
        key.Values.Add(RegValue.Str("MultiSelectModel", "Single"));
        key.Values.Add(RegValue.Dword("CommandFlags", 0));
        key.Values.Add(RegValue.Str(MarkerName, MarkerValue));

        var cmd = Add($@"{path}\command", "空白处：%V 展开为当前目录路径");
        cmd.Values.Add(RegValue.Str("", WithLog(Cmd(_cli, "shell-compress", "\"%V\""))));
    }

    // ── 压缩包扩展名（解压动词只出现在这里）──────────────────────────────────────
    private void BuildArchiveExtensions()
    {
        foreach (string ext in ArchiveExtensions)
        {
            string parent = $@"{ClassesRoot}\SystemFileAssociations\{ext}\shell\YGZip";
            Roots.Add(parent);

            var key = Add(parent, $"压缩包 {ext}：YGZip 级联父项（含解压动词）");
            key.Values.Add(RegValue.Str("MUIVerb", "YGZip"));
            key.Values.Add(RegValue.Str("Icon", IconValue));
            key.Values.Add(RegValue.Str("MultiSelectModel", "Player"));
            key.Values.Add(RegValue.Str("SubCommands", ""));
            key.Values.Add(RegValue.Str(MarkerName, MarkerValue));

            AddVerb(parent, "01extract", "解压到当前目录",
                ExtractCommand("shell-extract-here", "--shell-extract-here", "\"%1\""),
                $"压缩包 {ext}：解压到压缩包所在目录");
            AddVerb(parent, "02extractfolder", "解压到同名文件夹",
                ExtractCommand("shell-extract-to-folder", "--shell-extract-to-folder", "\"%1\""),
                $"压缩包 {ext}：解压到与压缩包同名的文件夹");
            AddVerb(parent, "03addto", "添加到压缩包…",
                WithLog(AddToCommand("\"%1\"")),
                $"压缩包 {ext}：把选中的文件追加进该压缩包");
        }
    }

    // ── 工具方法 ──────────────────────────────────────────────────────────────
    private RegKeySpec Add(string path, string purpose)
    {
        var spec = new RegKeySpec(path, purpose);
        Keys.Add(spec);
        return spec;
    }

    private void AddVerb(string parentPath, string id, string label, string command, string purpose)
    {
        string path = $@"{parentPath}\shell\{id}";
        var verb = Add(path, purpose);
        verb.Values.Add(RegValue.Str("MUIVerb", label));
        verb.Values.Add(RegValue.Dword("CommandFlags", 0)); // 0 = 普通（不加粗、不需要 Shift）

        var cmd = Add($@"{path}\command", purpose + " · 命令行");
        cmd.Values.Add(RegValue.Str("", command));
    }

    /// <summary>"C:\...\ygz.exe" &lt;verb&gt; "&lt;placeholder&gt;"</summary>
    private static string Cmd(string exe, string verb, string placeholder) =>
        $"\"{exe}\" {verb} {placeholder}";

    /// <summary>「添加到压缩包…」：优先用 GUI；没有 GUI 时退回 cli 的 gui-add 子命令。</summary>
    private string AddToCommand(string placeholder) =>
        _gui != null ? Cmd(_gui, "-a", placeholder) : Cmd(_cli, "gui-add", placeholder);

    /// <summary>安装的默认界面是不是专业版（ygz-pro.exe / YGZip.Pro.exe）。</summary>
    private bool GuiIsPro =>
        _gui != null &&
        Path.GetFileNameWithoutExtension(_gui).IndexOf("pro", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// 右键「解压到当前目录 / 同名文件夹」的命令行。
    ///
    /// 用界面版（Pro）来接：不闪控制台黑框；目标位置有同名文件时由 Pro 弹
    /// ConflictDialog 让用户选覆盖 / 保留两者 / 跳过 / 取消。
    /// 界面不是 Pro（Std / Lite / 没装）时退回命令行：
    /// 1.3.1 起命令行会自己藏起控制台窗口，并在撞名时弹 Win32 询问框。
    /// </summary>
    private string ExtractCommand(string cliVerb, string proFlag, string placeholder) =>
        GuiIsPro ? Cmd(_gui!, proFlag, placeholder) : WithLog(Cmd(_cli, cliVerb, placeholder));

    /// <summary>把所有 command 键的命令行取出来（含 %1 / %V 原样）。</summary>
    public IEnumerable<(string KeyPath, string Command)> Commands()
    {
        foreach (var spec in Keys.Where(k => k.IsCommandKey))
        {
            var v = spec.Values.FirstOrDefault(v => v.Name.Length == 0);
            if (v.Data is string s) yield return (spec.Path, s);
        }
    }
}
