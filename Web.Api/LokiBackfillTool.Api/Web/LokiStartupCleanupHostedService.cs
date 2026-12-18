namespace PMI.LokiBackfillTool.Api.Web;

/// <summary>
/// 启动期清理上次异常退出遗留的解压目录
/// 清理范围被 ExtractCleanupService 限定在程序目录 .extract 之下，不会影响用户数据。
/// </summary>
public sealed class LokiStartupCleanupHostedService : IHostedService
{
    private readonly IOptions<LokiApiOptions> _options;
    private readonly ILogger<LokiStartupCleanupHostedService> _logger;
    private readonly BackfillJobService _jobs;

    public LokiStartupCleanupHostedService(
        IOptions<LokiApiOptions> options,
        ILogger<LokiStartupCleanupHostedService> logger,
        BackfillJobService jobs)
    {
        _options = options;
        _logger = logger;
        _jobs = jobs;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Value.CleanupExtractOnStartup)
            return Task.CompletedTask;

        try
        {
            var cleanup = _jobs.CleanupExtractLeftovers();
            if (cleanup.RefusalReason.Length > 0)
            {
                _logger.LogInformation("启动清理跳过：{Reason}", cleanup.RefusalReason);
            }
            else if (cleanup.Existed)
            {
                _logger.LogInformation(
                    "启动清理完成：{Scope}，删除 {Files} 个文件、{Bytes} 字节",
                    cleanup.ScopePath,
                    cleanup.DeletedFiles,
                    cleanup.FreedBytes);
            }
        }
        catch (Exception ex)
        {
            // 清理失败不影响后端启动
            _logger.LogWarning(ex, "启动清理解压残留失败");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
