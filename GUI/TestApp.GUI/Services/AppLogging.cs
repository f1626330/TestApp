using Microsoft.Extensions.Logging;
using System.IO;

namespace TestApp.GUI.Services
{
    /// <summary>
    /// GUI 进程级日志设施（TestApp.GUI.App 持有）
    /// </summary>
    internal static class AppLogging
    {
        /// <summary>
        /// 应用日志文件名模板（按日滚动）。
        /// </summary>
        public const string FileNameTemplate = "TestApp.GUI.log";

        /// <summary>
        /// 创建 GUI 进程级日志工厂。初始化失败时退化到 Debug 输出，不影响应用启动。
        /// </summary>
        public static ILoggerFactory CreateLoggerFactory()
        {
            try
            {
                var logFolder = StartupConfiguration.StartupConfiguration.Load().LoggingService.LogFolder;
                if (!Directory.Exists(logFolder))
                {
                    Directory.CreateDirectory(logFolder);
                }

                if (Enum.TryParse<LogLevel>(StartupConfiguration.StartupConfiguration.Load().LoggingService.MinLogLevel, out LogLevel minLogLevel))
                {
                    minLogLevel = LogLevel.Debug;
                }

                return LoggerFactory.Create(builder => builder
                    .SetMinimumLevel(minLogLevel)
                    .AddFile(Path.Combine(logFolder, FileNameTemplate)));
            }
            catch
            {
                return LoggerFactory.Create(builder => builder.AddDebug());
            }
        }
    }
}
