using System.Globalization;
using YGZip.Core;

namespace YGZip.Cli;

/// <summary>
/// 进度渲染：TTY 单行 \r 刷新；非 TTY 每 10% 打一行；--json 时输出 NDJSON 进度事件。
/// </summary>
internal sealed class ProgressRenderer : IProgress<ProgressInfo>
{
    private readonly Ui _ui;
    private readonly ProgressPhase _phase;
    private readonly long _totalBytes;
    private readonly DateTime _start = DateTime.UtcNow;

    private DateTime _lastTime = DateTime.UtcNow;
    private long _lastBytes;
    private double _rate;
    private int _lastBucket = -1;
    private int _lastPercent = -1;
    private DateTime _lastJson = DateTime.MinValue;
    private string _lastLine = string.Empty;
    private bool _completed;

    public ProgressRenderer(Ui ui, ProgressPhase phase, long totalBytes)
    {
        _ui = ui;
        _phase = phase;
        _totalBytes = totalBytes;
    }

    public void Report(ProgressInfo value)
    {
        if (_completed) return;

        var percent = Math.Clamp((int)Math.Round(value.Percent), 0, 100);
        var now = DateTime.UtcNow;
        var elapsedMs = (now - _start).TotalMilliseconds;

        long bytes = 0;
        if (_totalBytes > 0)
        {
            bytes = (long)(_totalBytes * (percent / 100.0));
            if (percent >= 100) bytes = _totalBytes;
        }
        else if (value.ProcessedBytes > 0)
        {
            bytes = value.ProcessedBytes;
        }

        var dt = (now - _lastTime).TotalSeconds;
        if (dt >= 0.15)
        {
            if (bytes > 0)
            {
                var instant = (bytes - _lastBytes) / dt;
                _rate = _rate <= 0 ? instant : _rate * 0.75 + instant * 0.25;
            }
            _lastBytes = bytes;
            _lastTime = now;
        }
        else if (bytes > 0)
        {
            _lastBytes = bytes;
        }

        var rateText = _rate > 0 ? _rate / (1024.0 * 1024.0) : 0;

        if (_ui.Json)
        {
            if (percent >= 100 || (now - _lastJson).TotalMilliseconds >= 250 && percent != _lastPercent)
            {
                _lastJson = now;
                _lastPercent = percent;
                var payload = Ui.JsonEvent("progress");
                payload["phase"] = _phase.ToString();
                payload["percent"] = percent;
                payload["file"] = value.CurrentFile;
                payload["bytes"] = bytes > 0 ? bytes : null;
                payload["total"] = _totalBytes > 0 ? _totalBytes : null;
                payload["mbps"] = rateText > 0 ? Math.Round(rateText, 2) : null;
                payload["elapsedMs"] = (long)elapsedMs;
                _ui.JsonLine(payload);
            }
            return;
        }

        if (_ui.Quiet) return;

        var file = value.CurrentFile ?? string.Empty;

        if (_ui.Tty)
        {
            var line = $"{percent,3}%  {FormatRate(rateText)}  {DisplayPhase()}  {Shorten(file, 72)}";
            lock (Ui.ConsoleGate)
            {
                var clear = _lastLine.Length > line.Length ? new string(' ', _lastLine.Length - line.Length) : string.Empty;
                Console.Out.Write('\r' + line + clear);
                Console.Out.Flush();
            }
            _lastLine = line;
            return;
        }

        // 重定向：只按 10% 步进打印，避免日志被进度行淹没。
        var bucket = percent / 10;
        if (bucket > _lastBucket && (bucket > 0 || percent == 0))
        {
            _lastBucket = bucket;
            lock (Ui.ConsoleGate)
            {
                Console.Out.WriteLine($"{percent}%  {DisplayPhase()}  {file}");
                Console.Out.Flush();
            }
        }
    }

    public void Complete()
    {
        if (_completed) return;
        _completed = true;

        if (_ui.Tty && !_ui.Json && !_ui.Quiet)
        {
            lock (Ui.ConsoleGate)
            {
                Console.Out.Write('\r' + new string(' ', Math.Max(0, _lastLine.Length)) + '\r');
                Console.Out.Flush();
            }
        }
    }

    private string DisplayPhase() => _phase switch
    {
        ProgressPhase.Compressing => "压缩",
        ProgressPhase.Extracting => "解压",
        ProgressPhase.Testing => "测试",
        ProgressPhase.Scanning => "扫描",
        ProgressPhase.Finalizing => "收尾",
        _ => "处理"
    };

    private static string FormatRate(double mbps) =>
        mbps > 0 ? mbps.ToString("F1", CultureInfo.InvariantCulture) + " MB/s" : "-- MB/s";

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        return "…" + text.Substring(text.Length - max + 1);
    }
}
