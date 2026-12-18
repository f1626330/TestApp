using System.IO;
using System.Text;
using System.Text.Json;

namespace PMI.LokiBackfillTool.Api.Configuration;

/// <summary>
/// wph-settings.json 的统一装载入口。
///
/// 该文件是后端唯一的配置文件，两个顶层节点各管一件事：
///   Wph        —— Options 配置（功能开关、连接池、trace 等，绑定到 WphOptions）；
///   DataSource —— 机台数据源清单（当前机台 + 机台列表，绑定到 MachineDataSourceOptions）。
/// 运行期对机台的增删改由 WphSettingsStore 定点写回同一份文件的 DataSource 节点。
///
/// 该文件随 PMI.LokiBackfillTool.Api 编译为嵌入资源（见 csproj 中显式设置的 LogicalName），
/// 因此插件内嵌宿主（WPHTool.LocalApiHost）与独立后端服务读到的是同一份默认值，
/// 不再依赖宿主进程工作目录里是否恰好存在该文件。
///
/// 装载优先级（后加入的配置源覆盖先加入的）：
///   1) 嵌入资源 —— 编译期默认值，随代码版本走；
///   2) {baseDirectory}/config/loki-settings.json —— 现场覆盖，首次运行由嵌入资源释放；
///   3) 环境变量 —— 由调用方在最后追加，保证临时调试优先级最高。
/// </summary>
public static class LokiSettingsLoader
{
    /// <summary>csproj 中显式指定的 LogicalName。</summary>
    public const string EmbeddedResourceName = "PMI.LokiBackfillTool.Api.config.loki-settings.json";

    /// <summary>磁盘覆盖文件的相对路径（相对于调用方传入的 baseDirectory）。</summary>
    public const string OverrideRelativePath = "config/loki-settings.json";

    /// <summary>
    /// 向配置构建器追加 wph-settings.json 配置源。
    /// </summary>
    /// <param name="builder">配置构建器。</param>
    /// <param name="baseDirectory">
    /// 磁盘覆盖文件的根目录，插件/独立服务通常传 <see cref="AppContext.BaseDirectory"/>；
    /// 传 null 表示仅使用嵌入资源。
    /// </param>
    /// <returns>同一个 builder，便于链式调用。</returns>
    public static IConfigurationBuilder AddLokiSettings(
        this IConfigurationBuilder builder,
        string? baseDirectory = null)
    {
        var embedded = ReadEmbeddedSettings();
        if (embedded is not null)
            builder.Add(new LokiSettingsSource(embedded));

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            // 首次运行时把内嵌默认值释放成可编辑文件，之后现场只改这个文件即可。
            EnsureSettingsFile(baseDirectory);

            var overridePath = Path.Combine(
                baseDirectory,
                OverrideRelativePath.Replace('/', Path.DirectorySeparatorChar));

            var fileValues = ReadJsonFile(overridePath);
            if (fileValues is not null)
                builder.Add(new LokiSettingsSource(fileValues));
        }

        return builder;
    }

    /// <summary>
    /// 首次运行时把内嵌默认配置释放为 {baseDirectory}/config/loki-settings.json，
    /// 供现场直接编辑；文件已存在时保持不动，避免重新编译冲掉现场配置。
    /// </summary>
    /// <param name="baseDirectory">覆盖文件所在的根目录，通常传 <see cref="AppContext.BaseDirectory"/>。</param>
    public static void EnsureSettingsFile(string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return;

        var path = Path.Combine(
            baseDirectory,
            OverrideRelativePath.Replace('/', Path.DirectorySeparatorChar));

        if (File.Exists(path))
            return;

        var json = ReadEmbeddedSettingsText();
        if (json is null)
            return;

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[WPHTool] 释放默认配置失败 {path}: {ex.Message}");
        }
    }

    /// <summary>读取程序集内嵌的默认配置；资源缺失时返回 null。</summary>
    private static IDictionary<string, string?>? ReadEmbeddedSettings()
    {
        var json = ReadEmbeddedSettingsText();
        return json is null ? null : ParseJson(json);
    }

    /// <summary>读取程序集内嵌配置的原始文本；资源缺失或读取失败时返回 null。</summary>
    public static string? ReadEmbeddedSettingsText()
    {
        try
        {
            using var stream = typeof(LokiSettingsLoader).Assembly
                .GetManifestResourceStream(EmbeddedResourceName);

            if (stream is null)
                return null;

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[WPHTool] 读取内嵌配置失败 {EmbeddedResourceName}: {ex.Message}");
            return null;
        }
    }

    /// <summary>读取磁盘覆盖配置；文件不存在或解析失败时返回 null。</summary>
    private static IDictionary<string, string?>? ReadJsonFile(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? ParseJson(File.ReadAllText(filePath)) : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[WPHTool] 读取配置文件失败 {filePath}: {ex.Message}");
            return null;
        }
    }

    private static IDictionary<string, string?> ParseJson(string json)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        using var document = JsonDocument.Parse(json);
        Flatten(document.RootElement, null, values);

        return values;
    }

    /// <summary>把 JSON 展平为 "Wph:Features:Timeline" 形式的键值对。</summary>
    private static void Flatten(
        JsonElement element,
        string? prefix,
        IDictionary<string, string?> sink)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var key = string.IsNullOrEmpty(prefix)
                        ? property.Name
                        : prefix + ":" + property.Name;
                    Flatten(property.Value, key, sink);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, prefix + ":" + index++, sink);
                }
                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                break;

            default:
                if (!string.IsNullOrEmpty(prefix))
                    sink[prefix] = element.ToString();
                break;
        }
    }

    /// <summary>
    /// 极简配置源：只依赖 IConfigurationSource / ConfigurationProvider，
    /// 避免为读一个 JSON 引入 Microsoft.Extensions.Configuration.Json 依赖。
    /// </summary>
    private sealed class LokiSettingsSource : IConfigurationSource
    {
        private readonly IDictionary<string, string?> _data;

        public LokiSettingsSource(IDictionary<string, string?> data) => _data = data;

        public IConfigurationProvider Build(IConfigurationBuilder builder)
            => new LokiSettingsConfigurationProvider(_data);
    }

    private sealed class LokiSettingsConfigurationProvider : ConfigurationProvider
    {
        private readonly IDictionary<string, string?> _data;

        public LokiSettingsConfigurationProvider(IDictionary<string, string?> data) => _data = data;

        public override void Load()
            => Data = new Dictionary<string, string?>(_data, StringComparer.OrdinalIgnoreCase);
    }
}
