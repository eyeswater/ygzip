using System;
using System.IO;

namespace YGZip.Core
{
    /// <summary>
    /// 统一的路径决策：安装版把配置放 %LOCALAPPDATA%\YGZip，便携版放在程序旁边的 config 目录。
    /// 便携版判定：环境变量 YGZIP_PORTABLE=1，或程序目录下存在名为 ygzip.portable 的标记文件。
    /// </summary>
    public static class AppPaths
    {
        private const string MarkerFileName = "ygzip.portable";

        /// <summary>是否处于便携模式（每次访问重新判定，方便测试里改环境变量）。</summary>
        public static bool IsPortable
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("YGZIP_PORTABLE");
                if (!string.IsNullOrEmpty(env) && env != "0")
                    return true;
                try { return File.Exists(Path.Combine(BaseDirectory, MarkerFileName)); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>程序所在目录（便携版数据就落在它旁边）。</summary>
        public static string BaseDirectory
        {
            get
            {
                var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.IsNullOrEmpty(dir) ? Environment.CurrentDirectory : dir;
            }
        }

        /// <summary>配置与日志的根目录。</summary>
        public static string ConfigDirectory
        {
            get
            {
                if (IsPortable)
                    return Path.Combine(BaseDirectory, "config");

                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local))
                    local = Path.Combine(Path.GetTempPath(), "YGZip");
                return Path.Combine(local, "YGZip");
            }
        }

        /// <summary>日志目录（右键静默调用出错时写在这里）。</summary>
        public static string LogDirectory => Path.Combine(ConfigDirectory, "logs");

        /// <summary>取某个配置文件的全路径，并确保所在目录存在。</summary>
        public static string ConfigFile(string fileName)
        {
            var dir = ConfigDirectory;
            PathUtil.EnsureDirectory(dir);
            return Path.Combine(dir, fileName);
        }

        /// <summary>取某个日志文件的全路径，并确保所在目录存在。</summary>
        public static string LogFile(string fileName)
        {
            var dir = LogDirectory;
            PathUtil.EnsureDirectory(dir);
            return Path.Combine(dir, fileName);
        }
    }
}
