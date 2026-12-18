using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>
/// 扫描日志文件并还原日志行：
/// 1) 空行 / 纯空白行 → 计入「空行跳过」，不作为失败；
/// 2) 不以 yyyy-MM-dd HH:mm:ss.fff 开头的非空行 → 视为上一条的续行，追加到上一条正文（保留换行，时间戳沿用上一条）；
/// 3) 文件开头无归属的续行 → 计入「孤立行」，不推送并给出提示。
/// 每条 entry 对应一条完整日志（可能多行），不为续行单独生成 entry、不伪造时间戳。
///
/// 按字节流读取（自行按 LF 切行、剥离行尾 CR），因此可以精确记录每行的
/// 起始字节偏移与本行字节数（含行终止符），供「未推送行明细」审计使用。
/// </summary>
public static class LogFileScanner
{
    private static readonly Regex TimestampRegex = new(
        @"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private const int SkippedSampleLimit = 5000;

    /// <summary>未推送行明细记录上限，防止超大文件把明细列表撑爆内存（超出后只计数不记录）。</summary>
    private const int UnpushedDetailLimit = 500000;

    public static async Task<ScanResult> ScanAsync(
        string path,
        IProgress<string>? progress,
        CancellationToken token,
        int maxUnpushedDetail = UnpushedDetailLimit)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("日志文件不存在：" + path, path);
        }

        long length = new FileInfo(path).Length;
        var entries = new List<LogEntry>(capacity: 4096);
        var orphans = new List<SkippedLine>();
        var unpushed = new List<UnpushedLine>();
        bool unpushedTruncated = false;
        int totalLines = 0;
        int emptyLines = 0;
        int continuationLines = 0;
        int orphanTotal = 0;
        bool outOfOrder = false;
        long lastNs = long.MinValue;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        await using FileStream stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            1 << 20,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        long lastReportTicks = Environment.TickCount64;

        void AddUnpushed(UnpushedLine line)
        {
            if (unpushed.Count < maxUnpushedDetail)
            {
                unpushed.Add(line);
            }
            else
            {
                unpushedTruncated = true;
            }
        }

        // 处理一行（text 已剥离行终止符；byteOffset 为 0-based；byteLength 含行终止符）
        void ProcessLine(string text, long byteOffset, int byteLength)
        {
            totalLines++;

            if (string.IsNullOrWhiteSpace(text))
            {
                // 规则 1：空行 / 纯空白行计入「空行跳过」，不作为失败、也不产生 entry
                emptyLines++;
                AddUnpushed(new UnpushedLine
                {
                    LineNumber = totalLines,
                    ByteOffset = byteOffset,
                    ByteLength = byteLength,
                    Category = UnpushedCategories.EmptyLine,
                    Text = text,
                    ContentLength = text.Length,
                    OwnerLineNumber = 0,
                    OwnerTimestamp = string.Empty,
                    PushedWithOwner = false,
                    LossRisk = LossRisks.None,
                    Reason = text.Length == 0
                        ? $"空行（本行 {byteLength} 字节，无正文），不产生 entry、不推送，本身无内容可丢"
                        : $"纯空白行（{text.Length} 个空白字符），不产生 entry、不推送，本身无内容可丢"
                });
                return;
            }

            Match match = TimestampRegex.Match(text);
            if (match.Success)
            {
                DateTime localTime = DateTime.ParseExact(
                    match.Groups[1].Value,
                    "yyyy-MM-dd HH:mm:ss.fff",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None);

                LogEntry entry = LogEntry.Create(totalLines, localTime, text);
                entries.Add(entry);

                if (entry.TimestampNs < lastNs)
                {
                    outOfOrder = true;
                }

                lastNs = entry.TimestampNs;
                return;
            }

            if (entries.Count > 0)
            {
                // 规则 2：不以时间戳开头的非空行 = 上一条的续行，追加正文、沿用上一条时间戳
                LogEntry owner = entries[^1];
                owner.AppendContinuation(text, totalLines);
                continuationLines++;
                AddUnpushed(new UnpushedLine
                {
                    LineNumber = totalLines,
                    ByteOffset = byteOffset,
                    ByteLength = byteLength,
                    Category = UnpushedCategories.ContinuationMerged,
                    Text = text,
                    ContentLength = text.Length,
                    OwnerLineNumber = owner.LineNumber,
                    OwnerTimestamp = owner.LocalTime.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    PushedWithOwner = true,
                    LossRisk = LossRisks.MergedNotLost,
                    Reason =
                        $"不以时间戳开头的非空行，作为第 {owner.LineNumber} 行日志的续行合并进该条正文（以 \\n 拼接），" +
                        "随该条目一起推送，内容未丢失"
                });
                return;
            }

            // 规则 3：文件开头出现无归属的续行 → 孤立行，单独统计并提示
            orphanTotal++;
            if (orphans.Count < SkippedSampleLimit)
            {
                orphans.Add(new SkippedLine
                {
                    LineNumber = totalLines,
                    Text = text,
                    Reason = "孤立行：文件开头即出现无归属续行（上方没有可归属的时间戳行），不推送"
                });
            }

            AddUnpushed(new UnpushedLine
            {
                LineNumber = totalLines,
                ByteOffset = byteOffset,
                ByteLength = byteLength,
                Category = UnpushedCategories.Orphan,
                Text = text,
                ContentLength = text.Length,
                OwnerLineNumber = 0,
                OwnerTimestamp = string.Empty,
                PushedWithOwner = false,
                LossRisk = LossRisks.Lost,
                Reason = "无归属续行：上方没有任何可归属的时间戳条目，未进入任何 payload，正文真实丢失"
            });
        }

        byte[] buffer = new byte[1 << 20];
        byte[] lineBuffer = new byte[8192];
        int lineLength = 0;
        long lineStart = 0;
        long consumed = 0;

        while (true)
        {
            token.ThrowIfCancellationRequested();

            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            int index = 0;
            while (index < read)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', index, read - index);
                int chunkEnd = newline < 0 ? read : newline;
                int chunkLength = chunkEnd - index;

                if (chunkLength > 0)
                {
                    if (lineLength + chunkLength > lineBuffer.Length)
                    {
                        Array.Resize(ref lineBuffer, Math.Max(lineBuffer.Length * 2, lineLength + chunkLength));
                    }

                    Buffer.BlockCopy(buffer, index, lineBuffer, lineLength, chunkLength);
                    lineLength += chunkLength;
                }

                consumed += chunkLength;

                if (newline < 0)
                {
                    break;
                }

                // 完整一行：contentLength 去掉行尾 CR，byteLength 含 LF
                int contentLength = lineLength;
                if (contentLength > 0 && lineBuffer[contentLength - 1] == (byte)'\r')
                {
                    contentLength--;
                }

                string text = encoding.GetString(lineBuffer, 0, contentLength);
                int byteLength = (int)(consumed + 1 - lineStart);
                ProcessLine(text, lineStart, byteLength);

                consumed += 1; // 消费 LF
                lineStart = consumed;
                lineLength = 0;
                index = newline + 1;
            }

            long now = Environment.TickCount64;
            if (now - lastReportTicks >= 200)
            {
                lastReportTicks = now;
                double percent = length <= 0 ? 0 : consumed * 100.0 / length;
                progress?.Report($"扫描中 {percent:F0}%（已读 {totalLines} 行，可推送 {entries.Count} 条，续行合并 {continuationLines} 行，空行 {emptyLines} 行）");
            }
        }

        // 文件末尾没有换行符时的最后一行
        if (lineLength > 0)
        {
            int contentLength = lineLength;
            if (contentLength > 0 && lineBuffer[contentLength - 1] == (byte)'\r')
            {
                contentLength--;
            }

            string text = encoding.GetString(lineBuffer, 0, contentLength);
            ProcessLine(text, lineStart, (int)(consumed - lineStart));
        }

        if (outOfOrder)
        {
            // Loki 同一 stream 内要求时间戳递增，乱序会导致 push 被拒，这里按时间稳定排序
            // 续行已合并进对应 entry 正文，排序不会破坏多行正文的归属关系
            entries.Sort((a, b) =>
            {
                int cmp = a.TimestampNs.CompareTo(b.TimestampNs);
                return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
            });
            progress?.Report("检测到时间戳乱序，已按时间升序重排（不改写时间戳，续行已并入原条目正文）");
        }

        unpushed.Sort((a, b) => a.LineNumber.CompareTo(b.LineNumber));

        int coveredLines = entries.Sum(e => e.MergedLineCount) + emptyLines + orphanTotal;
        progress?.Report(
            $"扫描完成：总 {totalLines} 行｜可推送 {entries.Count} 条（含多行正文 {entries.Count(e => e.HasContinuation)} 条）" +
            $"｜续行合并 {continuationLines} 行｜空行 {emptyLines} 行｜孤立行 {orphanTotal} 行｜未推送 {totalLines - entries.Count} 行");
        if (coveredLines != totalLines)
        {
            progress?.Report($"注意：行数核对不一致（总 {totalLines} 行，已归属 {coveredLines} 行），请检查文件是否在扫描过程中被改写");
        }

        return new ScanResult
        {
            FilePath = path,
            FileBytes = length,
            TotalLines = totalLines,
            Entries = entries,
            OrphanLines = orphans,
            OrphanTotalCount = orphanTotal,
            UnpushedLines = unpushed,
            UnpushedDetailTruncated = unpushedTruncated,
            EmptyLineCount = emptyLines,
            ContinuationLineCount = continuationLines
        };
    }
}
