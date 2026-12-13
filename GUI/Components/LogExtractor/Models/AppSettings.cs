using System.Text.Json.Serialization;

namespace LogExtractor.Models;

/// <summary>站点定义：站点名 + 该站点下属的设备ID列表（可在 settings.json 中自由增删）。</summary>
public sealed class SiteDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("devices")]
    public List<string> Devices { get; set; } = new();
}

/// <summary>
/// 界面持久化配置，落盘为程序目录（不可写时回落 %AppData%）下的 settings.json。
/// 全部字段均为可读可改的纯文本，便于现场直接编辑扩展站点与设备。
/// </summary>
public sealed class AppSettings
{
    public const string DefaultLogDirectory = @"D:\PMIWork\BFI\log";

    // 输出根目录无界面编辑入口，缺失或为空时按此默认值兜底（正常场景由 settings.json 的 outputRootDirectory 提供）。
    public const string DefaultOutputRoot = @"C:\Users\JC1805\Desktop\data_export";

    public const string DefaultDeviceId = "BFI-200XT-2";

    [JsonPropertyName("logDirectory")]
    public string LogDirectory { get; set; } = DefaultLogDirectory;

    [JsonPropertyName("outputRootDirectory")]
    public string OutputRootDirectory { get; set; } = DefaultOutputRoot;

    /// <summary>站点：界面不再提供选择入口，只读此处配置；缺失、为空或不在 sites 列表内时按默认站点兜底。</summary>
    [JsonPropertyName("site")]
    public string Site { get; set; } = "PXW";

    /// <summary>设备ID：界面不再提供选择入口，只读此处配置；缺失、为空或不在该站点设备列表内时按默认设备兜底。</summary>
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = DefaultDeviceId;

    [JsonPropertyName("sites")]
    public List<SiteDefinition> Sites { get; set; } = CreateDefaultSites();

    /// <summary>每个站点上一次使用的设备ID映射（界面已无切换入口，仅作为配置数据保留）。</summary>
    [JsonPropertyName("lastDeviceBySite")]
    public Dictionary<string, string> LastDeviceBySite { get; set; } = new();

    public static List<SiteDefinition> CreateDefaultSites()
    {
        return new List<SiteDefinition>
        {
            new() { Name = "PXW", Devices = new List<string> { DefaultDeviceId } },
            new() { Name = "JH", Devices = new List<string> { DefaultDeviceId } },
            new() { Name = "IRAY", Devices = new List<string> { DefaultDeviceId } },
            new() { Name = "ICEAM", Devices = new List<string> { DefaultDeviceId } },
            new() { Name = "PMISZ", Devices = new List<string> { DefaultDeviceId } },
            new() { Name = "PMISH", Devices = new List<string> { DefaultDeviceId } }
        };
    }

    public static AppSettings CreateDefault()
    {
        return new AppSettings { Sites = CreateDefaultSites() };
    }

    public SiteDefinition? FindSite(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return Sites.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public string LastDeviceOf(string? site)
    {
        if (string.IsNullOrWhiteSpace(site))
        {
            return string.Empty;
        }

        return LastDeviceBySite.TryGetValue(site.Trim().ToUpperInvariant(), out string? device) ? device : string.Empty;
    }
}
