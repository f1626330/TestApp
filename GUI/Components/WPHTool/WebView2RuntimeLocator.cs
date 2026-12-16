using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.IO;

namespace PMI.WPHTool;

/// <summary>
/// WebView2 运行时的来源模式。
/// </summary>
internal enum WebView2RuntimeMode
{
    /// <summary>随插件包分发的固定版运行时（Fixed Version Runtime），不依赖设备安装。</summary>
    FixedVersion,

    /// <summary>未找到随包运行时，回退到设备上安装的 Evergreen 运行时。</summary>
    Evergreen,
}

/// <summary>
/// WebView2 运行时定位结果：包含 <c>BrowserExecutableFolder</c>、可写的 <c>UserDataFolder</c> 与诊断信息。
/// </summary>
internal sealed class WebView2RuntimeLocation
{
    /// <summary>运行时来源模式。</summary>
    internal WebView2RuntimeMode Mode { get; init; }

    /// <summary>固定版运行时目录（含 msedgewebview2.exe）；Evergreen 模式下为 <c>null</c>。</summary>
    internal string? BrowserExecutableFolder { get; init; }

    /// <summary>WebView2 用户数据目录（已确保可写）。</summary>
    internal string UserDataFolder { get; init; } = string.Empty;

    /// <summary>面向现场排查的多行诊断信息（选中的模式、路径、是否回退及原因）。</summary>
    internal string Diagnostic { get; init; } = string.Empty;

    /// <summary>是否使用随包分发的固定版运行时。</summary>
    internal bool UsesFixedVersion => Mode == WebView2RuntimeMode.FixedVersion;
}

/// <summary>
/// WebView2 运行时定位器。
///
/// 现场设备可能完全无网络且未安装 WebView2 Runtime，此时
/// <c>EnsureCoreWebView2Async</c> 会抛出
/// "Couldn't find a compatible Webview2 Runtime installation to host WebViews"。
/// 这里在初始化前按固定优先级解析运行时目录，通过 <c>CoreWebView2CreationProperties</c>
/// 显式指定 <c>BrowserExecutableFolder</c> 即可使用随包分发的固定版运行时：
/// <list type="number">
///   <item>环境变量 <c>PMI_WEBVIEW2_RUNTIME</c> 指向的目录（便于现场临时切换/排查）；</item>
///   <item>插件自身目录下的 <c>WebView2Runtime</c> 子目录（交付形态）；</item>
///   <item>宿主进程目录下的 <c>WebView2Runtime</c> 子目录（宿主统一携带时）。</item>
/// </list>
/// 三者都不存在时返回 <c>null</c> 运行时目录，由调用方回退到 Evergreen。
/// 本类只做路径解析与目录准备，不创建 WebView2 环境，也不改变 LocalApiHost / WebContent 的行为。
/// </summary>
internal static class WebView2RuntimeLocator
{
    /// <summary>随包分发的运行时目录名。</summary>
    internal const string RuntimeFolderName = "WebView2Runtime";

    /// <summary>指向固定版运行时目录的环境变量。</summary>
    internal const string RuntimePathVariable = "PMI_WEBVIEW2_RUNTIME";

    /// <summary>固定版运行时的主可执行文件。</summary>
    internal const string BrowserExecutableName = "msedgewebview2.exe";

    private const int MaxSearchDepth = 2;

    private static readonly object LogSync = new();

    /// <summary>
    /// 解析 WebView2 运行时位置。
    /// 找到固定版运行时则返回对应目录；否则返回 Evergreen 模式并附带回退原因。
    /// </summary>
    internal static WebView2RuntimeLocation Resolve()
    {
        var diagnostics = new List<string> { "WebView2 运行时定位：" };
        var userDataFolder = CreateUserDataFolder(diagnostics);
        var index = 0;

        foreach (var (source, directory) in EnumerateCandidates())
        {
            index++;

            if (string.IsNullOrWhiteSpace(directory))
            {
                diagnostics.Add($"  [{index}] {source}：未配置");
                continue;
            }

            var normalized = NormalizeDirectory(directory!);
            if (normalized is null)
            {
                diagnostics.Add($"  [{index}] {source}：路径无效（{directory}）");
                continue;
            }

            if (!SafeDirectoryExists(normalized))
            {
                diagnostics.Add($"  [{index}] {source}：目录不存在（{normalized}）");
                continue;
            }

            var runtimeRoot = FindRuntimeRoot(normalized);
            if (runtimeRoot is null)
            {
                diagnostics.Add($"  [{index}] {source}：目录内未找到 {BrowserExecutableName}（{normalized}）");
                continue;
            }

            diagnostics.Add($"  [{index}] {source}：命中固定版运行时（{runtimeRoot}）");
            diagnostics.Add($"  结果：固定版运行时（Fixed Version），BrowserExecutableFolder = {runtimeRoot}");

            var fixedLocation = new WebView2RuntimeLocation
            {
                Mode = WebView2RuntimeMode.FixedVersion,
                BrowserExecutableFolder = runtimeRoot,
                UserDataFolder = userDataFolder,
                Diagnostic = string.Join(Environment.NewLine, diagnostics),
            };

            WriteLog(fixedLocation.Diagnostic);
            return fixedLocation;
        }

        diagnostics.Add($"  结果：未找到随包分发的固定版运行时，回退系统 Evergreen 运行时（{DescribeEvergreen()}）");

        var evergreenLocation = new WebView2RuntimeLocation
        {
            Mode = WebView2RuntimeMode.Evergreen,
            BrowserExecutableFolder = null,
            UserDataFolder = userDataFolder,
            Diagnostic = string.Join(Environment.NewLine, diagnostics),
        };

        WriteLog(evergreenLocation.Diagnostic);
        return evergreenLocation;
    }

    /// <summary>
    /// 检测系统 Evergreen 运行时是否可用（仅用于诊断展示，不参与定位决策）。
    /// </summary>
    internal static bool TryGetEvergreenVersion(out string? version, out string? error)
    {
        try
        {
            version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            error = string.IsNullOrEmpty(version) ? "系统未返回 Evergreen 运行时版本" : null;
            return !string.IsNullOrEmpty(version);
        }
        catch (Exception ex)
        {
            version = null;
            error = ex.Message;
            return false;
        }
    }

    private static IEnumerable<(string Source, string? Directory)> EnumerateCandidates()
    {
        yield return ("环境变量 " + RuntimePathVariable, Environment.GetEnvironmentVariable(RuntimePathVariable));

        var pluginDirectory = GetPluginDirectory();
        yield return (RuntimeFolderName + "（插件目录）", pluginDirectory is null ? null : Path.Combine(pluginDirectory, RuntimeFolderName));

        var baseDirectory = AppContext.BaseDirectory;
        var hostRuntime = string.IsNullOrEmpty(baseDirectory) ? null : Path.Combine(baseDirectory, RuntimeFolderName);
        yield return (RuntimeFolderName + "（宿主目录）", hostRuntime);
    }

    private static string? GetPluginDirectory()
    {
        try
        {
            var assembly = typeof(WebView2RuntimeLocator).Assembly;
            var location = assembly.Location;
            return string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 在给定目录内查找固定版运行时根目录（即 msedgewebview2.exe 所在目录），
    /// 兼容把运行时放在版本号子目录的交付形态。
    /// </summary>
    private static string? FindRuntimeRoot(string directory)
    {
        if (TryBuildRuntimeRoot(directory, out var directRoot))
        {
            return directRoot;
        }

        return SearchChildDirectories(directory, 1);
    }

    /// <summary>
    /// 逐层向下搜索最多 <see cref="MaxSearchDepth"/> 层子目录。
    /// </summary>
    private static string? SearchChildDirectories(string directory, int depth)
    {
        if (depth > MaxSearchDepth)
        {
            return null;
        }

        try
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (TryBuildRuntimeRoot(child, out var childRoot))
                {
                    return childRoot;
                }

                var nestedRoot = SearchChildDirectories(child, depth + 1);
                if (nestedRoot is not null)
                {
                    return nestedRoot;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"枚举固定版运行时目录失败：{ex.Message}");
        }

        return null;
    }

    private static bool TryBuildRuntimeRoot(string directory, out string? runtimeRoot)
    {
        runtimeRoot = null;

        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            if (!File.Exists(Path.Combine(directory, BrowserExecutableName)))
            {
                return false;
            }

            // WebView2 要求 BrowserExecutableFolder 不带结尾分隔符。
            var fullPath = Path.GetFullPath(directory);
            runtimeRoot = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 准备 WebView2 用户数据目录：优先 %LOCALAPPDATA%\PMI\WPHTool\WebView2\UserData，
    /// 创建或写入失败时回退到系统临时目录下的同名结构。
    /// </summary>
    private static string CreateUserDataFolder(ICollection<string> diagnostics)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData) && Path.IsPathRooted(localAppData))
        {
            var preferred = Path.Combine(localAppData, "PMI", "WPHTool", "WebView2", "UserData");
            if (TryPrepareDirectory(preferred, out var error))
            {
                diagnostics.Add($"  UserDataFolder：{preferred}");
                return preferred;
            }

            diagnostics.Add($"  UserDataFolder（%LOCALAPPDATA%）：不可写，回退临时目录（{error}）");
        }
        else
        {
            diagnostics.Add("  UserDataFolder（%LOCALAPPDATA%）：不可用，回退临时目录");
        }

        var fallback = Path.Combine(Path.GetTempPath(), "PMI", "WPHTool", "WebView2", "UserData");
        if (TryPrepareDirectory(fallback, out var fallbackError))
        {
            diagnostics.Add($"  UserDataFolder（回退）：{fallback}");
            return fallback;
        }

        diagnostics.Add($"  UserDataFolder（回退）：临时目录也不可写（{fallbackError}），交给 WebView2 使用默认目录");
        return string.Empty;
    }

    private static bool TryPrepareDirectory(string path, out string? error)
    {
        error = null;

        try
        {
            Directory.CreateDirectory(path);

            // 仅创建目录不足以说明可写（可能命中只读目录或权限受限），用探测文件确认。
            var probe = Path.Combine(path, ".write-probe");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? NormalizeDirectory(string directory)
    {
        var trimmed = directory.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool SafeDirectoryExists(string directory)
    {
        try
        {
            return Directory.Exists(directory);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string DescribeEvergreen()
    {
        if (TryGetEvergreenVersion(out var version, out var error))
        {
            return "版本 " + version;
        }

        return "不可用：" + (error ?? "未知原因");
    }

    private static void WriteLog(string message)
    {
        Debug.WriteLine(message);

        try
        {
            var logDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PMI",
                "WPHTool",
                "logs");

            if (!Path.IsPathRooted(logDirectory))
            {
                return;
            }

            Directory.CreateDirectory(logDirectory);
            var logFile = Path.Combine(logDirectory, "webview2-runtime.log");

            lock (LogSync)
            {
                File.AppendAllText(
                    logFile,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // 诊断日志写入失败不应影响业务界面。
        }
    }
}
