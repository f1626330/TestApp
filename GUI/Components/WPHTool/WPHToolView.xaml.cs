using Common.Utils;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Controls;

namespace PMI.WPHTool;

/// <summary>
/// Reusable WPF control: starts a local API host and displays its web UI.
/// The owner should call StopAsync when the containing window is closing.
/// </summary>
public partial class WPHToolView : UserControl
{
    /// <summary>
    /// 关闭 GPU 加速：现场设备显卡驱动老旧（虚拟机、远程桌面、集显）时，
    /// GPU 合成容易导致白屏、闪烁或渲染进程崩溃，改用软件渲染保证界面稳定输出。
    /// </summary>
    private const string DisableGpuArgument = "--disable-gpu";

    private readonly ILogger<WPHToolView> _logger;
    private readonly LocalApiHost _apiHost = new();
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private WebView2RuntimeLocation? _runtimeLocation;
    private CoreWebView2Environment? _environment;
    private bool _initialized;
    private bool _stopped;

    public string ApiBaseAddress => _apiHost.BaseAddress;

    /// <summary>
    /// 最近一次运行时定位的诊断信息（模式 / 路径 / 是否回退），便于现场排查部署问题。
    /// </summary>
    public string RuntimeDiagnostics => _runtimeLocation?.Diagnostic ?? string.Empty;

    public WPHToolView()
    {
        InitializeComponent();
        Loaded += OnLoaded;

        var product = AssemblyAttributeReader.GetProduct<WPHToolView>();
        _logger = LoggerProvider.GetLogger<WPHToolView>($"{product}.log");
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "WebView2初始化失败");
        }
    }

    public async Task InitializeAsync()
    {
        await _initializeGate.WaitAsync();
        try
        {
            if (_initialized || _stopped)
                return;

            StatusText.Text = "正在启动本地 Web API...";
            LoadingPanel.Visibility = Visibility.Visible;

            await _apiHost.StartAsync();

            StatusText.Text = "正在初始化 WebView2...";
            // 环境只创建一次：WebView2 不允许用不同的 CoreWebView2Environment 重复初始化同一个控件。
            _environment ??= await ApplyWebView2RuntimeAsync();
            await Browser.EnsureCoreWebView2Async(_environment);
            Browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;
            Browser.CoreWebView2.ProcessFailed += CoreWebView2_ProcessFailed;

            Browser.CoreWebView2.Navigate(_apiHost.BaseAddress + "/");
            _initialized = true;

            _logger.LogInformation("WebView2已正常启动");
        }
        catch (Exception ex)
        {
            StatusText.Text = BuildFailureText(ex);
            throw;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_stopped)
            return;

        _stopped = true;
        await _apiHost.StopAsync();
    }

    private void CoreWebView2_ProcessFailed(
    object? sender,
    CoreWebView2ProcessFailedEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            // 记录进程异常类型
            _logger.LogError($"WebView2 Process Failed: {e.ProcessFailedKind}");

            // 记录进程信息
            _logger.LogError($"Reason: {e.Reason}");

            // 根据异常类型执行恢复策略
        });
    }

    /// <summary>
    /// 在 EnsureCoreWebView2Async 之前显式创建 WebView2 环境，用于指定运行时目录、用户数据目录与浏览器启动参数：
    /// 现场设备无网络且未安装 WebView2 Runtime 时，只能使用随包分发的固定版运行时。
    /// </summary>
    private async Task<CoreWebView2Environment> ApplyWebView2RuntimeAsync()
    {
        var location = WebView2RuntimeLocator.Resolve();
        _runtimeLocation = location;

        // 兼容宿主或 XAML 预先设置的创建属性：仅在定位结果缺失时回退，避免覆盖既有配置。
        var creationProperties = Browser.CreationProperties;
        var browserExecutableFolder = location.BrowserExecutableFolder ?? creationProperties?.BrowserExecutableFolder;
        var userDataFolder = location.UserDataFolder;
        if (string.IsNullOrEmpty(userDataFolder))
            userDataFolder = creationProperties?.UserDataFolder;

        var options = new CoreWebView2EnvironmentOptions
        {
            // 与既有浏览器参数合并：保留原有参数及顺序，仅在缺失时追加 --disable-gpu，既不覆盖也不重复追加。
            AdditionalBrowserArguments = MergeBrowserArguments(
                creationProperties?.AdditionalBrowserArguments,
                DisableGpuArgument),
        };

        _logger.LogInformation($"WebView2 启动参数：{options.AdditionalBrowserArguments}");

        return await CoreWebView2Environment.CreateAsync(
            // 固定版运行时目录；Evergreen 模式下为 null，由 WebView2 自行发现系统安装。
            browserExecutableFolder,
            string.IsNullOrEmpty(userDataFolder) ? null : userDataFolder,
            options);
    }

    /// <summary>
    /// 合并浏览器启动参数：按空格拆分，保留既有参数及其顺序，按不区分大小写去重后追加缺失的参数。
    /// </summary>
    private static string MergeBrowserArguments(string? existingArguments, params string[] requiredArguments)
    {
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var existing = (existingArguments ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var argument in existing)
        {
            if (seen.Add(argument))
                merged.Add(argument);
        }

        foreach (var argument in requiredArguments)
        {
            if (!string.IsNullOrWhiteSpace(argument) && seen.Add(argument))
                merged.Add(argument);
        }

        return string.Join(' ', merged);
    }

    private string BuildFailureText(Exception ex)
    {
        if (IsWebView2RuntimeMissing(ex))
        {
            var location = _runtimeLocation;
            var mode = location is null
                ? "未定位"
                : location.UsesFixedVersion ? "固定版运行时" : "系统 Evergreen 运行时（回退）";

            return "初始化失败：未检测到可用的 WebView2 运行时（当前：" + mode + "）。"
                + Environment.NewLine
                + "请将固定版运行时解压到插件目录下的 " + WebView2RuntimeLocator.RuntimeFolderName
                + " 子目录（该目录内需包含 " + WebView2RuntimeLocator.BrowserExecutableName + "），"
                + "或设置环境变量 " + WebView2RuntimeLocator.RuntimePathVariable + " 指向该目录后重启程序。";
        }

        return "初始化失败：" + ex.Message;
    }

    private static bool IsWebView2RuntimeMissing(Exception? ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (string.Equals(
                    current.GetType().FullName,
                    "Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException",
                    StringComparison.Ordinal))
            {
                return true;
            }

            // 不同 WebView2 SDK 版本的异常类型可能变化，按关键信息兜底识别。
            if (current.Message.Contains("WebView2 Runtime", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("EdgeWebView", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void Browser_NavigationCompleted(
        object? sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
    }
}
