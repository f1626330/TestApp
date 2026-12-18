using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace PMI.LokiBackfillTool.Api;

/// <summary>
/// LokiBackfillTool 后端 Web API 的宿主接入点（对齐 WPHTool.Api 的 WphApiHost 组织方式）：
/// <c>AddLokiApiServices</c> 负责服务注册，<c>UseLokiApi</c> 负责中间件与路由接线。
/// 后端项目本身不依赖 WPF，可被 WPF 宿主、控制台或测试宿主复用。
/// </summary>
public static class LokiApiHost
{
    /// <summary>允许跨域访问时使用的策略名。</summary>
    public const string CorsPolicyName = "LokiApiCors";

    /// <summary>
    /// 注册 Loki 补采后端所需的全部服务：业务配置、控制器与 JSON 约定、任务编排服务、后台清理。
    /// </summary>
    public static IServiceCollection AddLokiApiServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions();
        services.Configure<LokiApiOptions>(configuration.GetSection(LokiApiOptions.SectionName));
        services.Configure<AppSettings>(configuration.GetSection("Loki"));

        // 业务配置快照 + 回写（config/loki-settings.json，缺失时由内嵌默认配置释放）
        services.AddSingleton(sp => new LokiSettingsProvider(
            sp.GetRequiredService<ILogger<LokiSettingsProvider>>()));

        // 文件选择能力由宿主替换实现；类库默认为无界面实现（宿主已注册时保留宿主实现）
        services.TryAddSingleton<IArchivePicker, HeadlessArchivePicker>();

        services.AddSingleton<BackfillJobService>();
        services.AddHostedService<LokiStartupCleanupHostedService>();

        services.AddCors(options =>
        {
            options.AddPolicy(CorsPolicyName, policy => policy
                .AllowAnyHeader()
                .AllowAnyMethod()
                .SetIsOriginAllowed(_ => true));
        });

        services
            .AddControllers()
            .AddApplicationPart(typeof(LokiApiHost).Assembly)
            .AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));

        return services;
    }

    /// <summary>
    /// 接入中间件与路由：统一异常处理、可选 CORS、配置文件兜底释放、控制器与健康检查。
    /// </summary>
    public static WebApplication UseLokiApi(this WebApplication app, bool enableCors = false)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<GlobalExceptionMiddleware>();

        if (enableCors)
            app.UseCors(CorsPolicyName);

        // 配置文件兜底释放：确保 config/loki-settings.json 存在，便于现场人工修改
        try
        {
            LokiSettingsLoader.EnsureSettingsFile();
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "释放默认配置文件失败，将继续使用内嵌配置");
        }

        app.MapControllers();

        app.MapGet("/actuator/health", (IHostEnvironment environment) => new
        {
            code = 0,
            message = "success",
            data = new
            {
                status = "UP",
                application = "LokiBackfillTool.Api",
                environment = environment.EnvironmentName,
                serverTime = DateTime.Now,
                processId = Environment.ProcessId,
            },
        });

        return app;
    }

    /// <summary>统一 JSON 约定：camelCase、忽略 null、中文不转义、Java 风格时间。</summary>
    private static void ConfigureJson(JsonSerializerOptions json)
    {
        json.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        json.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        json.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        json.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        json.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        json.Converters.Add(new JavaDateTimeConverter());
    }
}
