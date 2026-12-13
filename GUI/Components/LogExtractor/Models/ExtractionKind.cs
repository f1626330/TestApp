namespace LogExtractor.Models;

/// <summary>提取类型。</summary>
public enum ExtractionKind
{
    /// <summary>Light Train Start ~ Light Train Completed。</summary>
    LightTrain,

    /// <summary>inspect recipe start ~ run_id 最后一次出现。</summary>
    Run
}
