using System.IO;
using System.Text;

namespace LogExtractor.Services;

/// <summary>把扫描范围快照渲染成可读文本（界面「扫描 / 排除清单」窗口与自检输出共用）。</summary>
public static class ScanScopeReport
{
    public static string BuildText(ScanScope scope)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"日志根目录：{scope.RootDirectory}");
        builder.AppendLine($"输出根目录：{(scope.OutputRootDirectory.Length == 0 ? "（未设置）" : scope.OutputRootDirectory)}");

        if (scope.OutputRootInsideRoot)
        {
            builder.AppendLine($"警告：{LogScanScope.OutputInsideWarning}");
            if (scope.OutputRootEqualsRoot)
            {
                builder.AppendLine("说明：输出根目录与日志根目录相同，仅按目录命名规则排除 *_故障日志_* 目录。");
            }
        }
        else
        {
            builder.AppendLine("输出目录检查：输出根目录在日志扫描范围之外（无重叠风险）。");
        }

        builder.AppendLine();

        builder.AppendLine($"== 已扫描日志文件（{scope.LogFiles.Count} 个，排除前共发现 {scope.DiscoveredLogFiles} 个 bfi*.log）==");
        if (scope.LogFiles.Count == 0)
        {
            builder.AppendLine("（无）");
        }
        else
        {
            int index = 0;
            foreach (string file in scope.LogFiles)
            {
                index++;
                builder.AppendLine($"{index}. {ToRelative(scope.RootDirectory, file)}  [{FormatSize(file)}]");
            }
        }

        builder.AppendLine();
        builder.AppendLine($"== 排除清单（目录 {scope.ExcludedDirectoryCount} 个 / 文件 {scope.ExcludedFileCount} 个）==");
        if (scope.Exclusions.Count == 0)
        {
            builder.AppendLine("（本次没有被排除的目录或文件）");
        }
        else
        {
            int index = 0;
            foreach (ScanExclusion exclusion in scope.Exclusions)
            {
                index++;
                string suffix = exclusion.IsDirectory && exclusion.SkippedLogFiles > 0
                    ? $"，其下 {exclusion.SkippedLogFiles} 个 bfi*.log 已一并排除"
                    : string.Empty;
                builder.AppendLine($"{index}. [{exclusion.KindText}] {ToRelative(scope.RootDirectory, exclusion.Path)} → {exclusion.Reason}{suffix}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("== 提示 ==");
        builder.AppendLine($"- 跳过非日志文件 {scope.SkippedNonLogFiles} 个（csv / md / 非 bfi 前缀日志等，本来就不作为日志源）");
        builder.AppendLine($"- 参与扫描的日志副本数：{scope.LogFiles.Count}；被排除的日志副本数：{scope.ExcludedLogFiles}");
        foreach (string note in scope.Notes)
        {
            builder.AppendLine($"- {note}");
        }

        return builder.ToString();
    }

    /// <summary>状态栏用的一行摘要。</summary>
    public static string BuildStatusLine(ScanScope scope)
        => scope.Summary + (scope.OutputRootInsideRoot ? "；" + LogScanScope.OutputInsideWarning : string.Empty);

    private static string ToRelative(string root, string path)
    {
        if (root.Length == 0)
        {
            return path;
        }

        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return path.Substring(prefix.Length);
        }

        return path;
    }

    private static string FormatSize(string path)
    {
        try
        {
            long length = new FileInfo(path).Length;
            if (length >= 1024L * 1024L * 1024L)
            {
                return $"{length / 1024d / 1024d / 1024d:F2} GB";
            }

            if (length >= 1024L * 1024L)
            {
                return $"{length / 1024d / 1024d:F2} MB";
            }

            if (length >= 1024L)
            {
                return $"{length / 1024d:F1} KB";
            }

            return $"{length} B";
        }
        catch (Exception)
        {
            return "大小未知";
        }
    }
}
