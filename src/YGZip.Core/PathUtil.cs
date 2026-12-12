using System;
using System.IO;

namespace YGZip.Core
{
    /// <summary>路径工具：长路径前缀、安全解压校验、同名去重。</summary>
    public static class PathUtil
    {
        /// <summary>给绝对路径加 \\?\ 前缀以突破 260 字符限制（已是前缀则原样返回）。</summary>
        public static string WithLongPathPrefix(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\.\", StringComparison.Ordinal)) return path;
            if (path.Length < 2) return path;

            var full = Path.GetFullPath(path);
            // UNC 路径（\\server\share\...）不能直接拼 \\?\，正确写法是 \\?\UNC\server\share\...
            // 老代码拼出来是 \\?\\\server\...，是个非法路径，7z 一碰就报 "文件名语法错误"。
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
                return @"\\?\UNC\" + full.Substring(2);
            return @"\\?\" + full;
        }

        /// <summary>判断 child 是否位于 root 之下（防 Zip Slip 目录穿越）。</summary>
        public static bool IsInside(string root, string child)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(child)) return false;

            string Full(string p)
            {
                var s = p.Replace('/', '\\');
                if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) s = @"\\" + s.Substring(8);
                else if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
                return Path.GetFullPath(s).TrimEnd('\\');
            }

            var r = Full(root);
            var c = Full(child);
            if (string.Equals(r, c, StringComparison.OrdinalIgnoreCase)) return true;
            return c.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>计算不改写已有文件的目标路径（自动追加 (1)、(2)...）。</summary>
        public static string UniquePath(string desiredPath)
        {
            if (string.IsNullOrWhiteSpace(desiredPath)) return desiredPath;
            if (!File.Exists(desiredPath) && !Directory.Exists(desiredPath)) return desiredPath;

            var dir = Path.GetDirectoryName(desiredPath) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(desiredPath);
            var ext = Path.GetExtension(desiredPath);

            for (var i = 1; i < 10000; i++)
            {
                var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }

            return desiredPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>确保目录存在（自动识别长路径）。</summary>
        public static string EnsureDirectory(string path)
        {
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) Directory.CreateDirectory(WithLongPathPrefix(full));
            return full;
        }

        /// <summary>规范化用户输入的源路径（去掉首尾引号、展开环境变量、转为绝对路径）。</summary>
        public static string NormalizeSource(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (p.EndsWith("*", StringComparison.Ordinal))
            {
                var parent = Path.GetDirectoryName(p.TrimEnd('*')) ?? string.Empty;
                return string.IsNullOrEmpty(parent) ? p : Path.GetFullPath(parent) + "*";
            }
            return Path.GetFullPath(p);
        }
    }
}
