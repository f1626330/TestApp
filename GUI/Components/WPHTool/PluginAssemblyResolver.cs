using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace PMI.WPHTool;

/// <summary>
/// 插件依赖解析器。
///
/// TestApp.GUI 通过 Prism <c>IPluginLoader</c> 以 <see cref="AssemblyLoadContext.Default"/>
/// 加载 ViewPlugins 目录下的插件 DLL，Default ALC 只按宿主 deps.json（TPA）解析依赖，
/// 不会自动探测插件目录，因此 Dapper / Npgsql / ClosedXML 这类插件私有依赖会抛出
/// FileNotFoundException。这里在程序集加载时挂一次 Resolving 回调，按插件自身目录 + 宿主目录
/// 顺序查找同名 DLL，使插件自带的依赖可以被解析。
/// </summary>
internal static class PluginAssemblyResolver
{
    private static readonly object Sync = new();
    private static readonly HashSet<string> Misses = new(StringComparer.OrdinalIgnoreCase);
    private static bool _hooked;

    [ModuleInitializer]
    internal static void Init() => EnsureHooked();

    internal static void EnsureHooked()
    {
        lock (Sync)
        {
            if (_hooked)
            {
                return;
            }

            AssemblyLoadContext.Default.Resolving += OnResolving;
            _hooked = true;
        }
    }

    private static Assembly? OnResolving(AssemblyLoadContext context, AssemblyName name)
    {
        var simpleName = name.Name;
        if (string.IsNullOrEmpty(simpleName))
        {
            return null;
        }

        lock (Sync)
        {
            if (Misses.Contains(simpleName))
            {
                return null;
            }
        }

        foreach (var dir in CandidateDirectories())
        {
            var candidate = Path.Combine(dir, simpleName + ".dll");
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                return context.LoadFromAssemblyPath(candidate);
            }
            catch (Exception)
            {
                // 原生 DLL 或版本不匹配：继续尝试下一个目录。
            }
        }

        lock (Sync)
        {
            Misses.Add(simpleName);
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var self = typeof(PluginAssemblyResolver).Assembly;
        var pluginDir = string.IsNullOrEmpty(self.Location) ? null : Path.GetDirectoryName(self.Location);
        if (!string.IsNullOrEmpty(pluginDir))
        {
            yield return pluginDir!;
        }

        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir) && !string.Equals(baseDir.TrimEnd(Path.DirectorySeparatorChar), pluginDir?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            yield return baseDir;
        }
    }
}
