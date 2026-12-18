using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>
/// 一个文件的 site / equipment_id 解析结果。
/// 解析成功取解析值；解析失败回退用户在界面上的选择。
/// </summary>
public sealed class ResolvedMetadata
{
    public string Site { get; init; } = string.Empty;

    public string EquipmentId { get; init; } = string.Empty;

    /// <summary>解析来源说明，例如「site←压缩包名 · equipment_id←用户选择」。</summary>
    public string Source { get; init; } = string.Empty;

    public bool SiteParsed { get; init; }

    public bool EquipmentParsed { get; init; }

    /// <summary>是否存在回退（任一字段未解析成功）。</summary>
    public bool HasFallback => !SiteParsed || !EquipmentParsed;

    /// <summary>回退详情，供状态栏提示使用。</summary>
    public string FallbackNote
    {
        get
        {
            if (!HasFallback)
            {
                return string.Empty;
            }

            var missing = new List<string>();
            if (!SiteParsed)
            {
                missing.Add(Site.Length > 0 ? "site 已回退用户选择" : "site 未解析且未选择");
            }

            if (!EquipmentParsed)
            {
                missing.Add(EquipmentId.Length > 0 ? "equipment_id 已回退用户选择" : "equipment_id 未解析且未选择");
            }

            return string.Join("；", missing);
        }
    }
}

/// <summary>
/// 从压缩包名 / 包内日志文件名解析 site、equipment_id，
/// 并按配置模板展开 filename label。
/// 规则全部来自 settings.json（siteWhitelist / sitePattern / equipmentIdPattern / filenameLabel）。
/// </summary>
public static class MetadataResolver
{
    /// <summary>
    /// 解析 site 与 equipment_id。压缩包名优先，包内日志文件名兜底，均失败回落用户选择。
    /// </summary>
    public static ResolvedMetadata Resolve(
        string archiveFileName,
        string logFileName,
        string logRelativePath,
        AppSettings settings,
        string? userSite,
        string? userEquipment)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string archiveBase = ArchiveExtractor.StripArchiveExtension(archiveFileName ?? string.Empty);
        string logBase = StripLogExtension(logFileName ?? string.Empty);
        string relativeBase = StripLogExtension(NormalizeSeparator(logRelativePath ?? string.Empty));

        string siteArchive = MatchSite(archiveBase, settings);
        string siteLog = siteArchive.Length == 0 ? MatchSite(logBase, settings) : string.Empty;
        if (siteArchive.Length == 0 && siteLog.Length == 0)
        {
            siteLog = MatchSite(relativeBase, settings);
        }

        string equipArchive = MatchEquipment(archiveBase, settings);
        string equipLog = equipArchive.Length == 0 ? MatchEquipment(logBase, settings) : string.Empty;
        if (equipArchive.Length == 0 && equipLog.Length == 0)
        {
            equipLog = MatchEquipment(relativeBase, settings);
        }

        bool siteParsed = siteArchive.Length > 0 || siteLog.Length > 0;
        bool equipParsed = equipArchive.Length > 0 || equipLog.Length > 0;

        string site = siteArchive.Length > 0 ? siteArchive : siteLog;
        string equipment = equipArchive.Length > 0 ? equipArchive : equipLog;

        string siteOrigin = siteArchive.Length > 0 ? "压缩包名" : (siteLog.Length > 0 ? "日志名" : string.Empty);
        string equipOrigin = equipArchive.Length > 0 ? "压缩包名" : (equipLog.Length > 0 ? "日志名" : string.Empty);

        if (!siteParsed)
        {
            site = (userSite ?? string.Empty).Trim();
            siteOrigin = site.Length > 0 ? "用户选择" : "未解析";
        }

        if (!equipParsed)
        {
            equipment = (userEquipment ?? string.Empty).Trim();
            equipOrigin = equipment.Length > 0 ? "用户选择" : "未解析";
        }

        // 界面取值优先：用户在界面上填写或修改的值必须真实贯穿后续全部环节
        string uiSite = (userSite ?? string.Empty).Trim();
        if (uiSite.Length > 0 && !string.Equals(uiSite, site, StringComparison.OrdinalIgnoreCase))
        {
            site = uiSite;
            siteOrigin = "界面设定";
        }

        string uiEquipment = (userEquipment ?? string.Empty).Trim();
        if (uiEquipment.Length > 0 && !string.Equals(uiEquipment, equipment, StringComparison.OrdinalIgnoreCase))
        {
            equipment = uiEquipment;
            equipOrigin = "界面设定";
        }

        return new ResolvedMetadata
        {
            Site = site,
            EquipmentId = equipment,
            Source = $"site←{siteOrigin} · equipment_id←{equipOrigin}",
            SiteParsed = siteParsed,
            EquipmentParsed = equipParsed
        };
    }

    /// <summary>
    /// 展开 filename label 模板，支持 {zipName} {zipFileName} {logName} {relativePath} {site} {equipmentId}。
    /// 结果为空时回落日志文件名。
    /// </summary>
    public static string ExpandFilenameLabel(
        string template,
        string archiveFileName,
        string logFileName,
        string logRelativePath,
        string site,
        string equipmentId)
    {
        string zipFileName = archiveFileName ?? string.Empty;
        string zipName = ArchiveExtractor.StripArchiveExtension(zipFileName);
        string logName = (logFileName ?? string.Empty).Trim();
        string logNameNoExt = StripLogExtension(logName);
        string relative = NormalizeSeparator(logRelativePath ?? string.Empty);

        string result = string.IsNullOrWhiteSpace(template)
            ? "/data/backfill/{zipName}/{logName}"
            : template.Trim();

        result = result
            .Replace("{zipFileName}", zipFileName, StringComparison.OrdinalIgnoreCase)
            .Replace("{zipName}", zipName, StringComparison.OrdinalIgnoreCase)
            .Replace("{relativePath}", relative, StringComparison.OrdinalIgnoreCase)
            .Replace("{logName}", logName, StringComparison.OrdinalIgnoreCase)
            .Replace("{logNameNoExt}", logNameNoExt, StringComparison.OrdinalIgnoreCase)
            .Replace("{site}", site ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{equipmentId}", equipmentId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{equipment_id}", equipmentId ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        result = NormalizeSeparator(result).Replace("//", "/", StringComparison.Ordinal).Trim();
        return result.Length > 0 ? result : logName;
    }

    /// <summary>把 Windows 路径分隔符统一为 /，避免 label 中出现反斜杠。</summary>
    public static string NormalizeSeparator(string value)
        => (value ?? string.Empty).Replace('\\', '/');

    /// <summary>从任意文本（通常为压缩包文件名）解析 site 并做白名单校验，失败返回空串。</summary>
    public static string MatchSiteValue(string text, AppSettings settings)
        => settings is null ? string.Empty : MatchSite(text ?? string.Empty, settings);

    /// <summary>从任意文本（通常为压缩包文件名）解析 equipment_id，失败返回空串。</summary>
    public static string MatchEquipmentValue(string text, AppSettings settings)
        => settings is null ? string.Empty : MatchEquipment(text ?? string.Empty, settings);

    private static string StripLogExtension(string name)
    {
        string value = name ?? string.Empty;
        if (value.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
        {
            value = value.Substring(0, value.Length - 4);
        }
        else if (value.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            value = value.Substring(0, value.Length - 3);
        }

        return value;
    }

    private static string MatchSite(string text, AppSettings settings)
    {
        string matched = MatchGroup(text, settings.SitePattern, "site");
        if (matched.Length == 0)
        {
            return string.Empty;
        }

        System.Collections.Generic.List<string> whitelist = settings.SiteWhitelist;
        if (whitelist is null || whitelist.Count == 0)
        {
            return matched;
        }

        string? canonical = whitelist.FirstOrDefault(
            s => string.Equals(s, matched, StringComparison.OrdinalIgnoreCase));
        return canonical ?? string.Empty;
    }

    private static string MatchEquipment(string text, AppSettings settings)
    {
        string matched = MatchGroup(text, settings.EquipmentIdPattern, "equipment_id");
        return matched.Trim().TrimEnd('_', '-', '.');
    }

    /// <summary>按给定正则取命名分组；正则非法或未命中均返回空串。</summary>
    private static string MatchGroup(string text, string pattern, string groupName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(pattern))
        {
            return string.Empty;
        }

        try
        {
            Match match = Regex.Match(text, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            if (!match.Success)
            {
                return string.Empty;
            }

            if (match.Groups[groupName].Success && match.Groups[groupName].Value.Length > 0)
            {
                return match.Groups[groupName].Value.Trim();
            }

            return match.Value.Trim();
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
        catch (RegexMatchTimeoutException)
        {
            return string.Empty;
        }
    }
}
