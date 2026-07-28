using Findy.Common.Configs;
using Findy.Common.Utils;
using System.Collections.ObjectModel;

namespace Findy.Assets.Converters
{
    public static class RegionManagerExtensions
    {
        public static IList<Tuple<string, string>> LoadPlugins(this IRegionManager _RegionManger, IPluginLoader<UserControl> pluginLoader, IList<PluginConfig> _PluginConfigs)
        {
            var viewPlugins = pluginLoader.LoadAll(_PluginConfigs);
            ObservableCollection<Tuple<string, string>> pluginCategories = [];
            foreach (var vp in viewPlugins)
            {
                var pluginType = vp.Item2.GetType();
                // 使用 FullName（含命名空间）作为唯一标识，避免不同插件 DLL 中
                // 类名相同时注册和导航发生冲突。
                _RegionManger.RegisterViewWithRegion("ContentRegion", pluginType);
                pluginCategories.Add(new Tuple<string, string>(vp.Item1, pluginType.FullName!));
            }

            return pluginCategories;
        }

    }
}
