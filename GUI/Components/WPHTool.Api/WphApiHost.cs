using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PMI.WPHTool.Api.Common;
using PMI.WPHTool.Api.Configuration;
using PMI.WPHTool.Api.Data;
using PMI.WPHTool.Api.Services;
using PMI.WPHTool.Api.Web;

namespace PMI.WPHTool.Api;

/// <summary>
/// WPHTool 后端 Web API 的唯一装配入口，同一套代码支持两种部署方式：
///
/// 1) 插件内嵌：由 WPHTool 的 LocalApiHost 在 WPF 进程内启动 Kestrel，
///    页面与 API 同源（http://127.0.0.1:&lt;port&gt;），不需要 CORS；
/// 2) 独立后端服务：由 PMI.WPHTool.ApiService 的 Program 调用，
///    跨源访问场景传入 enableCors: true 即可。
///
/// Swagger 属于开发者表面，未纳入本装配入口。
/// </summary>
public static class WphApiHost
{
    /// <summary>
    /// Registers the controllers, business services and background workers
    /// </summary>
    public static void AddWphApiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<WphOptions>(configuration.GetSection(WphOptions.SectionName));

        // Same JSON contract as the standalone service:
        // camelCase, null 不输出, 非转义中文, Java 风格日期。
        services.AddControllers()
            .AddApplicationPart(typeof(WphApiHost).Assembly)
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                options.JsonSerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
                options.JsonSerializerOptions.Converters.Add(new JavaDateTimeConverter());
            });

        // 统一配置文件的落盘入口：机台增删改写回 wph-settings.json 的 DataSource 节点。
        services.AddSingleton<WphSettingsStore>();
        services.AddSingleton<MachineConfigService>();
        services.AddScoped<WphRepository>();
        services.AddScoped<WphSpanService>();
        services.AddHostedService<MachineProbeHostedService>();
        services.AddHostedService<WphSpanCleanupHostedService>();

        // 独立后端服务可能被跨源调用，策略在此注册；是否启用由 UseWphApi(enableCors) 决定，
        // 插件内嵌模式同源托管，不启用也不会产生开销。
        services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy => policy
                .AllowAnyOrigin()
                .AllowAnyHeader()
                .AllowAnyMethod());
        });
    }

    /// <summary>
    /// 把 API 接入已构建的宿主管道，须在 WebApplication.Build() 之后、
    /// 静态资源 catch-all 路由之前调用。
    /// </summary>
    /// <param name="app">宿主应用。</param>
    /// <param name="enableCors">
    /// 独立后端服务跨源部署时传 true；插件内嵌（页面与 API 同源）保持默认 false。
    /// </param>
    public static void UseWphApi(this WebApplication app, bool enableCors = false)
    {
        // 管道顺序：GlobalException -> (CORS) -> MapControllers -> /actuator/health
        app.UseMiddleware<GlobalExceptionMiddleware>();

        if (enableCors)
        {
            app.UseCors();
        }

        EnsureSettingsFile(app.Services);
        app.Services.GetRequiredService<MachineConfigService>().Init();

        app.MapControllers();

        // 等价 actuator health，保留为存活探针。
        app.MapGet("/actuator/health", () => Results.Json(new Dictionary<string, object?>
        {
            ["status"] = "UP"
        }));
    }

    /// <summary>
    /// 统一配置文件的兜底释放：wph-settings.json 既是 Options 配置源，也是机台数据源的持久化载体，
    /// 因此启动时必须确保它存在于宿主目录的 config 下（缺失时用程序集内嵌默认值生成）。
    ///
    /// <p>构建体系不复制该文件（避免给宿主工程引入构建变更），文件完全由运行期释放与维护；
    /// 已存在的现场配置不会被覆盖。
    /// </summary>
    private static void EnsureSettingsFile(IServiceProvider services)
    {
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("PMI.WPHTool.Api");

        try
        {
            var store = services.GetRequiredService<WphSettingsStore>();
            var existed = File.Exists(store.FilePath);

            WphSettingsLoader.EnsureSettingsFile(store.BaseDirectory);

            if (existed)
            {
                logger?.LogDebug("使用现网配置: {Path}", store.FilePath);
            }
            else
            {
                logger?.LogInformation("已生成默认配置: {Path}", store.FilePath);
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "配置初始化失败，将使用程序集内嵌默认值");
        }
    }
}
