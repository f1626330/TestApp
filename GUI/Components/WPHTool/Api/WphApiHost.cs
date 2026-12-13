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
/// Mounts the WPHTool backend Web API onto the
/// in-process Kestrel server owned by <see cref="LocalApiHost"/>.
///
/// The page and the API share one origin (http://127.0.0.1:&lt;port&gt;), so the
/// original CORS policy and the fixed 18080 port are no longer needed.
/// Swagger is dropped as well (developer-only surface).
/// </summary>
internal static class WphApiHost
{
    /// <summary>Seed file embedded by WPHTool.csproj (LogicalName set explicitly).</summary>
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
    }

    /// <summary>
    /// Wires the API into the running host pipeline. Call right after
    /// WebApplication.Build() and before the static-resource catch-all route.
    /// </summary>
    public static void UseWphApi(this WebApplication app)
    {
        // middleware pipeline was:
        //   GlobalExceptionMiddleware -> UseCors -> Swagger -> MapControllers -> /actuator/health
        // CORS 由同源托管消除，Swagger 不进入桌面端；异常中间件保留。
        app.UseMiddleware<GlobalExceptionMiddleware>();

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
