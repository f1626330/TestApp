using Microsoft.Extensions.Logging;

namespace Common.Utils
{
    public static class LoggerProvider
    {
        public static Dictionary<string, ILoggerFactory> LoggerFactoryDict { get; private set; } = [];

        /// <summary>
        /// 创建日志工厂。初始化失败时退化到 Debug 输出，不影响应用启动。
        /// </summary>
        public static ILoggerFactory GetLoggerFactory(string logFilename)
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

                if (!LoggerFactoryDict.ContainsKey(logFilename))
                {
                    return LoggerFactoryDict[logFilename] = LoggerFactory.Create(builder => builder
                                                                            .SetMinimumLevel(minLogLevel)
                                                                            .AddFile(Path.Combine(logFolder, logFilename)));
                }

                return LoggerFactoryDict[logFilename];

            }
            catch
            {
                return LoggerFactory.Create(builder => builder.AddDebug());
            }
        }

        public static ILogger<T> GetLogger<T>(string logFilename)
        {
            return GetLoggerFactory(logFilename).CreateLogger<T>();
        }
    }
}
