namespace PMI.LokiBackfillTool.Api.Common;

/// <summary>
/// 等价 com.wph.tool.common.Result：统一返回外壳 {code,message,data}。
/// code=0 表示成功，message="success"；失败 code=1。
/// </summary>
public class Result<T>
{
    public int Code { get; set; }
    public string? Message { get; set; }
    public T? Data { get; set; }
}

/// <summary>Result 的静态构造函数集合（等价 Result.ok / Result.error）。</summary>
public static class Result
{
    public static Result<T> Ok<T>(T? data)
    {
        return new Result<T> { Code = 0, Message = "success", Data = data };
    }

    public static Result<object> OkEmpty()
    {
        return new Result<object> { Code = 0, Message = "success", Data = null };
    }

    public static Result<T> Error<T>(int code, string? message)
    {
        return new Result<T> { Code = code, Message = message, Data = default };
    }
}
