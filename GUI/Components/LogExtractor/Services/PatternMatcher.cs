using System.Text.RegularExpressions;

namespace LogExtractor.Services;

/// <summary>匹配文本的解析结果。</summary>
public sealed class PatternPlan
{
    public string Pattern { get; init; } = string.Empty;

    public bool UseRegex { get; init; }

    public Regex? Regex { get; init; }

    /// <summary>正则语法无效而回退为字面量。</summary>
    public bool Degraded { get; init; }

    /// <summary>面向界面的模式说明。</summary>
    public string Note { get; init; } = string.Empty;

    public string ModeText => UseRegex ? "正则" : "字面量";
}

/// <summary>
/// 匹配文本自动识别：含正则元字符（\ ^ $ . | ? * + ( ) [ ] { }）按正则解释，否则按字面量子串包含。
/// 两种模式统一大小写不敏感；正则编译失败时自动降级为字面量并给出提示。
/// </summary>
public static class PatternMatcher
{
    private static readonly char[] MetaChars = { '\\', '^', '$', '.', '|', '?', '*', '+', '(', ')', '[', ']', '{', '}' };

    private const RegexOptions CommonOptions =
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(5);

    public static bool LooksLikeRegex(string? pattern)
    {
        return !string.IsNullOrEmpty(pattern) && pattern.IndexOfAny(MetaChars) >= 0;
    }

    public static PatternPlan Build(string? pattern)
    {
        string text = (pattern ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return new PatternPlan { Pattern = text, Note = "匹配文本为空。" };
        }

        if (!LooksLikeRegex(text))
        {
            return new PatternPlan
            {
                Pattern = text,
                UseRegex = false,
                Note = "按字面量匹配（子串包含，大小写不敏感）"
            };
        }

        try
        {
            var regex = new Regex(text, CommonOptions, MatchTimeout);
            return new PatternPlan
            {
                Pattern = text,
                UseRegex = true,
                Regex = regex,
                Note = "按正则表达式匹配（大小写不敏感）"
            };
        }
        catch (ArgumentException ex)
        {
            return new PatternPlan
            {
                Pattern = text,
                UseRegex = false,
                Degraded = true,
                Note = $"正则表达式无效（{ex.Message}），已降级为字面量匹配"
            };
        }
    }

    /// <summary>
    /// 空输入回退：输入框内容为空（或仅空白）时自动使用默认匹配文本，其余情况按输入原样解析。
    /// 默认文本本身不区分字面量/正则，仍由本类自动识别，既有检索能力不变。
    /// </summary>
    public static PatternPlan BuildWithFallback(string? pattern, out bool usedDefault)
    {
        string text = (pattern ?? string.Empty).Trim();
        usedDefault = text.Length == 0;
        return Build(usedDefault ? LogLineParser.DefaultPattern : text);
    }

    public static bool IsMatch(PatternPlan plan, string text)
    {
        if (plan.UseRegex && plan.Regex != null)
        {
            try
            {
                return plan.Regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        return text.Contains(plan.Pattern, StringComparison.OrdinalIgnoreCase);
    }
}
