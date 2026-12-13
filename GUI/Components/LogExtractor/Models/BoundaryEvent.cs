namespace LogExtractor.Models;

/// <summary>区间边界类型。</summary>
public enum BoundaryKind
{
    /// <summary>"Light Train Start, before train illumination brightness:"。</summary>
    LightTrainStart,

    /// <summary>"Light Train Completed, after train illumination brightness:"。</summary>
    LightTrainCompleted,

    /// <summary>"inspect recipe start &lt;序号&gt; &lt;run_id&gt;"。</summary>
    RunStart
}

/// <summary>一条区间边界日志行。</summary>
public sealed class BoundaryEvent
{
    public BoundaryKind Kind { get; init; }

    public DateTime Timestamp { get; init; }

    public string Sid { get; init; } = string.Empty;

    public string Thread { get; init; } = string.Empty;

    /// <summary>仅 RunStart 有效：从行内解析出的 run_id。</summary>
    public string RunId { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;

    public int FileOrder { get; init; }

    public int LineNumber { get; init; }
}
