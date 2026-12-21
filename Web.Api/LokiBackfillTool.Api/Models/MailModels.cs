using System;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>
/// 一次补采任务的邮件汇总上下文：字段与追溯日志保持一致，
/// 邮件正文只输出这些允许外发的内容，不含任何凭据、日志正文或原始行数据。
/// </summary>
public sealed class MailSummaryContext
{
    /// <summary>站点（如 PXW）。</summary>
    public string Site { get; init; } = string.Empty;

    /// <summary>设备号（如 BFI-200XT-2）。</summary>
    public string EquipmentId { get; init; } = string.Empty;

    /// <summary>压缩包文件名（不含目录）。</summary>
    public string ArchiveName { get; init; } = string.Empty;

    /// <summary>参与补采的文件数（已扫描的 .log 数）。</summary>
    public int FileCount { get; init; }

    /// <summary>可推送条目数（扫描统计）。</summary>
    public int PushableEntries { get; init; }

    /// <summary>成功推送条数（Loki 返回 2xx 的累计条目数）。</summary>
    public int PushedEntries { get; init; }

    /// <summary>未推送行数（空行 / 合并续行 / 孤立行，正文已并入上一条）。</summary>
    public int UnpushedLines { get; init; }

    /// <summary>失败批次数（推送失败或部分失败时的留痕）。</summary>
    public int FailedBatches { get; init; }

    /// <summary>补采开始时间。</summary>
    public DateTime StartedAt { get; init; } = DateTime.Now;

    /// <summary>补采结束时间。</summary>
    public DateTime FinishedAt { get; init; } = DateTime.Now;

    /// <summary>最终结果：成功 / 部分失败 / 失败 / 已取消。</summary>
    public string Outcome { get; init; } = string.Empty;

    /// <summary>本次补采追溯日志的绝对路径。</summary>
    public string TraceLogPath { get; init; } = string.Empty;

    /// <summary>压缩包在共享目录中的对外访问地址（共享 UNC / http，可直接打开）；未上传成功时为空。</summary>
    public string ShareAccessPath { get; init; } = string.Empty;

    /// <summary>共享上传状态短语（已上传 / 未上传：原因 / 失败：原因）。</summary>
    public string ShareStatus { get; init; } = string.Empty;

    /// <summary>补采耗时。</summary>
    public TimeSpan Elapsed => FinishedAt - StartedAt;
}

/// <summary>邮件发送结果（不抛出异常，失败原因只用于日志与状态栏）。</summary>
public sealed class MailSendResult
{
    /// <summary>是否已交给 SMTP 并被接受。</summary>
    public bool Success { get; set; }

    /// <summary>是否属于未发送（如配置缺失 / 未启用）。</summary>
    public bool Skipped { get; set; }

    /// <summary>状态短语：已发送 / 未发送 / 失败。</summary>
    public string Status { get; set; } = "未发送";

    /// <summary>失败或跳过原因（不含任何凭据）。</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>实际使用的邮件主题。</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>SMTP 端点描述，如 127.0.0.1:2525（SSL：否）。</summary>
    public string SmtpEndpoint { get; set; } = string.Empty;

    /// <summary>发件人。</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>收件人（多个以分号连接）。</summary>
    public string To { get; set; } = string.Empty;

    /// <summary>发送耗时（毫秒）。</summary>
    public double ElapsedMilliseconds { get; set; }

    /// <summary>一行式描述，供状态栏与追溯日志复用。</summary>
    public string Describe()
        => Success
            ? "已发送（" + Subject + "）"
            : (Skipped ? "未发送：" : "失败：") + Message;
}
