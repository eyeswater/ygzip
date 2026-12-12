using System;
using System.Collections.Generic;
using System.IO;

namespace YGZip.Lite
{
    /// <summary>大小 / 时间 / 类型 的可读化格式。</summary>
    internal static class Human
    {
        private static readonly string[] Units = { "KB", "MB", "GB", "TB" };

        public static string Size(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes + " B";
            var value = (double)bytes;
            var unit = -1;
            do
            {
                value /= 1024d;
                unit++;
            }
            while (value >= 1024d && unit < Units.Length - 1);

            var pattern = value < 10d ? "0.00" : value < 100d ? "0.0" : "0";
            return value.ToString(pattern) + " " + Units[unit];
        }

        public static string Number(long value) => value.ToString("N0");

        public static string Time(DateTime? value) =>
            value.HasValue ? value.Value.ToString("yyyy-MM-dd HH:mm") : "—";

        public static string Elapsed(long milliseconds)
        {
            if (milliseconds < 1000) return milliseconds + " ms";
            var seconds = milliseconds / 1000d;
            if (seconds < 60d) return seconds.ToString("0.0") + " s";
            var minutes = (int)(seconds / 60);
            var rest = (int)(seconds % 60);
            return minutes + " 分 " + rest + " 秒";
        }

        private static readonly Dictionary<string, string> TypeMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "txt", "文本文档" }, { "md", "文本文档" }, { "log", "日志文件" }, { "csv", "表格数据" },
                { "json", "JSON 数据" }, { "xml", "XML 数据" }, { "yml", "配置文件" }, { "yaml", "配置文件" },
                { "ini", "配置文件" }, { "cfg", "配置文件" }, { "htm", "网页" }, { "html", "网页" },
                { "pdf", "PDF 文档" }, { "doc", "Word 文档" }, { "docx", "Word 文档" },
                { "xls", "Excel 表格" }, { "xlsx", "Excel 表格" }, { "ppt", "幻灯片" }, { "pptx", "幻灯片" },
                { "png", "PNG 图片" }, { "jpg", "JPEG 图片" }, { "jpeg", "JPEG 图片" }, { "gif", "GIF 图片" },
                { "bmp", "位图" }, { "webp", "WebP 图片" }, { "svg", "矢量图" }, { "ico", "图标" },
                { "mp3", "音频" }, { "wav", "音频" }, { "flac", "音频" }, { "mp4", "视频" },
                { "mkv", "视频" }, { "avi", "视频" }, { "mov", "视频" }, { "webm", "视频" },
                { "cs", "C# 源码" }, { "js", "JavaScript" }, { "ts", "TypeScript" }, { "py", "Python" },
                { "java", "Java 源码" }, { "c", "C 源码" }, { "cpp", "C++ 源码" }, { "h", "头文件" },
                { "go", "Go 源码" }, { "rs", "Rust 源码" }, { "sh", "脚本" }, { "ps1", "脚本" },
                { "exe", "可执行文件" }, { "dll", "动态库" }, { "msi", "安装包" },
                { "7z", "7z 压缩包" }, { "zip", "ZIP 压缩包" }, { "rar", "RAR 压缩包" },
                { "tar", "TAR 归档" }, { "gz", "GZIP 压缩" }, { "tgz", "TAR.GZ 压缩包" },
                { "bz2", "BZIP2 压缩" }, { "xz", "XZ 压缩" }, { "wim", "WIM 映像" }
            };

        public static string TypeLabel(bool isDirectory, string path)
        {
            if (isDirectory) return "文件夹";
            var ext = Path.GetExtension(path)?.TrimStart('.') ?? string.Empty;
            if (ext.Length == 0) return "文件";
            return TypeMap.TryGetValue(ext, out var label) ? label : ext.ToUpperInvariant() + " 文件";
        }

        public static FileKind KindOf(bool isDirectory, string path)
        {
            if (isDirectory) return FileKind.Folder;
            var ext = Path.GetExtension(path)?.TrimStart('.').ToLowerInvariant() ?? string.Empty;
            return ext switch
            {
                "7z" or "zip" or "rar" or "tar" or "gz" or "tgz" or "bz2" or "xz" or "wim" or "cab"
                    or "iso" or "001" or "jar" or "apk" => FileKind.Archive,
                "png" or "jpg" or "jpeg" or "gif" or "bmp" or "webp" or "svg" or "ico" or "tif"
                    or "tiff" or "psd" => FileKind.Image,
                "mp3" or "wav" or "flac" or "ogg" or "m4a" or "mp4" or "mkv" or "avi" or "mov"
                    or "webm" or "wmv" => FileKind.Media,
                "cs" or "js" or "ts" or "py" or "java" or "c" or "cpp" or "h" or "hpp" or "go"
                    or "rs" or "rb" or "php" or "sh" or "ps1" or "css" or "scss" or "vue" or "json"
                    or "xml" or "yml" or "yaml" or "html" or "htm" => FileKind.Code,
                "txt" or "md" or "log" or "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt"
                    or "pptx" or "csv" or "ini" or "cfg" or "rtf" => FileKind.Document,
                _ => FileKind.Generic
            };
        }
    }

    internal enum FileKind
    {
        Folder,
        Archive,
        Image,
        Media,
        Code,
        Document,
        Generic
    }
}
