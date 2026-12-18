using System.Globalization;

namespace PMI.LokiBackfillTool.Api.Common;

/// <summary>
/// 等价 com.wph.tool.common.DateUtils。
/// Java 侧使用 ZoneId.systemDefault()，本工程按 Java 服务的部署时区固定为 GMT+8。
/// 库中时间统一按 timestamp without time zone 读取（Kind=Unspecified），不做时区换算。
/// </summary>
public static class TimeUtil
{
    /// <summary>yyyy-MM-dd HH:mm:ss.SSS</summary>
    public const string MsFormat = "yyyy-MM-dd HH:mm:ss.fff";

    /// <summary>yyyy-MM-dd HH:mm:ss</summary>
    public const string SecFormat = "yyyy-MM-dd HH:mm:ss";

    private static readonly string[] ParseFormats =
    {
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd"
    };

    /// <summary>等价 DateUtils.parseDateTime：空白返回 null，解析失败抛异常（文案与 Java 一致）。</summary>
    public static DateTime? ParseDateTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var value = text.Trim();
        if (DateTime.TryParseExact(value, ParseFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
        {
            return DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
        }
        // 兼容带小数秒的 ISO 时间（Java 的 LocalDateTime.parse 默认解析器支持）
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose))
        {
            return DateTime.SpecifyKind(loose, DateTimeKind.Unspecified);
        }
        throw new ArgumentException("无法解析的日期时间：" + text);
    }

    /// <summary>等价 DateUtils.formatDateTime。</summary>
    public static string? FormatDateTime(DateTime? date)
    {
        return date?.ToString(SecFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>等价 DateUtils.toMsStr。</summary>
    public static string? ToMsStr(DateTime? date)
    {
        return date?.ToString(MsFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>等价 DateUtils.beginOfDay。</summary>
    public static DateTime? BeginOfDay(DateTime? date)
    {
        if (date == null)
        {
            return null;
        }
        return new DateTime(date.Value.Year, date.Value.Month, date.Value.Day, 0, 0, 0, DateTimeKind.Unspecified);
    }

    /// <summary>等价 DateUtils.offsetMillisecond。</summary>
    public static DateTime? OffsetMilliseconds(DateTime? date, long offsetMs)
    {
        return date?.AddMilliseconds(offsetMs);
    }

    /// <summary>
    /// 等价 Date#getTime()：真实 epoch 毫秒（UTC 基准）。
    /// 库内时间按 GMT+8 挂钟时间读入（Kind=Unspecified），换算成 epoch 时需减去 8 小时偏移，
    /// 与 Java「Date 存 epoch、按 GMT+8 展示」的口径一致，页面用 new Date(ms) 才能显示正确时间。
    /// </summary>
    public static long? ToUnixMillis(DateTime? date)
    {
        if (date == null)
        {
            return null;
        }
        return new DateTimeOffset(DateTime.SpecifyKind(date.Value, DateTimeKind.Unspecified), Gmt8)
            .ToUnixTimeMilliseconds();
    }

    /// <summary>毫秒时间戳格式化为本地时间字符串（页面展示用，等价 DateUtils.toMsStr(new Date(ms))）。</summary>
    public static string? FormatMillis(long? millis)
    {
        if (millis == null)
        {
            return null;
        }
        return DateTimeOffset.FromUnixTimeMilliseconds(millis.Value).ToOffset(Gmt8)
            .ToString(MsFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>Java 服务部署时区：GMT+8。</summary>
    public static readonly TimeSpan Gmt8 = TimeSpan.FromHours(8);
}
