using Microsoft.Web.WebView2.Wpf;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace PMI.WPHTool;

/// <summary>
/// Reusable WPF control: starts a local API host and displays its web UI.
/// The owner should call StopAsync when the containing window is closing.
/// </summary>
public partial class WPHToolView : UserControl
{
    private readonly LocalApiHost _apiHost = new();
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private WebView2RuntimeLocation? _runtimeLocation;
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
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            // 失败原因已在 InitializeAsync 中呈现到 StatusText；
            // 这里必须吞掉异常，否则 async void 会把未处理异常抛到 UI 线程导致进程崩溃。
            Debug.WriteLine("WPHTool 初始化失败：" + ex);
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
            ApplyWebView2Runtime();
            await Browser.EnsureCoreWebView2Async();
            Browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;

            Browser.CoreWebView2.Navigate(_apiHost.BaseAddress + "/");
            _initialized = true;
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

    /// <summary>
    /// 在 EnsureCoreWebView2Async 之前显式指定运行时目录与用户数据目录：
    /// 现场设备无网络且未安装 WebView2 Runtime 时，只能使用随包分发的固定版运行时。
    /// </summary>
    private void ApplyWebView2Runtime()
    {
        var location = WebView2RuntimeLocator.Resolve();
        _runtimeLocation = location;

        Browser.CreationProperties = new CoreWebView2CreationProperties
        {
            // 固定版运行时目录；Evergreen 模式下为 null，由 WebView2 自行发现系统安装。
            BrowserExecutableFolder = location.BrowserExecutableFolder,
            UserDataFolder = string.IsNullOrEmpty(location.UserDataFolder) ? null : location.UserDataFolder,
        };

        Debug.WriteLine(location.Diagnostic);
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
