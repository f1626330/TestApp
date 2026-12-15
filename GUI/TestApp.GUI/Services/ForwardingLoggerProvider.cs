using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TestApp.GUI.Services
{
    /// <summary>
    /// 把内嵌宿主的日志转发到 GUI 进程的日志工厂（TestApp.GUI-{Date}.log）。
    /// 由 <see cref="ConfigurationGrpcHost"/> 通过 EmbeddedConfigurationGrpcServer.StartAsync 的
    /// configureLogging 参数挂接，宿主自身不感知 GUI 的日志实现。
    /// </summary>
    internal sealed class ForwardingLoggerProvider : ILoggerProvider
    {
        private readonly ILoggerFactory _loggerFactory;
        private readonly ConcurrentDictionary<string, ForwardingLogger> _loggers = new(StringComparer.Ordinal);

        public ForwardingLoggerProvider(ILoggerFactory loggerFactory)
        {
            _loggerFactory = loggerFactory;
        }

        public ILogger CreateLogger(string categoryName)
            => _loggers.GetOrAdd(categoryName, name => new ForwardingLogger(_loggerFactory, name));

        public void Dispose() => _loggers.Clear();

        private sealed class ForwardingLogger : ILogger
        {
            private readonly ILoggerFactory _loggerFactory;
            private readonly string _categoryName;

            public ForwardingLogger(ILoggerFactory loggerFactory, string categoryName)
            {
                _loggerFactory = loggerFactory;
                _categoryName = categoryName;
            }

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                try
                {
                    // 宿主停止阶段 GUI 日志工厂可能已释放，转发失败不应影响退出流程。
                    _loggerFactory.CreateLogger(_categoryName).Log(logLevel, eventId, state, exception, formatter);
                }
                catch
                {
                    // 日志转发失败静默忽略。
                }
            }
        }
    }
}
