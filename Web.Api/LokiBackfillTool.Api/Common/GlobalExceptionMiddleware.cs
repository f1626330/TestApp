using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PMI.LokiBackfillTool.Api.Common;

namespace PMI.LokiBackfillTool.Api.Web;

/// <summary>
/// 等价 Java @RestControllerAdvice 的全局异常处理：HTTP 200 + {code:1,message:...}。
/// </summary>
public class GlobalExceptionMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "接口执行异常：{Path}", context.Request.Path);

            if (context.Response.HasStarted)
            {
                throw;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json; charset=utf-8";

            var payload = Result.Error<object>(1, Describe(ex));
            await context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
        }
    }

    /// <summary>
    /// 等价 GlobalExceptionHandler#rootMessage：取异常链最底层且非空的消息（前端可见真实原因），
    /// 超过 300 字符截断为 300 + "..."；全为空时用异常类型名。
    /// </summary>
    private static string Describe(Exception ex)
    {
        string? detail = null;
        Exception? current = ex;
        var guard = 0;
        while (current != null && guard++ < 20)
        {
            var message = current.Message;
            if (!string.IsNullOrWhiteSpace(message))
            {
                detail = message.Trim();
            }
            current = current.InnerException;
        }
        detail ??= ex.GetType().Name;
        return detail.Length > 300 ? detail.Substring(0, 300) + "..." : detail;
    }
}
