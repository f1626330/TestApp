using PMI.LokiBackfillTool.Api.Abstractions;
using PMI.LokiBackfillTool.Api.Common;

namespace PMI.LokiBackfillTool.Api.Controllers;

/// <summary>
/// 应用级配置与连接探测端点（对应原 MainWindow 的 ApplySettingsToUi / ProbeConnectionAsync）。
/// </summary>
[ApiController]
[Route("api/app")]
public sealed class AppController : ControllerBase
{
    private readonly LokiSettingsProvider _settings;
    private readonly IArchivePicker _picker;
    private readonly BackfillJobService _jobs;

    public AppController(LokiSettingsProvider settings, IArchivePicker picker, BackfillJobService jobs)
    {
        _settings = settings;
        _picker = picker;
        _jobs = jobs;
    }

    /// <summary>界面初始化所需的全部选项：站点、设备、业务参数、旁路开关状态。</summary>
    [HttpGet("options")]
    public Result<object> GetOptions()
    {
        var settings = _settings.Current;
        var sites = settings.GetSiteOptions().ToList();
        var equipmentBySite = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in sites)
            equipmentBySite[site] = settings.GetEquipmentOptions(site).ToList();

        NoCache();

        return Result.Ok<object>(new
        {
            lokiUrl = settings.LokiUrl,
            tenantId = settings.TenantId,
            queryTimeoutSeconds = settings.QueryTimeoutSeconds,
            batchMaxEntries = settings.BatchMaxEntries,
            batchMaxBytes = settings.BatchMaxBytes,
            maxRetry = settings.MaxRetry,
            queryLimit = settings.QueryLimit,
            filenameLabel = settings.FilenameLabel,
            lastArchiveDirectory = settings.LastArchiveDirectory,
            verifyAfterPush = settings.VerifyAfterPush,
            siteOptions = sites,
            equipmentOptionsBySite = equipmentBySite,
            supportedExtensions = new[] { ".zip", ".tar.gz", ".tgz", ".gz" },
            pickerAvailable = _picker.IsAvailable,
            settingsPath = _settings.FilePath,
            mail = new
            {
                enabled = settings.EnableMailNotify,
                configured = !string.IsNullOrWhiteSpace(settings.SmtpHost)
                             && !string.IsNullOrWhiteSpace(settings.MailFrom)
                             && !string.IsNullOrWhiteSpace(settings.MailTo),
                description = MailNotifyService.DescribeConfiguration(settings),
            },
            share = new
            {
                enabled = settings.ShareUploadEnabled,
                rootPath = settings.ShareRootPath,
                description = ShareUploadService.DescribeConfiguration(settings),
            },
        });
    }

    /// <summary>回写界面偏好（最近目录、推送后校验开关）。</summary>
    [HttpPut("preferences")]
    public Result<object> UpdatePreferences([FromBody] AppPreferencesCommand command)
    {
        if (command is null)
            return Result.Error<object>(1, "请求体不能为空");

        var error = _settings.Save(settings =>
        {
            if (command.LastArchiveDirectory is not null)
                settings.LastArchiveDirectory = command.LastArchiveDirectory.Trim();

            if (command.VerifyAfterPush.HasValue)
                settings.VerifyAfterPush = command.VerifyAfterPush.Value;
        });

        if (error.Length > 0)
            return Result.Error<object>(1, "配置回写失败：" + error);

        return Result.Ok<object>(new
        {
            lastArchiveDirectory = _settings.Current.LastArchiveDirectory,
            verifyAfterPush = _settings.Current.VerifyAfterPush,
            settingsPath = _settings.FilePath,
        });
    }

    /// <summary>Loki 连通性探测（取 label 名称列表，失败不影响主流程）。</summary>
    [HttpGet("connection")]
    public async Task<Result<object>> ProbeConnectionAsync(CancellationToken cancellationToken)
    {
        var settings = _settings.Current;
        var timeoutSeconds = settings.QueryTimeoutSeconds <= 0 ? 30 : settings.QueryTimeoutSeconds;

        try
        {
            using var client = new LokiClient(settings.LokiUrl, settings.TenantId, TimeSpan.FromSeconds(timeoutSeconds));
            var result = await client.GetLabelsAsync(cancellationToken).ConfigureAwait(false);

            NoCache();

            if (result.IsSuccess)
            {
                return Result.Ok<object>(new
                {
                    reachable = true,
                    statusCode = result.StatusCode,
                    message = "Loki 可连通 · 租户 " + settings.TenantId + " · " + settings.LokiUrl,
                    lokiUrl = settings.LokiUrl,
                    tenantId = settings.TenantId,
                });
            }

            var reason = result.Error.Length > 0 ? result.Error : "HTTP " + result.StatusCode;
            return Result.Ok<object>(new
            {
                reachable = false,
                statusCode = result.StatusCode,
                message = "Loki 不可连通（" + reason + "）· 租户 " + settings.TenantId,
                lokiUrl = settings.LokiUrl,
                tenantId = settings.TenantId,
            });
        }
        catch (OperationCanceledException)
        {
            return Result.Error<object>(1, "Loki 连通性探测超时（" + timeoutSeconds + " 秒）");
        }
        catch (Exception ex)
        {
            return Result.Error<object>(1, "Loki 连通性探测失败：" + ex.Message);
        }
    }

    /// <summary>当前任务是否运行中（前端用于禁用按钮）。</summary>
    [HttpGet("busy")]
    public Result<object> GetBusy() => Result.Ok<object>(new { busy = _jobs.IsRunning });

    private void NoCache()
    {
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
    }
}

/// <summary>界面偏好回写入参。</summary>
public sealed class AppPreferencesCommand
{
    public string? LastArchiveDirectory { get; set; }

    public bool? VerifyAfterPush { get; set; }
}
