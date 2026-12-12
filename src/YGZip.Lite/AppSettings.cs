using System;
using System.IO;
using System.Text.Json;

namespace YGZip.Lite
{
    /// <summary>lite.json 持久化：上次目录、窗口位置、上次格式/等级、语言占位。</summary>
    internal sealed class AppSettings
    {
        public string LastDirectory { get; set; } = string.Empty;
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public int WindowX { get; set; }
        public int WindowY { get; set; }
        public bool Maximized { get; set; }
        public string LastFormat { get; set; } = "7z";
        public int LastLevel { get; set; } = 5;
        public string Language { get; set; } = "zh-CN";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        /// <summary>安装版在 %LOCALAPPDATA%\YGZip，便携版在 &lt;exe&gt;\config（由 Core.AppPaths 决定）。</summary>
        public static string FilePath => YGZip.Core.AppPaths.ConfigFile("lite.json");

        public static AppSettings Load()
        {
            try
            {
                var path = FilePath;
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded != null)
                    {
                        if (string.IsNullOrWhiteSpace(loaded.LastFormat)) loaded.LastFormat = "7z";
                        if (loaded.LastLevel < 0 || loaded.LastLevel > 9) loaded.LastLevel = 5;
                        return loaded;
                    }
                }
            }
            catch (Exception)
            {
                // 配置损坏时回退默认值，绝不因设置文件阻断启动。
            }

            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                var path = FilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
            }
            catch (Exception)
            {
                // 无权限或磁盘只读时静默失败，不影响使用。
            }
        }
    }

    /// <summary>命令行：ygz-lite.exe [archive] / -e archive / --demo=…（仅供截图与自检）。</summary>
    internal sealed class CommandLine
    {
        public string? ArchivePath { get; private set; }
        public bool ExtractOnly { get; private set; }
        public string? Demo { get; private set; }
        public string[] Raw { get; } = Array.Empty<string>();

        public static CommandLine Parse(string[] args)
        {
            var cli = new CommandLine();
            if (args == null || args.Length == 0) return cli;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i] ?? string.Empty;
                if (arg.Length == 0) continue;

                if (arg.Equals("-e", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--extract", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("/e", StringComparison.OrdinalIgnoreCase))
                {
                    cli.ExtractOnly = true;
                    continue;
                }

                if (arg.StartsWith("--demo", StringComparison.OrdinalIgnoreCase))
                {
                    var eq = arg.IndexOf('=');
                    if (eq >= 0) cli.Demo = arg.Substring(eq + 1);
                    else if (i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                        cli.Demo = args[++i];
                    else
                        cli.Demo = "empty";
                    continue;
                }

                if (arg.StartsWith("-", StringComparison.Ordinal) || arg.StartsWith("/", StringComparison.Ordinal))
                    continue;

                cli.ArchivePath ??= arg;
            }

            return cli;
        }
    }
}
