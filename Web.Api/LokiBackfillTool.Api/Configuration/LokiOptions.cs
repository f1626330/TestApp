namespace PMI.LokiBackfillTool.Api.Configuration;

/// <summary>
/// loki-settings.json 顶层 LokiApi 节点：进程级行为开关。
///
/// 与 WPHTool.Api 的 WphOptions 分工对齐：
///   LokiApi —— 宿主进程行为（CORS、启动清理、日志保留行数），不含任何业务参数；
///   Loki    —— 业务参数，由 <see cref="LokiSettingsProvider"/> 绑定到 <see cref="Models.AppSettings"/>。
/// </summary>
public sealed class LokiApiOptions
{
    /// <summary>该节点在配置文件中的名称。</summary>
    public const string SectionName = "LokiApi";

    /// <summary>是否放开跨域（独立部署、外部前端调试时才需要）。</summary>
    public bool EnableCors { get; set; }

    /// <summary>启动时是否清理上次遗留的解压目录（等价原 MainWindow 的 CleanupExtractLeftovers）。</summary>
    public bool CleanupExtractOnStartup { get; set; } = true;

    /// <summary>内存日志环形缓冲的最大行数（等价原 UI 的 2000 行裁剪）。</summary>
    public int MaxLogLines { get; set; } = 2000;
}
