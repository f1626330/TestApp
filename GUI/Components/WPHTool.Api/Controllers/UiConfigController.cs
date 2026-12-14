using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Configuration;

namespace PMI.WPHTool.Api.Controllers;

/// <summary>
/// 前端功能开关下发接口：GET /api/config/features。
/// 取代原 WebContent/js/wph-config.js，开关统一由后端配置 Wph:Features:* 决定，
/// 插件内嵌与独立服务两种部署方式共用同一份实现与同一份配置模型。
/// </summary>
[ApiController]
[Route("api/config")]
public class UiConfigController : ControllerBase
{
    private readonly IOptionsMonitor<WphOptions> _options;
    private readonly ILogger<UiConfigController> _logger;

    public UiConfigController(IOptionsMonitor<WphOptions> options, ILogger<UiConfigController> logger)
    {
        _options = options;
        _logger = logger;
    }

    /// <summary>页面功能开关（前端据此控制按钮显隐）。</summary>
    [HttpGet("features")]
    public Result<Dictionary<string, object?>> Features()
    {
        try
        {
            var features = _options.CurrentValue.Features ?? new WphFeatureOptions();

            // 开关是部署期配置，禁止浏览器缓存旧值（原先改 wph-config.js 后必须 Ctrl+F5 的问题在这里解决）
            Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            Response.Headers.Pragma = "no-cache";

            return Result.Ok(new Dictionary<string, object?>
            {
                ["timeline"] = features.Timeline
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查询页面功能开关失败");
            return Result.Error<Dictionary<string, object?>>(1, "查询功能开关失败：" + ex.Message);
        }
    }
}
