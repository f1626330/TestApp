using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>一次「压缩包补采准备」的完整结果：解压清单 + 逐文件扫描统计 + 批次切分。</summary>
public sealed class PipelineResult
{
    public string ArchivePath { get; init; } = string.Empty;

    public ExtractResult? Extract { get; init; }

    public List<InventoryItem> Items { get; } = new();

    public List<string> Messages { get; } = new();

    public string ExtractDir => Extract?.ExtractDir ?? string.Empty;

    /// <summary>参与补采且已完成扫描的文件。</summary>
    public IReadOnlyList<InventoryItem> IncludedItems
        => Items.Where(i => i.Included && i.Scan is not null).ToList();

    public int IncludedCount => Items.Count(i => i.Included && i.Scan is not null);

    public int SkippedCount => Items.Count(i => !i.Included);

    public int TotalLines => IncludedItems.Sum(i => i.Scan!.TotalLines);

    public int TotalEntries => IncludedItems.Sum(i => i.Scan!.PushedEntryCount);

    public int TotalUnpushedLines => IncludedItems.Sum(i => i.Scan!.UnpushedLineCount);

    public int TotalBatches => IncludedItems.Sum(i => i.BatchCount);

    public long TotalBatchBytes => IncludedItems.Sum(i => i.BatchBytes);

    /// <summary>清单汇总文本，供状态栏与报告使用。</summary>
    public string SummaryText
        => $"参与补采 {IncludedCount} 个 .log / 跳过 {SkippedCount} 个 · " +
           $"可推送 {TotalEntries} 条 · 分 {TotalBatches} 批（{FormatBytes(TotalBatchBytes)}） · " +
           $"未推送行 {TotalUnpushedLines} 行";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        double value = bytes;
        foreach (string unit in new[] { "KB", "MB", "GB" })
        {
            value /= 1024;
            if (value < 1024 || unit == "GB")
            {
                return value.ToString("F1", CultureInfo.InvariantCulture) + " " + unit;
            }
        }

        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}

/// <summary>
/// 压缩包补采流水线：
/// 解压到程序目录 extract 子目录 → 递归遍历 *.log（含包内 .log.gz 二次解压）
/// → 逐文件解析 site / equipment_id → 扫描统计未推送行 → 按配置上限切分批次。
/// 全流程只读源压缩包，不接触源日志目录，也不向 Loki 发送任何写请求；
/// 明细结果交由追溯日志（BackfillTraceLog）留痕，界面不再展示清单表格。
/// </summary>
public static class BackfillPipeline
{
    /// <summary>执行完整的本地准备流程（不推送）。</summary>
    public static async Task<PipelineResult> PrepareAsync(
        string archivePath,
        AppSettings settings,
        string? userSite,
        string? userEquipment,
        IProgress<string>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // 解压目录固定为程序内部临时目录（程序目录 .extract），不受任何配置项影响
        string extractRoot = ArchiveExtractor.ResolveExtractRoot();
        var messages = new List<string>();

        progress?.Report("正在解压压缩包…");
        ExtractResult extract = await ArchiveExtractor
            .ExtractAsync(archivePath, extractRoot, progress, token)
            .ConfigureAwait(false);

        messages.AddRange(extract.Messages);

        var result = new PipelineResult
        {
            ArchivePath = extract.ArchivePath,
            Extract = extract
        };
        result.Messages.AddRange(messages);

        var files = new List<(ExtractedFile File, bool FromGZip)>();
        foreach (ExtractedFile file in extract.Files)
        {
            files.Add((file, false));
        }

        // 压缩包内嵌 .log.gz：再解一层，产出同名 .log 后参与补采
        foreach (ExtractedFile gz in extract.Files.Where(
                     f => !f.IsLog && f.FileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            string inner = gz.FileName.Substring(0, gz.FileName.Length - 3);
            if (!ArchiveExtractor.IsLogFileName(inner))
            {
                continue;
            }

            try
            {
                string inflated = await ArchiveExtractor
                    .InflateGZipFileAsync(gz.FullPath, Path.GetDirectoryName(gz.FullPath) ?? extract.ExtractDir, token)
                    .ConfigureAwait(false);

                var info = new FileInfo(inflated);
                var item = new ExtractedFile
                {
                    FullPath = inflated,
                    RelativePath = Path.GetRelativePath(extract.ExtractDir, inflated),
                    FileName = info.Name,
                    Bytes = info.Length
                };
                files.Add((item, true));
                result.Messages.Add($"包内 gzip 已解出：{gz.RelativePath} → {item.RelativePath}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Messages.Add($"包内 gzip 解压失败：{gz.RelativePath}（{ex.Message}）");
            }
        }

        PushOptions batchOptions = CreatePushOptions(settings);

        foreach ((ExtractedFile file, bool fromGZip) in files.OrderBy(
                     f => f.File.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();

            var item = new InventoryItem
            {
                FileName = file.FileName,
                RelativePath = file.RelativePath,
                FullPath = file.FullPath,
                Bytes = file.Bytes,
                IsLog = ArchiveExtractor.IsLogFileName(file.FileName),
                InflatedFromGZip = fromGZip
            };

            if (!item.IsLog)
            {
                item.Included = false;
                item.SkipReason = item.FileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
                    ? "包内 gzip 原件，已解出同名 .log 后参与补采"
                    : "非 .log 文件（不参与补采）";
                item.ResultText = "已跳过";
                result.Items.Add(item);
                continue;
            }

            ResolvedMetadata meta = MetadataResolver.Resolve(
                extract.ArchiveFileName,
                file.FileName,
                file.RelativePath,
                settings,
                userSite,
                userEquipment);

            item.Site = meta.Site;
            item.EquipmentId = meta.EquipmentId;
            item.MetadataSource = meta.Source;
            item.FileNameLabel = MetadataResolver.ExpandFilenameLabel(
                settings.FilenameLabel,
                extract.ArchiveFileName,
                file.FileName,
                file.RelativePath,
                meta.Site,
                meta.EquipmentId);

            if (item.Site.Length == 0 && item.EquipmentId.Length == 0)
            {
                item.Included = false;
                item.SkipReason = "site / equipment_id 均未解析成功，且未在界面选择";
                item.ResultText = "已跳过";
                result.Messages.Add($"{item.RelativePath}：{item.SkipReason}");
                result.Items.Add(item);
                continue;
            }

            item.Included = true;
            progress?.Report($"扫描 {item.RelativePath}…");

            try
            {
                ScanResult scan = await LogFileScanner
                    .ScanAsync(file.FullPath, progress, token)
                    .ConfigureAwait(false);

                item.ApplyScan(scan);

                List<LogBatch> batches = BackfillRunner.BuildBatches(scan.Entries, batchOptions);
                item.BatchCount = batches.Count;
                item.BatchBytes = batches.Sum(b => (long)b.Bytes);
                item.ResultText = "待补采";

                if (meta.HasFallback)
                {
                    result.Messages.Add($"{item.RelativePath}：{meta.FallbackNote}");
                }

                if (scan.PushedEntryCount == 0)
                {
                    item.ResultText = "无可推送条目";
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                item.Included = false;
                item.SkipReason = "扫描失败：" + ex.Message;
                item.ResultText = "扫描失败";
                result.Messages.Add($"{item.RelativePath}：{item.SkipReason}");
            }

            result.Items.Add(item);
        }

        return result;
    }

    /// <summary>按 settings.json 生成批次上限与超时配置。</summary>
    public static PushOptions CreatePushOptions(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        int maxEntries = Math.Clamp(settings.BatchMaxEntries, 1, 1000);
        long maxBytes = Math.Clamp(settings.BatchMaxBytes, 64L * 1024, 4L * 1024 * 1024);

        return new PushOptions
        {
            BaseUrl = settings.LokiUrl,
            OrgId = settings.TenantId,
            MaxLinesPerRequest = maxEntries,
            MaxBytesPerRequest = (int)maxBytes,
            MaxRetry = Math.Max(0, settings.MaxRetry),
            Timeout = TimeSpan.FromSeconds(Math.Max(5, settings.QueryTimeoutSeconds))
        };
    }

    /// <summary>stream labels 仅含 site / equipment_id / filename，不再携带 equipment_type、application。</summary>
    public static Dictionary<string, string> BuildStreamLabels(InventoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (item.Site.Length > 0)
        {
            labels["site"] = item.Site;
        }

        if (item.EquipmentId.Length > 0)
        {
            labels["equipment_id"] = item.EquipmentId;
        }

        labels["filename"] = item.FileNameLabel;
        return labels;
    }
}
