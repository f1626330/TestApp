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
    /// <summary>Seed file embedded by PMI.WPHTool.Api.csproj (LogicalName set explicitly).</summary>
    private const string DefaultConfigResource = "PMI.WPHTool.Api.config.wph-machines.json";

    /// <summary>Same default as the standalone service (WphOptions.ConfigFile).</summary>
    private const string DefaultConfigFile = "config/wph-machines.json";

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

        EnsureMachineConfigFile(app.Services);
        app.Services.GetRequiredService<MachineConfigService>().Init();

        app.MapControllers();

        // 等价 actuator health，保留为存活探针。
        app.MapGet("/actuator/health", () => Results.Json(new Dictionary<string, object?>
        {
            ["status"] = "UP"
        }));
    }

    /// <summary>
    /// The standalone service shipped config/wph-machines.json next to the exe.
    /// Keep the same runtime layout: seed the file on first run from the
    /// embedded default so a fresh GUI install still has a machine entry.
    /// </summary>
    private static void EnsureMachineConfigFile(IServiceProvider services)
    {
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("PMI.WPHTool.Api");

        try
        {
            var options = services.GetRequiredService<IOptions<WphOptions>>().Value;
            var configured = string.IsNullOrWhiteSpace(options.ConfigFile)
                ? DefaultConfigFile
                : options.ConfigFile;

            var path = Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(AppContext.BaseDirectory, configured);

            if (File.Exists(path))
                return;

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using var seed = typeof(WphApiHost).Assembly.GetManifestResourceStream(DefaultConfigResource);
            if (seed is null)
            {
                logger?.LogWarning("机台配置默认资源缺失: {Resource}", DefaultConfigResource);
                return;
            }

            using var target = File.Create(path);
            seed.CopyTo(target);

            logger?.LogInformation("已生成机台配置文件: {Path}", path);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "机台配置文件初始化失败，将使用内存机台列表");
        }
    }
}
