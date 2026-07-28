using Findy.Common.Utils.Interface;
using System.Reflection;
using System.Runtime.Loader;

namespace Findy.Common.Utils
{
    /// <summary>
    /// A utility class that implements type injection.
    /// </summary>
    public class TypeInjector : ITypeInjector
    {
        /// <summary>
        /// 每个插件 DLL 使用独立的 AssemblyLoadContext，实现可卸载（collectible）。
        /// </summary>
        private sealed class PluginLoadContext : AssemblyLoadContext
        {
            private readonly AssemblyDependencyResolver _resolver;

            /// <summary>
            /// 插件 DLL 的完整文件路径，用于去重判断。
            /// </summary>
            public string PluginDllPath { get; }

            public PluginLoadContext(string pluginDllPath) : base(pluginDllPath, isCollectible: true)
            {
                PluginDllPath = pluginDllPath;
                _resolver = new AssemblyDependencyResolver(pluginDllPath);
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                // 优先共享默认 ALC 中已加载的程序集（如 PluginContract），
                // 避免类型身份分裂导致 IsAssignableFrom 失败。
                var defaultAsm = Default.Assemblies.FirstOrDefault(a =>
                    AssemblyName.ReferenceMatchesDefinition(assemblyName, a.GetName()));
                if (defaultAsm != null)
                    return null;

                var path = _resolver.ResolveAssemblyToPath(assemblyName);
                return path != null ? LoadFromAssemblyPath(path) : null;
            }

            protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            {
                var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
                return string.IsNullOrEmpty(path) ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
            }
        }

        private readonly IList<AssemblyLoadContext> loadedAssemblies = [];

        public IList<Tuple<string, Version>> InjectedAssemblyVersions
        {
            get
            {
                var assemblies = new List<Tuple<string, Version>>();
                foreach (var item in loadedAssemblies)
                {
                    using var enumerator = item.Assemblies.GetEnumerator();
                    while (enumerator.MoveNext())
                    {
                        var an = enumerator.Current.GetName();
                        if (an?.Name != null && an.Version != null)
                        {
                            assemblies.Add(Tuple.Create(an.Name, an.Version));
                        }
                    }
                }
                return assemblies;
            }
        }

        public bool GetAssemblyVersion(string assemblyName, out Version? version, out string? gitSHA)
        {
            gitSHA = null;
            version = null;
            foreach (var item in loadedAssemblies)
            {
                using var enumerator = item.Assemblies.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    var an = enumerator.Current.GetName();
                    if (an?.Name != null && an.Version != null && an.Name.Equals(assemblyName))
                    {
                        version = an.Version;
                        var gitHash = enumerator.Current.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false) as AssemblyInformationalVersionAttribute[];
                        if (gitHash?.Length > 0 && !string.IsNullOrEmpty(gitHash[0].InformationalVersion))
                        {
                            gitSHA = gitHash[0].InformationalVersion;
                        }

                        return true;
                    }
                }
            }

            return false;
        }

        public Type? GetDeviceType(string typeFullName, string assemblyFilePath)
        {
            Type? retVal = null;
            if (string.IsNullOrEmpty(typeFullName))
            {
                return retVal;
            }

            retVal = Type.GetType(typeFullName);
            string[]? assemblyNames = typeFullName.Split(',');
            if (retVal == null && assemblyNames.Length == 2)
            {
                var assembly = LoadAssembly(assemblyNames[1].Trim(), assemblyFilePath);
                string assemblyName = assemblyNames[0];
                int lIdx = assemblyName.IndexOf('<');
                int rIdx = assemblyName.IndexOf('>');
                if (lIdx > 0 && rIdx > 0)
                {
                    List<Type> types = [];
                    string typeParam = assemblyName.Substring(lIdx + 1, rIdx - lIdx - 1);
                    var typeParams = typeParam.Replace(" ", "").Split(',');
                    assemblyName = assemblyName[..lIdx] + "`" + typeParams.Length;
                    foreach (var tp in typeParams)
                    {
                        var ty = assembly?.GetType(tp);
                        if (ty != null)
                        {
                            types.Add(ty);
                        }
                    }
                    var tempType = assembly?.GetType(assemblyName);
                    if (tempType != null)
                    {
                        retVal = tempType.MakeGenericType([.. types]);
                    }
                }
                else
                {
                    retVal = assembly?.GetType(assemblyName);
                }
            }

            if (retVal == null)
            {
                // TODO:
                // If null, maybe a missing or wrong config, log warning if need.
            }
            return retVal;
        }

        private Assembly? LoadAssembly(string assemblyName, string assemblyFilePath)
        {
            // If already loaded the assembly, don't load it again.
            var dllPath = Path.Combine(assemblyFilePath, $"{assemblyName}.dll");
            var existedObjs = loadedAssemblies.FirstOrDefault(a =>
                a is PluginLoadContext plc && string.Equals(plc.PluginDllPath, dllPath, StringComparison.OrdinalIgnoreCase));
            if (existedObjs != null)
            {
                return existedObjs.Assemblies.FirstOrDefault(a =>
                    !string.IsNullOrEmpty(a.FullName) && a.FullName.Contains($"{assemblyName}"));
            }
            var asyContext = new PluginLoadContext(dllPath);
            var assembly = asyContext.LoadFromAssemblyPath(dllPath);
            string libPath = Path.Combine(assemblyFilePath, "Lib");
            if (Directory.Exists(libPath))
            {
                var libfiles = Directory.GetFiles(libPath, "*.dll");
                foreach (var libfile in libfiles)
                {
                    asyContext.LoadFromAssemblyPath(libfile);
                }
            }
            loadedAssemblies.Add(asyContext);

            return assembly;
        }

        public void UnloadAssemblies()
        {
            foreach (var alc in loadedAssemblies)
            {
                alc.Unload();
            }
            loadedAssemblies.Clear();

            // 强制 GC 回收已卸载 ALC 的内存
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}