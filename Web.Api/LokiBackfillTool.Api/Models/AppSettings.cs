using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>
/// 程序配置（程序目录 settings.json）。Loki 连接参数、filename label 模板、
/// site / equipment_id 解析规则、批次上限均由本配置驱动，界面上不再展示。
/// </summary>
public sealed class AppSettings
{
    /// <summary>Loki 网关根地址（不含 /loki/api/v1）。</summary>
    public string LokiUrl { get; set; } = "http://10.100.114.68:3100";

    /// <summary>租户头 X-Scope-OrgID。</summary>
    public string TenantId { get; set; } = "tenant1";

    /// <summary>单次查询 / 校验的超时秒数。</summary>
    public int QueryTimeoutSeconds { get; set; } = 100;

    /// <summary>单请求最大条目数（硬上限 1000）。</summary>
    public int BatchMaxEntries { get; set; } = 1000;

    /// <summary>单请求最大字节数（硬上限 4MB）。</summary>
    public long BatchMaxBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>429 退避重试次数上限。</summary>
    public int MaxRetry { get; set; } = 3;

    /// <summary>query_range 校验的 limit。</summary>
    public int QueryLimit { get; set; } = 5000;

    /// <summary>
    /// filename label 取值。支持固定值，也支持占位符模板：
    /// {zipName} 压缩包文件名（不含扩展名）、{logName} 日志文件名、
    /// {site} 解析出的站点、{equipmentId} 解析出的设备号、{zipFileName} 压缩包完整文件名。
    /// </summary>
    public string FilenameLabel { get; set; } = @"/data/backfill/{zipName}/{logName}";

    /// <summary>站点白名单：sitePattern 命中但不在白名单内视为解析失败。</summary>
    public List<string> SiteWhitelist { get; set; } = new()
    {
        "PMI_SH",
        "PMI_SZ",
        "PXW",
        "JH",
        "IRAY",
        "ICEAM",
        "PMISZ",
        "PMISH"
    };

    /// <summary>站点解析正则（具名组 site 可选，缺省取整个匹配）。</summary>
    public string SitePattern { get; set; } = "(?<site>PMI_SH|PMI_SZ|PMISZ|PMISH|ICEAM|IRAY|PXW|JH)";

    /// <summary>设备号解析正则（具名组 equipment_id 可选，缺省取整个匹配）。</summary>
    public string EquipmentIdPattern { get; set; } = @"(?<equipment_id>[A-Z]{2,6}-[A-Z0-9]{2,8}-[A-Z0-9]{1,8}(?:-\d{1,4})?)";

    /// <summary>各站点候选设备号，用于界面下拉候选与站点联动。</summary>
    public Dictionary<string, List<string>> EquipmentIdsBySite { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PMI_SH"] = new() { "BFI-200E-4", "BFI-200XT-2" },
        ["PMI_SZ"] = new() { "SZ-RD-JC1805" },
        ["PXW"] = new() { "BFI-200XT-2" },
        ["JH"] = new() { "BFI-200XT-2" },
        ["IRAY"] = new() { "BFI-200XT-2" },
        ["ICEAM"] = new() { "BFI-200XT-2" },
        ["PMISZ"] = new() { "SZ-RD-JC1805" },
        ["PMISH"] = new() { "BFI-200E-4" }
    };

    /// <summary>上次选择压缩包所在目录。</summary>
    public string LastArchiveDirectory { get; set; } = string.Empty;

    /// <summary>推送后是否默认自动校验。</summary>
    public bool VerifyAfterPush { get; set; } = true;

    // ───────────────────────────── 补采完成后邮件提醒 ─────────────────────────────

    /// <summary>补采完成后是否发送汇总邮件（界面上「补采完成后邮件提醒」勾选框）。</summary>
    [JsonPropertyName("enableMailNotify")]
    public bool EnableMailNotify { get; set; }

    /// <summary>SMTP 服务器地址（为空视为未配置，不发送）。</summary>
    [JsonPropertyName("smtpHost")]
    public string SmtpHost { get; set; } = string.Empty;

    /// <summary>SMTP 端口，默认 25。</summary>
    [JsonPropertyName("smtpPort")]
    public int SmtpPort { get; set; } = 25;

    /// <summary>是否使用 SSL 加密连接。</summary>
    [JsonPropertyName("smtpUseSsl")]
    public bool SmtpUseSsl { get; set; }

    /// <summary>SMTP 认证用户名（留空表示不做认证）。</summary>
    [JsonPropertyName("smtpUser")]
    public string SmtpUser { get; set; } = string.Empty;

    /// <summary>
    /// SMTP 认证密码 / 授权码。只从配置文件读取，界面不提供输入框，
    /// 日志与状态栏仅输出「已配置 / 未配置」，任何位置都不回显明文。
    /// </summary>
    [JsonPropertyName("smtpPassword")]
    public string SmtpPassword { get; set; } = string.Empty;

    /// <summary>发件人地址。</summary>
    [JsonPropertyName("mailFrom")]
    public string MailFrom { get; set; } = string.Empty;

    /// <summary>收件人地址，多个用分号或逗号分隔。</summary>
    [JsonPropertyName("mailTo")]
    public string MailTo { get; set; } = string.Empty;

    /// <summary>邮件主题前缀，默认「[现场日志回传]」。</summary>
    [JsonPropertyName("mailSubjectPrefix")]
    public string MailSubjectPrefix { get; set; } = "[现场日志回传]";

    /// <summary>密码是否已配置（仅供日志 / 状态栏脱敏展示，不参与序列化）。</summary>
    [JsonIgnore]
    public bool MailPasswordConfigured => !string.IsNullOrEmpty(SmtpPassword);

    /// <summary>共享目录根路径的出厂默认值（仅在配置缺省时使用，运行期一律以配置值为准）。</summary>
    public const string DefaultShareRootPath = @"\\10.100.112.119\pmishare\10 现场日志";

    /// <summary>是否在补采推送完成后把压缩包上传（复制）到共享目录，默认启用。</summary>
    [JsonPropertyName("shareUploadEnabled")]
    public bool ShareUploadEnabled { get; set; } = true;

    /// <summary>共享目录根路径（来自配置，代码中不硬编码实际目标路径）。</summary>
    [JsonPropertyName("shareRootPath")]
    public string ShareRootPath { get; set; } = DefaultShareRootPath;

    /// <summary>
    /// 共享目录根路径的「对外访问地址」：与 shareRootPath 指向同一目录，
    /// 但写成人可直接打开的路径（Windows 共享 UNC，例如 <c>\\10.100.112.119\PmiShare</c>，
    /// 或 http 地址）。容器部署时 shareRootPath 是挂载点（<c>/data/share</c>），
    /// 该地址用于邮件与追溯日志中给出可访问的共享目录地址；留空则按 shareRootPath 原样输出。
    /// </summary>
    [JsonPropertyName("shareAccessRoot")]
    public string ShareAccessRoot { get; set; } = string.Empty;

    /// <summary>站点子目录命名模式，默认 {site}；支持 {site} / {siteLower} / {date} 占位符。</summary>
    [JsonPropertyName("shareSiteFolderPattern")]
    public string ShareSiteFolderPattern { get; set; } = "{site}";

    /// <summary>同名文件覆盖策略：Skip（跳过并记录）/ Overwrite（覆盖）/ Rename（加时间戳后缀，默认）。</summary>
    [JsonPropertyName("shareOverwritePolicy")]
    public string ShareOverwritePolicy { get; set; } = "Rename";

    /// <summary>配置来源路径（运行期填入，不参与序列化）。</summary>
    [JsonIgnore]
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>裁剪越界值，保证硬性上限（≤1000 条、≤4MB）。</summary>
    public void Normalize()
    {
        LokiUrl = string.IsNullOrWhiteSpace(LokiUrl) ? "http://10.100.114.68:3100" : LokiUrl.Trim();
        TenantId = (TenantId ?? string.Empty).Trim();
        QueryTimeoutSeconds = Math.Clamp(QueryTimeoutSeconds <= 0 ? 100 : QueryTimeoutSeconds, 5, 600);
        BatchMaxEntries = Math.Clamp(BatchMaxEntries <= 0 ? 1000 : BatchMaxEntries, 1, 1000);
        BatchMaxBytes = Math.Clamp(BatchMaxBytes <= 0 ? 4 * 1024 * 1024 : BatchMaxBytes, 64 * 1024, 4 * 1024 * 1024);
        MaxRetry = Math.Clamp(MaxRetry, 0, 5);
        QueryLimit = Math.Clamp(QueryLimit <= 0 ? 5000 : QueryLimit, 1, 10000);

        if (string.IsNullOrWhiteSpace(FilenameLabel))
        {
            FilenameLabel = @"/data/backfill/{zipName}/{logName}";
        }
        else
        {
            FilenameLabel = FilenameLabel.Trim();
        }

        SiteWhitelist ??= new List<string>();
        SiteWhitelist = SiteWhitelist
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(SitePattern))
        {
            SitePattern = "(?<site>PMI_SH|PMI_SZ|PMISZ|PMISH|ICEAM|IRAY|PXW|JH)";
        }

        if (string.IsNullOrWhiteSpace(EquipmentIdPattern))
        {
            EquipmentIdPattern = @"(?<equipment_id>[A-Z]{2,6}-[A-Z0-9]{2,8}-[A-Z0-9]{1,8}(?:-\d{1,4})?)";
        }

        EquipmentIdsBySite ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var normalizedMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, List<string>> pair in EquipmentIdsBySite)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            normalizedMap[pair.Key.Trim()] = (pair.Value ?? new List<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        EquipmentIdsBySite = normalizedMap;

        LastArchiveDirectory = (LastArchiveDirectory ?? string.Empty).Trim();

        SmtpHost = (SmtpHost ?? string.Empty).Trim();
        SmtpPort = SmtpPort <= 0 ? 25 : Math.Clamp(SmtpPort, 1, 65535);
        SmtpUser = (SmtpUser ?? string.Empty).Trim();
        SmtpPassword ??= string.Empty;
        MailFrom = (MailFrom ?? string.Empty).Trim();
        MailTo = (MailTo ?? string.Empty).Trim();
        MailSubjectPrefix = string.IsNullOrWhiteSpace(MailSubjectPrefix)
            ? "[现场日志回传]"
            : MailSubjectPrefix.Trim();

        ShareRootPath = string.IsNullOrWhiteSpace(ShareRootPath) ? DefaultShareRootPath : ShareRootPath.Trim();
        ShareAccessRoot = (ShareAccessRoot ?? string.Empty).Trim();
        ShareSiteFolderPattern = string.IsNullOrWhiteSpace(ShareSiteFolderPattern)
            ? "{site}"
            : ShareSiteFolderPattern.Trim();
        ShareOverwritePolicy = NormalizeShareOverwritePolicy(ShareOverwritePolicy);
    }

    /// <summary>把覆盖策略规范化为 Skip / Overwrite / Rename（无法识别时回落到最安全的 Rename）。</summary>
    public static string NormalizeShareOverwritePolicy(string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Equals("Skip", StringComparison.OrdinalIgnoreCase))
        {
            return "Skip";
        }

        if (text.Equals("Overwrite", StringComparison.OrdinalIgnoreCase))
        {
            return "Overwrite";
        }

        return "Rename";
    }

    /// <summary>站点候选列表（只来自 SiteWhitelist；不再提供默认站点兜底）。</summary>
    public List<string> GetSiteOptions()
    {
        return new List<string>(SiteWhitelist);
    }

    /// <summary>某站点的设备号候选（只来自 EquipmentIdsBySite；不再有默认设备兜底）。</summary>
    public List<string> GetEquipmentOptions(string? site)
    {
        var list = new List<string>();
        string key = (site ?? string.Empty).Trim();
        if (key.Length > 0 && EquipmentIdsBySite.TryGetValue(key, out List<string>? items))
        {
            list.AddRange(items);
        }

        return list;
    }

}
