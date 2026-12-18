using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>
/// 「补采/排除清单」一行：对应解压目录里的一个文件。
/// 记录是否参与补采、跳过原因、site / equipment_id 解析结果与来源、
/// 可推送条目数、未推送行分类计数、批次统计与推送结果。
/// </summary>
public sealed class InventoryItem : INotifyPropertyChanged
{
    private bool _included;
    private string _skipReason = string.Empty;
    private string _site = string.Empty;
    private string _equipmentId = string.Empty;
    private string _metadataSource = string.Empty;
    private string _fileNameLabel = string.Empty;
    private int _totalLines;
    private int _entryCount;
    private string _unpushedText = string.Empty;
    private int _batchCount;
    private long _batchBytes;
    private string _resultText = string.Empty;

    /// <summary>文件名（不含目录）。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>相对解压目录的路径。</summary>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>绝对路径。</summary>
    public string FullPath { get; init; } = string.Empty;

    /// <summary>文件字节数。</summary>
    public long Bytes { get; init; }

    /// <summary>是否以 .log 结尾（不区分大小写）。</summary>
    public bool IsLog { get; init; }

    /// <summary>是否由压缩包内的 .log.gz 二次解压得到。</summary>
    public bool InflatedFromGZip { get; init; }

    /// <summary>清单展示名（优先相对路径）。</summary>
    public string DisplayName => RelativePath.Length > 0 ? RelativePath : FileName;

    /// <summary>是否参与本次补采。</summary>
    public bool Included
    {
        get => _included;
        set
        {
            Set(ref _included, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IncludedText)));
        }
    }

    /// <summary>清单表格展示用的参与状态文本。</summary>
    public string IncludedText => Included ? "是" : "否";

    /// <summary>不参与补采的原因。</summary>
    public string SkipReason
    {
        get => _skipReason;
        set => Set(ref _skipReason, value);
    }

    /// <summary>最终使用的 site。</summary>
    public string Site
    {
        get => _site;
        set => Set(ref _site, value);
    }

    /// <summary>最终使用的 equipment_id。</summary>
    public string EquipmentId
    {
        get => _equipmentId;
        set => Set(ref _equipmentId, value);
    }

    /// <summary>site / equipment_id 的来源说明（压缩包名 / 日志名 / 用户选择 / 未解析）。</summary>
    public string MetadataSource
    {
        get => _metadataSource;
        set => Set(ref _metadataSource, value);
    }

    /// <summary>展开后的 filename label 值。</summary>
    public string FileNameLabel
    {
        get => _fileNameLabel;
        set => Set(ref _fileNameLabel, value);
    }

    /// <summary>源文件总行数。</summary>
    public int TotalLines
    {
        get => _totalLines;
        set => Set(ref _totalLines, value);
    }

    /// <summary>可推送条目数。</summary>
    public int EntryCount
    {
        get => _entryCount;
        set => Set(ref _entryCount, value);
    }

    /// <summary>未推送行分类计数文本（空行 / 合并续行 / 孤立行）。</summary>
    public string UnpushedText
    {
        get => _unpushedText;
        set => Set(ref _unpushedText, value);
    }

    /// <summary>按配置上限切分出的批次数。</summary>
    public int BatchCount
    {
        get => _batchCount;
        set => Set(ref _batchCount, value);
    }

    /// <summary>全部批次的字节合计。</summary>
    public long BatchBytes
    {
        get => _batchBytes;
        set => Set(ref _batchBytes, value);
    }

    /// <summary>推送 / 跳过结果说明，同步写入清单。</summary>
    public string ResultText
    {
        get => _resultText;
        set => Set(ref _resultText, value);
    }

    /// <summary>该文件的扫描结果（不参与序列化，也不作为清单列展示）。</summary>
    [JsonIgnore]
    public ScanResult? Scan { get; set; }

    /// <summary>把扫描统计写入清单行。</summary>
    public void ApplyScan(ScanResult scan)
    {
        Scan = scan;
        TotalLines = scan.TotalLines;
        EntryCount = scan.PushedEntryCount;
        UnpushedText =
            $"总 {scan.UnpushedLineCount}（空行 {scan.EmptyUnpushedCount} / 合并续行 {scan.ContinuationUnpushedCount} / 孤立行 {scan.OrphanUnpushedCount}）";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
