using System.Text.Json.Serialization;

namespace PMI.WPHTool.Api.Models;

/// <summary>等价 com.wph.tool.model.WphSpan（表 wph_span）。字段顺序与 Java 一致。</summary>
public class WphSpan
{
    public long? Id { get; set; }
    public string? Name { get; set; }
    public string? TraceId { get; set; }
    public string? SpanId { get; set; }
    public string? ParentSpanId { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public string? Attributes { get; set; }
    public string? SpanEnum { get; set; }
    public string? SubName { get; set; }
}

/// <summary>等价 com.wph.tool.model.InspectionRunWafer（表 inspection_run_wafer，只读）。</summary>
public class InspectionRunWafer
{
    public long? Id { get; set; }
    public string? RunStartUniqKey { get; set; }
    public string? TestProps { get; set; }
}

/// <summary>等价 com.wph.tool.model.JobWaferHistory（表 job_wafer_history，只读）。</summary>
public class JobWaferHistory
{
    public long? Id { get; set; }
    public string? WaferRunningId { get; set; }
    public string? UniqueRunIds { get; set; }
}

/// <summary>等价 ParentSpanInfo：parentSpanId, childCount, startTime, lotId。</summary>
public class ParentSpanInfo
{
    public ParentSpanInfo()
    {
    }

    public ParentSpanInfo(string? parentSpanId, long childCount, DateTime? startTime, string? lotId)
    {
        ParentSpanId = parentSpanId;
        ChildCount = childCount;
        StartTime = startTime;
        LotId = lotId;
    }

    public string? ParentSpanId { get; set; }
    public long ChildCount { get; set; }
    public DateTime? StartTime { get; set; }
    public string? LotId { get; set; }
}

/// <summary>等价 ParentSpanStats：totalSpans, totalParents, actualStartTime, actualEndTime。</summary>
public class ParentSpanStats
{
    public long TotalSpans { get; set; }
    public long TotalParents { get; set; }
    public DateTime? ActualStartTime { get; set; }
    public DateTime? ActualEndTime { get; set; }
}

/// <summary>等价 ParentSpanPage：parents, stats。</summary>
public class ParentSpanPage
{
    public ParentSpanPage()
    {
    }

    public ParentSpanPage(List<ParentSpanInfo> parents, ParentSpanStats stats)
    {
        Parents = parents;
        Stats = stats;
    }

    public List<ParentSpanInfo> Parents { get; set; } = new();
    public ParentSpanStats Stats { get; set; } = new();
}

/// <summary>等价 SpanTreeNode。</summary>
public class SpanTreeNode
{
    public long? Id { get; set; }
    public string? Name { get; set; }
    public string? SpanId { get; set; }
    public string? ParentSpanId { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public string? Attributes { get; set; }
    public int? Level { get; set; }
    public bool? Expanded { get; set; }
    public long? Duration { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public List<SpanTreeNode>? Children { get; set; }

    public bool? HasChildren { get; set; }
    public string? StartTimeStr { get; set; }
    public string? EndTimeStr { get; set; }
}

/// <summary>等价 WphTimelineItem：taskName, start, attributes, end, spanId, startTimeStr, endTimeStr。</summary>
public class WphTimelineItem
{
    public string? TaskName { get; set; }
    public long? Start { get; set; }
    public string? Attributes { get; set; }
    public long? End { get; set; }
    public string? SpanId { get; set; }
    public string? StartTimeStr { get; set; }
    public string? EndTimeStr { get; set; }
}

/// <summary>等价 TraceSpanResponse：traceId, spans, wphTimelineItemList, tree, count。</summary>
public class TraceSpanResponse
{
    public string? TraceId { get; set; }
    public List<WphSpan> Spans { get; set; } = new();

    [JsonPropertyName("wphTimelineItemList")]
    public List<WphTimelineItem>? WphTimelineItemList { get; set; }

    public List<SpanTreeNode> Tree { get; set; } = new();
    public int Count { get; set; }
}

/// <summary>等价 RunStartTestDTO：testId, testName, thresholdMode。</summary>
public class RunStartTestDto
{
    public string? TestId { get; set; }
    public string? TestName { get; set; }
    public string? ThresholdMode { get; set; }
}

/// <summary>等价 WphSpanExcelRow：列名/列宽与 Java 导出文件保持一致。</summary>
public class WphSpanExcelRow
{
    public const int MaxCellLength = 32767;

    public long? Id { get; set; }
    public string? TraceId { get; set; }
    public string? SpanId { get; set; }
    public string? ParentSpanId { get; set; }
    public string? Name { get; set; }
    public string? SubName { get; set; }
    public string? SpanEnum { get; set; }
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public string? Attributes { get; set; }

    /// <summary>等价 WphSpanExcelRow#limit：单元格上限 32767 字符。</summary>
    public static string? Limit(string? text)
    {
        if (text == null)
        {
            return null;
        }
        return text.Length > MaxCellLength ? text.Substring(0, MaxCellLength) : text;
    }
}
