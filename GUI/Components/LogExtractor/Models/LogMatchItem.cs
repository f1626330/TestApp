using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LogExtractor.Models;

/// <summary>
/// 一条命中「时间区间 + 匹配文本/正则」的日志行。
/// ListBox 中默认只显示行头（时间戳 + 线程 + 截断摘要），完整原始行保存在 <see cref="RawLine"/>。
/// </summary>
public sealed class LogMatchItem : INotifyPropertyChanged
{
    private bool _activeLightTrain;
    private bool _activeRun;
    private string _activationNote = string.Empty;

    /// <summary>行首时间戳（无法解析时为 default）。</summary>
    public DateTime Timestamp { get; init; }

    public string Level { get; init; } = string.Empty;

    /// <summary>日志线程名，如 http-nio-19999-exec-5。</summary>
    public string Thread { get; init; } = string.Empty;

    public string Logger { get; init; } = string.Empty;

    /// <summary>日志前缀 JSON 中的 sid，用于会话（同一次训练 / 同一次 Run）关联。</summary>
    public string Sid { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;

    /// <summary>文件在全局时间顺序中的序号（0 起），检索完成后由边界索引回填。</summary>
    public int FileOrder { get; set; }

    /// <summary>该行在文件中的物理行号（1 起）。</summary>
    public int LineNumber { get; init; }

    /// <summary>原始日志行，不做任何裁剪或改写。</summary>
    public string RawLine { get; init; } = string.Empty;

    /// <summary>行头摘要（已截断、已压平换行）。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>该行是否位于某次 LightTrain 的 Start ~ Completed 区间内；false 时右键菜单「提取LightTrain日志」置灰。</summary>
    public bool ActiveLightTrain
    {
        get => _activeLightTrain;
        set
        {
            if (_activeLightTrain != value)
            {
                _activeLightTrain = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>该行是否位于某次 Run 的 inspect recipe start ~ run_id 最后出现 区间内；false 时右键菜单「提取Run日志」置灰。</summary>
    public bool ActiveRun
    {
        get => _activeRun;
        set
        {
            if (_activeRun != value)
            {
                _activeRun = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>区间判定说明（含降级原因），用于提示与状态栏。</summary>
    public string ActivationNote
    {
        get => _activationNote;
        set
        {
            if (_activationNote != value)
            {
                _activationNote = value;
                OnPropertyChanged();
            }
        }
    }

    public string TimestampText => Timestamp == default ? "(无时间戳)" : Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff");

    /// <summary>ListBox 显示文本：时间戳 + 线程 + 截断摘要。</summary>
    public string DisplayText => $"{TimestampText} [{Show(Thread)}] {Summary}";

    public string LocationText =>
        $"文件：{FilePath}    行号：{LineNumber}    sid={Show(Sid)}    提取判定：{ShowNote(ActivationNote)}";

    public string ToolTipText => $"{LocationText}\n{FilePath} 第 {LineNumber} 行";

    private static string ShowNote(string value) => string.IsNullOrEmpty(value) ? "(尚未判定)" : value;

    private static string Show(string? value) => string.IsNullOrEmpty(value) ? "(未知)" : value;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
