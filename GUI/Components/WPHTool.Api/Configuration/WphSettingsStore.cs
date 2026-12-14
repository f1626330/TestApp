using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace PMI.WPHTool.Api.Configuration;

/// <summary>
/// wph-settings.json 的落盘入口：负责把运行期变更（机台数据源）写回统一配置文件。
///
/// 该文件既是 Options 配置源（<c>Wph:*</c>、<c>DataSource:*</c>），也是机台清单的持久化载体，
/// 因此写入必须"定点更新"：只替换 <c>DataSource</c> 节点，其余节点（Wph、以及现场自行追加的
/// 任意节点）原样保留，避免把人工维护的内容冲掉。
///
/// 读取职责不在这里：<see cref="WphSettingsLoader"/> 已把嵌入默认值 + 磁盘覆盖 + 环境变量
/// 合并进 <see cref="Microsoft.Extensions.Configuration.IConfiguration"/>，消费方直接绑定即可。
/// </summary>
public sealed class WphSettingsStore
{
    private static readonly JsonSerializerOptions PersistJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions DocumentJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ILogger<WphSettingsStore>? _logger;

    public WphSettingsStore(ILogger<WphSettingsStore>? logger = null)
        : this(AppContext.BaseDirectory, logger)
    {
    }

    /// <param name="baseDirectory">配置文件所在根目录，插件/独立服务均为 <see cref="AppContext.BaseDirectory"/>。</param>
    /// <param name="logger">可选日志。</param>
    public WphSettingsStore(string baseDirectory, ILogger<WphSettingsStore>? logger = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        _logger = logger;
    }

    public string BaseDirectory { get; }

    /// <summary>统一配置文件的绝对路径：<c>{baseDirectory}/config/wph-settings.json</c>。</summary>
    public string FilePath => Path.Combine(
        BaseDirectory,
        WphSettingsLoader.OverrideRelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// 把机台数据源写回统一配置文件的 <c>DataSource</c> 节点。
    /// 文件缺失时先由嵌入默认值生成，保证写出来的仍是结构完整的配置。
    /// </summary>
    /// <returns>写入成功返回 true；失败只记日志，不影响内存中的运行状态。</returns>
    public bool SaveDataSource(MachineDataSourceOptions value)
    {
        if (value is null)
        {
            return false;
        }

        var path = FilePath;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var root = LoadDocument(path);
            root["DataSource"] = JsonSerializer.SerializeToNode(value, PersistJsonOptions);

            File.WriteAllText(path, root.ToJsonString(DocumentJsonOptions), new UTF8Encoding(false));
            _logger?.LogDebug("数据源配置已写回 {Path}", path);
            return true;
        }
        catch (Exception e)
        {
            _logger?.LogWarning("数据源配置持久化失败({Path}): {Message}", path, e.Message);
            return false;
        }
    }

    /// <summary>读取现有文档；缺失或损坏时退化为嵌入默认值，再退化为空文档。</summary>
    private JsonObject LoadDocument(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject existing)
                {
                    return existing;
                }
            }
            catch (Exception e)
            {
                _logger?.LogWarning("配置文件解析失败({Path})，将按嵌入默认值重建: {Message}", path, e.Message);
            }
        }

        var embedded = WphSettingsLoader.ReadEmbeddedSettingsText();
        if (!string.IsNullOrWhiteSpace(embedded))
        {
            try
            {
                if (JsonNode.Parse(embedded!) is JsonObject seeded)
                {
                    return seeded;
                }
            }
            catch (Exception e)
            {
                _logger?.LogWarning("嵌入默认配置解析失败: {Message}", e.Message);
            }
        }

        return new JsonObject();
    }
}
