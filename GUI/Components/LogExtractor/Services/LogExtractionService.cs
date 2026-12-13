using System.Globalization;
using System.IO;
using System.Text;
using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>提取请求。</summary>
public sealed class ExtractionRequest
{
    public ResolvedInterval Interval { get; init; } = null!;

    /// <summary>站点标识，默认 PXW，与设备ID一起组成 {site}_{设备ID}_故障日志_{yyyyMMdd}。</summary>
    public string Site { get; init; } = "PXW";

    /// <summary>设备ID，默认 BFI-200XT-2。</summary>
    public string DeviceId { get; init; } = "BFI-200XT-2";

    /// <summary>输出根目录，由 settings.json 的 outputRootDirectory 决定；缺省时回落程序所在目录。</summary>
    public string OutputRoot { get; init; } = AppContext.BaseDirectory;

    /// <summary>触发提取的命中行行号（写入索引，便于回溯）。</summary>
    public int MatchLineNumber { get; init; }

    public string MatchFilePath { get; init; } = string.Empty;
}

/// <summary>单个来源文件的落盘明细。</summary>
public sealed class FileSegment
{
    public string SourceFile { get; init; } = string.Empty;

    public string TargetFile { get; init; } = string.Empty;

    public int FirstLine { get; init; }

    public int LastLine { get; init; }

    public int LineCount { get; init; }
}

/// <summary>提取结果。</summary>
public sealed class ExtractionOutcome
{
    public string TargetDirectory { get; init; } = string.Empty;

    public string IndexFile { get; set; } = string.Empty;

    public List<FileSegment> Segments { get; } = new();

    public int TotalLines { get; set; }

    public bool Degraded { get; init; }

    public string Note { get; init; } = string.Empty;

    public TimeSpan Elapsed { get; set; }

    /// <summary>非阻断性提示，例如目标路径过长导致部分旧工具无法读取。</summary>
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// 日志提取服务。
/// 输出规则：{输出根}\{site}_{设备ID}_故障日志_{yyyyMMdd}\{LightTrain_首行时间 | Run_runId}\，
/// 子目录内按来源文件原名分别落盘（跨文件不合并、不改名），并生成 extraction_index.csv。
/// 写出的每一行都是原始日志行，不修改时间戳、不重排、不补空行。
/// </summary>
public static class LogExtractionService
{
    public static async Task<ExtractionOutcome> ExtractAsync(
        BoundaryIndex index,
        ExtractionRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        DateTime startedAt = DateTime.Now;
        ResolvedInterval interval = request.Interval;

        var plans = new List<(int Order, string Path, int From, int To)>();
        for (int order = interval.StartFileOrder; order <= interval.EndFileOrder; order++)
        {
            if (order < 0 || order >= index.Files.Count)
            {
                continue;
            }

            LogFileMeta meta = index.Files[order];
            int from = order == interval.StartFileOrder ? interval.StartLine : 1;
            int to = order == interval.EndFileOrder ? interval.EndLine : Math.Max(meta.LineCount, 1);
            if (to < from)
            {
                continue;
            }

            plans.Add((order, meta.Path, from, to));
        }

        DateTime dateStamp = interval.StartTimestamp == default ? startedAt : interval.StartTimestamp;
        string site = SanitizeSite(request.Site);
        string deviceId = SanitizeDevice(request.DeviceId);
        string root = string.IsNullOrWhiteSpace(request.OutputRoot) ? AppContext.BaseDirectory : request.OutputRoot;
        string dayDirectory = Path.Combine(root, $"{site}_{deviceId}_故障日志_{dateStamp:yyyyMMdd}");
        string subDirectoryName = interval.Kind == ExtractionKind.LightTrain
            ? "LightTrain_" + dateStamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
            : "Run_" + SanitizeSegment(interval.RunId);

        string targetDirectory = Path.Combine(dayDirectory, subDirectoryName);
        Directory.CreateDirectory(targetDirectory);

        var outcome = new ExtractionOutcome
        {
            TargetDirectory = targetDirectory,
            Degraded = interval.Degraded,
            Note = interval.Note
        };

        int planIndex = 0;
        foreach ((int order, string path, int from, int to) in plans)
        {
            token.ThrowIfCancellationRequested();
            planIndex++;

            progress?.Report(new OperationProgress
            {
                Phase = "写出日志",
                Percent = plans.Count == 0 ? 100 : (planIndex - 1) * 100.0 / plans.Count,
                Detail = $"{Path.GetFileName(path)} 第 {from}-{to} 行"
            });

            string targetPath = Path.Combine(targetDirectory, Path.GetFileName(path));
            string newLine = LogFileAccess.DetectNewLine(path);
            int written = 0;
            int firstActual = 0;
            int lastActual = 0;

            var stream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20, FileOptions.Asynchronous);
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 20) { NewLine = newLine })
            {
                DateTime lastTimestamp = interval.StartTimestamp;
                await foreach ((int lineNumber, string text) in LogFileAccess.ReadLinesAsync(path, null, token).ConfigureAwait(false))
                {
                    if (lineNumber < from)
                    {
                        continue;
                    }

                    if (lineNumber > to)
                    {
                        break;
                    }

                    if (LogLineParser.TryParseTimestamp(text, out DateTime lineTimestamp))
                    {
                        lastTimestamp = lineTimestamp;
                    }

                    // 跨文件时按时间窗裁剪：只保留时间戳落在区间首末之间的原始行，避免把同目录其它日志流的滞后内容一并带出。
                    if (interval.StartTimestamp != default && lastTimestamp < interval.StartTimestamp)
                    {
                        continue;
                    }

                    if (interval.EndTimestamp != default && lastTimestamp > interval.EndTimestamp)
                    {
                        break;
                    }

                    await writer.WriteLineAsync(text).ConfigureAwait(false);
                    written++;
                    if (written == 1)
                    {
                        firstActual = lineNumber;
                    }

                    lastActual = lineNumber;
                }
            }

            if (written == 0)
            {
                // 该文件在时间窗内没有任何行，不保留空文件。
                try
                {
                    File.Delete(targetPath);
                }
                catch (IOException)
                {
                    // 忽略删除失败，仅影响空文件的清理。
                }

                continue;
            }

            outcome.Segments.Add(new FileSegment
            {
                SourceFile = path,
                TargetFile = targetPath,
                FirstLine = firstActual,
                LastLine = lastActual,
                LineCount = written
            });
            outcome.TotalLines += written;

            if (targetPath.Length > 250)
            {
                outcome.Warnings.Add($"路径长度 {targetPath.Length} 个字符，超过 255 字符的经典上限，部分旧工具可能无法打开：{targetPath}");
            }
        }

        string indexFile = Path.Combine(targetDirectory, "extraction_index.csv");
        outcome.IndexFile = indexFile;
        await WriteIndexAsync(indexFile, request, interval, outcome, startedAt).ConfigureAwait(false);
        outcome.Elapsed = DateTime.Now - startedAt;

        progress?.Report(new OperationProgress { Phase = "写出日志", Percent = 100, Detail = "完成" });
        return outcome;
    }

    private static async Task WriteIndexAsync(
        string indexFile,
        ExtractionRequest request,
        ResolvedInterval interval,
        ExtractionOutcome outcome,
        DateTime startedAt)
    {
        var builder = new StringBuilder();
        builder.AppendLine("提取类型,站点,设备ID,区间起始时间,区间结束时间,首行文件,首行行号,末行文件,末行行号,来源文件,来源行范围,来源行数,run_id,sid,是否降级,降级原因,命中日志文件,命中行号,提取时间");

        string kindText = interval.Kind == ExtractionKind.LightTrain ? "LightTrain" : "Run";
        string startFile = Path.GetFileName(interval.StartFile);
        string endFile = Path.GetFileName(interval.EndFile);
        string extractedAt = startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        foreach (FileSegment segment in outcome.Segments)
        {
            builder.AppendLine(string.Join(',', new[]
            {
                Csv(kindText),
                Csv(SanitizeSite(request.Site)),
                Csv(SanitizeDevice(request.DeviceId)),
                Csv(interval.StartTimestamp == default ? string.Empty : interval.StartTimestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)),
                Csv(interval.EndTimestamp == default ? string.Empty : interval.EndTimestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)),
                Csv(startFile),
                Csv(interval.StartLine.ToString(CultureInfo.InvariantCulture)),
                Csv(endFile),
                Csv(interval.EndLine.ToString(CultureInfo.InvariantCulture)),
                Csv(Path.GetFileName(segment.SourceFile)),
                Csv($"{segment.FirstLine}-{segment.LastLine}"),
                Csv(segment.LineCount.ToString(CultureInfo.InvariantCulture)),
                Csv(interval.RunId),
                Csv(interval.Sid),
                Csv(interval.Degraded ? "是" : "否"),
                Csv(interval.Note),
                Csv(string.IsNullOrEmpty(request.MatchFilePath) ? string.Empty : Path.GetFileName(request.MatchFilePath)),
                Csv(request.MatchLineNumber.ToString(CultureInfo.InvariantCulture)),
                Csv(extractedAt)
            }));
        }

        builder.AppendLine(string.Join(',', new[]
        {
            Csv("合计"),
            Csv(SanitizeSite(request.Site)),
            Csv(SanitizeDevice(request.DeviceId)),
            Csv(string.Empty),
            Csv(string.Empty),
            Csv(startFile),
            Csv(interval.StartLine.ToString(CultureInfo.InvariantCulture)),
            Csv(endFile),
            Csv(interval.EndLine.ToString(CultureInfo.InvariantCulture)),
            Csv($"共 {outcome.Segments.Count} 个来源文件"),
            Csv(string.Empty),
            Csv(outcome.TotalLines.ToString(CultureInfo.InvariantCulture)),
            Csv(interval.RunId),
            Csv(interval.Sid),
            Csv(interval.Degraded ? "是" : "否"),
            Csv(interval.Note),
            Csv(string.IsNullOrEmpty(request.MatchFilePath) ? string.Empty : Path.GetFileName(request.MatchFilePath)),
            Csv(request.MatchLineNumber.ToString(CultureInfo.InvariantCulture)),
            Csv(extractedAt)
        }));

        await File.WriteAllTextAsync(indexFile, builder.ToString(), new UTF8Encoding(true)).ConfigureAwait(false);
    }

    private static string Csv(string? value)
    {
        string text = value ?? string.Empty;
        text = text.Replace("\r", " ").Replace("\n", " ");
        if (text.Contains(',') || text.Contains('"'))
        {
            text = "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        return text;
    }

    private static string SanitizeSite(string? site)
    {
        string text = string.IsNullOrWhiteSpace(site) ? "PXW" : site.Trim();
        return SanitizeSegment(text);
    }

    private static string SanitizeDevice(string? deviceId)
    {
        string text = string.IsNullOrWhiteSpace(deviceId) ? "BFI-200XT-2" : deviceId.Trim();
        return SanitizeSegment(text);
    }

    private static string SanitizeSegment(string? value)
    {
        string text = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            text = text.Replace(invalid, '-');
        }

        text = text.Replace('\\', '-').Replace('/', '-').Replace(' ', '-');
        return text.Length > 120 ? text.Substring(0, 120) : text;
    }
}
