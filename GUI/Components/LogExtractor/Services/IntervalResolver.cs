using System.IO;
using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>解析出的可提取区间（可能为降级区间）。</summary>
public sealed class ResolvedInterval
{
    public ExtractionKind Kind { get; init; }

    public DateTime StartTimestamp { get; init; }

    public DateTime EndTimestamp { get; init; }

    public string StartFile { get; init; } = string.Empty;

    public int StartLine { get; init; }

    public string EndFile { get; init; } = string.Empty;

    public int EndLine { get; init; }

    public int StartFileOrder { get; init; }

    public int EndFileOrder { get; init; }

    public string RunId { get; init; } = string.Empty;

    public string Sid { get; init; } = string.Empty;

    /// <summary>终点是否降级（未找到 Completed / 未找到 run_id 后续出现）。</summary>
    public bool Degraded { get; init; }

    /// <summary>降级原因，空表示正常闭合。</summary>
    public string Note { get; init; } = string.Empty;

    public long Span => BoundaryIndex.Position(EndFileOrder, EndLine) - BoundaryIndex.Position(StartFileOrder, StartLine);

    public string Describe()
        => $"{Kind} 区间：{StartTimestamp:yyyy-MM-dd HH:mm:ss.fff}（{System.IO.Path.GetFileName(StartFile)}:{StartLine}）→ "
           + $"{EndTimestamp:yyyy-MM-dd HH:mm:ss.fff}（{System.IO.Path.GetFileName(EndFile)}:{EndLine}）"
           + (Degraded ? $"；降级：{Note}" : "；闭合正常");
}

/// <summary>某个 run_id 在日志中的最后一次出现位置。</summary>
public sealed class RunEndInfo
{
    public long Position { get; set; }

    public string FilePath { get; set; } = string.Empty;

    public int FileOrder { get; set; }

    public int LineNumber { get; set; }

    public DateTime Timestamp { get; set; }
}

/// <summary>
/// 区间判定器。
/// LightTrain：向后找最近 Start、向前找最近 Completed（同 sid 优先、同线程更优），一个命中行落在多个嵌套/重叠区间时取跨度最小者。
/// Run：定位所在 Run 起始行，终点为该 run_id 在日志中最后一次出现的行。
/// </summary>
public sealed class IntervalResolver
{
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromMinutes(10);

    private readonly BoundaryIndex _index;

    public IntervalResolver(BoundaryIndex index) => _index = index;

    /// <summary>判定命中行所属的 LightTrain 区间；不在任何可用区间内返回 null。</summary>
    public ResolvedInterval? ResolveLightTrain(LogMatchItem item)
    {
        var starts = _index.LightTrainStarts;
        if (starts.Count == 0)
        {
            return null;
        }

        long position = _index.PositionOf(item);
        int startIndex = LastIndexAtOrBefore(starts, position);
        if (startIndex < 0)
        {
            return null;
        }

        ResolvedInterval? best = null;
        long bestSpan = long.MaxValue;
        int lowerBound = Math.Max(0, startIndex - 63);

        for (int k = startIndex; k >= lowerBound; k--)
        {
            BoundaryEvent start = starts[k];
            long startPosition = _index.PositionOf(start);
            if (position < startPosition)
            {
                continue;
            }

            long limitPosition = NextStartPositionSameSid(start, startPosition);
            BoundaryEvent? completed = FindCompleted(start, startPosition, limitPosition);
            if (completed == null)
            {
                continue;
            }

            long completedPosition = _index.PositionOf(completed);
            if (position > completedPosition)
            {
                continue;
            }

            long span = completedPosition - startPosition;
            if (span < bestSpan)
            {
                bestSpan = span;
                best = new ResolvedInterval
                {
                    Kind = ExtractionKind.LightTrain,
                    StartTimestamp = start.Timestamp,
                    EndTimestamp = completed.Timestamp,
                    StartFile = start.FilePath,
                    StartFileOrder = start.FileOrder,
                    StartLine = start.LineNumber,
                    EndFile = completed.FilePath,
                    EndFileOrder = completed.FileOrder,
                    EndLine = completed.LineNumber,
                    Sid = start.Sid,
                    Degraded = false,
                    Note = string.Empty
                };
            }
        }

        if (best != null)
        {
            return best;
        }

        // 降级：最近 Start 之后找不到匹配的 Completed，取「下一个 Start 前一行」或「日志最后一行」
        BoundaryEvent nearestStart = starts[startIndex];
        long nearestStartPosition = _index.PositionOf(nearestStart);
        if (position < nearestStartPosition)
        {
            return null;
        }

        BoundaryEvent? nextStart = NextStart(nearestStartPosition);
        string endFile;
        int endLine;
        DateTime endTimestamp;
        string reason;

        if (nextStart != null)
        {
            (endFile, endLine, endTimestamp) = _index.PreviousLineOf(nextStart.FileOrder, nextStart.LineNumber);
            reason = "未找到匹配的 \"Light Train Completed\"，终点降级为下一条 Light Train Start 的前一行";
        }
        else
        {
            LogFileMeta last = _index.Files[_index.Files.Count - 1];
            endFile = last.Path;
            endLine = Math.Max(last.LineCount, 1);
            endTimestamp = last.LastTimestamp ?? nearestStart.Timestamp;
            reason = "未找到匹配的 \"Light Train Completed\"，且其后无新的 Light Train Start，终点降级为日志最后一行";
        }

        int endOrder = _index.IndexOfFile(endFile);
        if (endOrder < 0)
        {
            endOrder = nearestStart.FileOrder;
        }

        if (BoundaryIndex.Position(endOrder, endLine) < nearestStartPosition)
        {
            return null;
        }

        return new ResolvedInterval
        {
            Kind = ExtractionKind.LightTrain,
            StartTimestamp = nearestStart.Timestamp,
            EndTimestamp = endTimestamp,
            StartFile = nearestStart.FilePath,
            StartFileOrder = nearestStart.FileOrder,
            StartLine = nearestStart.LineNumber,
            EndFile = endFile,
            EndFileOrder = endOrder,
            EndLine = endLine,
            Sid = nearestStart.Sid,
            Degraded = true,
            Note = reason
        };
    }

    /// <summary>定位命中行所属的 Run 起始行（取最近的一个，不含终点判定）。</summary>
    public BoundaryEvent? FindRunStart(LogMatchItem item)
    {
        var runs = _index.RunStarts;
        if (runs.Count == 0)
        {
            return null;
        }

        long position = _index.PositionOf(item);
        int index = LastIndexAtOrBefore(runs, position);
        return index < 0 ? null : runs[index];
    }

    /// <summary>根据 run_id 最后出现位置判定 Run 区间；不在任何可用区间内返回 null。</summary>
    public ResolvedInterval? ResolveRun(LogMatchItem item, IReadOnlyDictionary<string, RunEndInfo> runEnds)
    {
        var runs = _index.RunStarts;
        if (runs.Count == 0)
        {
            return null;
        }

        long position = _index.PositionOf(item);
        int startIndex = LastIndexAtOrBefore(runs, position);
        if (startIndex < 0)
        {
            return null;
        }

        ResolvedInterval? best = null;
        long bestSpan = long.MaxValue;
        int lowerBound = Math.Max(0, startIndex - 31);

        for (int k = startIndex; k >= lowerBound; k--)
        {
            BoundaryEvent start = runs[k];
            long startPosition = _index.PositionOf(start);
            if (position < startPosition)
            {
                continue;
            }

            if (!runEnds.TryGetValue(start.RunId, out RunEndInfo? end))
            {
                continue;
            }

            if (end.Position < startPosition || position > end.Position)
            {
                continue;
            }

            long span = end.Position - startPosition;
            if (span < bestSpan)
            {
                bestSpan = span;
                best = new ResolvedInterval
                {
                    Kind = ExtractionKind.Run,
                    StartTimestamp = start.Timestamp,
                    EndTimestamp = end.Timestamp,
                    StartFile = start.FilePath,
                    StartFileOrder = start.FileOrder,
                    StartLine = start.LineNumber,
                    EndFile = end.FilePath,
                    EndFileOrder = end.FileOrder,
                    EndLine = end.LineNumber,
                    RunId = start.RunId,
                    Sid = start.Sid,
                    Degraded = end.FileOrder == start.FileOrder && end.LineNumber == start.LineNumber,
                    Note = end.FileOrder == start.FileOrder && end.LineNumber == start.LineNumber
                        ? "run_id 仅出现在 Run 起始行，未检索到后续引用行，终点降级为起始行"
                        : string.Empty
                };
            }
        }

        return best;
    }

    private BoundaryEvent? FindCompleted(BoundaryEvent start, long startPosition, long limitPosition)
    {
        var completes = _index.LightTrainCompleted;
        BoundaryEvent? sameSid = null;
        BoundaryEvent? any = null;

        int index = FirstIndexAfter(completes, startPosition);
        for (; index < completes.Count; index++)
        {
            BoundaryEvent candidate = completes[index];
            long position = _index.PositionOf(candidate);
            if (position >= limitPosition)
            {
                break;
            }

            if (candidate.Timestamp - start.Timestamp > SessionTimeout)
            {
                break;
            }

            bool sameSidMatch = !string.IsNullOrEmpty(start.Sid)
                && string.Equals(start.Sid, candidate.Sid, StringComparison.Ordinal);

            if (sameSidMatch && string.Equals(start.Thread, candidate.Thread, StringComparison.Ordinal))
            {
                return candidate;
            }

            if (sameSidMatch && sameSid == null)
            {
                sameSid = candidate;
            }

            any ??= candidate;
        }

        if (sameSid != null)
        {
            return sameSid;
        }

        return string.IsNullOrEmpty(start.Sid) ? any : null;
    }

    private long NextStartPositionSameSid(BoundaryEvent start, long startPosition)
    {
        if (string.IsNullOrEmpty(start.Sid))
        {
            return long.MaxValue;
        }

        var starts = _index.LightTrainStarts;
        int index = FirstIndexAfter(starts, startPosition);
        for (; index < starts.Count; index++)
        {
            BoundaryEvent candidate = starts[index];
            if (string.Equals(candidate.Sid, start.Sid, StringComparison.Ordinal))
            {
                return _index.PositionOf(candidate);
            }
        }

        return long.MaxValue;
    }

    private BoundaryEvent? NextStart(long startPosition)
    {
        var starts = _index.LightTrainStarts;
        int index = FirstIndexAfter(starts, startPosition);
        return index < starts.Count ? starts[index] : null;
    }

    private int LastIndexAtOrBefore(IReadOnlyList<BoundaryEvent> events, long position)
    {
        int low = 0;
        int high = events.Count - 1;
        int found = -1;

        while (low <= high)
        {
            int mid = (low + high) / 2;
            long midPosition = _index.PositionOf(events[mid]);
            if (midPosition <= position)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return found;
    }

    private int FirstIndexAfter(IReadOnlyList<BoundaryEvent> events, long position)
    {
        int low = 0;
        int high = events.Count - 1;
        int found = events.Count;

        while (low <= high)
        {
            int mid = (low + high) / 2;
            long midPosition = _index.PositionOf(events[mid]);
            if (midPosition > position)
            {
                found = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }

        return found;
    }
}

/// <summary>
/// 批量扫描各 run_id 在日志中的最后一次出现位置。
/// 单次顺序扫描即可同时统计多个 run_id，避免逐个 run 反复读盘。
/// </summary>
public static class RunEndScanner
{
    public static async Task<Dictionary<string, RunEndInfo>> FindLastOccurrencesAsync(
        BoundaryIndex index,
        IReadOnlyCollection<BoundaryEvent> anchors,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        var result = new Dictionary<string, RunEndInfo>(StringComparer.Ordinal);
        if (anchors.Count == 0)
        {
            return result;
        }

        // run_id -> 起始位置（同一 run_id 只保留最早的起始位置）
        var anchorPositions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (BoundaryEvent anchor in anchors)
        {
            long position = index.PositionOf(anchor);
            if (!anchorPositions.TryGetValue(anchor.RunId, out long existing) || position < existing)
            {
                anchorPositions[anchor.RunId] = position;
            }
        }

        long firstPosition = long.MaxValue;
        foreach (long position in anchorPositions.Values)
        {
            firstPosition = Math.Min(firstPosition, position);
        }

        if (firstPosition == long.MaxValue)
        {
            return result;
        }

        int firstFileOrder = (int)(firstPosition >> 32);
        int firstLine = (int)(firstPosition & 0xFFFFFFFF);

        for (int fileOrder = firstFileOrder; fileOrder < index.Files.Count; fileOrder++)
        {
            token.ThrowIfCancellationRequested();
            LogFileMeta meta = index.Files[fileOrder];
            double percent = (fileOrder - firstFileOrder + 1) * 100.0 / Math.Max(index.Files.Count - firstFileOrder, 1);
            progress?.Report(new OperationProgress
            {
                Phase = "定位 Run 区间终点",
                Percent = Math.Min(percent, 100),
                Detail = meta.FileName
            });

            await foreach ((int lineNumber, string text) in LogFileAccess.ReadLinesAsync(meta.Path, null, token).ConfigureAwait(false))
            {
                if (fileOrder == firstFileOrder && lineNumber < firstLine)
                {
                    continue;
                }

                long position = BoundaryIndex.Position(fileOrder, lineNumber);
                foreach (KeyValuePair<string, long> pair in anchorPositions)
                {
                    if (position < pair.Value)
                    {
                        continue;
                    }

                    if (!text.Contains(pair.Key, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    LogLineParser.TryParseTimestamp(text, out DateTime timestamp);

                    // 终点取「时间戳最晚」的出现行；同一时间戳出现多次时取文件中最早的位置。
                    // 这样可避免把目录内由其它工具导出、时间范围被主日志包含的派生日志（内容为主日志片段）误当作终点。
                    if (result.TryGetValue(pair.Key, out RunEndInfo? existing))
                    {
                        if (timestamp < existing.Timestamp)
                        {
                            continue;
                        }

                        if (timestamp == existing.Timestamp && existing.Position < position)
                        {
                            continue;
                        }
                    }

                    result[pair.Key] = new RunEndInfo
                    {
                        Position = position,
                        FilePath = meta.Path,
                        FileOrder = fileOrder,
                        LineNumber = lineNumber,
                        Timestamp = timestamp
                    };
                }
            }
        }

        progress?.Report(new OperationProgress { Phase = "定位 Run 区间终点", Percent = 100, Detail = "完成" });
        return result;
    }
}
