using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Findy.ConfigurationService.Hosting
{
    /// <summary>
    /// ConfigurationService 的 gRPC 服务装配入口。
    /// 独立宿主（ConfigurationService.exe）与内嵌宿主（TestApp.GUI.exe）共用同一套注册/映射/监听逻辑，
    /// 保证两种部署方式下对外暴露的端口、协议与路由完全一致。
    /// </summary>
    public static class ConfigurationGrpcServer
    {
        /// <summary>
        /// gRPC 根路由的提示文本（非 gRPC 客户端访问根路径时返回）。
        /// </summary>
        public const string RootResponse =
            "Communication with gRPC endpoints must be made through a gRPC client. To learn how to create a client, visit: https://go.microsoft.com/fwlink/?linkid=2086909";

        /// <summary>
        /// 注册 gRPC 服务与其实现。
        /// </summary>
        public static IServiceCollection AddConfigurationGrpcServer(this IServiceCollection services)
        {
            services.AddGrpc();
            services.AddSingleton<Services.ConfigurationService>();
            return services;
        }

        /// <summary>
        /// 映射 gRPC 服务端点与根路径提示。
        /// </summary>
        public static IEndpointRouteBuilder MapConfigurationGrpcServer(this IEndpointRouteBuilder endpoints)
        {
            endpoints.MapGrpcService<Services.ConfigurationService>();
            endpoints.MapGet("/", () => RootResponse);
            return endpoints;
        }

        /// <summary>
        /// 按 ServiceUrls 中登记的服务地址配置 Kestrel 监听：HTTP/2（无 TLS），端口与独立宿主一致。
        /// </summary>
        public static KestrelServerOptions ListenConfigurationGrpc(this KestrelServerOptions serverOptions, string? ipAddress, int port)
        {
            // 目前无 SSL 证书机制，只能使用 http + HTTP/2（gRPC 要求）。
            serverOptions.ConfigureEndpointDefaults(listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });

            var bindAddress = ResolveBindAddress(ipAddress);
            if (bindAddress is null || IPAddress.IsLoopback(bindAddress))
            {
                serverOptions.ListenLocalhost(port);
            }
            else
            {
                serverOptions.Listen(bindAddress, port);
            }

            return serverOptions;
        }

        /// <summary>
        /// 将 ServiceUrls 中的地址文本（如 "http://localhost"、"127.0.0.1"）解析为绑定地址。
        /// 返回 null 表示绑定回环地址。
        /// </summary>
        private static IPAddress? ResolveBindAddress(string? ipAddress)
        {
            if (string.IsNullOrWhiteSpace(ipAddress))
            {
                return null;
            }

            var text = ipAddress.Trim();
            if (text.Contains("://", StringComparison.Ordinal))
            {
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
                {
                    text = uri.Host;
                }
            }

            text = text.TrimEnd('/');

            if (string.Equals(text, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return IPAddress.TryParse(text, out var parsed) ? parsed : null;
        }
    }

    /// <summary>
    /// 进程内 gRPC 服务宿主：供 GUI 等宿主进程以单体方式托管 ConfigurationService。
    /// 与 ConfigurationService.exe 使用同一份服务实现与端点配置。
    /// </summary>
    public sealed class EmbeddedConfigurationGrpcServer : IAsyncDisposable
    {
        /// <summary>
        /// 单体部署下停止内嵌服务时等待优雅关闭的上限（端口早已停止监听）。
        /// </summary>
        private static readonly TimeSpan GracefulStopTimeout = TimeSpan.FromSeconds(1);

        private WebApplication? _app;

        private EmbeddedConfigurationGrpcServer(WebApplication app, int port, string? ipAddress)
        {
            _app = app;
            Port = port;
            IpAddress = ipAddress;
        }

        public int Port { get; }

        public string? IpAddress { get; }

        public bool IsRunning => _app is not null;

        /// <summary>
        /// 默认日志配置：写入 %ProgramData%\Findy\Log\ConfigurationService.log。
        /// 目录不可用时退化到 Debug 输出，避免日志初始化失败阻断服务启动。
        /// </summary>
        private static void ConfigureDefaultLogging(ILoggingBuilder logging)
        {
            try
            {
                var logFolder = StartupConfiguration.StartupConfiguration.Load()!.LoggingService!.LogFolder!;
                if (!Directory.Exists(logFolder))
                {
                    Directory.CreateDirectory(logFolder);
                }

                logging.AddFile(Path.Combine(logFolder, "ConfigurationService.log"));
            }
            catch (Exception)
            {
                logging.AddDebug();
            }
        }

        /// <summary>
        /// 启动内嵌 gRPC 服务。
        /// </summary>
        /// <param name="ipAddress">ServiceUrls 中登记的地址，如 "http://localhost"。</param>
        /// <param name="port">监听端口。</param>
        /// <param name="configureLogging">宿主提供的日志配置（通常挂接宿主自己的日志管道）。</param>
        public static async Task<EmbeddedConfigurationGrpcServer> StartAsync(
            string? ipAddress,
            int port,
            Action<ILoggingBuilder>? configureLogging = null,
            CancellationToken cancellationToken = default)
        {
            var options = new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
                ApplicationName = typeof(EmbeddedConfigurationGrpcServer).Assembly.GetName().Name,
                // 忽略宿主进程的命令行参数，避免宿主参数被 WebHost 解析。
                Args = Array.Empty<string>()
            };

            var builder = WebApplication.CreateBuilder(options);

            builder.WebHost.ConfigureKestrel(serverOptions => serverOptions.ListenConfigurationGrpc(ipAddress, port));

            // 单体部署下宿主与客户端同进程：退出时宿主自身持有的长连接会阻塞优雅关闭，
            // 这里压缩优雅关闭窗口，避免 GUI 退出被拖到默认 30 秒。
            builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));

            // 默认日志（Console/Debug）在 GUI 进程中无意义且会重复输出，交由宿主决定。
            builder.Logging.ClearProviders();

            if (configureLogging is null)
            {
                ConfigureDefaultLogging(builder.Logging);
            }
            else
            {
                configureLogging(builder.Logging);
            }

            builder.Services.AddConfigurationGrpcServer();

            var app = builder.Build();
            app.MapConfigurationGrpcServer();

            try
            {
                await app.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return new EmbeddedConfigurationGrpcServer(app, port, ipAddress);
        }

        /// <summary>
        /// 停止内嵌服务并释放资源。
        /// 单体部署下宿主与客户端同进程，客户端持有的 HTTP/2 长连接会让优雅关闭一直等到
        /// HostOptions.ShutdownTimeout（默认 30 秒）；这里只给有限窗口，超时后放弃等待，
        /// 端口在 Kestrel 停止监听阶段即已释放，进程退出后连接随之终止。
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            var app = Interlocked.Exchange(ref _app, null);
            if (app is null)
            {
                return;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(GracefulStopTimeout);

            try
            {
                await app.StopAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 退出路径上忽略停止异常与停等超时，避免影响宿主退出流程。
            }

            try
            {
                var disposeTask = app.DisposeAsync().AsTask();
                if (await Task.WhenAny(disposeTask, Task.Delay(GracefulStopTimeout, CancellationToken.None))
                        .ConfigureAwait(false) != disposeTask)
                {
                    // 释放超时：交由进程退出回收，异常在此观察掉，避免未观察异常。
                    _ = disposeTask.ContinueWith(
                        task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default);
                }
            }
            catch (Exception)
            {
                // 同上：退出路径不抛。
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
        }
    }
}
