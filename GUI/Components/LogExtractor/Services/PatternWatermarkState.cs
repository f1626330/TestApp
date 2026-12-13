namespace LogExtractor.Services;

/// <summary>
/// 匹配文本输入框水印的显示规则（WPF 无原生 placeholder，由叠加层实现）：
/// 仅在输入为空且没有键盘焦点时显示；获得焦点或输入任意字符后隐藏；清空后重新显示。
/// 该规则单独抽出，便于界面与自检（--selftest / --uiprobe）用同一份逻辑验证三种状态。
/// </summary>
public static class PatternWatermarkState
{
    /// <summary>固定水印文案。</summary>
    public const string WatermarkText = "支持正则表达式";

    public static bool ShouldShow(string? text, bool hasKeyboardFocus)
    {
        return string.IsNullOrEmpty(text) && !hasKeyboardFocus;
    }

    /// <summary>面向自检报告的状态描述。</summary>
    public static string Describe(string? text, bool hasKeyboardFocus)
    {
        return ShouldShow(text, hasKeyboardFocus) ? "可见" : "隐藏";
    }
}
