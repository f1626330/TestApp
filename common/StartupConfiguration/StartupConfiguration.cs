using Findy.Common.Caching;
using System.Text.Json;

namespace StartupConfiguration
{
    /// <summary>
    /// Manage the startup configuration for all services.
    /// 
    /// </summary>
    public class StartupConfiguration
    {
        public static string Instrument { get; private set; } = "TestApp";
        static LoggingServiceConfiguration? _LoggingService;
        static List<ServiceConnectionConfiguration>? _ServiceConnectionConfigurations;

        public static StartupConfiguration? Load(string instrument = "TestApp")
        {
            Instrument = instrument;
            var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "ServiceUrls".ToLower()
                                                                    && p.Category.ToLower() == "System".ToLower()
                                                                    && p.Instrument.ToLower() == Instrument.ToLower());
            if (entity != null)
            {
                _ServiceConnectionConfigurations = JsonSerializer.Deserialize<List<ServiceConnectionConfiguration>>(entity.Value);
                return new StartupConfiguration();
            }

            return null;
        }

        public ServiceConnectionConfiguration? ConfigurationService => _ServiceConnectionConfigurations?.Find(sc => sc.ServiceName == "ConfigurationService");

        public LoggingServiceConfiguration? LoggingService
        {
            get
            {
                if (_LoggingService == null)
                {
                    var sc = _ServiceConnectionConfigurations?.Find(sc => sc.ServiceName == "LoggingService");
                    if (sc != null)
                    {
                        _LoggingService = new LoggingServiceConfiguration
                        {
                            ServiceName = sc.ServiceName,
                            IpAddress = sc.IpAddress,
                            Port = sc.Port,
                            UseConsole = true,
                            MinLogLevel = "Info",
                            LogFolder = "Findy/Log",
                            RetentionPeriod_days = 90,
                            MaxLogSize_MB = 100,
                        };

                        var entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "Default_MinLogLevel".ToLower()
                                                                                && p.Category.ToLower() == "Logger".ToLower()
                                                                                && p.Instrument.ToLower() == Instrument.ToLower());
                        if (!string.IsNullOrEmpty(entity?.Value))
                        {
                            _LoggingService.MinLogLevel = entity.Value;
                        }

                        entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "Default_RootPath".ToLower()
                                                                                && p.Category.ToLower() == "Logger".ToLower()
                                                                                && p.Instrument.ToLower() == Instrument.ToLower());
                        if (!string.IsNullOrEmpty(entity?.Value))
                        {
                            _LoggingService.LogFolder = entity.Value;
                        }

                        entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "Default_UseConsole".ToLower()
                                                                                && p.Category.ToLower() == "Logger".ToLower()
                                                                                && p.Instrument.ToLower() == Instrument.ToLower());
                        if (bool.TryParse(entity?.Value, out bool useConsole))
                        {
                            _LoggingService.UseConsole = useConsole;
                        }

                        entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "Default_MaxLogSizeMB".ToLower()
                                                                               && p.Category.ToLower() == "Logger".ToLower()
                                                                               && p.Instrument.ToLower() == Instrument.ToLower());
                        if (int.TryParse(entity?.Value, out int maxLogSize))
                        {
                            _LoggingService.MaxLogSize_MB = maxLogSize;
                        }

                        entity = ConfigCacheMgr.SqliteCache.FirstOrDefault(p => p.ParamName.ToLower() == "Default_RetentionPeriodDays".ToLower()
                                                                               && p.Category.ToLower() == "Logger".ToLower()
                                                                               && p.Instrument.ToLower() == Instrument.ToLower());
                        if (int.TryParse(entity?.Value, out int retentionPeriod))
                        {
                            _LoggingService.RetentionPeriod_days = retentionPeriod;
                        }
                    }
                }

                return _LoggingService;
            }
        }
    }

    public class ServiceConnectionConfiguration
    {
        public string? ServiceName { get; set; }
        public string? IpAddress { get; set; }
        public int Port { get; set; }
    }

    public class LoggingServiceConfiguration : ServiceConnectionConfiguration
    {
        public string? LogFolder { get; set; }
        public string? MinLogLevel { get; set; }
        public bool UseConsole { get; set; }
        public int RetentionPeriod_days { get; set; }
        public int MaxLogSize_MB { get; set; }
    }
}
