using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>浏览选中压缩包后立即解析出的 site / equipment_id，以及给状态栏的提示。</summary>
public sealed class ArchiveSelectionResult
{
    public string ArchivePath { get; init; } = string.Empty;

    public string ArchiveFileName { get; init; } = string.Empty;

    public string Site { get; init; } = string.Empty;

    public string EquipmentId { get; init; } = string.Empty;

    public bool SiteParsed { get; init; }

    public bool EquipmentParsed { get; init; }

    public string SiteOrigin { get; init; } = string.Empty;

    public string EquipmentOrigin { get; init; } = string.Empty;

    /// <summary>白名单命中情况、设备归属补充等需要告知用户的信息。</summary>
    public List<string> Notes { get; } = new();

    public bool Success => Site.Length > 0 && EquipmentId.Length > 0;

    /// <summary>解析来源说明，同时写入追溯日志。</summary>
    public string Source
        => "site\u2190" + (SiteOrigin.Length > 0 ? SiteOrigin : "未解析")
           + " \u00b7 equipment_id\u2190" + (EquipmentOrigin.Length > 0 ? EquipmentOrigin : "未解析");

    /// <summary>状态栏提示文案。</summary>
    public string StatusText
    {
        get
        {
            var parts = new List<string>();
            if (SiteParsed && EquipmentParsed)
            {
                parts.Add("已从压缩包名解析 site=" + Site + " / equipment_id=" + EquipmentId);
            }
            else if (SiteParsed || EquipmentParsed)
            {
                parts.Add("部分解析：site=" + Show(Site) + "\uff08" + SiteOrigin + "\uff09/ equipment_id="
                          + Show(EquipmentId) + "\uff08" + EquipmentOrigin + "\uff09");
            }
            else
            {
                parts.Add("压缩包名未解析出 site / equipment_id，已在界面留空，请手工选择或输入后再提交");
            }

            parts.AddRange(Notes);
            return string.Join(" \u00b7 ", parts);
        }
    }

    private static string Show(string value) => value.Length > 0 ? value : "\uff08空\uff09";
}

/// <summary>
/// 浏览选中压缩包后的解析与回写：
/// 1) 从压缩包文件名解析 site / equipment_id；
/// 2) 校验 site 是否在配置白名单内，不在白名单则提示且不自动采用；
/// 3) 解析出的设备不属于该站点时，补充到该站点设备候选并提示，不静默忽略；
/// 4) 只把解析结果交给界面，不再回写「上次使用站点 / 设备」之类的记忆字段。
/// </summary>
public static class ArchiveSelection
{
    /// <summary>解析压缩包文件名，返回赋值给界面 ComboBox 的 site / equipment_id。</summary>
    public static ArchiveSelectionResult Resolve(
        string archivePath,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(archivePath))
        {
            throw new ArgumentException("压缩包路径为空", nameof(archivePath));
        }

        string fileName = Path.GetFileName(archivePath);
        string archiveBase = ArchiveExtractor.StripArchiveExtension(fileName);

        string rawSite = MetadataResolver.MatchSiteValue(archiveBase, settings);
        string rawEquipment = MetadataResolver.MatchEquipmentValue(archiveBase, settings);

        var notes = new List<string>();
        string site = string.Empty;
        string siteOrigin = "未解析";
        bool siteParsed = false;

        if (rawSite.Length > 0)
        {
            string? canonical = settings.SiteWhitelist
                .FirstOrDefault(s => string.Equals(s, rawSite, StringComparison.OrdinalIgnoreCase));

            if (canonical is null && settings.SiteWhitelist.Count > 0)
            {
                notes.Add("解析出的 site\u300c" + rawSite + "\u300d不在配置白名单内，未自动选中（可手工修改）");
            }
            else
            {
                site = canonical ?? rawSite;
                siteOrigin = "压缩包名";
                siteParsed = true;
            }
        }

        if (!siteParsed)
        {
            // 已移除「默认站点」兜底与沿用旧值：解析失败一律留空，交由用户手工设定
            site = string.Empty;
            siteOrigin = "未解析";
        }

        string equipment = string.Empty;
        string equipmentOrigin = "未解析";
        bool equipmentParsed = rawEquipment.Length > 0;

        if (equipmentParsed)
        {
            equipment = rawEquipment;
            equipmentOrigin = "压缩包名";
        }
        else
        {
            // 已移除「默认设备 / 该站点上次设备」兜底与沿用旧值：解析失败一律留空
            equipment = string.Empty;
            equipmentOrigin = "未解析";
            notes.Add("压缩包名未解析出 equipment_id，请在界面手工选择或输入");
        }

        // 站点与设备一致性：解析出的设备不在该站点候选中时补充进去并提示
        if (site.Length > 0 && equipment.Length > 0 && equipmentParsed)
        {
            bool known = settings.GetEquipmentOptions(site)
                .Any(o => string.Equals(o, equipment, StringComparison.OrdinalIgnoreCase));

            if (!known)
            {
                if (!settings.EquipmentIdsBySite.TryGetValue(site, out List<string>? bucket) || bucket is null)
                {
                    bucket = new List<string>();
                    settings.EquipmentIdsBySite[site] = bucket;
                }

                if (!bucket.Any(b => string.Equals(b, equipment, StringComparison.OrdinalIgnoreCase)))
                {
                    bucket.Add(equipment);
                }

                notes.Add("设备\u300c" + equipment + "\u300d不在站点\u300c" + site
                          + "\u300d的配置候选中，已补充到该站点设备列表");
            }
        }

        var result = new ArchiveSelectionResult
        {
            ArchivePath = Path.GetFullPath(archivePath),
            ArchiveFileName = fileName,
            Site = site,
            EquipmentId = equipment,
            SiteParsed = siteParsed,
            EquipmentParsed = equipmentParsed,
            SiteOrigin = siteOrigin,
            EquipmentOrigin = equipmentOrigin
        };

        result.Notes.AddRange(notes);
        return result;
    }
}
