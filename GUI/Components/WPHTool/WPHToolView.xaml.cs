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
    private bool _initialized;
    private bool _stopped;

    public string ApiBaseAddress => _apiHost.BaseAddress;

    public WPHToolView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await InitializeAsync();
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
            await Browser.EnsureCoreWebView2Async();
            Browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;

            Browser.CoreWebView2.Navigate(_apiHost.BaseAddress + "/");
            _initialized = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "初始化失败：" + ex.Message;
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

    private void Browser_NavigationCompleted(
        object? sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
    }
}
