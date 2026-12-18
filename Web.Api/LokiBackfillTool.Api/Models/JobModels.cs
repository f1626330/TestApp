namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>补采任务状态机（等价原 MainWindow 的 _busy + 状态栏语义）。</summary>
public enum BackfillJobState
{
    /// <summary>空闲，可开始新的补采。</summary>
    Idle,

    /// <summary>正在解压与扫描（不产生任何写请求）。</summary>
    Preparing,

    /// <summary>扫描完成，等待用户确认部署。</summary>
    Prepared,

    /// <summary>正在向 Loki 推送。</summary>
    Pushing,

    /// <summary>全部批次成功。</summary>
    Succeeded,

    /// <summary>部分批次失败或条目不齐。</summary>
    PartiallyFailed,

    /// <summary>失败。</summary>
    Failed,

    /// <summary>已取消。</summary>
    Canceled,
}

/// <summary>一条界面日志（前端按 seq 增量拉取）。</summary>
public sealed class JobLogLine
{
    public long Seq { get; init; }

    /// <summary>本地时间 HH:mm:ss。</summary>
    public string Time { get; init; } = string.Empty;

    /// <summary>日志标签，例如 [扫描]、[推送]、[校验]。</summary>
    public string? Tag { get; init; }

    public string Text { get; init; } = string.Empty;
}

/// <summary>参与补采的单个文件摘要。</summary>
public sealed class PipelineItemBrief
{
    public string FileName { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string FullPath { get; init; } = string.Empty;

    public long Bytes { get; init; }

    public string ResultText { get; init; } = string.Empty;
}

/// <summary>扫描结果摘要（等价 MainWindow 中用到的那部分 PipelineResult 字段）。</summary>
public sealed class PipelineBrief
{
    public string ArchivePath { get; init; } = string.Empty;

    public string ExtractDir { get; init; } = string.Empty;

    public int IncludedCount { get; init; }

    public int SkippedCount { get; init; }

    public int TotalEntries { get; init; }

    public int TotalUnpushedLines { get; init; }

    public int TotalBatches { get; init; }

    public long TotalBatchBytes { get; init; }

    public string SummaryText { get; init; } = string.Empty;

    public IReadOnlyList<string> Messages { get; init; } = Array.Empty<string>();

    public IReadOnlyList<PipelineItemBrief> Items { get; init; } = Array.Empty<PipelineItemBrief>();
}

/// <summary>前端轮询使用的任务快照。</summary>
public sealed class BackfillJobSnapshot
{
    public BackfillJobState State { get; init; }

    /// <summary>状态的中文短语，前端直接展示。</summary>
    public string StateText { get; init; } = string.Empty;

    public string JobId { get; init; } = string.Empty;

    public string ArchivePath { get; init; } = string.Empty;

    public string Site { get; init; } = string.Empty;

    public string EquipmentId { get; init; } = string.Empty;

    public double Percent { get; init; }

    public string StatusText { get; init; } = string.Empty;

    public int PushedLines { get; init; }

    public int TotalLines { get; init; }

    public int TotalBatches { get; init; }

    public int FailedBatches { get; init; }

    public string Outcome { get; init; } = string.Empty;

    public string StartedAtText { get; init; } = string.Empty;

    public string FinishedAtText { get; init; } = string.Empty;

    /// <summary>推送前二次确认的主文案（真实写入 N 条日志，不可撤销）。</summary>
    public string ConfirmationText { get; init; } = string.Empty;

    /// <summary>推送前二次确认的明细文案。</summary>
    public string ConfirmationDetail { get; init; } = string.Empty;

    public string TraceLogPath { get; init; } = string.Empty;

    public string MailStatus { get; init; } = string.Empty;

    public string ShareStatus { get; init; } = string.Empty;

    public PipelineBrief? Pipeline { get; init; }

    /// <summary>本次拉取到的日志行（仅 seq &gt; cursor 的部分）。</summary>
    public IReadOnlyList<JobLogLine> Lines { get; init; } = Array.Empty<JobLogLine>();

    /// <summary>下一次轮询应携带的 cursor。</summary>
    public long Cursor { get; init; }

    /// <summary>任务是否处于运行中（Preparing / Pushing）。</summary>
    public bool Running => State is BackfillJobState.Preparing or BackfillJobState.Pushing;
}

/// <summary>准备阶段入参。</summary>
public sealed class PrepareJobCommand
{
    public string? ArchivePath { get; set; }

    public string? Site { get; set; }

    public string? EquipmentId { get; set; }
}

/// <summary>启动阶段入参（回传准备阶段拿到的 JobId，防止误触发）。</summary>
public sealed class StartJobCommand
{
    public string? JobId { get; set; }
}
