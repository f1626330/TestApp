namespace PMI.WPHTool.Api.Common;

/// <summary>
/// 与 Java hashCode 语义一致的稳定哈希。
///
/// <p>Java 侧 Test 分组节点的 spanId/id 由 <c>Math.abs((long) test.hashCode())</c> 得到，
/// 其中 hashCode 由 Lombok @Data 按对象全部字段生成，依赖对象身份与集合内部哈希，
/// 无法在 .NET 中逐位复现（页面仅把它当作 React key 与父引用使用）。
/// 本工程改用「名称 + 开始时间 + 子节点数」的确定性哈希，保证同一份数据每次生成的 id 稳定一致。
/// </summary>
public static class JavaHash
{
    /// <summary>等价 java.lang.String#hashCode。</summary>
    public static int StringHash(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }
        unchecked
        {
            var h = 0;
            foreach (var ch in text)
            {
                h = 31 * h + ch;
            }
            return h;
        }
    }

    /// <summary>稳定节点哈希（用于 Test 分组节点的 spanId / id）。</summary>
    public static long StableNodeHash(string? name, DateTime? start, int childCount)
    {
        var seed = (name ?? string.Empty) + "|" + TimeUtil.ToMsStr(start) + "|" + childCount;
        unchecked
        {
            var h = 17;
            foreach (var ch in seed)
            {
                h = 31 * h + ch;
            }
            h = 31 * h + childCount;
            return Math.Abs((long)h);
        }
    }
}
