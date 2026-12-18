using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using PMI.LokiBackfillTool.Api.Models;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>
/// 共享目录上传（把补采压缩包复制到 <c>{shareRootPath}\{site}</c>）。
///
/// 设计约束：
///   * 共享根路径、站点子目录模式、覆盖策略全部来自 settings.json，代码中不硬编码实际目标路径；
///   * 任何失败（不可达 / 权限不足 / 路径不存在 / IO 错误）都只返回失败结果，绝不抛出到调用方，
///     因此不会阻断补采主流程、也不会弹出阻断式对话框；
///   * 复制后校验「字节数 + SHA256」，与源文件不一致即判定失败并保留差异信息；
///   * 不删除共享目录中的任何既有文件：Rename 策略只新建带时间戳后缀的新文件，
///     Skip 策略直接放弃本次上传，Overwrite 策略按配置覆盖同名目标。
/// </summary>
public static class ShareUploadService
{
    /// <summary>站点子目录缺失时使用的占位目录名（避免直接写根目录）。</summary>
    private const string UnknownSiteFolder = "_UNKNOWN_SITE";

    /// <summary>重名改名的最大尝试次数，超过则判定失败。</summary>
    private const int MaxRenameAttempts = 200;

    /// <summary>状态栏 / 追溯日志用的一行式配置描述（不含任何凭据）。</summary>
    public static string DescribeConfiguration(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.ShareUploadEnabled)
        {
            return "共享上传：未启用（settings.json shareUploadEnabled=false）";
        }

        string root = describeRoot(settings);
        return "共享上传：已启用 · " + root + " · 策略 " + safe(settings.ShareOverwritePolicy, "Rename");
    }

    /// <summary>
    /// 只读探测共享根路径：仅做一次目录枚举，用于验证入口与人工排查，不修改任何内容。
    /// </summary>
    public static ShareProbeResult Probe(string? rootPath)
    {
        var result = new ShareProbeResult { RootPath = (rootPath ?? string.Empty).Trim() };
        var watch = Stopwatch.StartNew();
        try
        {
            if (result.RootPath.Length == 0)
            {
                result.Message = "shareRootPath 未配置";
                return result;
            }

            if (!Directory.Exists(result.RootPath))
            {
                result.Message = "路径不可达或不存在：" + result.RootPath;
                return result;
            }

            foreach (string dir in Directory.EnumerateDirectories(result.RootPath).Take(50))
            {
                result.SubDirectories.Add(Path.GetFileName(dir));
            }

            result.Ok = true;
            result.Message = "可达（只读列目录成功，子目录 "
                             + result.SubDirectories.Count.ToString(CultureInfo.InvariantCulture) + " 个）";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = DescribeFailure(ex);
            return result;
        }
        finally
        {
            watch.Stop();
            result.ElapsedMilliseconds = watch.ElapsedMilliseconds;
        }
    }

    /// <summary>按配置与站点计算目标子目录的完整路径（不创建目录）。</summary>
    public static string BuildTargetDirectory(AppSettings settings, string? site)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string root = (settings.ShareRootPath ?? string.Empty).Trim();
        string folder = BuildSiteFolderName(settings, site);
        if (root.Length == 0)
        {
            return folder;
        }

        return Path.Combine(root, folder);
    }

    /// <summary>按 shareSiteFolderPattern 生成站点子目录名（支持 {site} / {siteLower} / {date}）。</summary>
    public static string BuildSiteFolderName(AppSettings settings, string? site)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string siteText = (site ?? string.Empty).Trim();
        if (siteText.Length == 0)
        {
            siteText = UnknownSiteFolder;
        }

        string pattern = string.IsNullOrWhiteSpace(settings.ShareSiteFolderPattern)
            ? "{site}"
            : settings.ShareSiteFolderPattern.Trim();

        string folder = pattern
            .Replace("{site}", siteText, StringComparison.OrdinalIgnoreCase)
            .Replace("{siteLower}", siteText.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Trim();

        if (folder.Length == 0)
        {
            folder = siteText;
        }

        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            folder = folder.Replace(invalid, '_');
        }

        return folder.Trim('\\', '/');
    }

    /// <summary>
    /// 把压缩包复制到 <c>{shareRootPath}\{site}</c>。永不抛出异常。
    /// </summary>
    /// <param name="settings">运行期配置。</param>
    /// <param name="archivePath">本次补采的压缩包绝对路径。</param>
    /// <param name="site">本次补采确定的站点。</param>
    /// <param name="fileNamePrefix">目标文件名前缀（测试用 <c>_TEST_</c>，正式流程为空）。</param>
    public static ShareUploadResult Upload(
        AppSettings settings,
        string? archivePath,
        string? site,
        string fileNamePrefix = "")
    {
        ArgumentNullException.ThrowIfNull(settings);

        var result = new ShareUploadResult
        {
            ShareRootPath = (settings.ShareRootPath ?? string.Empty).Trim(),
            SourcePath = archivePath ?? string.Empty,
            Policy = AppSettings.NormalizeShareOverwritePolicy(settings.ShareOverwritePolicy)
        };

        var watch = Stopwatch.StartNew();
        try
        {
            if (!settings.ShareUploadEnabled)
            {
                result.Skipped = true;
                result.Status = "未上传";
                result.Message = "shareUploadEnabled=false，按配置跳过共享上传";
                return result;
            }

            string source = (archivePath ?? string.Empty).Trim();
            if (source.Length == 0 || !File.Exists(source))
            {
                result.Status = "失败";
                result.Message = source.Length == 0 ? "未取到本次补采的压缩包路径" : "压缩包不存在：" + source;
                return result;
            }

            if (result.ShareRootPath.Length == 0)
            {
                result.Status = "失败";
                result.Message = "shareRootPath 未配置";
                return result;
            }

            result.SourceBytes = new FileInfo(source).Length;
            result.TargetDirectory = BuildTargetDirectory(settings, site);
            if (!Directory.Exists(result.TargetDirectory))
            {
                Directory.CreateDirectory(result.TargetDirectory);
                result.DirectoryCreated = true;
            }

            string prefix = fileNamePrefix ?? string.Empty;
            string sourceName = Path.GetFileName(source);
            string plannedName = prefix + sourceName;
            string targetPath = Path.Combine(result.TargetDirectory, plannedName);
            bool overwrite = false;

            if (File.Exists(targetPath))
            {
                if (result.Policy == "Skip")
                {
                    result.Skipped = true;
                    result.Status = "未上传";
                    result.TargetPath = targetPath;
                    result.Message = "同名文件已存在，按 Skip 策略跳过（未修改既有文件）";
                    return result;
                }

                if (result.Policy == "Overwrite")
                {
                    overwrite = true;
                    result.Overwritten = true;
                }
                else
                {
                    targetPath = buildRenamedTarget(result.TargetDirectory, plannedName);
                    if (string.IsNullOrEmpty(targetPath))
                    {
                        result.Status = "失败";
                        result.Message = "同名文件过多，Rename 策略在 " + MaxRenameAttempts.ToString(CultureInfo.InvariantCulture)
                                         + " 次尝试后仍未找到可用文件名";
                        return result;
                    }

                    result.Renamed = true;
                }
            }

            result.TargetPath = targetPath;
            File.Copy(source, targetPath, overwrite);

            var targetInfo = new FileInfo(targetPath);
            result.TargetBytes = targetInfo.Exists ? targetInfo.Length : 0;
            result.Sha256Source = computeSha256(source);
            result.Sha256Target = computeSha256(targetPath);
            result.Sha256Match = result.SourceBytes == result.TargetBytes
                                 && string.Equals(result.Sha256Source, result.Sha256Target, StringComparison.OrdinalIgnoreCase);

            if (!result.Sha256Match)
            {
                result.Status = "失败";
                result.Message = "复制后校验不一致（源 " + result.SourceBytes.ToString(CultureInfo.InvariantCulture)
                                 + " 字节 / SHA256 " + shortSha(result.Sha256Source)
                                 + "，目标 " + result.TargetBytes.ToString(CultureInfo.InvariantCulture)
                                 + " 字节 / SHA256 " + shortSha(result.Sha256Target)
                                 + "），请人工核查目标文件 " + targetPath;
                return result;
            }

            result.Success = true;
            result.Status = "已上传";
            result.Message = "已复制到共享目录并通过字节数与 SHA256 校验";
            return result;
        }
        catch (Exception ex)
        {
            result.Status = "失败";
            result.Message = DescribeFailure(ex);
            return result;
        }
        finally
        {
            watch.Stop();
            result.ElapsedMilliseconds = watch.ElapsedMilliseconds;
        }
    }

    /// <summary>把上传结果追加到追溯日志（与邮件段并列，失败返回 false，不抛出）。</summary>
    public static bool AppendToTraceLog(string? logPath, ShareUploadResult? result)
    {
        if (string.IsNullOrWhiteSpace(logPath) || result is null)
        {
            return false;
        }

        try
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("-- 共享目录上传 --");
            sb.AppendLine("状态：" + safe(result.Status, "未上传"));
            if (!result.Success)
            {
                sb.AppendLine("原因：" + safe(result.Message, "未提供"));
            }

            sb.AppendLine("共享根路径：" + safe(result.ShareRootPath, "(空)"));
            sb.AppendLine("站点子目录：" + safe(result.TargetDirectory, "(未计算)"));
            sb.AppendLine("源压缩包：" + safe(result.SourcePath, "(空)"));
            sb.AppendLine("目标文件：" + safe(result.TargetPath, "(未生成)"));
            sb.AppendLine("源字节数：" + result.SourceBytes.ToString(CultureInfo.InvariantCulture)
                          + "  目标字节数：" + result.TargetBytes.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("SHA256(源)：" + safe(result.Sha256Source, "(未计算)"));
            sb.AppendLine("SHA256(目标)：" + safe(result.Sha256Target, "(未计算)"));
            sb.AppendLine("校验结果：" + (result.Sha256Match ? "字节数与 SHA256 一致" : "不一致或未执行"));
            sb.AppendLine("覆盖策略：" + safe(result.Policy, "Rename")
                          + "（改名=" + (result.Renamed ? "是" : "否")
                          + " 覆盖=" + (result.Overwritten ? "是" : "否")
                          + " 新建目录=" + (result.DirectoryCreated ? "是" : "否") + "）");
            sb.AppendLine("耗时：" + result.ElapsedMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
            sb.AppendLine("说明：共享路径来自 settings.json，上传失败不影响补采结果。");

            File.AppendAllText(logPath, sb.ToString(), new UTF8Encoding(false));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 测试收尾：删除本次验证自建的测试副本。
    /// 仅当目标文件名带测试前缀、位于共享根路径之下、且 SHA256 与源文件一致时才会删除；
    /// 其余情况一律拒绝删除，确保不会误删共享目录中的既有文件。
    /// </summary>
    public static bool TryDeleteTestCopy(ShareUploadResult? result, string requiredPrefix, out string message)
    {
        message = string.Empty;

        if (result is null)
        {
            message = "无上传结果，未执行删除";
            return false;
        }

        if (!result.Success || !result.Sha256Match)
        {
            message = "上传未成功或校验未通过，不删除任何文件（目标 " + safe(result.TargetPath, "(未生成)") + "）";
            return false;
        }

        string target = (result.TargetPath ?? string.Empty).Trim();
        if (target.Length == 0 || !File.Exists(target))
        {
            message = "目标文件不存在，无需删除：" + target;
            return false;
        }

        string name = Path.GetFileName(target);
        if (requiredPrefix.Length > 0 && !name.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
        {
            message = "目标文件名不带测试前缀 " + requiredPrefix + "，拒绝删除：" + target;
            return false;
        }

        string root = (result.ShareRootPath ?? string.Empty).Trim();
        if (root.Length == 0
            || !target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            message = "目标路径不在共享根路径之下，拒绝删除：" + target;
            return false;
        }

        try
        {
            File.Delete(target);
            message = "已删除本次自建的测试副本：" + target
                      + "（SHA256 " + safe(result.Sha256Target, "(未计算)") + "）";
            return true;
        }
        catch (Exception ex)
        {
            message = "删除测试副本失败：" + DescribeFailure(ex);
            return false;
        }
    }

    /// <summary>把异常翻译成「网络 / 权限 / 路径」可判读的原因描述。</summary>
    public static string DescribeFailure(Exception ex)
    {
        string detail = (ex.Message ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        string kind;

        if (ex is UnauthorizedAccessException)
        {
            kind = "权限不足";
        }
        else if (ex is DirectoryNotFoundException)
        {
            kind = "路径不存在";
        }
        else if (ex is IOException)
        {
            kind = "网络不可达或 IO 错误";
        }
        else if (ex is PathTooLongException)
        {
            kind = "目标路径过长";
        }
        else
        {
            kind = "其他错误";
        }

        return kind + "（" + ex.GetType().Name + "）：" + (detail.Length == 0 ? "无详细信息" : detail);
    }

    private static string buildRenamedTarget(string directory, string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);

        for (int i = 0; i < MaxRenameAttempts; i++)
        {
            string suffix = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            if (i > 0)
            {
                suffix += "_" + i.ToString(CultureInfo.InvariantCulture);
            }

            string candidate = Path.Combine(directory, name + "_" + suffix + ext);
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            Thread.Sleep(5);
        }

        return string.Empty;
    }

    private static string computeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(stream);
        var sb = new StringBuilder(hash.Length * 2);
        foreach (byte b in hash)
        {
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static string shortSha(string value)
        => value.Length <= 16 ? value : value.Substring(0, 16) + "…";

    private static string describeRoot(AppSettings settings)
    {
        string root = (settings.ShareRootPath ?? string.Empty).Trim();
        return root.Length == 0 ? "shareRootPath 未配置" : root;
    }

    private static string safe(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
