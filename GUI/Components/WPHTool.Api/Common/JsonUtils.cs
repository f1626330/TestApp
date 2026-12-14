using System.Text.Json;

namespace PMI.WPHTool.Api.Common;

/// <summary>
/// 等价 com.wph.tool.common.JsonUtils：从 attributes 文本中取字段，解析失败一律返回 null（不抛异常）。
/// </summary>
public static class JsonUtils
{
    private static JsonDocument? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? GetString(string? json, string field)
    {
        using var doc = TryParse(json);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!doc.RootElement.TryGetProperty(field, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => value.GetRawText()
        };
    }

    public static long? GetLong(string? json, string field)
    {
        using var doc = TryParse(json);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!doc.RootElement.TryGetProperty(field, out var value))
        {
            return null;
        }
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetInt64(out var l):
                return l;
            case JsonValueKind.String when long.TryParse(value.GetString(), out var parsed):
                return parsed;
            default:
                return null;
        }
    }
}
