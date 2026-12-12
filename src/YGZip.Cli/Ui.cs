using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YGZip.Cli;

/// <summary>统一控制台输出：人类可读文本、stderr 错误、NDJSON 事件。</summary>
internal sealed class Ui
{
    internal static readonly object ConsoleGate = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool Quiet { get; }
    public bool Json { get; }
    public bool Verbose { get; }
    public bool Tty { get; }

    public Ui(CliOptions options)
    {
        Quiet = options.Quiet;
        Json = options.Json;
        Verbose = options.Verbose;
        Tty = !Console.IsOutputRedirected;
    }

    /// <summary>普通进度/状态信息（--quiet 或 --json 时静默）。</summary>
    public void Info(string message)
    {
        if (Quiet || Json) return;
        lock (ConsoleGate)
        {
            Console.Out.WriteLine(message);
            Console.Out.Flush();
        }
    }

    /// <summary>无条件打印的一行结果（shell 动词返回路径用）。</summary>
    public void Result(string message)
    {
        lock (ConsoleGate)
        {
            Console.Out.WriteLine(message);
            Console.Out.Flush();
        }
    }

    /// <summary>错误输出：一句中文到 stderr；7z 原始输出只在 --verbose 时打印。</summary>
    public void Error(string message, string? detail = null, int? exitCode = null)
    {
        lock (ConsoleGate)
        {
            Console.Error.WriteLine("ERROR: " + message);
            if (Verbose && !string.IsNullOrWhiteSpace(detail))
            {
                Console.Error.WriteLine("--- 7z 输出 ---");
                Console.Error.WriteLine(detail.TrimEnd());
                Console.Error.WriteLine("--- 结束 ---");
            }
            Console.Error.Flush();
        }

        if (Json)
        {
            var payload = JsonEvent("error");
            payload["message"] = message;
            if (exitCode.HasValue) payload["exitCode"] = exitCode.Value;
            if (Verbose && !string.IsNullOrWhiteSpace(detail)) payload["detail"] = detail;
            JsonLine(payload);
        }
    }

    public void JsonLine(IDictionary<string, object?> payload)
    {
        lock (ConsoleGate)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            Console.Out.Flush();
        }
    }

    public static Dictionary<string, object?> JsonEvent(string name) =>
        new(StringComparer.Ordinal) { ["event"] = name };

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        var kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("F1") + " KB";
        var mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("F1") + " MB";
        return (mb / 1024.0).ToString("F2") + " GB";
    }
}
