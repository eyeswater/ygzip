using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using YGZip.Core;

namespace YGZip.Pro
{
    internal sealed class ProSettings
    {
        public string Theme { get; set; } = "浅色";
        public string DefaultFormat { get; set; } = "zip";  // 默认用内置引擎能压的格式，首启不依赖 7-Zip
        public bool RememberWindow { get; set; } = true;

        /// <summary>首次启动的三步引导看过（勾了「不再显示」）以后不再自动弹出。</summary>
        public bool GuideDismissed { get; set; }
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public double Width { get; set; } = 1100;
        public double Height { get; set; } = 720;
        public List<string> Recent { get; set; } = new List<string>();

        /// <summary>上一次把压缩包存到哪个目录。下次「新建压缩包」直接从这里开始，省得每次重新点。</summary>
        public string LastOutputDir { get; set; } = "";

        private static readonly string Path = AppPaths.ConfigFile("pro.json");

        public static ProSettings Load()
        {
            try { if (File.Exists(Path)) return JsonSerializer.Deserialize<ProSettings>(File.ReadAllText(Path)) ?? new ProSettings(); }
            catch { }
            return new ProSettings();
        }

        public void Save()
        {
            try { File.WriteAllText(Path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }
}
