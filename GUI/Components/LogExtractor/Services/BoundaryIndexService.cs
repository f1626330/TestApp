using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>
/// 全局边界索引：把所有日志文件按时间顺序排列，并抽出 LightTrain Start / Completed 与 Run start 三类边界行。
/// 位置比较统一使用 Position = (文件序号 &lt;&lt; 32) | 行号，可直接做长整型比较，实现跨文件先后判定。
/// </summary>
public sealed class BoundaryIndex
{
    public IReadOnlyList<LogFileMeta> Files { get; init; } = Array.Empty<LogFileMeta>();

    public IReadOnlyList<BoundaryEvent> LightTrainStarts { get; init; } = Array.Empty<BoundaryEvent>();

    public IReadOnlyList<BoundaryEvent> LightTrainCompleted { get; init; } = Array.Empty<BoundaryEvent>();

    public IReadOnlyList<BoundaryEvent> RunStarts { get; init; } = Array.Empty<BoundaryEvent>();

    public static long Position(int fileOrder, int lineNumber) => ((long)fileOrder << 32) | (uint)lineNumber;

    public long PositionOf(BoundaryEvent item) => Position(item.FileOrder, item.LineNumber);

    public long PositionOf(LogMatchItem item) => Position(item.FileOrder, item.LineNumber);

    public int IndexOfFile(string path)
    {
        for (int i = 0; i < Files.Count; i++)
        {
            if (string.Equals(Files[i].Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>全局最后一行位置。</summary>
    public long LastPosition()
    {
        if (Files.Count == 0)
        {
            return -1;
        }

        LogFileMeta last = Files[Files.Count - 1];
        return Position(last.FileOrder, Math.Max(last.LineCount, 1));
    }

    /// <summary>取指定位置的前一行的位置描述（用于终点降级：下一个 Start 前一行）。</summary>
    public (string FilePath, int LineNumber, DateTime Timestamp) PreviousLineOf(int fileOrder, int lineNumber)
    {
        if (fileOrder < 0 || fileOrder >= Files.Count)
        {
            return (string.Empty, 0, default);
        }

        InvalidateFilePosition(fileOrder, lineNumber, out string path, out int line, out DateTime ts);
        return (path, line, ts);
    }

    private void InvalidateFilePosition(int fileOrder, int lineNumber, out string path, out int line, out DateTime ts)
    {
        LogFileMeta meta = Files[fileOrder];
        path = meta.Path;
        ts = meta.LastTimestamp ?? meta.FirstTimestamp ?? default;

        if (lineNumber > 1)
        {
            line = lineNumber - 1;
            return;
        }

        if (fileOrder > 0)
        {
            LogFileMeta previous = Files[fileOrder - 1];
            path = previous.Path;
            line = Math.Max(previous.LineCount, 1);
            ts = previous.LastTimestamp ?? previous.FirstTimestamp ?? ts;
            return;
        }

        line = Math.Max(lineNumber, 1);
    }
}

/// <summary>边界索引构建服务。</summary>
public static class BoundaryIndexService
{
    /// <summary>
    /// 递归扫描目录内全部 bfi*.log，先按每条文件首条时间戳排序，再逐行抽取边界事件。
    /// 整个过程为流式读取，只保留边界行，不缓存正文。
    /// </summary>
    public static async Task<BoundaryIndex> BuildAsync(
        string rootDirectory,
        string? outputRootDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        List<string> paths = LogFileAccess.EnumerateLogFiles(rootDirectory, outputRootDirectory);
        var metas = new List<LogFileMeta>(paths.Count);

        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            DateTime? first = await LogFileAccess.TryReadFirstTimestampAsync(path, token).ConfigureAwait(false);
            metas.Add(new LogFileMeta
            {
                Path = path,
                Length = LogFileAccess.SafeLength(path),
                FirstTimestamp = first
            });
        }

        // 按时间顺序排列：无时间戳的文件排在最后，同时间按路径稳定排序
        metas.Sort((a, b) =>
        {
            DateTime left = a.FirstTimestamp ?? DateTime.MaxValue;
            DateTime right = b.FirstTimestamp ?? DateTime.MaxValue;
            int compare = left.CompareTo(right);
            return compare != 0 ? compare : string.CompareOrdinal(a.Path, b.Path);
        });

        for (int i = 0; i < metas.Count; i++)
        {
            metas[i].FileOrder = i;
        }

        long totalBytes = 0;
        foreach (LogFileMeta meta in metas)
        {
            totalBytes += Math.Max(meta.Length, 1);
        }

        var starts = new List<BoundaryEvent>();
        var completes = new List<BoundaryEvent>();
        var runs = new List<BoundaryEvent>();
        long processed = 0;

        foreach (LogFileMeta meta in metas)
        {
            token.ThrowIfCancellationRequested();
            int fileOrder = meta.FileOrder;
            long baseBytes = processed;
            long fileLength = Math.Max(meta.Length, 1);
            int lineCount = 0;
            DateTime? lastTimestamp = null;

            var report = new Action<long>(position =>
            {
                double percent = totalBytes <= 0 ? 0 : (baseBytes + Math.Min(position, fileLength)) * 100.0 / totalBytes;
                progress?.Report(new OperationProgress
                {
                    Phase = "构建边界索引",
                    Percent = Math.Min(percent, 100),
                    Detail = meta.FileName
                });
            });

            await foreach ((int lineNumber, string text) in LogFileAccess.ReadLinesAsync(meta.Path, report, token).ConfigureAwait(false))
            {
                lineCount = lineNumber;

                if (LogLineParser.TryParseTimestamp(text, out DateTime ts))
                {
                    lastTimestamp = ts;
                }

                bool isStart = LogLineParser.IsLightTrainStart(text);
                bool isCompleted = LogLineParser.IsLightTrainCompleted(text);
                bool isRun = !isStart && !isCompleted && LogLineParser.IsRunStart(text);

                if (!isStart && !isCompleted && !isRun)
                {
                    continue;
                }

                LogLineParser.TryParseHeader(text, out LogLineHeader header);

                if (isStart)
                {
                    starts.Add(new BoundaryEvent
                    {
                        Kind = BoundaryKind.LightTrainStart,
                        Timestamp = header.Timestamp,
                        Sid = header.Sid,
                        Thread = header.Thread,
                        FilePath = meta.Path,
                        FileOrder = fileOrder,
                        LineNumber = lineNumber
                    });
                }

                if (isCompleted)
                {
                    completes.Add(new BoundaryEvent
                    {
                        Kind = BoundaryKind.LightTrainCompleted,
                        Timestamp = header.Timestamp,
                        Sid = header.Sid,
                        Thread = header.Thread,
                        FilePath = meta.Path,
                        FileOrder = fileOrder,
                        LineNumber = lineNumber
                    });
                }

                if (isRun && LogLineParser.TryExtractRunId(text, out string runId))
                {
                    runs.Add(new BoundaryEvent
                    {
                        Kind = BoundaryKind.RunStart,
                        Timestamp = header.Timestamp,
                        Sid = header.Sid,
                        Thread = header.Thread,
                        RunId = runId,
                        FilePath = meta.Path,
                        FileOrder = fileOrder,
                        LineNumber = lineNumber
                    });
                }
            }

            meta.LineCount = lineCount;
            meta.LastTimestamp = lastTimestamp;
            processed = baseBytes + fileLength;
        }

        progress?.Report(new OperationProgress { Phase = "构建边界索引", Percent = 100, Detail = "完成" });

        return new BoundaryIndex
        {
            Files = metas,
            LightTrainStarts = starts,
            LightTrainCompleted = completes,
            RunStarts = runs
        };
    }
}
