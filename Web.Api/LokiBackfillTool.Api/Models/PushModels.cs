using System;
using System.Collections.Generic;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>推送参数。</summary>
public sealed class PushOptions
{
    public string BaseUrl { get; init; } = string.Empty;

    public string OrgId { get; init; } = string.Empty;

    /// <summary>写入 Loki 的 filename label 值（可与源文件真实路径不同）。</summary>
    public string FileNameLabel { get; init; } = string.Empty;

    /// <summary>用户在界面配置的 label 集合（不含 filename）。</summary>
    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();

    public int MaxLinesPerRequest { get; init; } = 1000;

    public int MaxBytesPerRequest { get; init; } = 4 * 1024 * 1024;

    public int MaxRetry { get; init; } = 3;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);
}

/// <summary>单次推送失败的明细。</summary>
public sealed class PushFailure
{
    public int BatchIndex { get; init; }

    public int FirstLineNumber { get; init; }

    public int LastLineNumber { get; init; }

    public int EntryCount { get; init; }

    public int StatusCode { get; init; }

    public string Message { get; init; } = string.Empty;
}

/// <summary>推送进度。</summary>
public sealed class PushProgress
{
    public string Phase { get; init; } = string.Empty;

    public double Percent { get; init; }

    public int PushedLines { get; init; }

    public int TotalLines { get; init; }

    public int BatchCount { get; init; }

    public int TotalBatches { get; init; }
}

/// <summary>单批次推送记录（供追溯日志输出条目数、字节数、HTTP 状态与耗时）。</summary>
public sealed class PushBatchRecord
{
    public int BatchIndex { get; init; }

    public string FileName { get; init; } = string.Empty;

    public int EntryCount { get; init; }

    public int Bytes { get; init; }

    public int StatusCode { get; init; }

    public double ElapsedMilliseconds { get; init; }

    public int Attempts { get; init; }

    public bool Succeeded { get; init; }

    public string Message { get; init; } = string.Empty;
}

/// <summary>推送结果汇总。</summary>
public sealed class PushSummary
{
    public int TotalBatches { get; set; }

    public int SucceededBatches { get; set; }

    public int FailedBatches { get; set; }

    public int PushedLines { get; set; }

    public bool Canceled { get; set; }

    public List<PushFailure> Failures { get; } = new();

    /// <summary>逐批次明细，按发送顺序追加。</summary>
    public List<PushBatchRecord> Records { get; } = new();

    public TimeSpan Elapsed { get; set; }
}
