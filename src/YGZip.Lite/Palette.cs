using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace YGZip.Lite
{
    /// <summary>读取 assets/palette.json（编译期内嵌，构建时唯一色板来源），缺失时用同值兜底。</summary>
    internal static class Palette
    {
        private const string ResourceName = "YGZip.Lite.palette.json";

        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["primary"] = "#2A5FE8",
            ["primaryPressed"] = "#1F4BC4",
            ["accent"] = "#5AC8FA",
            ["bg"] = "#F7F8FA",
            ["surface"] = "#FFFFFF",
            ["text"] = "#1B1F24",
            ["muted"] = "#6B7280",
            ["disabled"] = "#B4BAC4",
            ["border"] = "#E5E7EB",
            ["danger"] = "#CE3238",
            ["success"] = "#1F7F55",
            ["mutedDark"] = "#9AA4B2"
        };

        private static readonly Dictionary<string, string> Values = Load();

        private static Dictionary<string, string> Load()
        {
            var map = new Dictionary<string, string>(Defaults, StringComparer.OrdinalIgnoreCase);
            try
            {
                using var stream = typeof(Palette).Assembly.GetManifestResourceStream(ResourceName);
                if (stream == null) return map;

                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;

                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) continue;
                    var value = property.Value.GetString();
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    map[property.Name] = value!;
                }
            }
            catch (Exception)
            {
                // 内嵌资源损坏时继续使用兜底色板
            }

            return map;
        }

        public static string Hex(string key) => Values.TryGetValue(key, out var value) ? value : "#000000";

        public static System.Drawing.Color Get(string key)
        {
            try
            {
                return System.Drawing.ColorTranslator.FromHtml(Hex(key));
            }
            catch (Exception)
            {
                return System.Drawing.Color.Black;
            }
        }
    }
}
