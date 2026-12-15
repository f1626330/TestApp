using System.Net.NetworkInformation;
using Findy.ConfigurationService.Hosting;
using Microsoft.Extensions.Logging;

namespace TestApp.GUI.Services
{
    /// <summary>
    /// GUI 进程内的 ConfigurationService 宿主（单体部署）。
    /// 启动时按 ServiceUrls 中登记的地址在进程内托管 gRPC 服务；
    /// 若该端口已由外部 ConfigurationService.exe 监听，则直接沿用外部服务，
    /// 保证“独立部署”与“单体部署”两种方式都能工作。
    /// </summary>
    internal sealed class ConfigurationGrpcHost
    {
        /// <summary>
        /// 停止内嵌服务的等待上限：超时后不再等待，交由进程退出释放端口与连接。
        /// </summary>
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger _logger;
        private EmbeddedConfigurationGrpcServer? _server;

        public ConfigurationGrpcHost(ILoggerFactory loggerFactory)
        {
            _loggerFactory = loggerFactory;
            _logger = loggerFactory.CreateLogger<ConfigurationGrpcHost>();
        }

        /// <summary>
        /// 是否由当前进程内嵌托管了配置服务。
        /// </summary>
        public bool IsEmbedded => _server is not null;

        /// <summary>
        /// 启动内嵌配置服务。失败时不会阻断 GUI 启动，客户端仍可连接外部服务。
        /// </summary>
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var serviceConfig = StartupConfiguration.StartupConfiguration.Load()?.ConfigurationService;
                if (serviceConfig is null)
                {
                    _logger.LogWarning("ServiceUrls 中未登记 ConfigurationService，跳过内嵌托管（客户端将依赖外部服务）。");
                    return;
                }

                if (IsPortListening(serviceConfig.Port))
                {
                    _logger.LogInformation("端口 {Port} 已有服务在监听，沿用外部 ConfigurationService，不重复托管。", serviceConfig.Port);
                    return;
                }

                // 通过 configureLogging 把 GUI 进程日志交给内嵌宿主：宿主的框架日志（Kestrel/gRPC）
                // 与 GUI 应用日志写入同一出口 TestApp.GUI-{Date}.log，不再单独产出 ConfigurationService.log。
                _server = await EmbeddedConfigurationGrpcServer.StartAsync(
                    serviceConfig.IpAddress,
                    serviceConfig.Port,
                    //configureLogging: logging => logging.AddProvider(new ForwardingLoggerProvider(_loggerFactory)),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                _logger.LogInformation("ConfigurationService 已启动：{Address}:{Port}", serviceConfig.IpAddress, serviceConfig.Port);
            }
            catch (Exception ex)
            {
                // 内嵌托管失败不阻断 GUI 启动，客户端仍可连接外部服务。
                _logger.LogError(ex, "ConfigurationService 启动失败，GUI 将继续启动。");
            }
        }

        /// <summary>
        /// 停止内嵌配置服务。
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            var server = _server;
            _server = null;
            if (server is not null)
            {
                _logger.LogInformation("正在停止 ConfigurationService。");

                // 单体部署下宿主与本进程客户端的 HTTP/2 长连接会让 Kestrel 的停止等待阻塞
                // （同步前缀最长到 HostOptions.ShutdownTimeout），因此放到线程池并限时等待，
                // 避免阻塞 GUI 退出线程；端口在 Kestrel 停止监听阶段即释放。
                var stopTask = Task.Run(() => server.StopAsync(cancellationToken), CancellationToken.None);
                if (await Task.WhenAny(stopTask, Task.Delay(StopTimeout, CancellationToken.None))
                        .ConfigureAwait(false) != stopTask)
                {
                    _logger.LogWarning("ConfigurationService 停止等待超过 {Timeout}，端口随进程退出释放。", StopTimeout);
                    _ = stopTask.ContinueWith(
                        task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default);
                }
                else
                {
                    await stopTask.ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 判断端口是否已有监听者（外部独立服务是否已在运行）。
        /// </summary>
        private bool IsPortListening(int port)
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties()
                    .GetActiveTcpListeners()
                    .Any(endPoint => endPoint.Port == port);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "端口占用检测失败，按未占用处理。");
                return false;
            }
        }
    }
}
