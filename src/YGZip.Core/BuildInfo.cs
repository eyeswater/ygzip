namespace YGZip.Core;

/// <summary>
/// 版本号的唯一来源。
///
/// 以前 Cli/Shell/Setup 各自写了一个 const "1.0.0"，升到 1.1.0 时漏改，
/// 结果 exe 属性显示 1.1.0、程序自己打印 1.0.0。现在统一从本程序集的
/// AssemblyVersion 读，只改各 csproj 的 &lt;Version&gt; 即可。
/// </summary>
public static class BuildInfo
{
    public static string Version { get; } =
        (typeof(BuildInfo).Assembly.GetName().Version ?? new System.Version(0, 0, 0)).ToString(3);
}
