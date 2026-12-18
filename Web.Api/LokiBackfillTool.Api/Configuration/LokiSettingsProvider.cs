using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PMI.LokiBackfillTool.Api.Configuration;

/// <summary>
/// loki-settings.json 中 Loki 业务节点的强类型读写入口（对应 WPHTool.Api 的 WphSettingsStore）。
///
/// 设计要点：
///   1) 读取优先级：{baseDirectory}/config/loki-settings.json &gt; 程序集内嵌默认配置；
///   2) 兼容旧版 LokiBackfillTool 的平铺 settings.json（根节点直接是业务字段），首次读取后统一收敛到 Loki 节点；
///   3) 回写只替换 Loki 节点，保留同一文件中的 LokiApi 等人工维护节点与注释性字段；
///   4) 回写采用「临时文件 + 覆盖移动」，避免写坏现场配置。
/// </summary>
public sealed class LokiSettingsProvider
{
    /// <summary>业务节点名称。</summary>
    private const string RootNodeName = "Loki";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ILogger<LokiSettingsProvider> _logger;
    private readonly object _sync = new();
    private AppSettings _current;

    public LokiSettingsProvider(ILogger<LokiSettingsProvider> logger)
    {
        _logger = logger;
        BaseDirectory = AppContext.BaseDirectory;
        FilePath = Path.Combine(
            BaseDirectory,
            LokiSettingsLoader.OverrideRelativePath.Replace('/', Path.DirectorySeparatorChar));

        // 首次运行时把内嵌默认配置释放成可编辑文件（与 WPHTool.Api 的配置文件策略一致）。
        LokiSettingsLoader.EnsureSettingsFile(BaseDirectory);

        _current = Load();
    }

    /// <summary>配置文件根目录（通常为 AppContext.BaseDirectory）。</summary>
    public string BaseDirectory { get; }

    /// <summary>现场可编辑的配置文件绝对路径。</summary>
    public string FilePath { get; }

    /// <summary>当前业务配置快照。</summary>
    public AppSettings Current
    {
        get
        {
            lock (_sync)
                return _current;
        }
    }

    /// <summary>
    /// 修改并回写业务配置。
    /// </summary>
    /// <param name="mutate">对配置对象的就地修改委托。</param>
    /// <returns>回写结果说明；空字符串表示成功。</returns>
    public string Save(Action<AppSettings>? mutate = null)
    {
        lock (_sync)
        {
            mutate?.Invoke(_current);

            try
            {
                _current.Normalize();

                JsonObject root;
                var text = File.Exists(FilePath)
                    ? File.ReadAllText(FilePath, Encoding.UTF8)
                    : LokiSettingsLoader.ReadEmbeddedSettingsText() ?? "{}";

                try
                {
                    root = JsonNode.Parse(text) as JsonObject ?? new JsonObject();
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "配置文件解析失败，回写时以空对象重建：{Path}", FilePath);
                    root = new JsonObject();
                }

                root[RootNodeName] = JsonSerializer.SerializeToNode(_current, WriteOptions);

                var directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                var tempPath = FilePath + ".tmp";
                File.WriteAllText(tempPath, root.ToJsonString(WriteOptions), new UTF8Encoding(false));
                File.Move(tempPath, FilePath, true);

                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "配置回写失败：{Path}", FilePath);
                return ex.Message;
            }
        }
    }

    /// <summary>从磁盘覆盖文件（或内嵌默认值）装载业务配置。</summary>
    private AppSettings Load()
    {
        try
        {
            string? text = null;
            if (File.Exists(FilePath))
                text = File.ReadAllText(FilePath, Encoding.UTF8);

            text ??= LokiSettingsLoader.ReadEmbeddedSettingsText();
            if (string.IsNullOrWhiteSpace(text))
            {
                _logger.LogWarning("未找到任何配置来源，使用内置默认业务参数");
                return Normalize(new AppSettings());
            }

            return Parse(text);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "装载配置失败，使用内置默认业务参数");
            return Normalize(new AppSettings());
        }
    }

    private AppSettings Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        var rootElement = document.RootElement;

        var section = rootElement;
        if (rootElement.ValueKind == JsonValueKind.Object
            && rootElement.TryGetProperty(RootNodeName, out var node)
            && node.ValueKind == JsonValueKind.Object)
        {
            section = node;
        }
        else if (rootElement.ValueKind == JsonValueKind.Object
                 && rootElement.TryGetProperty("lokiUrl", out _))
        {
            // 旧版 LokiBackfillTool 的平铺配置：根节点即业务字段。
            _logger.LogInformation("检测到旧版平铺配置，已按 Loki 节点重新装载：{Path}", FilePath);
        }

        var settings = section.Deserialize<AppSettings>(ReadOptions) ?? new AppSettings();
        settings.SourcePath = FilePath;
        return Normalize(settings);
    }

    private AppSettings Normalize(AppSettings settings)
    {
        settings.Normalize();
        return settings;
    }
}
