using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LogExtractor.Models;

namespace LogExtractor.Services;

/// <summary>
/// settings.json 读写。优先写入程序所在目录；该目录不可写时自动回落到
/// %AppData%\LogExtractor\settings.json。读取失败不抛异常，一律回落默认值并记录提示。
/// </summary>
public static class SettingsService
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly List<string> WarningsList = new();

    /// <summary>当前实际使用的 settings.json 绝对路径。</summary>
    public static string SettingsPath { get; private set; } = string.Empty;

    /// <summary>本次加载过程中的非阻断提示（如读取失败已回落默认值）。</summary>
    public static IReadOnlyList<string> LoadWarnings => WarningsList;

    public static string FallbackPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LogExtractor",
        FileName);

    /// <summary>加载配置；文件不存在时立即生成一份默认配置，便于用户直接编辑。</summary>
    public static AppSettings Load()
    {
        WarningsList.Clear();
        SettingsPath = ResolveSettingsPath();

        AppSettings settings;
        if (!File.Exists(SettingsPath))
        {
            settings = Normalize(AppSettings.CreateDefault());
            TrySave(settings, out _);
            return settings;
        }

        try
        {
            string json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            settings = loaded == null
                ? AppSettings.CreateDefault()
                : Normalize(loaded);
            if (loaded == null)
            {
                WarningsList.Add("settings.json 内容为空，已回落到默认配置。");
            }
        }
        catch (Exception ex)
        {
            WarningsList.Add($"settings.json 读取失败，已回落到默认配置：{ex.Message}");
            settings = Normalize(AppSettings.CreateDefault());
        }

        return settings;
    }

    /// <summary>保存配置；失败时尝试回落到 %AppData% 并返回 false + 错误说明。</summary>
    public static bool Save(AppSettings settings, out string? error)
    {
        error = null;
        AppSettings normalized = Normalize(settings);
        if (TrySave(normalized, out error))
        {
            return true;
        }

        string fallback = FallbackPath;
        if (!string.Equals(fallback, SettingsPath, StringComparison.OrdinalIgnoreCase))
        {
            if (TryWrite(fallback, normalized, out string? fallbackError))
            {
                SettingsPath = fallback;
                error = $"程序目录不可写，配置已改存到 {fallback}（原错误：{error}）";
                return true;
            }

            error = "配置保存失败：" + fallbackError;
            return false;
        }

        error = "配置保存失败：" + error;
        return false;
    }

    private static bool TrySave(AppSettings settings, out string? error)
    {
        if (string.IsNullOrEmpty(SettingsPath))
        {
            SettingsPath = ResolveSettingsPath();
        }

        return TryWrite(SettingsPath, settings, out error);
    }

    private static bool TryWrite(string path, AppSettings settings, out string? error)
    {
        error = null;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temp, path, null);
                }
                catch (Exception)
                {
                    File.Copy(temp, path, true);
                    File.Delete(temp);
                }
            }
            else
            {
                File.Move(temp, path);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 解析 settings.json 的实际路径。
    /// 独立运行（自身进程启动）时保持原行为：程序目录可写则用程序目录，否则回落 %AppData%。
    /// 被 TestApp.GUI 作为插件加载时，程序集位于框架创建的影子副本目录、<see cref="AppContext.BaseDirectory"/> 指向宿主程序目录，
    /// 若沿用原规则会把配置写到临时目录或宿主目录，导致“目录记忆”失效或污染宿主，因此一律使用 %AppData% 下的稳定路径。
    /// </summary>
    private static string ResolveSettingsPath()
    {
        if (!IsStandaloneProcess())
        {
            return FallbackPath;
        }

        string programDirectory = AppContext.BaseDirectory;
        string candidate = Path.Combine(programDirectory, FileName);
        string probe = Path.Combine(programDirectory, ".write_probe_" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }

            File.Delete(probe);
            return candidate;
        }
        catch (Exception)
        {
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch (Exception)
            {
                // 探测文件清理失败不影响主流程。
            }

            return FallbackPath;
        }
    }

    /// <summary>当前进程是否为 LogExtractor 自身启动（而非被 TestApp.GUI 作为插件加载）。</summary>
    private static bool IsStandaloneProcess()
    {
        string? entryName = Assembly.GetEntryAssembly()?.GetName().Name;
        string selfName = typeof(SettingsService).Assembly.GetName().Name ?? string.Empty;
        return string.Equals(entryName, selfName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>补齐缺失项、去重、保证站点与设备始终可用，避免手改配置后界面崩溃。</summary>
    private static AppSettings Normalize(AppSettings settings)
    {
        settings.LogDirectory = string.IsNullOrWhiteSpace(settings.LogDirectory)
            ? AppSettings.DefaultLogDirectory
            : settings.LogDirectory.Trim();

        bool outputRootMissing = string.IsNullOrWhiteSpace(settings.OutputRootDirectory);
        settings.OutputRootDirectory = outputRootMissing
            ? AppSettings.DefaultOutputRoot
            : settings.OutputRootDirectory.Trim();

        if (outputRootMissing)
        {
            AddWarning("settings.json 未配置 outputRootDirectory，已按默认输出目录兜底：" + AppSettings.DefaultOutputRoot);
        }

        var validSites = new List<SiteDefinition>();
        if (settings.Sites != null)
        {
            foreach (SiteDefinition site in settings.Sites)
            {
                if (site == null || string.IsNullOrWhiteSpace(site.Name))
                {
                    continue;
                }

                string name = site.Name.Trim();
                if (validSites.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var devices = new List<string>();
                if (site.Devices != null)
                {
                    foreach (string device in site.Devices)
                    {
                        string value = (device ?? string.Empty).Trim();
                        if (value.Length == 0 || devices.Contains(value, StringComparer.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        devices.Add(value);
                    }
                }

                if (devices.Count == 0)
                {
                    devices.Add(AppSettings.DefaultDeviceId);
                }

                validSites.Add(new SiteDefinition { Name = name, Devices = devices });
            }
        }

        if (validSites.Count == 0)
        {
            validSites = AppSettings.CreateDefaultSites();
        }

        settings.Sites = validSites;

        // 站点与设备ID 只来自 settings.json（界面已不提供任何修正入口）：
        // 缺失、为空或不在已声明的 sites 集合内时，一律按既有默认值兜底，提示进入 WarningsList 由状态栏显示一次。
        string defaultSiteName = validSites[0].Name;
        string site0 = (settings.Site ?? string.Empty).Trim();
        if (site0.Length == 0)
        {
            site0 = defaultSiteName;
            AddWarning("settings.json 未配置 site，站点已按默认值兜底：" + defaultSiteName);
        }

        SiteDefinition? current = settings.FindSite(site0);
        if (current == null)
        {
            AddWarning("settings.json 中的 site \"" + site0 + "\" 不在 sites 列表内，站点已按默认值兜底：" + defaultSiteName);
            site0 = defaultSiteName;
            current = settings.FindSite(defaultSiteName) ?? validSites[0];
        }

        settings.Site = current.Name;

        string device0;
        if (string.IsNullOrWhiteSpace(settings.DeviceId))
        {
            device0 = current.Devices[0];
            AddWarning("settings.json 未配置 deviceId，设备ID 已按默认值兜底：" + device0);
        }
        else
        {
            device0 = settings.DeviceId.Trim();
            if (!current.Devices.Any(d => string.Equals(d, device0, StringComparison.OrdinalIgnoreCase)))
            {
                device0 = current.Devices[0];
                AddWarning("settings.json 中的 deviceId 不在站点 " + current.Name + " 的设备列表内，设备ID 已按默认值兜底：" + device0);
            }
        }

        settings.DeviceId = device0;

        var lastDevices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings.LastDeviceBySite != null)
        {
            foreach (KeyValuePair<string, string> pair in settings.LastDeviceBySite)
            {
                string key = (pair.Key ?? string.Empty).Trim();
                string value = (pair.Value ?? string.Empty).Trim();
                if (key.Length == 0 || value.Length == 0)
                {
                    continue;
                }

                lastDevices[key.ToUpperInvariant()] = value;
            }
        }

        lastDevices[current.Name.ToUpperInvariant()] = settings.DeviceId;
        settings.LastDeviceBySite = lastDevices;

        return settings;
    }

    /// <summary>同一提示只登记一次，供状态栏统一显示（不弹窗）。</summary>
    private static void AddWarning(string notice)
    {
        if (!string.IsNullOrWhiteSpace(notice) && !WarningsList.Contains(notice))
        {
            WarningsList.Add(notice);
        }
    }
}
