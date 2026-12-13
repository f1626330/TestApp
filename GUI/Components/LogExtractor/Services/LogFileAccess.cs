using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace LogExtractor.Services;

/// <summary>进度信息（阶段 / 百分比 / 明细）。</summary>
public sealed class OperationProgress
{
    public string Phase { get; init; } = string.Empty;

    public double Percent { get; init; }

    public string Detail { get; init; } = string.Empty;
}

/// <summary>日志文件元信息。构建边界索引时会补齐 LineCount / LastTimestamp。</summary>
public sealed class LogFileMeta
{
    public string Path { get; init; } = string.Empty;

    public long Length { get; init; }

    /// <summary>文件首条带时间戳日志的时间。</summary>
    public DateTime? FirstTimestamp { get; set; }

    /// <summary>文件最后一条带时间戳日志的时间。</summary>
    public DateTime? LastTimestamp { get; set; }

    /// <summary>文件物理行数。</summary>
    public int LineCount { get; set; }

    /// <summary>在全局时间顺序中的序号，0 起。</summary>
    public int FileOrder { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>日志文件定位与流式读取。</summary>
public static class LogFileAccess
{
    /// <summary>
    /// 递归枚举 bfi*.log（含 bfi.log、bfi-xxx.0.log 轮转文件与备份子目录），按路径排序。
    /// 枚举统一走 <see cref="LogScanScope"/>，自动跳过工具自身产物（*_故障日志_* 目录、输出根目录子树、索引文件）。
    /// </summary>
    public static List<string> EnumerateLogFiles(string rootDirectory, string? outputRootDirectory = null)
        => LogScanScope.Build(rootDirectory, outputRootDirectory).LogFiles;

    /// <summary>
    /// 流式逐行读取（支持数百 MB 文件与超长行），以共享读写方式打开，避免与正在写日志的进程冲突。
    /// onPosition 用于上报文件内已读字节数。
    /// </summary>
    public static async IAsyncEnumerable<(int LineNumber, string Text)> ReadLinesAsync(
        string path,
        Action<long>? onPosition,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            1 << 20,
            FileOptions.SequentialScan | FileOptions.Asynchronous);

        using (stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);
            int lineNumber = 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();

                string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line == null)
                {
                    break;
                }

                lineNumber++;
                if (onPosition != null && lineNumber % 512 == 0)
                {
                    onPosition(stream.Position);
                }

                yield return (lineNumber, line);
            }

            onPosition?.Invoke(stream.Length);
        }
    }

    /// <summary>读取文件首条带时间戳的日志行时间（最多探测 5000 行）。</summary>
    public static async Task<DateTime?> TryReadFirstTimestampAsync(string path, CancellationToken token)
    {
        try
        {
            int seen = 0;
            await foreach ((int _, string text) in ReadLinesAsync(path, null, token).ConfigureAwait(false))
            {
                if (LogLineParser.TryParseTimestamp(text, out DateTime ts))
                {
                    return ts;
                }

                if (++seen > 5000)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 忽略单文件读取异常
        }

        return null;
    }

    /// <summary>探测文件换行符，用于原样落盘（默认 CRLF）。</summary>
    public static string DetectNewLine(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var buffer = new byte[1 << 16];
            int read = stream.Read(buffer, 0, buffer.Length);
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    return i > 0 && buffer[i - 1] == (byte)'\r' ? "\r\n" : "\n";
                }
            }
        }
        catch (Exception)
        {
            // 忽略探测异常
        }

        return "\r\n";
    }

    public static long SafeLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
