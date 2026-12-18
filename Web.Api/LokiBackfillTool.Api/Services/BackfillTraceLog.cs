using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>单个文件的推送明细，供追溯日志按批次输出。</summary>
public sealed class TracePushDetail
{
    public string FileName { get; init; } = string.Empty;

    public string AbsolutePath { get; init; } = string.Empty;

    public PushSummary Summary { get; init; } = new();
}

/// <summary>一次补采追溯日志所需的全部上下文。</summary>
public sealed class TraceLogContext
{
    public DateTime StartedAt { get; init; } = DateTime.Now;

    public DateTime FinishedAt { get; init; } = DateTime.Now;

    public string ArchivePath { get; init; } = string.Empty;

    public long ArchiveBytes { get; init; }

    public string ExtractDirectory { get; init; } = string.Empty;

    public string Site { get; init; } = string.Empty;

    public string EquipmentId { get; init; } = string.Empty;

    public string MetadataSource { get; init; } = string.Empty;

    public string FilenameLabelTemplate { get; init; } = string.Empty;

    public string LokiUrl { get; init; } = string.Empty;

    public string TenantId { get; init; } = string.Empty;

    /// <summary>真实的二次确认文案（留痕）。</summary>
    public string ConfirmationText { get; init; } = string.Empty;

    public int ConfirmedEntries { get; init; }

    /// <summary>成功 / 部分失败 / 失败 / 已取消。</summary>
    public string Outcome { get; init; } = "失败";

    public PipelineResult? Pipeline { get; init; }

    public List<TracePushDetail> Pushes { get; } = new();

    public List<string> Notes { get; } = new();

    public List<string> FailureReasons { get; } = new();
}

/// <summary>
/// 单次补采的追溯日志：UTF-8、扩展名 .log、写入程序目录 logs 子目录，
/// 命名 backfill_{site}_{equipmentId}_{yyyyMMdd_HHmmss}.log。
/// 取代原先界面里的请求日志与补采 / 排除清单表格。
/// </summary>
public static class BackfillTraceLog
{
    public const string SubDirectory = "logs";

    /// <summary>追溯日志目录（程序目录下的 logs）。</summary>
    public static string ResolveLogDirectory()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, SubDirectory));

    /// <summary>按 site / equipment_id / 开始时间生成日志文件名。</summary>
    public static string BuildFileName(string? site, string? equipmentId, DateTime startedAt)
    {
        string siteToken = SafeToken(site, "unknown");
        string equipmentToken = SafeToken(equipmentId, "unknown");
        return "backfill_" + siteToken + "_" + equipmentToken + "_"
               + startedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".log";
    }

    /// <summary>写追溯日志，返回日志文件绝对路径。</summary>
    public static string Write(TraceLogContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var sb = new StringBuilder();
        PipelineResult? pipeline = context.Pipeline;

        sb.AppendLine("============================================================");
        sb.AppendLine("Loki 日志补采 \u00b7 追溯日志");
        sb.AppendLine("============================================================");
        sb.AppendLine("开始时间：" + Format(context.StartedAt));
        sb.AppendLine("结束时间：" + Format(context.FinishedAt));
        sb.AppendLine("耗时：" + FormatDuration(context.FinishedAt - context.StartedAt));
        sb.AppendLine("最终结果：" + context.Outcome);
        if (context.FailureReasons.Count > 0)
        {
            sb.AppendLine("失败 / 取消原因：");
            foreach (string reason in context.FailureReasons)
            {
                sb.AppendLine("  - " + reason);
            }
        }

        sb.AppendLine("目标 Loki 地址：" + Show(context.LokiUrl));
        sb.AppendLine("租户（X-Scope-OrgID）：" + Show(context.TenantId));
        sb.AppendLine("确认文案：" + Show(context.ConfirmationText));
        sb.AppendLine("确认条数：" + context.ConfirmedEntries.ToString(CultureInfo.InvariantCulture) + " 条");
        sb.AppendLine();

        sb.AppendLine("-- 压缩包 --");
        sb.AppendLine("绝对路径：" + Show(context.ArchivePath));
        sb.AppendLine("文件大小：" + FormatBytes(context.ArchiveBytes)
                      + "（" + context.ArchiveBytes.ToString(CultureInfo.InvariantCulture) + " 字节）");
        sb.AppendLine("解压目录：" + Show(context.ExtractDirectory));
        sb.AppendLine();

        sb.AppendLine("-- 元数据 --");
        sb.AppendLine("site：" + Show(context.Site));
        sb.AppendLine("equipment_id：" + Show(context.EquipmentId));
        sb.AppendLine("来源：" + Show(context.MetadataSource));
        sb.AppendLine("filename label 模板：" + Show(context.FilenameLabelTemplate));
        sb.AppendLine();

        AppendExtractedFiles(sb, pipeline);
        AppendIncludedFiles(sb, pipeline);
        AppendSkippedFiles(sb, pipeline);
        AppendBatches(sb, context);

        if (context.Notes.Count > 0)
        {
            sb.AppendLine("-- 过程消息 --");
            foreach (string note in context.Notes)
            {
                sb.AppendLine("- " + note);
            }

            sb.AppendLine();
        }

        sb.AppendLine("============================================================");
        sb.AppendLine("说明：空行与合并续行不单独成条，但正文已并入上一条 entry，不构成数据丢失。");
        sb.AppendLine("============================================================");

        string directory = ResolveLogDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, BuildFileName(context.Site, context.EquipmentId, context.StartedAt));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    private static void AppendExtractedFiles(StringBuilder sb, PipelineResult? pipeline)
    {
        List<ExtractedFile> files = pipeline?.Extract?.Files?.ToList() ?? new List<ExtractedFile>();
        sb.AppendLine("-- 解压出的文件清单（" + files.Count.ToString(CultureInfo.InvariantCulture) + "）--");
        if (files.Count == 0)
        {
            sb.AppendLine("（无：压缩包未解压或解压失败）");
            sb.AppendLine();
            return;
        }

        int index = 0;
        foreach (ExtractedFile file in files)
        {
            index++;
            sb.AppendLine(" " + index.ToString(CultureInfo.InvariantCulture) + ". " + file.RelativePath
                          + "  " + FormatBytes(file.Bytes)
                          + "（" + file.Bytes.ToString(CultureInfo.InvariantCulture) + " 字节）");
        }

        List<InventoryItem> inflated = pipeline is null
            ? new List<InventoryItem>()
            : pipeline.Items.Where(item => item.InflatedFromGZip).ToList();
        if (inflated.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("-- 包内 gzip 解出的 .log（" + inflated.Count.ToString(CultureInfo.InvariantCulture) + "）--");
            int inflatedIndex = 0;
            foreach (InventoryItem item in inflated)
            {
                inflatedIndex++;
                sb.AppendLine(" " + inflatedIndex.ToString(CultureInfo.InvariantCulture) + ". " + item.RelativePath
                              + "  " + FormatBytes(item.Bytes)
                              + "（" + item.Bytes.ToString(CultureInfo.InvariantCulture) + " 字节）");
            }
        }

        sb.AppendLine();
    }

    private static void AppendIncludedFiles(StringBuilder sb, PipelineResult? pipeline)
    {
        IReadOnlyList<InventoryItem> included = pipeline?.IncludedItems ?? new List<InventoryItem>();
        sb.AppendLine("-- 参与补采的文件（" + included.Count.ToString(CultureInfo.InvariantCulture) + "）--");
        if (included.Count == 0)
        {
            sb.AppendLine("（无）");
            sb.AppendLine();
            return;
        }

        int index = 0;
        foreach (InventoryItem item in included)
        {
            index++;
            ScanResult? scan = item.Scan;
            sb.AppendLine("[" + index.ToString(CultureInfo.InvariantCulture) + "] " + item.DisplayName);
            sb.AppendLine("    绝对路径：" + item.FullPath);
            sb.AppendLine("    文件大小：" + FormatBytes(item.Bytes)
                          + "（" + item.Bytes.ToString(CultureInfo.InvariantCulture) + " 字节）");
            sb.AppendLine("    site：" + Show(item.Site));
            sb.AppendLine("    equipment_id：" + Show(item.EquipmentId));
            sb.AppendLine("    元数据来源：" + Show(item.MetadataSource));
            sb.AppendLine("    filename label 实际值：" + Show(item.FileNameLabel));
            sb.AppendLine("    总行数：" + (scan?.TotalLines ?? 0).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("    可推送条目：" + (scan?.PushedEntryCount ?? 0).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("    未推送行：" + (scan?.UnpushedLineCount ?? 0).ToString(CultureInfo.InvariantCulture)
                          + "（空行 " + (scan?.EmptyUnpushedCount ?? 0).ToString(CultureInfo.InvariantCulture)
                          + " / 合并续行 " + (scan?.ContinuationUnpushedCount ?? 0).ToString(CultureInfo.InvariantCulture)
                          + " / 孤立行 " + (scan?.OrphanUnpushedCount ?? 0).ToString(CultureInfo.InvariantCulture) + "）");
            sb.AppendLine("    批次：" + item.BatchCount.ToString(CultureInfo.InvariantCulture)
                          + " 批（合计 " + FormatBytes(item.BatchBytes) + "）");
            sb.AppendLine("    结果：" + Show(item.ResultText));
            sb.AppendLine();
        }
    }

    private static void AppendSkippedFiles(StringBuilder sb, PipelineResult? pipeline)
    {
        List<InventoryItem> skipped = pipeline?.Items?.Where(i => !i.Included).ToList() ?? new List<InventoryItem>();
        sb.AppendLine("-- 跳过补采的文件（" + skipped.Count.ToString(CultureInfo.InvariantCulture) + "）--");
        if (skipped.Count == 0)
        {
            sb.AppendLine("（无）");
            sb.AppendLine();
            return;
        }

        int index = 0;
        foreach (InventoryItem item in skipped)
        {
            index++;
            sb.AppendLine("[" + index.ToString(CultureInfo.InvariantCulture) + "] " + item.DisplayName);
            sb.AppendLine("    原因：" + Show(item.SkipReason));
        }

        sb.AppendLine();
    }

    private static void AppendBatches(StringBuilder sb, TraceLogContext context)
    {
        int total = context.Pushes.Sum(p => p.Summary.Records.Count);
        sb.AppendLine("-- 批次明细（" + total.ToString(CultureInfo.InvariantCulture) + "）--");
        if (total == 0)
        {
            sb.AppendLine("（无：未向 Loki 发送任何批次）");
            sb.AppendLine();
            return;
        }

        foreach (TracePushDetail push in context.Pushes)
        {
            foreach (PushBatchRecord record in push.Summary.Records)
            {
                sb.AppendLine("#" + record.BatchIndex.ToString(CultureInfo.InvariantCulture)
                              + " 文件：" + Show(string.IsNullOrEmpty(push.FileName) ? record.FileName : push.FileName)
                              + " | 条目：" + record.EntryCount.ToString(CultureInfo.InvariantCulture)
                              + " | 字节：" + FormatBytes(record.Bytes)
                              + "（" + record.Bytes.ToString(CultureInfo.InvariantCulture) + " 字节）"
                              + " | HTTP：" + record.StatusCode.ToString(CultureInfo.InvariantCulture)
                              + " | 耗时：" + record.ElapsedMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms"
                              + " | 尝试：" + record.Attempts.ToString(CultureInfo.InvariantCulture) + " 次"
                              + " | 结果：" + (record.Succeeded ? "成功" : "失败：" + Show(record.Message)));
            }
        }

        sb.AppendLine();
        foreach (TracePushDetail push in context.Pushes)
        {
            PushSummary summary = push.Summary;
            sb.AppendLine("文件汇总：" + Show(push.FileName)
                          + " | 批次 " + summary.TotalBatches.ToString(CultureInfo.InvariantCulture)
                          + "（成功 " + summary.SucceededBatches.ToString(CultureInfo.InvariantCulture)
                          + " / 失败 " + summary.FailedBatches.ToString(CultureInfo.InvariantCulture) + "）"
                          + " | 已写入 " + summary.PushedLines.ToString(CultureInfo.InvariantCulture) + " 条"
                          + " | 总耗时 " + summary.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s"
                          + " | 取消：" + (summary.Canceled ? "是" : "否"));
        }

        sb.AppendLine();
    }

    private static string SafeToken(string? value, string fallback)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return fallback;
        }

        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            text = text.Replace(invalid, '_');
        }

        return text.Replace(' ', '_');
    }

    private static string Show(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();

    private static string Format(DateTime value)
        => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatDuration(TimeSpan value)
        => value.TotalMinutes >= 1
            ? ((int)value.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " 分 "
              + value.Seconds.ToString(CultureInfo.InvariantCulture) + " 秒"
            : ((int)value.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " 秒";

    private static string FormatBytes(long bytes) => PipelineResult.FormatBytes(bytes);
}
