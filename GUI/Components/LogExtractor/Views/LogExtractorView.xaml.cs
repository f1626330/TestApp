using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LogExtractor.Models;
using LogExtractor.Services;
using Microsoft.Win32;

namespace LogExtractor.Views;

public partial class LogExtractorView : UserControl
{
    private SearchWorkflowResult? _workflow;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private AppSettings _settings = AppSettings.CreateDefault();
    private bool _suppressPersist;

    public LogExtractorView()
    {
        InitializeComponent();

        _settings = SettingsService.Load();
        ApplySettings(_settings);

        Loaded += LogExtractorView_Loaded;
        Unloaded += LogExtractorView_Unloaded;
    }

    /// <summary>
    /// 取主题画刷：优先解析宿主（TestApp.GUI）或独立调试镜像主题中的框架资源键，
    /// 均未命中时回退到本地默认值，保证任何加载方式下都不会抛异常。
    /// </summary>
    private static Brush ThemedBrush(Brush fallback, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (Application.Current?.TryFindResource(key) is Brush brush)
            {
                return brush;
            }
        }

        return fallback;
    }

    /// <summary>
    /// 站点：界面不再提供编辑入口，一律取 settings.json 的 site。
    /// 缺失、为空或不在 sites 列表中时已由 SettingsService.Normalize 按默认站点兜底并通过 LoadWarnings 提示。
    /// </summary>
    private string SelectedSite => string.IsNullOrWhiteSpace(_settings.Site)
        ? AppSettings.CreateDefault().Sites[0].Name
        : _settings.Site.Trim();

    /// <summary>设备ID：界面不再提供编辑入口，一律取 settings.json 的 deviceId，空值兜底为默认设备。</summary>
    private string SelectedDevice => string.IsNullOrWhiteSpace(_settings.DeviceId)
        ? AppSettings.DefaultDeviceId
        : _settings.DeviceId.Trim();

    private void ApplySettings(AppSettings settings)
    {
        _suppressPersist = true;
        try
        {
            DirectoryBox.Text = string.IsNullOrWhiteSpace(settings.LogDirectory)
                ? AppSettings.DefaultLogDirectory
                : settings.LogDirectory;
            // 输出根目录无界面编辑入口：一律取 settings.json 的 outputRootDirectory，
            // 缺失/为空由 SettingsService 按默认输出目录兜底，提示语经 LoadWarnings 显示到状态栏（不弹窗）。

            StartBox.Text = "2026-11-18 16:30:00";
            EndBox.Text = "2026-11-18 17:30:00";

            // 匹配文本初始为空，只显示水印；空输入检索时由 PatternMatcher.BuildWithFallback 回退默认文本。
            PatternBox.Text = string.Empty;
            UpdatePatternWatermark();

            // 站点与设备ID 无界面编辑入口：一律取 settings.json 的 site / deviceId，不做任何界面回填；
            // 缺失、为空或不在 sites 列表中由 SettingsService.Normalize 按默认站点 / 设备兜底，
            // 提示语经 LoadWarnings 显示到状态栏（不弹窗要求选择）。

            if (SettingsService.LoadWarnings.Count > 0)
            {
                StatusText.Text = string.Join(" ", SettingsService.LoadWarnings);
            }
        }
        finally
        {
            _suppressPersist = false;
        }
    }

    /// <summary>按输入框真实状态刷新水印可见性。</summary>
    private void UpdatePatternWatermark()
    {
        ApplyPatternWatermark(PatternBox.Text, PatternBox.IsKeyboardFocusWithin);
    }

    /// <summary>
    /// 水印三态：空且无焦点=可见；空且有焦点=隐藏；有内容=隐藏。
    /// 单独抽出便于 --uiprobe / 自检复用同一条规则做状态回读。
    /// </summary>
    private void ApplyPatternWatermark(string? text, bool hasKeyboardFocus)
    {
        PatternWatermark.Visibility = PatternWatermarkState.ShouldShow(text, hasKeyboardFocus)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void PatternBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePatternWatermark();
    }

    private void PatternBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdatePatternWatermark();
    }

    private void PatternBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdatePatternWatermark();
    }

    private void PersistSettings()
    {
        if (_suppressPersist)
        {
            return;
        }

        _settings.LogDirectory = DirectoryBox.Text.Trim();
        // outputRootDirectory 不再由界面回写，保持 settings.json 原值（缺失时 ApplySettings 已按默认值兜底）。

        // site / deviceId / sites / lastDeviceBySite 不再由界面回写：界面已无对应控件，
        // 这些字段只作为 settings.json 的配置输入，保存时保持加载后的原值。

        if (!SettingsService.Save(_settings, out string? error))
        {
            StatusText.Text = error ?? "配置保存失败。";
        }
        else if (!string.IsNullOrEmpty(error))
        {
            StatusText.Text = error;
        }
    }

    private async void LogExtractorView_Loaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is Window host)
        {
            // 宿主窗口（独立调试壳或 TestApp.GUI 主窗口）关闭时持久化配置，等价于原窗口 Closing。
            host.Closing += HostWindow_Closing;
            UpdateScopeWarning(announce: true);
        }
    }

    private void LogExtractorView_Unloaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is Window host)
        {
            host.Closing -= HostWindow_Closing;
        }

        PersistSettings();
    }

    private void HostWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        PersistSettings();
    }

    private void BrowseLogDirectory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择日志根目录" };
        if (Directory.Exists(DirectoryBox.Text))
        {
            dialog.InitialDirectory = DirectoryBox.Text;
        }

        if (dialog.ShowDialog(HostWindow) == true)
        {
            DirectoryBox.Text = dialog.FolderName;
            PersistSettings();
            UpdateScopeWarning(announce: false);
        }
    }

    private void PathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        PersistSettings();
        UpdateScopeWarning(announce: false);
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        string root = DirectoryBox.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(HostWindow, "日志目录不存在：" + root, "检索", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseTime(StartBox.Text, out DateTime from) || !TryParseTime(EndBox.Text, out DateTime to))
        {
            MessageBox.Show(HostWindow, "时间格式无效，正确格式：yyyy-MM-dd HH:mm:ss", "检索", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (from > to)
        {
            MessageBox.Show(HostWindow, "开始时间不能晚于结束时间。", "检索", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        PatternPlan plan = PatternMatcher.BuildWithFallback(PatternBox.Text, out bool usedDefaultPattern);
        string defaultPatternNote = usedDefaultPattern ? "已使用默认匹配文本；" : string.Empty;

        PersistSettings();

        string outputRoot = ResolveOutputRoot();
        if (LogScanScope.IsOutputRootInScanRange(root, outputRoot))
        {
            MessageBoxResult choice = MessageBox.Show(HostWindow,
                LogScanScope.OutputInsideWarning + "。" + Environment.NewLine + Environment.NewLine
                + "日志根目录：" + LogScanScope.NormalizePath(root) + Environment.NewLine
                + "输出根目录：" + LogScanScope.NormalizePath(outputRoot) + Environment.NewLine + Environment.NewLine
                + "本次扫描会自动排除该输出目录及其全部子目录（以及 *_故障日志_* 目录与提取索引文件），不会把提取副本当作日志源，但把输出目录放在日志根内仍有被其它程序误读的风险。"
                + Environment.NewLine + Environment.NewLine + "是否继续检索？",
                "输出目录位于日志扫描范围内",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.Yes);

            if (choice != MessageBoxResult.Yes)
            {
                // 输出根目录无界面编辑入口，只能在 settings.json 中调整。
                StatusText.Text = "已取消检索：输出目录位于日志扫描范围内，请在 settings.json 的 outputRootDirectory 中把输出根目录改到日志目录之外。";
                return;
            }
        }

        ResultList.ItemsSource = null;
        _workflow = null;
        ScanScopeButton.IsEnabled = false;

        _cts = new CancellationTokenSource();
        SetBusy(true, plan.Note);

        try
        {
            var options = new SearchOptions
            {
                RootDirectory = root,
                OutputRootDirectory = outputRoot,
                From = from,
                To = to,
                Pattern = plan.Pattern
            };

            var progress = new Progress<OperationProgress>(UpdateProgress);
            SearchWorkflowResult result = await SearchWorkflow.RunAsync(options, progress, _cts.Token).ConfigureAwait(true);
            _workflow = result;

            ResultList.ItemsSource = result.Search.Items;

            int lightTrainCount = 0;
            int runCount = 0;
            foreach (LogMatchItem item in result.Search.Items)
            {
                if (item.ActiveLightTrain)
                {
                    lightTrainCount++;
                }

                if (item.ActiveRun)
                {
                    runCount++;
                }
            }

            string modeNote = string.IsNullOrEmpty(result.Search.PatternNote) ? string.Empty : result.Search.PatternNote + "；";
            StatusText.Text = $"{defaultPatternNote}{modeNote}命中 {result.Search.Items.Count} 行；扫描 {result.Search.ScannedFiles} 个日志文件"
                + $"（已排除 {result.Search.Scope.ExcludedDirectoryCount} 个目录 / {result.Search.Scope.ExcludedFileCount} 个文件）；"
                + $"可提取 LightTrain 的行 {lightTrainCount} 行；可提取 Run 的行 {runCount} 行；"
                + $"耗时 {result.Search.Elapsed.TotalSeconds:F2}s";

            ScanScopeButton.IsEnabled = result.Search.Scope.LogFiles.Count > 0 || result.Search.Scope.Exclusions.Count > 0;

            if (result.Search.PatternDegraded)
            {
                StatusText.Text = defaultPatternNote + result.Search.PatternNote;
            }
            else
            {
                StatusText.Text = $"{defaultPatternNote}检索完成：命中 {result.Search.Items.Count} 行";
            }

            if (result.Search.Warnings.Count > 0)
            {
                MessageBox.Show(HostWindow, string.Join(Environment.NewLine, result.Search.Warnings), "检索提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            if (result.Search.Items.Count > 0)
            {
                ResultList.SelectedIndex = 0;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "检索已取消。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(HostWindow, "检索失败：" + ex.Message, "检索", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "检索失败：" + ex.Message;
        }
        finally
        {
            SetBusy(false, null);
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>启动时校验输出根目录是否落在日志扫描范围内，只做警告提示，不静默改写设置。</summary>
    private void UpdateScopeWarning(bool announce)
    {
        string root = DirectoryBox.Text.Trim();
        string outputRoot = ResolveOutputRoot();
        bool inside = LogScanScope.IsOutputRootInScanRange(root, outputRoot);
        if (!inside)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(StatusText.Text) && StatusText.Text.StartsWith("已取消检索", StringComparison.Ordinal))
        {
            return;
        }

        StatusText.Text = LogScanScope.OutputInsideWarning + "（输出根目录：" + LogScanScope.NormalizePath(outputRoot) + "）";

        if (announce)
        {
            MessageBox.Show(HostWindow,
                LogScanScope.OutputInsideWarning + "。" + Environment.NewLine + Environment.NewLine
                + "日志根目录：" + LogScanScope.NormalizePath(root) + Environment.NewLine
                + "输出根目录：" + LogScanScope.NormalizePath(outputRoot) + Environment.NewLine + Environment.NewLine
                + "扫描时会自动排除该输出根目录及其全部子目录，不会把提取副本当作日志源；本工具不会自动改写 settings.json，如需调整请编辑其中的 outputRootDirectory。",
                "输出目录位于日志扫描范围内",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    /// <summary>展示本次扫描的日志文件清单与排除清单（含排除原因）。</summary>
    private void ScanScopeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_workflow == null)
        {
            MessageBox.Show(HostWindow, "请先执行一次检索，再查看扫描 / 排除清单。", "扫描清单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 弹窗布局与 ShowRawLineWindow 保持一致：Grid 仅两行（0=Auto 摘要信息、1=* 清单正文），
        // 正文 TextBox 水平/垂直 Stretch 并置于 * 行，随窗口缩放与最大化同步变化；长行按窗口宽度自动折行。
        var window = new Window
        {
            Title = "本次扫描的文件清单与排除清单",
            Owner = HostWindow,
            Width = 1000,
            Height = 700,
            MinWidth = 640,
            MinHeight = 420,
            SizeToContent = SizeToContent.Manual,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            WindowState = WindowState.Normal,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };
        // 窗口配色跟随主题（DynamicResource 等价写法）
        window.SetResourceReference(Control.BackgroundProperty, "DefaultBackgroundBrush");
        window.SetResourceReference(Control.ForegroundProperty, "DefaultTextBrush");

        var grid = new Grid { Margin = new Thickness(4) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 行 0：单行摘要，高度按内容 Auto，不参与拉伸，避免被正文挤压或遮挡
        var header = new TextBlock
        {
            Text = ScanScopeReport.BuildStatusLine(_workflow.Search.Scope),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            Margin = new Thickness(2, 0, 2, 4)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Gray400Brush");
        Grid.SetRow(header, 0);

        var box = new TextBox
        {
            Text = ScanScopeReport.BuildText(_workflow.Search.Scope),
            IsReadOnly = true,
            AcceptsReturn = true,
            // 清单按窗口宽度自动折行；Wrap 下 WPF 会在运行时把 HorizontalScrollBarVisibility 压制为 Disabled（预期行为）
            TextWrapping = TextWrapping.Wrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            // 纵向滚动必须保留：自动换行后内容变长，禁用将无法查看后续条目
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            // 覆盖框架隐式 TextBox 样式的固定 Height=40，使其按 * 行拉伸
            Height = double.NaN,
            Width = double.NaN,
            MinWidth = 0,
            MinHeight = 0
        };
        box.SetResourceReference(Control.ForegroundProperty, "DefaultTextBrush");
        box.SetResourceReference(Control.BackgroundProperty, "TextBoxBackgroundBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "BorderBrush200");
        Grid.SetRow(box, 1);

        grid.Children.Add(header);
        grid.Children.Add(box);

        window.Content = grid;
        window.Show();
    }

    private void ResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultList.SelectedItem is LogMatchItem item)
        {
            ShowRawLineWindow(item);
        }
    }

    private void ResultList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        ListBoxItem? container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is LogMatchItem item)
        {
            ResultList.SelectedItem = item;
            container.Focus();
        }
    }

    private void ViewRawLine_Click(object sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is LogMatchItem item)
        {
            ShowRawLineWindow(item);
        }
    }

    private void CopyRawLine_Click(object sender, RoutedEventArgs e)
    {
        if (ResultList.SelectedItem is LogMatchItem item)
        {
            Clipboard.SetText(item.RawLine);
            StatusText.Text = $"已复制 {Path.GetFileName(item.FilePath)} 第 {item.LineNumber} 行的原文。";
        }
    }

    private async void ExtractLightTrain_Click(object sender, RoutedEventArgs e)
        => await ExtractAsync(ExtractionKind.LightTrain).ConfigureAwait(true);

    private async void ExtractRun_Click(object sender, RoutedEventArgs e)
        => await ExtractAsync(ExtractionKind.Run).ConfigureAwait(true);

    private async Task ExtractAsync(ExtractionKind kind)
    {
        if (_busy)
        {
            return;
        }

        if (_workflow == null)
        {
            MessageBox.Show(HostWindow, "请先执行检索。", "提取日志", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (ResultList.SelectedItem is not LogMatchItem item)
        {
            MessageBox.Show(HostWindow, "请先选中一行日志。", "提取日志", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ResolvedInterval? interval = kind == ExtractionKind.LightTrain
            ? (_workflow.LightTrainIntervals.TryGetValue(item, out ResolvedInterval? lt) ? lt : null)
            : (_workflow.RunIntervals.TryGetValue(item, out ResolvedInterval? rd) ? rd : null);

        if (interval == null)
        {
            MessageBox.Show(HostWindow, "当前日志行不处于可提取区间内，菜单不可用。", "提取日志", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 站点 / 设备ID 仅来自 settings.json：SelectedSite / SelectedDevice 已内含空值兜底，无需界面取值。
        string site = SelectedSite;
        string deviceId = SelectedDevice;

        PersistSettings();

        string outputRoot = ResolveOutputRoot();

        _cts = new CancellationTokenSource();
        SetBusy(true, "开始提取…");

        try
        {
            var request = new ExtractionRequest
            {
                Interval = interval,
                Site = site,
                DeviceId = deviceId,
                OutputRoot = outputRoot,
                MatchLineNumber = item.LineNumber,
                MatchFilePath = item.FilePath
            };

            var progress = new Progress<OperationProgress>(UpdateProgress);
            ExtractionOutcome outcome = await LogExtractionService
                .ExtractAsync(_workflow.Index, request, progress, _cts.Token)
                .ConfigureAwait(true);

            var builder = new StringBuilder();
            builder.AppendLine($"提取类型：{(kind == ExtractionKind.LightTrain ? "LightTrain" : "Run")}");
            builder.AppendLine(interval.Describe());
            if (!string.IsNullOrEmpty(interval.RunId))
            {
                builder.AppendLine($"run_id：{interval.RunId}");
            }

            builder.AppendLine($"sid：{(string.IsNullOrEmpty(interval.Sid) ? "(未知)" : interval.Sid)}");
            builder.AppendLine($"站点 / 设备ID：{site} / {deviceId}");
            builder.AppendLine($"输出目录：{outcome.TargetDirectory}");
            builder.AppendLine("落盘明细：");
            foreach (FileSegment segment in outcome.Segments)
            {
                builder.AppendLine($"  {Path.GetFileName(segment.SourceFile)}  行 {segment.FirstLine}-{segment.LastLine}，{segment.LineCount} 行  →  {Path.GetFileName(segment.TargetFile)}");
            }

            builder.AppendLine($"合计：{outcome.TotalLines} 行，{outcome.Segments.Count} 个来源文件，耗时 {outcome.Elapsed.TotalSeconds:F2}s");
            if (outcome.Degraded)
            {
                builder.AppendLine($"降级说明：{outcome.Note}");
            }

            builder.AppendLine($"索引文件：{outcome.IndexFile}");
            foreach (string warning in outcome.Warnings)
            {
                builder.AppendLine("提示：" + warning);
            }

            StatusText.Text = $"提取完成：{outcome.TotalLines} 行 → {outcome.TargetDirectory}";
            MessageBox.Show(HostWindow, builder.ToString(), "提取完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "提取已取消。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(HostWindow, "提取失败：" + ex.Message, "提取日志", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "提取失败：" + ex.Message;
        }
        finally
        {
            SetBusy(false, null);
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>把输出根目录解析为绝对路径：取值来自 settings.json，缺失时空值兜底为默认输出目录，相对路径（如 .\）以程序所在目录为基准。</summary>
    private string ResolveOutputRoot()
    {
        string text = (_settings.OutputRootDirectory ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            text = AppSettings.DefaultOutputRoot;
        }

        text = Environment.ExpandEnvironmentVariables(text);
        if (!Path.IsPathRooted(text))
        {
            text = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, text));
        }

        return text;
    }

    private void ShowRawLineWindow(LogMatchItem item)
    {
        // 弹窗布局：Grid 仅两行（0=Auto 定位信息、1=* 正文），正文 TextBox 拉伸占满窗口可用区域。
        var window = new Window
        {
            Title = $"日志整行原文 - {Path.GetFileName(item.FilePath)} 第 {item.LineNumber} 行",
            Width = 1000,
            Height = 700,
            MinWidth = 640,
            MinHeight = 420,
            SizeToContent = SizeToContent.Manual,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            WindowState = WindowState.Normal,
            Owner = HostWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };
        // 窗口配色跟随主题（DynamicResource 等价写法）
        window.SetResourceReference(Control.BackgroundProperty, "DefaultBackgroundBrush");
        window.SetResourceReference(Control.ForegroundProperty, "DefaultTextBrush");

        var grid = new Grid { Margin = new Thickness(4) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 行 0：单行定位信息，最小高度，避免占用正文区域（原实现该 TextBlock 被注释未加入可视树，此处以最小行保留）
        var header = new TextBlock
        {
            Text = item.LocationText,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            Margin = new Thickness(2, 0, 2, 4)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Gray400Brush");
        Grid.SetRow(header, 0);

        var box = new TextBox
        {
            Text = item.RawLine,
            IsReadOnly = true,
            AcceptsReturn = true,
            // 长行按窗口宽度自动折行，不再要求横向滚动查看超长内容
            TextWrapping = TextWrapping.Wrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            // 覆盖框架隐式 TextBox 样式的固定 Height=40，使其按 * 行拉伸
            Height = double.NaN,
            Width = double.NaN,
            MinWidth = 0,
            MinHeight = 0
        };
        box.SetResourceReference(Control.ForegroundProperty, "DefaultTextBrush");
        box.SetResourceReference(Control.BackgroundProperty, "TextBoxBackgroundBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "BorderBrush200");
        Grid.SetRow(box, 1);

        grid.Children.Add(header);
        grid.Children.Add(box);
        window.Content = grid;
        window.Show();
    }

    private void SetBusy(bool busy, string? message)
    {
        _busy = busy;
        SearchButton.IsEnabled = !busy;

        if (busy)
        {
            ProgressBar.Value = 0;
        }

        if (message != null)
        {
            StatusText.Text = message;
        }

        if (!busy && ProgressBar.Value > 0 && ProgressBar.Value < 100)
        {
            ProgressBar.Value = 0;
        }
    }

    private void UpdateProgress(OperationProgress progress)
    {
        ProgressBar.Value = Math.Clamp(progress.Percent, 0, 100);
        StatusText.Text = $"{progress.Phase}：{progress.Percent:F1}%  {progress.Detail}";
    }

    private static bool TryParseTime(string text, out DateTime value)
    {
        value = default;
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        string[] formats =
        {
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy/MM/dd HH:mm:ss",
            "yyyyMMddHHmmss"
        };

        return DateTime.TryParseExact(trimmed, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out value)
               || DateTime.TryParse(trimmed, out value);
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T match)
            {
                return match;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    /// <summary>当前承载窗口：独立调试宿主时为宿主窗口；插件模式下为 TestApp.GUI 宿主主窗口。</summary>
    private Window? HostWindow => Window.GetWindow(this);
}
