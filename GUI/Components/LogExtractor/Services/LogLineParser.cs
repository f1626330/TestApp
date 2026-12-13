using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LogExtractor.Services;

/// <summary>日志行头部信息（时间戳 / 级别 / 线程 / logger / JSON 前缀 / 正文）。</summary>
public sealed class LogLineHeader
{
    public DateTime Timestamp { get; set; }

    public string Level { get; set; } = string.Empty;

    public string Thread { get; set; } = string.Empty;

    public string Logger { get; set; } = string.Empty;

    public string Json { get; set; } = string.Empty;

    public string Sid { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// 日志行解析器。日志格式：
/// yyyy-MM-dd HH:mm:ss.fff LEVEL 线程 logger {"sid":"66",...} 正文
/// 单行长度可达数十万字符，解析必须做到 O(n) 且不抛异常。
/// </summary>
public static class LogLineParser
{
    /// <summary>默认匹配文本。</summary>
    public const string DefaultPattern = "LightTrainingUtils - doLightTrain param:";

    public const string DoLightTrainMarker = "doLightTrain param:";

    public const string LightTrainStartMarker = "Light Train Start, before train illumination brightness:";

    public const string LightTrainCompletedMarker = "Light Train Completed, after train illumination brightness:";

    public const string RunStartMarker = "inspect recipe start";

    private const string SidKey = "\"sid\":\"";

    /// <summary>
    /// Run 起始行中的 run_id，示例：inspect recipe start 1 20261126194859041。
    /// 实际日志中 run_id 形如 yyyyMMddHHmmssfff（17 位），此处放宽数字长度以兼容不同现场版本。
    /// </summary>
    private static readonly Regex RunIdRegex = new(
        @"inspect\s+recipe\s+start\s+\d+\s+(?<id>\d{10,32})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex RunIdFallbackRegex = new(
        @"inspect\s+recipe\s+start\s+(?<id>\d{10,32})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>解析行首时间戳；失败不抛异常。</summary>
    public static bool TryParseTimestamp(string? line, out DateTime timestamp)
    {
        timestamp = default;
        if (string.IsNullOrEmpty(line) || line.Length < 19)
        {
            return false;
        }

        if (!DateTime.TryParseExact(
                line.AsSpan(0, 19),
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime value))
        {
            return false;
        }

        if (line.Length >= 23 && line[19] == '.' && int.TryParse(line.AsSpan(20, 3), out int ms))
        {
            value = value.AddMilliseconds(ms);
        }

        timestamp = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return true;
    }

    /// <summary>解析完整行头部；格式不符返回 false，不抛异常。</summary>
    public static bool TryParseHeader(string? line, out LogLineHeader header)
    {
        header = new LogLineHeader();
        if (string.IsNullOrEmpty(line))
        {
            return false;
        }

        if (!TryParseTimestamp(line, out DateTime timestamp))
        {
            return false;
        }

        header.Timestamp = timestamp;

        int index = Math.Min(23, line.Length);
        if (index < line.Length && line[index] == ' ')
        {
            index++;
        }

        int space = line.IndexOf(' ', index);
        if (space < 0)
        {
            header.Message = line.Substring(index);
            return true;
        }

        header.Level = line.Substring(index, space - index);
        index = space + 1;

        space = line.IndexOf(' ', index);
        if (space < 0)
        {
            header.Thread = line.Substring(index);
            return true;
        }

        header.Thread = line.Substring(index, space - index);
        index = space + 1;

        space = line.IndexOf(' ', index);
        if (space < 0)
        {
            header.Logger = line.Substring(index);
            return true;
        }

        header.Logger = line.Substring(index, space - index);
        index = space + 1;

        if (index >= line.Length)
        {
            return true;
        }

        string rest = line.Substring(index);
        if (rest.Length > 0 && rest[0] == '{')
        {
            int end = FindJsonEnd(rest);
            if (end > 0)
            {
                header.Json = rest.Substring(0, end + 1);
                header.Sid = ExtractSid(header.Json);
                header.Message = rest.Substring(end + 1).TrimStart();
                return true;
            }
        }

        header.Message = rest;
        return true;
    }

    /// <summary>是否为 "Light Train Start" 边界行。</summary>
    public static bool IsLightTrainStart(string line)
        => line.Contains(LightTrainStartMarker, StringComparison.Ordinal);

    /// <summary>是否为 "Light Train Completed" 边界行（兼容无 LightTrainingService 前缀）。</summary>
    public static bool IsLightTrainCompleted(string line)
        => line.Contains(LightTrainCompletedMarker, StringComparison.Ordinal);

    /// <summary>是否为 "inspect recipe start" 边界行。</summary>
    public static bool IsRunStart(string line)
        => line.Contains(RunStartMarker, StringComparison.OrdinalIgnoreCase);

    /// <summary>从 Run 起始行中提取 run_id。</summary>
    public static bool TryExtractRunId(string line, out string runId)
    {
        runId = string.Empty;
        if (string.IsNullOrEmpty(line))
        {
            return false;
        }

        Match match = RunIdRegex.Match(line);
        if (!match.Success)
        {
            match = RunIdFallbackRegex.Match(line);
        }

        if (!match.Success)
        {
            return false;
        }

        runId = match.Groups["id"].Value;
        return runId.Length > 0;
    }

    /// <summary>从日志行前缀 JSON 中提取 sid。</summary>
    public static string ExtractSid(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return string.Empty;
        }

        int index = json.IndexOf(SidKey, StringComparison.Ordinal);
        if (index < 0)
        {
            return string.Empty;
        }

        int start = index + SidKey.Length;
        int end = json.IndexOf('"', start);
        return end < 0 ? string.Empty : json.Substring(start, end - start);
    }

    /// <summary>生成行头摘要：优先取正文，压平空白并截断。</summary>
    public static string BuildSummary(string rawLine, string message, int maxLength = 160)
    {
        string text = string.IsNullOrWhiteSpace(message) ? rawLine : message;
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        bool lastWasSpace = false;
        foreach (char c in text)
        {
            if (c == '\r' || c == '\n' || c == '\t' || c == ' ')
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            builder.Append(c);
            lastWasSpace = false;
            if (builder.Length > maxLength + 40)
            {
                break;
            }
        }

        string result = builder.ToString().Trim();
        if (result.Length > maxLength)
        {
            result = result.Substring(0, maxLength) + "…";
        }

        return result;
    }

    /// <summary>定位行内 JSON 对象的结束花括号位置（考虑字符串与转义），失败返回 -1。</summary>
    private static int FindJsonEnd(string text)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }

                    if (depth < 0)
                    {
                        return -1;
                    }

                    break;
            }
        }

        return -1;
    }
}
