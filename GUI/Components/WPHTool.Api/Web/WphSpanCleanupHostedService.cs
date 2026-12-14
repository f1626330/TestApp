using PMI.WPHTool.Api.Services;

namespace PMI.WPHTool.Api.Web;

/// <summary>
/// 等价 @Scheduled(cron = "0 0 2 * * ?") 的每日清理任务：
/// 每天 02:00 删除 start_time 早于「当前 - 90 天」当天 0 点的 wph_span 记录。
/// Quartz 的 cron 用 6 位（秒 分 时），因此等价为每天 2 点整触发。
/// </summary>
public class WphSpanCleanupHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WphSpanCleanupHostedService> _logger;

    public WphSpanCleanupHostedService(IServiceScopeFactory scopeFactory, ILogger<WphSpanCleanupHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeUntilNextRun();
            _logger.LogInformation("下一次 wph_span 清理任务将在 {Delay} 后执行（{Next}）",
                delay, TimeUtilLocal(DateTime.Now.Add(delay)));

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<WphSpanService>();
                await service.DeleteOldWphSpanDataAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // 定时任务异常不能终止后台循环，也不应影响接口
                _logger.LogError(ex, "清理 90 天前 wph_span 数据失败");
            }
        }
    }

    /// <summary>距下一个 02:00 的间隔。</summary>
    private static TimeSpan TimeUntilNextRun()
    {
        var now = DateTime.Now;
        var next = now.Date.AddHours(2);
        if (next <= now)
        {
            next = next.AddDays(1);
        }
        return next - now;
    }

    private static string TimeUtilLocal(DateTime value)
    {
        return $"{value.Year}年{value.Month:00}月{value.Day:00}日 {value.Hour:00}:{value.Minute:00}:{value.Second:00}";
    }
}
