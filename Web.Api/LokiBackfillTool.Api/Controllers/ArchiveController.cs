using System.IO;
using PMI.LokiBackfillTool.Api.Common;

namespace PMI.LokiBackfillTool.Api.Controllers;

/// <summary>
/// 压缩包相关端点（对应原 MainWindow 的 BrowseArchive_Click / ApplyArchive）。
/// 压缩包由浏览器在本机选取，提交时才上传到服务端；服务端不提供任何原生文件选择对话框。
/// </summary>
[ApiController]
[Route("api/archive")]
public sealed class ArchiveController : ControllerBase
{
    private readonly LokiSettingsProvider _settings;

    public ArchiveController(LokiSettingsProvider settings)
    {
        _settings = settings;
    }

    /// <summary>上传压缩包大小上限：200 MB。</summary>
    public const long MaxUploadBytes = 200L * 1024 * 1024;

    /// <summary>
    /// 浏览器直连场景（无文件选择对话框）下上传本机压缩包：multipart/form-data，字段名 file。
    /// 落盘目录优先取当前配置的 lastArchiveDirectory（存在且可写），否则回落到 {BaseDirectory}\uploads；
    /// 目标文件重名时追加时间戳后缀，不覆盖已有文件。
    /// </summary>
    [HttpPost("upload")]
    [RequestSizeLimit(MaxUploadBytes + 1048576L)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes + 1048576L)]
    public async Task<Result<object>> UploadAsync(
        [FromForm(Name = "file")] IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null)
        {
            var fallbackFile = Request.HasFormContentType ? Request.Form.Files.FirstOrDefault() : null;
            if (fallbackFile is null)
                return Result.Error<object>(1, "未收到上传文件（multipart/form-data 字段名应为 file）");

            file = fallbackFile;
        }

        var originalName = SanitizeFileName(Path.GetFileName(file.FileName ?? string.Empty));
        if (originalName.Length == 0)
            return Result.Error<object>(1, "上传文件缺少有效文件名");

        if (!ArchiveExtractor.IsSupported(originalName))
            return Result.Error<object>(1, "仅支持 zip / tar.gz / tgz / gz 格式：" + originalName);

        if (file.Length <= 0)
            return Result.Error<object>(1, "上传文件为空：" + originalName);

        if (file.Length > MaxUploadBytes)
            return Result.Error<object>(1, "压缩包超过大小上限 " + (MaxUploadBytes / 1024 / 1024) + " MB：" + originalName);

        var usedFallbackDir = false;
        var targetDir = (_settings.Current.LastArchiveDirectory ?? string.Empty).Trim();
        if (targetDir.Length == 0 || !IsWritableDirectory(targetDir))
        {
            targetDir = Path.Combine(AppContext.BaseDirectory, "uploads");
            usedFallbackDir = true;
        }

        string targetPath;
        try
        {
            Directory.CreateDirectory(targetDir);
            targetPath = BuildUniqueTargetPath(targetDir, originalName);
        }
        catch (Exception ex)
        {
            return Result.Error<object>(1, "创建上传目录失败：" + ex.Message);
        }

        try
        {
            using (var target = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await file.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (System.IO.File.Exists(targetPath)) System.IO.File.Delete(targetPath);
            }
            catch (IOException)
            {
                // 清理失败不影响错误返回
            }

            return Result.Error<object>(1, "保存上传文件失败：" + ex.Message);
        }

        NoCache();

        return Result.Ok<object>(new
        {
            path = targetPath,
            fileName = Path.GetFileName(targetPath),
            sizeBytes = SafeLength(targetPath),
            targetDir,
            usedFallbackDir,
        });
    }

    /// <summary>
    /// 仅按压缩包文件名解析 Site / EquipmentId（不读取文件本体，文件不必存在于服务端）。
    /// 供浏览器回退模式使用：用户在本地选中压缩包、尚未上传时也能立刻回填站点与设备。
    /// </summary>
    [HttpGet("inspect-name")]
    public Result<object> InspectByName([FromQuery] string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Result.Error<object>(1, "未提供压缩包文件名");
        }

        string safeName = Path.GetFileName(fileName.Trim());
        try
        {
            var selection = ArchiveSelection.Resolve(safeName, _settings.Current);
            NoCache();
            return Result.Ok<object>(new
            {
                archiveFileName = safeName,
                site = selection.Site,
                equipmentId = selection.EquipmentId,
                siteParsed = selection.SiteParsed,
                equipmentParsed = selection.EquipmentParsed,
                siteOrigin = selection.SiteOrigin,
                equipmentOrigin = selection.EquipmentOrigin,
                notes = selection.Notes
            });
        }
        catch (Exception ex)
        {
            return Result.Error<object>(1, "压缩包名解析失败：" + ex.Message);
        }
    }

    [HttpGet("inspect")]
    public Result<object> Inspect([FromQuery] string? path)
    {
        var archivePath = (path ?? string.Empty).Trim();
        if (archivePath.Length == 0)
            return Result.Error<object>(1, "未提供压缩包路径");

        if (!System.IO.File.Exists(archivePath))
            return Result.Error<object>(1, "压缩包不存在：" + archivePath);

        if (!ArchiveExtractor.IsSupported(archivePath))
            return Result.Error<object>(1, "仅支持 zip / tar.gz / tgz / gz 格式：" + Path.GetFileName(archivePath));

        ArchiveSelectionResult selection;
        try
        {
            selection = ArchiveSelection.Resolve(archivePath, _settings.Current);
        }
        catch (Exception ex)
        {
            return Result.Error<object>(1, "压缩包解析失败：" + ex.Message);
        }

        var savedDirectory = Path.GetDirectoryName(archivePath) ?? string.Empty;
        var saveError = _settings.Save(settings => settings.LastArchiveDirectory = savedDirectory);

        NoCache();

        return Result.Ok<object>(new
        {
            archivePath = selection.ArchivePath,
            archiveFileName = selection.ArchiveFileName,
            format = ArchiveExtractor.GetFormat(archivePath),
            sizeBytes = SafeLength(archivePath),
            site = selection.Site,
            equipmentId = selection.EquipmentId,
            siteParsed = selection.SiteParsed,
            equipmentParsed = selection.EquipmentParsed,
            siteOrigin = selection.SiteOrigin,
            equipmentOrigin = selection.EquipmentOrigin,
            notes = selection.Notes,
            summary = selection.ArchiveFileName + " · site=" + selection.Site + " / equipment_id=" + selection.EquipmentId,
            lastArchiveDirectory = savedDirectory,
            settingsSaveError = saveError,
            settingsPath = _settings.FilePath,
        });
    }

    /// <summary>去掉客户端文件名里的非法字符，防止路径穿越或非法文件名。</summary>
    private static string SanitizeFileName(string? fileName)
    {
        var name = (fileName ?? string.Empty).Trim();
        if (name.Length == 0) return string.Empty;

        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');

        name = name.Trim('.', ' ');
        return name.Length == 0 ? string.Empty : name;
    }

    /// <summary>目录存在且可写（写入一个探测文件后立即删除）。</summary>
    private static bool IsWritableDirectory(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !System.IO.Directory.Exists(dir)) return false;

            var probe = Path.Combine(dir, ".write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                stream.WriteByte(0);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>重名时在主干名后追加时间戳后缀，不覆盖已有文件。</summary>
    private static string BuildUniqueTargetPath(string dir, string fileName)
    {
        var (baseName, extension) = SplitArchiveName(fileName);
        var candidate = Path.Combine(dir, baseName + extension);
        if (!System.IO.File.Exists(candidate)) return candidate;

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        for (var i = 0; i < 100; i++)
        {
            var suffix = i == 0 ? string.Empty : "_" + i;
            candidate = Path.Combine(dir, baseName + "_" + stamp + suffix + extension);
            if (!System.IO.File.Exists(candidate)) return candidate;
        }

        return Path.Combine(dir, baseName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + extension);
    }

    /// <summary>拆分出复合扩展名（.tar.gz / .tgz / .zip / .gz）。</summary>
    private static (string BaseName, string Extension) SplitArchiveName(string fileName)
    {
        foreach (var extension in new[] { ".tar.gz", ".tgz", ".zip", ".gz" })
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return (fileName[..^extension.Length], fileName[^extension.Length..]);
        }

        return (Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName));
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new System.IO.FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private void NoCache()
    {
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
    }
}
