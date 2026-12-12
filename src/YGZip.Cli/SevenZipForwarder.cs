using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YGZip.Core;

namespace YGZip.Cli;

/// <summary>
/// 少量 7z 命令（e / d）在 Core 契约里没有对应能力，这里直接转发给 7z.exe。
/// 只在 CLI 侧使用，不修改内核。
/// </summary>
internal static class SevenZipForwarder
{
    private static readonly Regex PercentRegex = new(@"(\d{1,3})%", RegexOptions.Compiled);

    public sealed class Result
    {
        public int ExitCode { get; init; }
        public string Output { get; init; } = string.Empty;
    }

    public static async Task<Result> RunAsync(string exePath, IReadOnlyList<string> args, ProgressPhase phase,
        IProgress<ProgressInfo>? progress, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.CurrentDirectory
        };

        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        var output = new StringBuilder();

        process.Start();

        var stdoutTask = PumpAsync(process.StandardOutput, output, progress, phase, cancellationToken);
        var stderrTask = PumpAsync(process.StandardError, output, null, phase, cancellationToken);

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已退出
            }
            throw;
        }

        if (progress != null)
        {
            progress.Report(new ProgressInfo { Phase = phase, Percent = 100, Message = "完成" });
        }

        return new Result { ExitCode = process.ExitCode, Output = output.ToString() };
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink, IProgress<ProgressInfo>? progress,
        ProgressPhase phase, CancellationToken cancellationToken)
    {
        var chunk = new char[2048];
        var line = new StringBuilder(256);
        var previousWasCr = false;

        void FlushLine()
        {
            var text = line.ToString();
            line.Clear();
            sink.Append(text).Append('\n');
            if (text.Length > 0) Emit(text, progress, phase);
        }

        while (true)
        {
            var read = await reader.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;

            for (var i = 0; i < read; i++)
            {
                var c = chunk[i];
                if (c == '\r')
                {
                    FlushLine();
                    previousWasCr = true;
                    continue;
                }
                if (c == '\n')
                {
                    if (!previousWasCr) FlushLine();
                    previousWasCr = false;
                    continue;
                }
                previousWasCr = false;
                line.Append(c);
            }
        }

        if (line.Length > 0) FlushLine();
    }

    private static void Emit(string text, IProgress<ProgressInfo>? progress, ProgressPhase phase)
    {
        if (progress == null) return;

        var match = PercentRegex.Match(text);
        if (!match.Success) return;
        if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent)) return;

        var tail = text.Substring(match.Index + match.Length).Trim().TrimStart('-').Trim();
        var parts = tail.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);

        progress.Report(new ProgressInfo
        {
            Phase = phase,
            Percent = Math.Clamp(percent, 0, 100),
            CurrentFile = parts.Length > 1 ? parts[1].Trim() : null,
            Message = "处理中"
        });
    }
}
