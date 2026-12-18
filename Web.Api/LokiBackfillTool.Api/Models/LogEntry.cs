using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>一条可推送的日志行（行首时间戳已解析）。</summary>
public sealed class LogEntry
{
    private static readonly long EpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    public int LineNumber { get; init; }

    public DateTime LocalTime { get; init; }

    public long TimestampNs { get; init; }

    /// <summary>
    /// 该条日志的正文（可能为多行：首行含时间戳，后续续行以换行拼接）。
    /// 推送时作为 Loki values 中的单个样本正文。
    /// </summary>
    public string Line { get; private set; } = string.Empty;

    /// <summary>该条在 JSON payload 中的近似字节数（含转义与分隔开销，随续行追加更新）。</summary>
    public int EstimatedBytes { get; private set; }

    /// <summary>已合并到本条的续行数量（不含首行）。</summary>
    public int ContinuationCount { get; private set; }

    /// <summary>已合并到本条的续行在源文件中的行号（1-based），供未推送行审计追溯归属。</summary>
    public List<int> ContinuationLineNumbers { get; } = new();

    /// <summary>本条实际覆盖的原始文件行数 = 1 + 续行数。</summary>
    public int MergedLineCount => ContinuationCount + 1;

    /// <summary>是否包含多行正文。</summary>
    public bool HasContinuation => ContinuationCount > 0;

    /// <summary>续行拼接使用的换行符（ReadLine 已剥离原始换行，统一用 LF 保留多行语义）。</summary>
    public const string ContinuationSeparator = "\n";

    /// <summary>
    /// 把一条续行追加到本条正文末尾（保留换行），时间戳不变、不新建 entry。
    /// </summary>
    public void AppendContinuation(string continuationLine)
    {
        AppendContinuation(continuationLine, lineNumber: 0);
    }

    /// <summary>
    /// 把一条续行追加到本条正文末尾，并记录该续行在源文件中的行号（用于未推送行审计）。
    /// </summary>
    public void AppendContinuation(string continuationLine, int lineNumber)
    {
        string text = continuationLine ?? string.Empty;
        Line = Line.Length == 0 ? text : Line + ContinuationSeparator + text;
        ContinuationCount++;
        if (lineNumber > 0)
        {
            ContinuationLineNumbers.Add(lineNumber);
        }

        EstimatedBytes = ComputeJsonCost(Line) + EntryOverheadBytes;
    }

    /// <summary>Loki values 里的纳秒时间戳字符串。</summary>
    public string TimestampNsText => TimestampNs.ToString(CultureInfo.InvariantCulture);

    public static LogEntry Create(int lineNumber, DateTime localTime, string line)
    {
        long ns = ToUnixNanoseconds(localTime);
        int bytes = ComputeJsonCost(line) + EntryOverheadBytes;
        return new LogEntry
        {
            LineNumber = lineNumber,
            LocalTime = localTime,
            TimestampNs = ns,
            Line = line,
            EstimatedBytes = bytes
        };
    }

    /// <summary>单条日志在 values 数组中的固定开销：纳秒时间戳字符串(19) + 引号 + 括号 + 逗号。</summary>
    private const int EntryOverheadBytes = 32;

    /// <summary>
    /// 估算字符串写成 JSON 字面量后的 UTF-8 字节数（与 UnsafeRelaxedJsonEscaping 一致：
    /// 仅转义引号、反斜杠与控制字符；代理对按 2×3 字节保守估高）。
    /// </summary>
    public static int ComputeJsonCost(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int total = 0;
        foreach (char c in text)
        {
            switch (c)
            {
                case '"':
                case '\\':
                case '\b':
                case '\f':
                case '\n':
                case '\r':
                case '\t':
                    total += 2;
                    break;
                default:
                    if (c < 0x20)
                    {
                        total += 6; // \u00XX
                    }
                    else if (c < 0x80)
                    {
                        total += 1;
                    }
                    else if (c < 0x800)
                    {
                        total += 2;
                    }
                    else
                    {
                        total += 3;
                    }

                    break;
            }
        }

        return total;
    }

    /// <summary>本地时间 → UTC Unix 纳秒（用秒与零头分别计算，避免 ticks*100 溢出）。</summary>
    public static long ToUnixNanoseconds(DateTime localTime)
    {
        DateTime utc = DateTime.SpecifyKind(localTime, DateTimeKind.Local).ToUniversalTime();
        long ticks = utc.Ticks - EpochTicks;
        long seconds = ticks / TimeSpan.TicksPerSecond;
        long remainderTicks = ticks % TimeSpan.TicksPerSecond;
        if (remainderTicks < 0)
        {
            seconds -= 1;
            remainderTicks += TimeSpan.TicksPerSecond;
        }

        return (seconds * 1_000_000_000L) + (remainderTicks * 100L);
    }
}

/// <summary>无法归属到任何一条日志的行（孤立续行，用于统计与导出）。</summary>
public sealed class SkippedLine
{
    public int LineNumber { get; init; }

    public string Text { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;
}

/// <summary>未作为独立 entry 推送的源行分类（审计用固定取值）。</summary>
public static class UnpushedCategories
{
    /// <summary>空行 / 纯空白行：本身无正文，未推送。</summary>
    public const string EmptyLine = "EMPTY_LINE";

    /// <summary>不以时间戳开头的非空行：已合并进上一条日志正文，随该条目一起推送。</summary>
    public const string ContinuationMerged = "CONTINUATION_MERGED";

    /// <summary>无归属的续行（文件开头等位置）：不推送，正文丢失。</summary>
    public const string Orphan = "ORPHAN";
}

/// <summary>内容损失风险等级（审计用固定取值）。</summary>
public static class LossRisks
{
    /// <summary>无正文可丢（空行）。</summary>
    public const string None = "NONE";

    /// <summary>内容已并入所属条目正文并随条目推送，未丢失。</summary>
    public const string MergedNotLost = "MERGED_NOT_LOST";

    /// <summary>内容未进入任何 payload，真实丢失。</summary>
    public const string Lost = "LOST";
}

/// <summary>
/// 未作为独立 entry 推送的一行源日志（空行 / 合并续行 / 孤立行），
/// 携带字节定位、归属条目与丢失风险，用于「未推送行明细」审计导出。
/// </summary>
public sealed class UnpushedLine
{
    /// <summary>源文件行号（1-based）。</summary>
    public int LineNumber { get; init; }

    /// <summary>该行在文件中的起始字节偏移（0-based）。</summary>
    public long ByteOffset { get; init; }

    /// <summary>该行字节数（含行终止符，CRLF 计 2 字节）。</summary>
    public int ByteLength { get; init; }

    /// <summary>分类：EMPTY_LINE / CONTINUATION_MERGED / ORPHAN。</summary>
    public string Category { get; init; } = UnpushedCategories.EmptyLine;

    /// <summary>行内容（已剥离行终止符）。空行为空字符串。</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>该项 Text 是否被截断（导出时按 MaxContentChars 截断）。</summary>
    public bool ContentTruncated { get; init; }

    /// <summary>原始内容字符数（未截断前的长度）。</summary>
    public int ContentLength { get; init; }

    /// <summary>归属条目首行行号（1-based）；0 表示无归属（孤立行）。</summary>
    public int OwnerLineNumber { get; init; }

    /// <summary>归属条目的时间戳文本（yyyy-MM-dd HH:mm:ss.fff）；空表示无归属。</summary>
    public string OwnerTimestamp { get; init; } = string.Empty;

    /// <summary>是否已随归属条目一起进入 push payload。</summary>
    public bool PushedWithOwner { get; init; }

    /// <summary>内容损失风险：NONE / MERGED_NOT_LOST / LOST。</summary>
    public string LossRisk { get; init; } = LossRisks.None;

    /// <summary>判定原因（规则说明）。</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>导出展示用文本（空行显示 &lt;EMPTY&gt;）。</summary>
    public string DisplayText => Text.Length == 0 ? "<EMPTY>" : Text;
}

/// <summary>扫描结果。</summary>
public sealed class ScanResult
{
    public string FilePath { get; init; } = string.Empty;

    public long FileBytes { get; init; }

    /// <summary>文件物理行数（含空行、续行、孤立行）。</summary>
    public int TotalLines { get; init; }

    /// <summary>可推送的日志条目（每条代表一条完整日志，可能含多行正文）。</summary>
    public List<LogEntry> Entries { get; init; } = new();

    /// <summary>文件开头等位置无法归属的孤立续行（不推送）。</summary>
    public List<SkippedLine> OrphanLines { get; init; } = new();

    /// <summary>
    /// 未作为独立 entry 推送的全部源行明细（空行 + 合并续行 + 孤立行），
    /// 按文件行号升序排列，用于「导出未推送行明细」。
    /// </summary>
    public List<UnpushedLine> UnpushedLines { get; init; } = new();

    /// <summary>空行 / 纯空白行数量（直接跳过，不作为失败）。</summary>
    public int EmptyLineCount { get; init; }

    /// <summary>已合并进上一条日志正文的续行数量。</summary>
    public int ContinuationLineCount { get; init; }

    /// <summary>孤立行总数（不受明细采样上限影响，用于行数核对）。</summary>
    public int OrphanTotalCount { get; init; }

    /// <summary>可推送条数。</summary>
    public int PushedEntryCount => Entries.Count;

    /// <summary>包含多行正文的条目数。</summary>
    public int MultiLineEntryCount => Entries.Count(e => e.HasContinuation);

    public int OrphanCount => OrphanLines.Count;

    /// <summary>未作为独立 entry 推送的行数 = 总行数 - 独立条目数（空行 + 合并续行 + 孤立行）。</summary>
    public int UnpushedLineCount => TotalLines - Entries.Count;

    /// <summary>未推送行明细中的空行计数（EMPTY_LINE）。</summary>
    public int EmptyUnpushedCount => UnpushedLines.Count(u => u.Category == UnpushedCategories.EmptyLine);

    /// <summary>未推送行明细中的合并续行计数（CONTINUATION_MERGED）。</summary>
    public int ContinuationUnpushedCount => UnpushedLines.Count(u => u.Category == UnpushedCategories.ContinuationMerged);

    /// <summary>未推送行明细中的孤立行计数（ORPHAN）。</summary>
    public int OrphanUnpushedCount => UnpushedLines.Count(u => u.Category == UnpushedCategories.Orphan);

    /// <summary>条目实际覆盖的源文件行数（含续行，不含空行与孤立行）。</summary>
    public int CoveredLineCount => Entries.Sum(e => e.MergedLineCount);

    /// <summary>内容真实丢失的行数（孤立行，正文未进入任何 payload）。</summary>
    public int LostLineCount => UnpushedLines.Count(u => u.LossRisk == LossRisks.Lost);

    /// <summary>未推送行分类计数摘要文本。</summary>
    public string UnpushedBreakdownText =>
        $"空行 {EmptyUnpushedCount} 行 / 合并续行 {ContinuationUnpushedCount} 行 / 孤立行 {OrphanUnpushedCount} 行";

    /// <summary>
    /// 未推送行是一行一记录还是因明细上限被截断；为 true 说明 UnpushedLines 不完整，
    /// 不可直接用 UnpushedLineCount 之外的明细计数下结论。
    /// </summary>
    public bool UnpushedDetailTruncated { get; init; }

    /// <summary>校验用：条目覆盖行数 + 空行 + 孤立行 应等于总行数。</summary>
    public int AccountedLines =>
        Entries.Sum(e => e.MergedLineCount) + EmptyLineCount + OrphanTotalCount;

    public DateTime? FirstLocalTime => Entries.Count > 0 ? Entries[0].LocalTime : null;

    public DateTime? LastLocalTime => Entries.Count > 0 ? Entries[^1].LocalTime : null;

    public string RangeText
    {
        get
        {
            if (FirstLocalTime is null || LastLocalTime is null)
            {
                return "（无可推送条目）";
            }

            DateTime first = FirstLocalTime.Value;
            DateTime last = LastLocalTime.Value;
            long ms = (long)(last - first).TotalMilliseconds;
            return $"{first:yyyy-MM-dd HH:mm:ss.fff} ~ {last:yyyy-MM-dd HH:mm:ss.fff}（本地时区，跨度 {ms} ms）";
        }
    }
}
