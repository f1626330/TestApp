using System.IO;
using System.Diagnostics;
using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>检索参数。</summary>
public sealed class SearchOptions
{
    public string RootDirectory { get; init; } = string.Empty;

    /// <summary>输出根目录（用于排除工具自身产物），可为相对路径或空。</summary>
    public string OutputRootDirectory { get; init; } = string.Empty;

    public DateTime From { get; init; }

    public DateTime To { get; init; }

    public string Pattern { get; init; } = string.Empty;
}

/// <summary>检索结果。</summary>
public sealed class SearchResult
{
    public List<LogMatchItem> Items { get; } = new();

    public List<string> Warnings { get; } = new();

    public int ScannedFiles { get; set; }

    public TimeSpan Elapsed { get; set; }

    public long TotalBytes { get; set; }

    /// <summary>实际采用的匹配模式说明（正则 / 字面量，含降级提示）。</summary>
    public string PatternNote { get; set; } = string.Empty;

    public bool PatternDegraded { get; set; }

    /// <summary>本次扫描范围快照（已扫描文件清单 + 排除清单 + 输出目录重叠提示）。</summary>
    public ScanScope Scope { get; set; } = new();
}

/// <summary>
/// 通用日志检索服务：按时间区间 + 匹配文本（自动识别正则或字面量，大小写不敏感）
/// 流式扫描日志目录（含备份子目录）。只保留命中的行本身，不把文件正文整体载入内存。
/// </summary>
public static class LogSearchService
{
    public static async Task<SearchResult> SearchAsync(
        SearchOptions options,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new SearchResult();
        ScanScope scope = LogScanScope.Build(options.RootDirectory, options.OutputRootDirectory);
        result.Scope = scope;

        if (string.IsNullOrWhiteSpace(options.RootDirectory) || !Directory.Exists(options.RootDirectory))
        {
            result.Warnings.Add($"日志目录不存在：{options.RootDirectory}");
            result.Elapsed = stopwatch.Elapsed;
            return result;
        }

        if (string.IsNullOrEmpty(options.Pattern))
        {
            result.Warnings.Add("匹配文本不能为空。");
            result.Elapsed = stopwatch.Elapsed;
            return result;
        }

        PatternPlan plan = PatternMatcher.Build(options.Pattern);
        result.PatternNote = plan.Note;
        result.PatternDegraded = plan.Degraded;
        if (plan.Degraded)
        {
            result.Warnings.Add(plan.Note);
        }

        List<string> paths = scope.LogFiles;
        result.ScannedFiles = paths.Count;
        if (paths.Count == 0)
        {
            result.Warnings.Add($"目录内未找到 bfi*.log 日志文件：{options.RootDirectory}");
            result.Elapsed = stopwatch.Elapsed;
            return result;
        }

        long totalBytes = 0;
        var fileSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            long size = LogFileAccess.SafeLength(path);
            fileSizes[path] = size;
            totalBytes += Math.Max(size, 1);
        }

        result.TotalBytes = totalBytes;
        long processedBytes = 0;

        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(path);
            long baseBytes = processedBytes;
            long fileLength = fileSizes[path];
            var positionReport = new Action<long>(position =>
            {
                double percent = totalBytes <= 0 ? 0 : (baseBytes + Math.Min(position, fileLength)) * 100.0 / totalBytes;
                progress?.Report(new OperationProgress
                {
                    Phase = "检索日志",
                    Percent = Math.Min(percent, 100),
                    Detail = $"{fileName}（已命中 {result.Items.Count} 行）"
                });
            });

            try
            {
                await foreach ((int lineNumber, string text) in LogFileAccess.ReadLinesAsync(path, positionReport, token).ConfigureAwait(false))
                {
                    bool matched = PatternMatcher.IsMatch(plan, text);

                    if (!matched)
                    {
                        continue;
                    }

                    if (!LogLineParser.TryParseHeader(text, out LogLineHeader header))
                    {
                        continue;
                    }

                    if (header.Timestamp < options.From || header.Timestamp > options.To)
                    {
                        continue;
                    }

                    result.Items.Add(new LogMatchItem
                    {
                        Timestamp = header.Timestamp,
                        Level = header.Level,
                        Thread = header.Thread,
                        Logger = header.Logger,
                        Sid = header.Sid,
                        FilePath = path,
                        FileOrder = 0,
                        LineNumber = lineNumber,
                        RawLine = text,
                        Summary = LogLineParser.BuildSummary(text, header.Message)
                    });
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"{fileName} 读取失败：{ex.Message}");
            }

            processedBytes = baseBytes + fileLength;
        }

        result.Items.Sort((a, b) =>
        {
            int compare = a.Timestamp.CompareTo(b.Timestamp);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.CompareOrdinal(a.FilePath, b.FilePath);
            return compare != 0 ? compare : a.LineNumber.CompareTo(b.LineNumber);
        });

        result.Elapsed = stopwatch.Elapsed;
        progress?.Report(new OperationProgress
        {
            Phase = "检索日志",
            Percent = 100,
            Detail = $"完成，命中 {result.Items.Count} 行"
        });

        return result;
    }
}
