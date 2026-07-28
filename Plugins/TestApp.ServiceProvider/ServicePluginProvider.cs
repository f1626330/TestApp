
using Findy.Common.Configs;
using Findy.Common.Utils;
using Findy.ConfigurationClient;
using Findy.ConfigurationService;
using TestApp.ServicePluginContract;

namespace TestApp.ServicePlugins
{
    public class ServicePluginProvider : IServicePluginProvider
    {
        IList<IServicePlugin> _ServicePlugins = [];

        IPluginLoader<IServicePlugin> _PluginLoader;
        public ServicePluginProvider(IConfigurationAccess configurationAccess, IPluginLoader<IServicePlugin> pluginLoader)
        {
            _PluginLoader = pluginLoader;
            var serviceConfigs = configurationAccess?.GetParams<PluginConfig>("ServicePluginConfig", CategoryType.System, true, [])!;
            var plugins = _PluginLoader.LoadAll(serviceConfigs);
            foreach (var item in plugins)
            {
                _ServicePlugins.Add(item.Item2);
            }
        }

        public T? GetService<T>() where T : IServicePlugin
        {
            foreach (var item in _ServicePlugins)
            {
                if (item is T service)
                {
                    return service;
                }
            }

            return default(T);
        }
    }
}
