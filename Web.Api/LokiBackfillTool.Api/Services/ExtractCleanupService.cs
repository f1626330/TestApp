using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PMI.LokiBackfillTool.Api.Services;

/// <summary>一次解压目录清理的结果。</summary>
public sealed class ExtractCleanupResult
{
    /// <summary>校验通过且目录存在、真正进入删除流程。</summary>
    public bool Attempted { get; set; }

    /// <summary>目标目录是否存在于磁盘上（false 表示本来就没有解压产物）。</summary>
    public bool Existed { get; set; }

    /// <summary>实际清理的目录绝对路径（程序内部固定解压目录）。</summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>本次运行自身使用的解压子目录（仅用于日志说明，可能为空）。</summary>
    public string RunDirectory { get; set; } = string.Empty;

    /// <summary>实际作用范围：本次解压子目录（可识别时）或解压根目录（仅清残留空目录）。</summary>
    public string ScopePath { get; set; } = string.Empty;

    /// <summary>true 表示只删除本次运行自身生成的解压子目录，未删除根目录下其它历史内容。</summary>
    public bool ScopedToRunDirectory { get; set; }

    /// <summary>删除的文件数。</summary>
    public int DeletedFiles { get; set; }

    /// <summary>删除文件对应的字节数（按删除前长度统计）。</summary>
    public long FreedBytes { get; set; }

    /// <summary>删除的子目录数。</summary>
    public int DeletedDirectories { get; set; }

    /// <summary>解压根目录是否已被移除（false 表示因占用或残留被保留）。</summary>
    public bool RootRemoved { get; set; }

    /// <summary>安全校验拒绝原因；非空表示没有执行任何删除。</summary>
    public string RefusalReason { get; set; } = string.Empty;

    /// <summary>删除失败明细（权限、占用等），不阻断任务结果。</summary>
    public List<string> Failures { get; } = new();

    /// <summary>是否完全成功（无拒绝、无失败、根目录已移除）。</summary>
    public bool Succeeded => Attempted && RefusalReason.Length == 0 && Failures.Count == 0 && RootRemoved;
}

/// <summary>
/// 解压目录清理器：删除本工具在「程序内部固定解压目录 .extract」下生成的解压产物。
/// 位置由程序内部决定、不接受任何配置输入；只对该目录生效，
/// 绝不触碰用户压缩包源文件、logs 追溯日志目录、output 导出目录与共享目录；
/// 任何失败（权限、占用）只记录明细，不抛出异常，不影响补采结果与退出码。
/// </summary>
public static class ExtractCleanupService
{
    /// <summary>程序目录下不允许被当作解压目录清理的兄弟目录（留痕与产物目录）。</summary>
    private static readonly string[] ProtectedSiblingDirectories = { "logs", "output" };

    /// <summary>
    /// 收尾清理：删除本次运行使用的解压运行子目录（并尽量移除固定解压根目录）。
    /// runDirectory 为空或不在固定目录内时，因固定目录完全由本工具所有，直接清理目录内全部残留。
    /// 永不抛出异常。
    /// </summary>
    public static ExtractCleanupResult Cleanup(string? runDirectory)
    {
        var result = new ExtractCleanupResult
        {
            RunDirectory = (runDirectory ?? string.Empty).Trim()
        };

        string fullRoot;
        string reason = ResolveFixedRoot(result, out fullRoot);
        if (reason.Length > 0)
        {
            result.RefusalReason = reason;
            return result;
        }

        result.RootPath = fullRoot;

        try
        {
            if (!Directory.Exists(fullRoot))
            {
                return result;
            }

            result.Existed = true;
            result.Attempted = true;

            string runFull = ResolveRunDirectory(fullRoot, result.RunDirectory, out bool scoped);
            result.ScopedToRunDirectory = scoped;
            result.ScopePath = scoped ? runFull : fullRoot;

            if (scoped)
            {
                DeleteFiles(runFull, result);
                DeleteChildDirectories(runFull, result);
                TryDeleteDirectory(runFull, result);
            }
            else
            {
                // 固定目录是程序内部临时目录，内容全部由本工具产生，识别不到运行子目录时整体清理
                DeleteFiles(fullRoot, result);
                DeleteChildDirectories(fullRoot, result);
            }

            RemoveRootIfEmpty(fullRoot, result);
        }
        catch (Exception ex)
        {
            result.Failures.Add("清理过程异常：" + ex.Message);
        }

        return result;
    }

    /// <summary>
    /// 启动兜底清理：清理上一次运行（异常退出、断电等）遗留在固定解压目录内的全部解压产物。
    /// 只作用于固定解压根目录内部，不删除用户压缩包、追溯日志、导出产物与共享目录内容。
    /// 永不抛出异常。
    /// </summary>
    public static ExtractCleanupResult CleanupLeftovers()
    {
        var result = new ExtractCleanupResult();

        string fullRoot;
        string reason = ResolveFixedRoot(result, out fullRoot);
        if (reason.Length > 0)
        {
            result.RefusalReason = reason;
            return result;
        }

        result.RootPath = fullRoot;

        try
        {
            if (!Directory.Exists(fullRoot))
            {
                return result;
            }

            result.Existed = true;
            result.Attempted = true;
            result.ScopedToRunDirectory = false;
            result.ScopePath = fullRoot;

            DeleteFiles(fullRoot, result);
            DeleteChildDirectories(fullRoot, result);
            RemoveRootIfEmpty(fullRoot, result);
        }
        catch (Exception ex)
        {
            result.Failures.Add("清理过程异常：" + ex.Message);
        }

        return result;
    }

    /// <summary>解析程序内部固定解压目录并做路径安全校验；返回空串表示通过。</summary>
    private static string ResolveFixedRoot(ExtractCleanupResult result, out string fullRoot)
    {
        fullRoot = string.Empty;

        string root;
        try
        {
            root = ArchiveExtractor.ResolveExtractRoot();
        }
        catch (Exception ex)
        {
            return "内部解压目录无法解析：" + ex.Message;
        }

        result.RootPath = root;
        return ValidateTarget(root, out fullRoot);
    }

    /// <summary>
    /// 路径安全校验：必须是绝对路径、不得含 ..、必须严格位于程序目录内，
    /// 且不得是程序目录本身、驱动器根、系统目录或 logs / output 目录。
    /// 返回空串表示通过，否则返回拒绝原因。
    /// </summary>
    private static string ValidateTarget(string raw, out string full)
    {
        full = string.Empty;

        if (raw.Length == 0)
        {
            return "解压目录为空，拒绝清理";
        }

        string[] segments = raw.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
        {
            return "解压目录路径包含 .. 跳出，拒绝清理：" + raw;
        }

        if (!Path.IsPathFullyQualified(raw))
        {
            return "解压目录不是绝对路径，拒绝清理：" + raw;
        }

        try
        {
            full = Path.GetFullPath(raw);
        }
        catch (Exception ex)
        {
            return "解压目录路径无法解析（" + ex.Message + "）：" + raw;
        }

        string fullTrim = full.TrimEnd('\\', '/');
        string baseFull = Path.GetFullPath(AppContext.BaseDirectory);
        string baseTrim = baseFull.TrimEnd('\\', '/');

        if (fullTrim.Length == 0)
        {
            return "解压目录为空，拒绝清理";
        }

        string? pathRoot = Path.GetPathRoot(full);
        if (pathRoot is not null && fullTrim.Equals(pathRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return "解压目录是驱动器根，拒绝清理：" + full;
        }

        if (fullTrim.Equals(baseTrim, StringComparison.OrdinalIgnoreCase))
        {
            return "解压目录是程序目录本身，拒绝清理：" + full;
        }

        if (!ArchiveExtractor.IsUnderDirectory(full, baseFull))
        {
            return "解压目录不在本工具程序目录（" + baseTrim + "）内，拒绝清理：" + full;
        }

        foreach (string systemDir in SystemDirectories())
        {
            if (ArchiveExtractor.IsUnderDirectory(full, systemDir))
            {
                return "解压目录位于系统目录（" + systemDir + "）内，拒绝清理：" + full;
            }
        }

        foreach (string sibling in ProtectedSiblingDirectories)
        {
            string protectedPath = Path.Combine(baseFull, sibling);
            if (ArchiveExtractor.IsUnderDirectory(full, protectedPath))
            {
                return "解压目录指向受保护目录（" + protectedPath + "），拒绝清理：" + full;
            }
        }

        return string.Empty;
    }

    /// <summary>系统级目录清单，命中即拒绝删除。</summary>
    private static IEnumerable<string> SystemDirectories()
    {
        var dirs = new List<string>();
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.System));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "..", "Default"));
        return dirs.Where(d => d.Length > 0 && Path.IsPathFullyQualified(d)).ToList();

        void Add(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir))
            {
                dirs.Add(dir.TrimEnd('\\', '/'));
            }
        }
    }

    /// <summary>
    /// 解析本次运行的解压子目录：必须为绝对路径、不含 ..、且严格位于解压根目录之内。
    /// 无法确认时 scoped 返回 false，调用方只做空目录回收，不做任何文件删除。
    /// </summary>
    private static string ResolveRunDirectory(string fullRoot, string runDirectory, out bool scoped)
    {
        scoped = false;
        if (runDirectory.Length == 0)
        {
            return fullRoot;
        }

        string[] segments = runDirectory.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == "..") || !Path.IsPathFullyQualified(runDirectory))
        {
            return fullRoot;
        }

        string runFull;
        try
        {
            runFull = Path.GetFullPath(runDirectory);
        }
        catch (Exception)
        {
            return fullRoot;
        }

        if (runFull.TrimEnd('\\', '/').Equals(fullRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            || !ArchiveExtractor.IsUnderDirectory(runFull, fullRoot)
            || !Directory.Exists(runFull))
        {
            return fullRoot;
        }

        scoped = true;
        return runFull;
    }

    /// <summary>删除指定目录本身（应为已清空的本次解压子目录），失败只记录。</summary>
    private static void TryDeleteDirectory(string directory, ExtractCleanupResult result)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, false);
                result.DeletedDirectories++;
            }
        }
        catch (Exception ex)
        {
            result.Failures.Add("删除解压子目录失败：" + directory + "（" + ex.Message + "）");
        }
    }

    /// <summary>逐个删除文件并统计数量与字节数；只读属性先复位，单文件失败不影响其余文件。</summary>
    private static void DeleteFiles(string fullRoot, ExtractCleanupResult result)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex)
        {
            result.Failures.Add("枚举解压文件失败：" + ex.Message);
            return;
        }

        foreach (string file in files)
        {
            long length = 0;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch (Exception)
            {
                length = 0;
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(file);
                result.DeletedFiles++;
                result.FreedBytes += length;
            }
            catch (Exception ex)
            {
                result.Failures.Add("删除文件失败：" + file + "（" + ex.Message + "）");
            }
        }
    }

    /// <summary>由深到浅删除已清空的子目录，失败（占用等）只记录。</summary>
    private static void DeleteChildDirectories(string fullRoot, ExtractCleanupResult result)
    {
        List<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(fullRoot, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex)
        {
            result.Failures.Add("枚举解压子目录失败：" + ex.Message);
            return;
        }

        // 路径越长层级越深，先删深层目录，保证父目录随后为空
        directories.Sort((a, b) => b.Length.CompareTo(a.Length));

        foreach (string directory in directories)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, false);
                    result.DeletedDirectories++;
                }
            }
            catch (Exception ex)
            {
                result.Failures.Add("删除子目录失败：" + directory + "（" + ex.Message + "）");
            }
        }
    }

    /// <summary>根目录仅在已清空时移除；被占用或仍有残留则保留并输出原因（允许保留空目录）。</summary>
    private static void RemoveRootIfEmpty(string fullRoot, ExtractCleanupResult result)
    {
        if (!Directory.Exists(fullRoot))
        {
            result.RootRemoved = true;
            return;
        }

        bool empty;
        try
        {
            empty = !Directory.EnumerateFileSystemEntries(fullRoot).Any();
        }
        catch (Exception ex)
        {
            result.Failures.Add("检查解压根目录失败：" + ex.Message);
            return;
        }

        if (!empty)
        {
            result.Failures.Add("解压根目录仍有未清理条目，已保留：" + fullRoot);
            return;
        }

        try
        {
            Directory.Delete(fullRoot, false);
            result.RootRemoved = true;
        }
        catch (Exception ex)
        {
            result.Failures.Add("解压根目录移除失败（可能被占用），已保留空目录：" + ex.Message);
        }
    }
}
