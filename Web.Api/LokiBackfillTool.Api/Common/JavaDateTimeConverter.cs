using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PMI.LokiBackfillTool.Api.Common;

/// <summary>
/// 等价 Spring Boot Jackson 配置 date-format=yyyy-MM-dd HH:mm:ss（time-zone=GMT+8）：
/// 输出统一为「yyyy-MM-dd HH:mm:ss」的本地挂钟字符串，不带时区后缀、不出现毫秒。
/// 入参兼容 ISO 形式（yyyy-MM-ddTHH:mm:ss）与纯日期。
/// </summary>
public class JavaDateTimeConverter : JsonConverter<DateTime>
{
    private static readonly string[] Formats =
    {
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd"
    };

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }
        var text = reader.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }
        text = text.Trim();
        if (DateTime.TryParseExact(text, Formats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var exact))
        {
            return DateTime.SpecifyKind(exact, DateTimeKind.Unspecified);
        }
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose))
        {
            // 带 Z 或偏移的入参按 GMT+8 归一为挂钟时间
            if (loose.Kind == DateTimeKind.Utc)
            {
                return DateTime.SpecifyKind(loose.AddHours(8), DateTimeKind.Unspecified);
            }
            return DateTime.SpecifyKind(loose, DateTimeKind.Unspecified);
        }
        throw new JsonException("无法解析的日期时间：" + text);
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString(TimeUtil.SecFormat, CultureInfo.InvariantCulture));
    }
}
