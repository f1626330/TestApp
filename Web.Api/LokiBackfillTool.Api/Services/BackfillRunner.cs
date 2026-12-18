using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>一批待推送日志（单请求 ≤1000 行且 ≤4MB）。</summary>
public sealed class LogBatch
{
    public int Index { get; init; }

    public List<LogEntry> Entries { get; init; } = new();

    public int Bytes { get; set; }

    public int FirstLineNumber => Entries.Count > 0 ? Entries[0].LineNumber : 0;

    public int LastLineNumber => Entries.Count > 0 ? Entries[^1].LineNumber : 0;
}

/// <summary>补采执行器：分批、顺序推送、429 退避重试、失败明细。</summary>
public sealed class BackfillRunner
{
    private readonly LokiClient _client;
    private readonly Action<string> _log;

    public BackfillRunner(LokiClient client, Action<string> log)
    {
        _client = client;
        _log = log;
    }

    public static List<LogBatch> BuildBatches(IReadOnlyList<LogEntry> entries, PushOptions options)
    {
        var batches = new List<LogBatch>();
        var current = new LogBatch { Index = 1 };
        // 预留 32KB 余量给 stream 标签与 JSON 结构，避免实测序列化后突破 4MB 上限
        long budgetBytes = Math.Max(64 * 1024, options.MaxBytesPerRequest - (32 * 1024));
        int maxLines = Math.Max(1, options.MaxLinesPerRequest);

        foreach (LogEntry entry in entries)
        {
            bool lineFull = current.Entries.Count >= maxLines;
            bool byteFull = current.Entries.Count > 0 && current.Bytes + entry.EstimatedBytes > budgetBytes;
            if (lineFull || byteFull)
            {
                batches.Add(current);
                current = new LogBatch { Index = batches.Count + 1 };
            }

            current.Entries.Add(entry);
            current.Bytes += entry.EstimatedBytes;
        }

        if (current.Entries.Count > 0)
        {
            batches.Add(current);
        }

        return batches;
    }

    public async Task<PushSummary> PushAsync(
        IReadOnlyList<LogBatch> batches,
        IReadOnlyDictionary<string, string> streamLabels,
        PushOptions options,
        IProgress<PushProgress>? progress,
        CancellationToken token)
    {
        var summary = new PushSummary { TotalBatches = batches.Count };
        var totalWatch = System.Diagnostics.Stopwatch.StartNew();
        int pushedLines = 0;
        int totalLines = 0;
        foreach (LogBatch batch in batches)
        {
            totalLines += batch.Entries.Count;
        }

        _log($"[开始] 共 {batches.Count} 批 / {totalLines} 条日志（每条可能含多行正文），单请求上限 {options.MaxLinesPerRequest} 条、{options.MaxBytesPerRequest / 1024} KB");

        for (int i = 0; i < batches.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            LogBatch batch = batches[i];

            byte[] payload = LokiClient.BuildPushPayload(streamLabels, batch.Entries);
            bool succeeded = false;
            string lastMessage = string.Empty;
            int lastStatus = 0;
            int attempts = 0;
            var batchWatch = System.Diagnostics.Stopwatch.StartNew();

            for (int attempt = 0; attempt <= options.MaxRetry; attempt++)
            {
                token.ThrowIfCancellationRequested();
                attempts++;

                LokiCallResult result = await _client.PushAsync(payload, token).ConfigureAwait(false);
                lastStatus = result.StatusCode;
                string sizeText = (payload.Length / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
                _log($"[{i + 1}/{batches.Count}] POST /loki/api/v1/push → {DescribeStatus(result)} | {sizeText} | {batch.Entries.Count} 条 | 耗时 {result.Elapsed.TotalMilliseconds:F0} ms"
                     + (attempt > 0 ? $"（第 {attempt + 1} 次尝试）" : string.Empty));

                if (result.IsSuccess)
                {
                    if (result.StatusCode != 204)
                    {
                        _log($"[警告] 期望 204，实际 {result.StatusCode}，响应体：{Shorten(result.Body)}");
                    }

                    succeeded = true;
                    break;
                }

                if (result.StatusCode == 429)
                {
                    TimeSpan delay = ResolveRetryDelay(result.RetryAfter, attempt);
                    if (attempt >= options.MaxRetry)
                    {
                        lastMessage = $"429 限流，已重试 {options.MaxRetry} 次仍失败";
                        break;
                    }

                    _log($"[429 限流] Retry-After={result.RetryAfter ?? "(未提供)"}，{delay.TotalSeconds:F1}s 后重试（{attempt + 1}/{options.MaxRetry}）");
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    continue;
                }

                lastMessage = $"HTTP {result.StatusCode}：{Shorten(result.Body)}";
                if (result.StatusCode < 0)
                {
                    lastMessage = $"请求异常：{result.Error}";
                }

                _log($"[失败] HTTP {result.StatusCode} 响应体：{Shorten(result.Body)}");
                break;
            }

            batchWatch.Stop();

            // 逐批留痕：条目数、字节数、HTTP 状态、耗时，供追溯日志输出
            summary.Records.Add(new PushBatchRecord
            {
                BatchIndex = batch.Index,
                EntryCount = batch.Entries.Count,
                Bytes = payload.Length,
                StatusCode = lastStatus,
                ElapsedMilliseconds = batchWatch.Elapsed.TotalMilliseconds,
                Attempts = attempts,
                Succeeded = succeeded,
                Message = succeeded ? string.Empty : lastMessage
            });

            if (succeeded)
            {
                summary.SucceededBatches++;
                summary.PushedLines += batch.Entries.Count;
                pushedLines += batch.Entries.Count;
            }
            else
            {
                summary.FailedBatches++;
                summary.Failures.Add(new PushFailure
                {
                    BatchIndex = batch.Index,
                    FirstLineNumber = batch.FirstLineNumber,
                    LastLineNumber = batch.LastLineNumber,
                    EntryCount = batch.Entries.Count,
                    StatusCode = lastStatus,
                    Message = lastMessage
                });
            }

            progress?.Report(new PushProgress
            {
                Phase = "推送中",
                Percent = (i + 1) * 100.0 / batches.Count,
                PushedLines = pushedLines,
                TotalLines = totalLines,
                BatchCount = i + 1,
                TotalBatches = batches.Count
            });
        }

        totalWatch.Stop();
        summary.Elapsed = totalWatch.Elapsed;
        return summary;
    }

    private static TimeSpan ResolveRetryDelay(string? retryAfter, int attempt)
    {
        if (!string.IsNullOrWhiteSpace(retryAfter))
        {
            if (double.TryParse(retryAfter.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double seconds)
                && seconds >= 0)
            {
                return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 60));
            }

            if (DateTimeOffset.TryParse(retryAfter, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset when))
            {
                TimeSpan delay = when - DateTimeOffset.UtcNow;
                if (delay > TimeSpan.Zero && delay <= TimeSpan.FromMinutes(5))
                {
                    return delay;
                }
            }
        }

        return TimeSpan.FromSeconds(Math.Min(30.0, Math.Pow(2, attempt + 1)));
    }

    private static string DescribeStatus(LokiCallResult result)
    {
        if (result.StatusCode < 0)
        {
            return "连接失败";
        }

        return result.StatusCode.ToString(CultureInfo.InvariantCulture);
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(空)";
        }

        string value = text.Replace("\r", " ").Replace("\n", " ");
        return value.Length <= 400 ? value : value.Substring(0, 400) + "…";
    }
}
