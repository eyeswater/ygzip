using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace YGZip.Core
{
    /// <summary>定位 7z 可执行文件：环境变量 → 程序目录 → Core 目录 → 系统安装 → PATH。</summary>
    public static class EngineLocator
    {
        private const string FileName = "7z.exe";

        /// <summary>7z.exe 的候选位置（去重后按优先级排序）。</summary>
        public static IEnumerable<string> Candidates()
        {
            var list = new List<string>();

            var env = Environment.GetEnvironmentVariable("YGZIP_7Z");
            if (!string.IsNullOrWhiteSpace(env))
            {
                list.Add(env.Trim('"'));
            }

            var baseDir = AppContext.BaseDirectory;
            list.Add(Path.Combine(baseDir, FileName));
            list.Add(Path.Combine(baseDir, "bin", FileName));
            list.Add(Path.Combine(baseDir, "7z", FileName));

            // 单文件发布时 Assembly.Location 返回空字符串（IL3000），
            // 拿它拼出来的候选路径全是相对当前工作目录的残缺路径。
            // AppContext.BaseDirectory 在单文件下指向 exe 所在目录，才是想要的。
            var coreDir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(coreDir))
            {
                list.Add(Path.Combine(coreDir, FileName));
                list.Add(Path.Combine(coreDir, "bin", FileName));
            }

            foreach (var pf in new[]
                     {
                         Environment.GetEnvironmentVariable("ProgramFiles"),
                         Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                         Environment.GetEnvironmentVariable("ProgramW6432")
                     })
            {
                if (string.IsNullOrWhiteSpace(pf)) continue;
                list.Add(Path.Combine(pf!, "7-Zip", FileName));
                list.Add(Path.Combine(pf!, "7-Zip-Zstandard", FileName));
            }

            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathVar.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
            {
                try { list.Add(Path.Combine(dir.Trim('"'), FileName)); }
                catch { /* 忽略非法 PATH 段 */ }
            }

            return list
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>返回第一个存在的 7z.exe；找不到返回 null。</summary>
        public static string? FindSevenZip()
        {
            foreach (var candidate in Candidates())
            {
                try
                {
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch { /* 忽略不可访问的路径 */ }
            }
            return null;
        }

        public static bool HasSevenZip => FindSevenZip() != null;
    }
}
