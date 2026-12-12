namespace YGZip.Cli;

/// <summary>中文帮助与版本信息。</summary>
internal static class HelpText
{
    public static readonly string Version = YGZip.Core.BuildInfo.Version;

    public static void Print()
    {
        Console.Out.WriteLine($$"""
YGZip 命令行 (ygz) {{Version}}

用法:
  ygz <命令> [选项] <参数...>

7-Zip 风格:
  a <archive> <src...>          压缩或追加到压缩包
  x <archive> [-o<dir>]         解压并保留目录结构
  e <archive> [-o<dir>]         解压到单层目录（不保留路径）
  l <archive>                   列出条目
  t <archive>                   完整性测试
  d <archive> <条目...>         从压缩包删除条目

人类友好风格:
  compress <src...> -o out.7z   压缩（-o 可省略，自动推断路径）
  extract <archive> --to <dir>  解压（省略 --to 时解到同名文件夹）
  list <archive> [--json]       列表；--json 输出机器可读结果
  test <archive>                完整性测试
  info                          显示引擎（内置/7z）与支持格式

Shell 右键辅助（静默执行）:
  shell-compress <路径...>              同目录生成 <名字>.7z（重名自动改名）
  shell-extract-here <archive>          解压到压缩包所在目录（跳过已有）
  shell-extract-to-folder <archive>     解压到同名文件夹
  shell-add-to <archive> <路径...>      追加文件到已存在的压缩包
  shell-extract-multi <archive...>      多个压缩包各自解到同名文件夹

常用选项:
  -t, --format <格式>                  目标格式：
                                    内置无需7z: zip tar tgz gz br deflate rgc mbit
                                    需7z后端:  7z bz2 xz tbz2 txz wim rar(仅解)
  -mx, --level <0-9>                    压缩等级（默认 5）
  -p, --password <口令>                 口令；--password-stdin 从标准输入读取
  -v, --volume <1m|10m|1g>              分卷大小
  --solid / --no-solid                  固实压缩（仅 7z）
  --mhe                                 加密 7z 文件名（配合口令）
  --method <名称>                       算法（7z: LZMA2；zip: Deflate；
                                    rgc: 递归分组编码；mbit: MinBit 4.0.1 上下文混合）
  --threads <n>                         线程数，0=自动
  -i, --include <通配符>                仅包含（可重复）
  -x, --exclude <通配符>                排除（可重复）
  --overwrite <a|s|u>                   覆盖 / 跳过 / 自动改名
  -y, --yes                             不再询问
  --progress / --no-progress            强制开启 / 关闭进度
  --cwd <目录>                          执行前切换工作目录
  -q, --quiet                           安静模式
  --verbose                             失败时打印 7z 原始输出
  --json                                机器可读输出（进度为 NDJSON）
  --                                    其后全部视为文件名

退出码:
  0 成功 | 1 警告 | 2 错误 | 7 命令行错误 | 8 内存不足 | 255 用户中断

示例:
  ygz a 备份.7z .\文档 -mx9
  ygz x 备份.7z -o.\还原
  ygz compress .\照片 -o 照片.zip -t zip -mx7
  ygz list 照片.zip --json
  ygz test 照片.zip
""");
    }

    public static void PrintShortUsage()
    {
        Console.Error.WriteLine("用法: ygz <命令> [选项] <参数...>（运行 ygz --help 查看完整帮助）");
    }
}
