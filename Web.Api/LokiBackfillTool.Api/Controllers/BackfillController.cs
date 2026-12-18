using PMI.LokiBackfillTool.Api.Common;

namespace PMI.LokiBackfillTool.Api.Controllers;

/// <summary>
/// 补采任务端点（对应原 MainWindow 的 StartBackfill_Click / Cancel_Click / 进度与状态栏）。
/// 语义被拆成三步：prepare（扫描，无写请求）→ start（二次确认后真实写 Loki）→ status（轮询）。
/// </summary>
[ApiController]
[Route("api/backfill")]
public sealed class BackfillController : ControllerBase
{
    private readonly BackfillJobService _jobs;

    public BackfillController(BackfillJobService jobs)
    {
        _jobs = jobs;
    }

    /// <summary>① 解压与扫描，返回待补采统计与二次确认文案；本步骤不向 Loki 写入任何数据。</summary>
    [HttpPost("prepare")]
    public async Task<Result<object>> PrepareAsync([FromBody] PrepareJobCommand? command, CancellationToken cancellationToken)
    {
        if (command is null)
            return Result.Error<object>(1, "请求体不能为空");

        try
        {
            var snapshot = await _jobs.PrepareAsync(command, cancellationToken).ConfigureAwait(false);
            return Result.Ok<object>(snapshot);
        }
        catch (ArgumentException ex)
        {
            return Result.Error<object>(1, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Result.Error<object>(1, ex.Message);
        }
    }

    /// <summary>② 二次确认后的真实推送（后台执行，立即返回）。</summary>
    [HttpPost("start")]
    public Result<object> Start([FromBody] StartJobCommand? command)
    {
        try
        {
            return Result.Ok<object>(_jobs.Start(command ?? new StartJobCommand()));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Error<object>(1, ex.Message);
        }
    }

    /// <summary>③ 取消当前任务。</summary>
    [HttpPost("cancel")]
    public Result<object> Cancel()
    {
        var accepted = _jobs.Cancel();
        return Result.Ok<object>(new
        {
            canceled = accepted,
            message = accepted ? "已发送取消请求" : "当前没有可取消的任务",
        });
    }

    /// <summary>④ 任务快照 + 增量日志（cursor 为上一次返回的 cursor，0 表示取全量）。</summary>
    [HttpGet("status")]
    public Result<object> Status([FromQuery] long cursor = 0)
    {
        NoCache();
        return Result.Ok<object>(_jobs.GetSnapshot(cursor));
    }

    private void NoCache()
    {
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
    }
}
