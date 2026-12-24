using PMI.Common.Configs;
using PMI.Common.Utils.Interface;
using System.Runtime.Loader;

namespace PMI.Common.Utils
{
    public interface IPluginLoader<TPlugin> where TPlugin : class
    {
        IList<Tuple<string, TPlugin>> ViewPlugins { get; }
        IList<Tuple<string, TPlugin>> LoadAll(IList<PluginConfig> pluginConfigs);
        void UnloadAll();
    }

    public class PluginLoader<TPlugin> : IPluginLoader<TPlugin> where TPlugin : class
    {
        public IList<Tuple<string, TPlugin>> ViewPlugins { get; } = [];

        private readonly ITypeInjector _TypeInjector;
        private readonly IVersionRecorder _VersionRecorder;
        private readonly Func<Type, PluginConfig, TPlugin?> _Factory;
        private readonly List<AssemblyLoadContext> _loadContexts = [];
        private static readonly List<string> _allShadowDirs = [];

        public PluginLoader(ITypeInjector typeInjector, IVersionRecorder versionRecorder, Func<Type, PluginConfig, TPlugin?> factory)
        {
            _Factory = factory;
            _TypeInjector = typeInjector;
            _VersionRecorder = versionRecorder;

            // 应用启动时清理上次运行遗留的 shadow 目录（此时没有任何 ALC 锁定）
            CleanupOrphanShadowDirs();

            // 进程退出时清理本次运行产生的所有 shadow 目录（此时 ALC 已随进程销毁）
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                DeleteShadowDirs(_allShadowDirs);
            };
        }

        public IList<Tuple<string, TPlugin>> LoadAll(IList<PluginConfig> pluginConfigs)
        {
            // 创建本次 shadow 目录（带时间戳，每次 LoadAll 全新目录，旧的不删）
            var shadowDir = Path.Combine(Path.GetTempPath(), $"TestApp_Plugins_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}");
            Directory.CreateDirectory(shadowDir);
            ViewPlugins.Clear();
            foreach (var plugin in pluginConfigs)
            {
                try
                {
                    CopyFile(plugin.AssemblyFilePath, shadowDir);

                    Type? pluginType = _TypeInjector.GetDeviceType(plugin.PluginType, /*plugin.AssemblyFilePath*/shadowDir);
                    if (pluginType != null)
                    {
                        if (_Factory(pluginType, plugin) is TPlugin pluginObj)
                        {
                            ViewPlugins.Add(new Tuple<string, TPlugin>(plugin.PluginName, pluginObj));

                            _VersionRecorder.RecordVersion(pluginType.Assembly);
                        }
                    }
                }
                catch (IOException ex)
                {
                    Console.WriteLine($"Error occurred reading plugin file {plugin.PluginName}. \r\n {ex}");
                    //_Logger?.LogError(ex, "Error occurred reading plugin file {PluginName}.", plugin.PluginName);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to load plugin for {plugin.PluginName}. \r\n {ex}");
                    //_Logger?.LogError(ex, "Failed to load plugin for {PluginName}.", plugin.PluginName);
                }
            }

            _allShadowDirs.Add(shadowDir);
            return ViewPlugins;
        }

        public void UnloadAll()
        {
            ViewPlugins.Clear();
            _TypeInjector.UnloadAssemblies();
        }

        /// <summary>
        /// 清理 TEMP 下所有 TestApp_Plugins_* 孤儿目录。
        /// 仅在应用启动时调用，此时无 ALC 锁定。
        /// </summary>
        private void CleanupOrphanShadowDirs()
        {
            try
            {
                var temp = Path.GetTempPath();
                foreach (var dir in Directory.GetDirectories(temp, "TestApp_Plugins_*"))
                {
                    try { Directory.Delete(dir, recursive: true); }
                    catch { /* 其他进程实例可能正在使用，忽略 */ }
                }
            }
            catch { /* TEMP 不可访问，忽略 */ }
        }

        /// <summary>
        /// 删除指定 shadow 目录列表。进程退出时调用。
        /// </summary>
        private void DeleteShadowDirs(IEnumerable<string> dirs)
        {
            foreach (var dir in dirs)
            {
                try { Directory.Delete(dir, recursive: true); }
                catch { /* 尽力清理 */ }
            }
        }

        void CopyFile(string sourceFolder, string destFolder, bool overwrite = false)
        {
            DirectoryInfo dinfo = new DirectoryInfo(sourceFolder);
            foreach (FileSystemInfo f in dinfo.GetFileSystemInfos())
            {
                string destName = Path.Combine(destFolder, f.Name);
                if (f is FileInfo)
                {
                    if (!File.Exists(destName) || overwrite)
                    {
                        File.Copy(f.FullName, destName, overwrite);
                    }
                }
                else
                {
                    Directory.CreateDirectory(destName);
                    CopyFile(f.FullName, destName);
                }
            }
        }
    }
}
