using PMI.LokiBackfillTool.Api.Common;

namespace PMI.LokiBackfillTool.Api.Controllers;

/// <summary>
/// 维护类端点（对应原 MainWindow 的 CleanupExtractLeftovers / CleanupExtractDirectoryAsync 的手动触发）。
/// 清理范围严格限定在程序目录下的 .extract，不会触及用户数据目录。
/// </summary>
[ApiController]
[Route("api/maintenance")]
public sealed class MaintenanceController : ControllerBase
{
    private readonly BackfillJobService _jobs;

    public MaintenanceController(BackfillJobService jobs)
    {
        _jobs = jobs;
    }

    /// <summary>清理解压残留目录，返回删除统计。</summary>
    [HttpPost("extract/cleanup")]
    public Result<object> CleanupExtract()
    {
        if (_jobs.IsRunning)
            return Result.Error<object>(1, "补采任务正在执行，暂不能清理解压目录");

        var cleanup = _jobs.CleanupExtract();

        return Result.Ok<object>(new
        {
            attempted = cleanup.Attempted,
            existed = cleanup.Existed,
            succeeded = cleanup.Succeeded,
            rootPath = cleanup.RootPath,
            scopePath = cleanup.ScopePath,
            deletedFiles = cleanup.DeletedFiles,
            freedBytes = cleanup.FreedBytes,
            deletedDirectories = cleanup.DeletedDirectories,
            rootRemoved = cleanup.RootRemoved,
            refusalReason = cleanup.RefusalReason,
            failures = cleanup.Failures,
            message = cleanup.RefusalReason.Length > 0
                ? "清理被拒绝：" + cleanup.RefusalReason
                : cleanup.Existed
                    ? "已清理解压目录 " + cleanup.ScopePath + "，删除 " + cleanup.DeletedFiles + " 个文件"
                    : "没有需要清理的解压目录",
        });
    }
}
